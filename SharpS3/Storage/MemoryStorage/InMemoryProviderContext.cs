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

internal sealed class InMemoryProviderContext
{
    internal static void ValidateObjectKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Trim('/').Length == 0)
            throw new S3Exception(new Error(ErrorCode.InvalidRequest));
    }

    /// <summary>
    /// Gets the versioning configuration for a bucket.
    /// </summary>
    internal VersioningConfiguration GetBucketVersioning(string bucket)
    {
        if (_BucketMeta.TryGetValue(bucket, out var meta))
        {
            lock (meta.SyncRoot)
            {
                if (meta.Versioning != null)
                    return meta.Versioning;
            }
        }
        return new VersioningConfiguration(); // Default is Suspended
    }

    internal bool HasBucketBeenVersioned(string bucket)
    {
        if (!_BucketMeta.TryGetValue(bucket, out var meta))
            return false;
        lock (meta.SyncRoot)
            return meta.HasBeenVersioned;
    }

    internal readonly object _BucketLifecycleLock = new();
    internal readonly ConcurrentDictionary<string, ConcurrentDictionary<string, StoredObject>> _Buckets = new(StringComparer.Ordinal);
    internal readonly ConcurrentDictionary<string, StoredBucketMeta> _BucketMeta = new(StringComparer.Ordinal);
    internal readonly ConcurrentDictionary<string, StoredUpload> _Uploads = new(StringComparer.Ordinal);
    internal Owner DefaultOwner { get; set; } = new("in-memory-owner-id", "in-memory");
    internal bool ValidatePartETags { get; set; } = true;
    internal long? MaxObjectSize { get; set; }

    internal long? MaxTotalBytes { get; set; }

    /// <summary>
    /// Current total payload bytes across all object versions and pending multipart parts.
    /// Updated atomically alongside each mutation so capacity checks are O(1).
    /// </summary>
    internal long _StoredBytes;

    /// <summary>
    /// Rejects a positive storage-size delta that would push stored data beyond <see cref="MaxTotalBytes"/>.
    /// Call while holding the mutation lock and pass the net change in payload bytes.
    /// </summary>
    internal void EnsureCapacity(long netDeltaBytes)
    {
        if (MaxTotalBytes is long limit && netDeltaBytes > 0 && _StoredBytes + netDeltaBytes > limit)
            throw new S3Exception(new Error(ErrorCode.ServiceUnavailable, "The in-memory storage capacity would be exceeded."));
    }

    /// <summary>
    /// Adds payload bytes to the running counter. Call while holding the mutation lock.
    /// </summary>
    internal void AddStoredBytes(long bytes)
    {
        if (bytes > 0)
            _StoredBytes += bytes;
    }

    /// <summary>
    /// Removes payload bytes from the running counter. Call while holding the mutation lock.
    /// </summary>
    internal void RemoveStoredBytes(long bytes)
    {
        if (bytes > 0)
            _StoredBytes -= bytes;
    }

    internal void ApplyStoredBytesDelta(long netDeltaBytes)
    {
        if (netDeltaBytes > 0)
            AddStoredBytes(netDeltaBytes);
        else if (netDeltaBytes < 0)
            RemoveStoredBytes(-netDeltaBytes);
    }

    internal async Task<byte[]> ReadStreamBytesAsync(Stream data, long contentLength, CancellationToken cancellationToken)
    {
        if (contentLength < 0)
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Content length cannot be negative."));
        if (contentLength > int.MaxValue || (MaxObjectSize.HasValue && contentLength > MaxObjectSize.Value))
        {
            throw new S3Exception(new Error(ErrorCode.EntityTooLarge));
        }
        if (contentLength > 0)
        {
            byte[] bytes = new byte[contentLength];
            int read = 0;
            while (read < contentLength)
            {
                int n = await data.ReadAsync(bytes, read, (int)contentLength - read, cancellationToken).ConfigureAwait(false);
                if (n <= 0)
                    throw new S3Exception(new Error(ErrorCode.IncompleteBody));
                read += n;
            }

            // Trigger EOF check on wrapping verifying streams (e.g., Sha256PayloadVerifyingStream, Md5PayloadVerifyingStream)
            // so that payload verification occurs before backend commit.
            byte[] oneByte = new byte[1];
            int extra = await data.ReadAsync(oneByte, 0, 1, cancellationToken).ConfigureAwait(false);
            if (extra > 0)
                throw new S3Exception(new Error(ErrorCode.EntityTooLarge));

            return bytes;
        }
        else
        {
            using var ms = new MemoryStream();
            byte[] buffer = new byte[81920];
            long totalRead = 0;
            while (true)
            {
                int n = await data.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                if (n <= 0) break;
                totalRead += n;
                if ((MaxObjectSize.HasValue && totalRead > MaxObjectSize.Value) || totalRead > int.MaxValue)
                {
                    throw new S3Exception(new Error(ErrorCode.EntityTooLarge));
                }
                ms.Write(buffer, 0, n);
            }
            return ms.ToArray();
        }
    }

    internal ConcurrentDictionary<string, StoredObject> GetBucket(string bucket)
    {
        if (string.IsNullOrEmpty(bucket) || !_Buckets.TryGetValue(bucket, out var b))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        return b;
    }

    internal StoredBucketMeta GetBucketMeta(string bucket)
    {
        if (string.IsNullOrEmpty(bucket) || !_BucketMeta.TryGetValue(bucket, out var meta))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        return meta;
    }

    internal void EnsureBucketIsCurrent(string bucket, ConcurrentDictionary<string, StoredObject> expected)
    {
        if (!ReferenceEquals(GetBucket(bucket), expected))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
    }

    internal void EnsureUploadIsCurrent(string uploadId, StoredUpload expected)
    {
        if (!_Uploads.TryGetValue(uploadId, out var current) || !ReferenceEquals(current, expected))
            throw new S3Exception(new Error(ErrorCode.NoSuchUpload));
    }

    internal void ApplyObjectLock(string bucket, ObjectVersionEntry version, LegalHold? hold, Retention? retention)
    {
        var config = _BucketMeta.TryGetValue(bucket, out var meta) ? meta.ObjectLock : null;
        (version.LegalHold, version.Retention) =
            ObjectLockPolicy.ResolveNewVersion(config, version.LastModified, hold, retention);
    }

    /// <summary>
    /// Gets the latest version of an object, or the specified version.
    /// </summary>
    internal ObjectVersionEntry? GetObjectVersion(string bucket, string key, string? versionId)
    {
        var b = GetBucket(bucket);
        if (!b.TryGetValue(key, out var o))
            return null;

        lock (o.SyncRoot)
        {
            return InMemoryObjectVersions.Find(o, versionId);
        }
    }
}
