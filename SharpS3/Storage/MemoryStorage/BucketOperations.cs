namespace SharpS3.Storage.MemoryStorage;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;

internal sealed class BucketOperations : IS3BucketOperationProvider, IS3StorageBackendListingLimits,
    IS3GetBucketPolicyService, IS3PutBucketPolicyService, IS3DeleteBucketPolicyService
{
    private readonly InMemoryProviderContext _Context;

    public BucketOperations(InMemoryProviderContext context) => _Context = context;

    /// <inheritdoc />
    public Task<ListAllMyBucketsResult> ListBucketsAsync(IS3Request request, CancellationToken cancellationToken = default)
    {
        var result = new ListAllMyBucketsResult
        {
            Owner = _Context.DefaultOwner,
            Buckets = new Buckets(_Context._Buckets.Keys
                .OrderBy(k => k, StringComparer.Ordinal)
                .Select(k => new Bucket(k, _Context._BucketMeta.TryGetValue(k, out var meta) ? meta.CreationDate : DateTime.UtcNow))
                .ToList())
        };

        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<bool> BucketExistsAsync(string bucket, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_Context._Buckets.ContainsKey(bucket));
    }

    /// <inheritdoc />
    public Task CreateBucketAsync(string bucket, CreateBucketConfiguration? configuration, CancellationToken cancellationToken = default)
    {
        BucketNameValidator.Validate(bucket);

        lock (_Context._BucketLifecycleLock)
        {
            if (_Context._Buckets.TryAdd(bucket, new ConcurrentDictionary<string, StoredObject>(StringComparer.Ordinal)))
            {
                _Context._BucketMeta[bucket] = new StoredBucketMeta
                {
                    CreationDate = DateTime.UtcNow,
                    Location = string.IsNullOrEmpty(configuration?.LocationConstraint) ? null : configuration!.LocationConstraint
                };
            }
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteBucketAsync(string bucket, CancellationToken cancellationToken = default)
    {
        lock (_Context._BucketLifecycleLock)
        {
            var b = _Context.GetBucket(bucket);
            if (!b.IsEmpty ||
                _Context._Uploads.Values.Any(upload => string.Equals(upload.Bucket, bucket, StringComparison.Ordinal)))
            {
                throw new S3Exception(new Error(ErrorCode.BucketNotEmpty));
            }

            _Context._Buckets.TryRemove(bucket, out _);
            _Context._BucketMeta.TryRemove(bucket, out _);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<LocationConstraint> GetBucketLocationAsync(string bucket, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        string? location = _Context._BucketMeta.TryGetValue(bucket, out var meta) ? meta.Location : null;
        return Task.FromResult(new LocationConstraint(string.IsNullOrEmpty(location) ? "us-east-1" : location));
    }

    /// <inheritdoc />
    public Task<ListMultipartUploadsResult> ListMultipartUploadsAsync(string bucket, CancellationToken cancellationToken = default)
    {
        return ListMultipartUploadsAsync(bucket, 0, cancellationToken);
    }

    /// <summary>
    /// Lists multipart uploads in a bucket, limiting enumeration when <paramref name="maxEntries"/> is positive.
    /// </summary>
    /// <param name="bucket">The bucket whose multipart uploads are listed.</param>
    /// <param name="maxEntries">Maximum number of uploads to enumerate, or zero to disable the limit.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The multipart uploads found in the bucket.</returns>
    /// <exception cref="S3Exception">Thrown when the bucket does not exist or the enumeration limit is exceeded.</exception>
    public Task<ListMultipartUploadsResult> ListMultipartUploadsAsync(
        string bucket,
        long maxEntries,
        CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        var r = new ListMultipartUploadsResult
        {
            Bucket = bucket,
            MaxUploads = 1000
        };

        long entryCount = 0;
        foreach (var u in _Context._Uploads.Values.Where(
                     upload => string.Equals(upload.Bucket, bucket, StringComparison.Ordinal)))
        {
            ListingEnumerationLimit.ThrowIfExceeded(++entryCount, maxEntries);
            r.Uploads.Add(new Upload
            {
                Key = u.Key,
                UploadId = u.UploadId,
                Owner = _Context.DefaultOwner,
                Initiator = _Context.DefaultOwner,
                StorageClass = StorageClassEnum.STANDARD,
                Initiated = u.Initiated
            });
        }

        r.Uploads = r.Uploads
            .OrderBy(u => u.Key, StringComparer.Ordinal)
            .ThenBy(u => u.UploadId, StringComparer.Ordinal)
            .ToList();

        return Task.FromResult(r);
    }

    /// <inheritdoc />
    public Task<ListBucketResult> ListObjectsAsync(string bucket, S3Request request, CancellationToken cancellationToken = default)
    {
        var b = _Context.GetBucket(bucket);
        if (request.MaxListObjectsEntries > 0 && b.Count > request.MaxListObjectsEntries)
            throw new S3Exception(new Error(ErrorCode.SlowDown, "The listing exceeded the configured enumeration limit."));
        bool isV2 = request.RetrieveQueryValue("list-type") == "2";
        string prefix = request.Prefix ?? "";
        string? delimiter = request.Delimiter;
        string? after = isV2 ? (request.ContinuationToken ?? request.StartAfter) : request.Marker;
        if (request.MaxKeys < 0)
            throw new S3Exception(new Error(ErrorCode.InvalidArgument));
        int max = Math.Min(request.MaxKeys, 1000);

        var r = new ListBucketResult
        {
            Name = bucket,
            Prefix = prefix,
            Delimiter = delimiter!,
            MaxKeys = max,
            Marker = (isV2 ? null : request.Marker)!,
            ContinuationToken = (isV2 ? request.ContinuationToken : null)!,
            StartAfter = (isV2 ? request.StartAfter : null)!
        };

        string? last = null;
        var seenPrefixes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var pair in b
                     .Where(entry => entry.Key.StartsWith(prefix, StringComparison.Ordinal))
                     .OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            string key = pair.Key;
            StoredObject o = pair.Value;
            ObjectVersionEntry? latestVersion;
            lock (o.SyncRoot)
                latestVersion = o.Versions.FirstOrDefault();
            if (latestVersion == null || latestVersion.IsDeleteMarker)
                continue;

            string entry = key;
            bool isPrefix = false;

            if (!string.IsNullOrEmpty(delimiter))
            {
                int i = key.IndexOf(delimiter, prefix.Length, StringComparison.Ordinal);
                if (i >= 0)
                {
                    entry = key.Substring(0, i + delimiter!.Length);
                    isPrefix = true;
                }
            }

            if (after != null && string.CompareOrdinal(entry, after) <= 0) continue;
            if (isPrefix && seenPrefixes.Contains(entry)) continue;

            if (r.Contents.Count + seenPrefixes.Count >= max)
            {
                r.IsTruncated = true;
                break;
            }

            if (isPrefix)
            {
                seenPrefixes.Add(entry);
                r.CommonPrefixes.Add(new CommonPrefixes(entry));
            }
            else
            {
                r.Contents.Add(new ObjectMetadata(key, latestVersion.LastModified, latestVersion.ETag, latestVersion.Data?.Length ?? 0, _Context.DefaultOwner));
            }

            // Track last entry for NextMarker (V1) - includes CommonPrefixes
            last = entry;
        }

        if (r.IsTruncated)
        {
            if (isV2) r.NextContinuationToken = last!;
            else r.NextMarker = last!;
        }

        if (isV2) r.KeyCount = r.Contents.Count + r.CommonPrefixes.Count;

        return Task.FromResult(r);
    }

    /// <inheritdoc />
    public Task<ListVersionsResult> ListObjectVersionsAsync(string bucket, CancellationToken cancellationToken = default)
    {
        return ListObjectVersionsAsync(bucket, 0, cancellationToken);
    }

    /// <inheritdoc />
    public Task<ListVersionsResult> ListObjectVersionsAsync(
        string bucket,
        long maxEntries,
        CancellationToken cancellationToken = default)
    {
        var b = _Context.GetBucket(bucket);
        var r = new ListVersionsResult
        {
            Name = bucket,
            MaxKeys = 1000
        };

        long entryCount = 0;
        foreach (var kvp in b)
        {
            var obj = kvp.Value;
            lock (obj.SyncRoot)
            {
                for (int versionIndex = 0; versionIndex < obj.Versions.Count; versionIndex++)
                {
                    var version = obj.Versions[versionIndex];
                    ListingEnumerationLimit.ThrowIfExceeded(++entryCount, maxEntries);
                    if (version.IsDeleteMarker)
                    {
                        r.DeleteMarkers.Add(new DeleteMarker(
                            kvp.Key,
                            version.VersionId,
                            versionIndex == 0,
                            version.LastModified,
                            _Context.DefaultOwner
                        ));
                    }
                    else
                    {
                        r.Versions.Add(new ObjectVersion(
                            kvp.Key,
                            version.VersionId,
                            versionIndex == 0,
                            version.LastModified,
                            version.ETag,
                            version.Data?.Length ?? 0,
                            _Context.DefaultOwner
                        ));
                    }
                }
            }
        }

        r.Versions = r.Versions
            .OrderBy(v => v.Key, StringComparer.Ordinal)
            .ThenByDescending(v => v.LastModified)
            .ToList();
        r.DeleteMarkers = r.DeleteMarkers
            .OrderBy(v => v.Key, StringComparer.Ordinal)
            .ThenByDescending(v => v.LastModified)
            .ToList();

        return Task.FromResult(r);
    }

    /// <inheritdoc />
    public Task<string> GetBucketPolicyAsync(string bucket, CancellationToken cancellationToken = default)
    {
        var meta = _Context.GetBucketMeta(bucket);
        return Task.FromResult(meta.Policy ?? string.Empty);
    }

    /// <inheritdoc />
    public Task PutBucketPolicyAsync(string bucket, string policy, CancellationToken cancellationToken = default)
    {
        var meta = _Context.GetBucketMeta(bucket);
        meta.Policy = policy;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteBucketPolicyAsync(string bucket, CancellationToken cancellationToken = default)
    {
        var meta = _Context.GetBucketMeta(bucket);
        meta.Policy = null;
        return Task.CompletedTask;
    }
}
