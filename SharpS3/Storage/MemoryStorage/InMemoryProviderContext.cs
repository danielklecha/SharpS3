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
    /// Bytes currently held by stored object versions and pending multipart parts.
    /// </summary>
    internal long CalculateStoredBytes()
    {
        long total = 0;
        foreach (var bucket in _Buckets.Values)
        {
            foreach (var stored in bucket.Values)
            {
                lock (stored.SyncRoot)
                {
                    foreach (var version in stored.Versions)
                        total += version.Data?.LongLength ?? 0;
                }
            }
        }

        foreach (var upload in _Uploads.Values)
        {
            foreach (var part in upload.Parts.Values)
                total += part.Data.LongLength;
        }

        return total;
    }

    /// <summary>
    /// Rejects a positive storage-size delta that would push stored data beyond <see cref="MaxTotalBytes"/>.
    /// Call while holding the mutation lock and subtract bytes replaced or removed by the same operation.
    /// </summary>
    internal void EnsureCapacity(long additionalBytes)
    {
        if (MaxTotalBytes is long limit && additionalBytes > 0 && CalculateStoredBytes() + additionalBytes > limit)
            throw new S3Exception(new Error(ErrorCode.ServiceUnavailable, "The in-memory storage capacity would be exceeded."));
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
