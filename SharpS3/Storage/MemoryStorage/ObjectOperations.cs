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

internal sealed class ObjectOperations : IS3ObjectDataOperationProvider, IS3ChecksumPutBackend
{
    private static void EnsureVersionCanBeDeleted(ObjectVersionEntry version)
        => ObjectLockPolicy.EnsureCanDelete(version.LegalHold, version.Retention);

    private readonly InMemoryProviderContext _Context;

    public ObjectOperations(InMemoryProviderContext context) => _Context = context;

    /// <inheritdoc />
    public Task<ObjectMetadata?> GetObjectMetadataAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        var b = _Context.GetBucket(bucket);
        if (!b.TryGetValue(key, out var o))
            return Task.FromResult<ObjectMetadata?>(null);

        var version = _Context.GetObjectVersion(bucket, key, versionId);
        if (version == null)
            return Task.FromResult<ObjectMetadata?>(null);

        // If it's a delete marker, return 404
        if (version.IsDeleteMarker)
            return Task.FromResult<ObjectMetadata?>(null);

        var md = new ObjectMetadata(key, version.LastModified, version.ETag, version.Data?.Length ?? 0, _Context.DefaultOwner)
        {
            ContentType = version.ContentType,
            Checksum = CopyChecksum(version.Checksum),
            VersionId = version.VersionId == "null" ? null : version.VersionId,
            ServerSideEncryption = version.ServerSideEncryption,
            ServerSideEncryptionCustomerAlgorithm = version.ServerSideEncryptionCustomerAlgorithm,
            ServerSideEncryptionAwsKmsKeyId = version.ServerSideEncryptionAwsKmsKeyId
        };
        lock (o.SyncRoot)
        {
            md.LegalHold = version.LegalHold == null ? null : new LegalHold(version.LegalHold.Status);
            md.Retention = version.Retention == null ? null : new Retention(version.Retention.Mode, version.Retention.RetainUntilDate);
        }
        if (version.Metadata != null)
        {
            foreach (var kvp in version.Metadata)
            {
                md.Metadata[kvp.Key] = kvp.Value;
            }
        }

        return Task.FromResult<ObjectMetadata?>(md);
    }

    /// <inheritdoc />
    public Task<S3ObjectPayload> GetObjectAsync(string bucket, string key, long? rangeStart = null, long? rangeEnd = null, string? versionId = null, CancellationToken cancellationToken = default)
    {
        var b = _Context.GetBucket(bucket);
        if (!b.TryGetValue(key, out var o))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));

        var version = _Context.GetObjectVersion(bucket, key, versionId);
        if (version == null)
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));

        // If it's a delete marker, return 404
        if (version.IsDeleteMarker)
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));

        byte[]? data = version.Data;
        if (data == null)
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));

        long total = data.Length;

        S3ObjectPayload payload;
        if (rangeStart != null || rangeEnd != null)
        {
            var range = S3RangeResolver.Resolve(total, rangeStart, rangeEnd);
            long start = range.Start;
            long end = range.End;
            long length = range.Length;
            byte[] slice = new byte[length];
            Buffer.BlockCopy(data, (int)start, slice, 0, (int)length);

            payload = new S3ObjectPayload
            {
                Stream = new MemoryStream(slice),
                ContentLength = length,
                ContentType = version.ContentType,
                ETag = version.ETag,
                Checksum = CopyChecksum(version.Checksum),
                LastModified = version.LastModified,
                TotalSize = total,
                RangeStart = start,
                RangeEnd = end,
                ServerSideEncryption = version.ServerSideEncryption,
                ServerSideEncryptionCustomerAlgorithm = version.ServerSideEncryptionCustomerAlgorithm,
                ServerSideEncryptionAwsKmsKeyId = version.ServerSideEncryptionAwsKmsKeyId
            };
        }
        else
        {
            payload = new S3ObjectPayload
            {
                Stream = new MemoryStream(data, writable: false),
                ContentLength = total,
                ContentType = version.ContentType,
                ETag = version.ETag,
                Checksum = CopyChecksum(version.Checksum),
                LastModified = version.LastModified,
                TotalSize = total,
                ServerSideEncryption = version.ServerSideEncryption,
                ServerSideEncryptionCustomerAlgorithm = version.ServerSideEncryptionCustomerAlgorithm,
                ServerSideEncryptionAwsKmsKeyId = version.ServerSideEncryptionAwsKmsKeyId
            };
        }

        if (version.VersionId != "null")
            payload.Headers["x-amz-version-id"] = version.VersionId;
        lock (o.SyncRoot)
        {
            AddObjectLockHeaders(payload.Headers, version.LegalHold, version.Retention);
        }
        S3MetadataHelper.PopulateMetadataHeaders(payload, version.Metadata);
        return Task.FromResult(payload);
    }

    private static void AddObjectLockHeaders(Dictionary<string, string> headers, LegalHold? hold, Retention? retention)
    {
        if (hold != null)
            headers["x-amz-object-lock-legal-hold"] = hold.Status;
        if (retention?.RetainUntilDate is DateTime until)
        {
            headers["x-amz-object-lock-mode"] = retention.Mode == RetentionModeEnum.Compliance ? "COMPLIANCE" : "GOVERNANCE";
            headers["x-amz-object-lock-retain-until-date"] = until.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }
    }

    /// <inheritdoc />
    public async Task<string> PutObjectAsync(
        string bucket,
        string key,
        Stream data,
        long contentLength,
        string? contentType,
        Dictionary<string, string>? metadata = null,
        string? serverSideEncryption = null,
        string? serverSideEncryptionCustomerAlgorithm = null,
        string? serverSideEncryptionCustomerKey = null,
        string? serverSideEncryptionCustomerKeyMd5 = null,
        string? serverSideEncryptionAwsKmsKeyId = null,
        CancellationToken cancellationToken = default)
    {
        RejectServerSideEncryption(serverSideEncryption, serverSideEncryptionCustomerAlgorithm,
            serverSideEncryptionCustomerKey, serverSideEncryptionCustomerKeyMd5, serverSideEncryptionAwsKmsKeyId);
        var result = await PutLockedObjectAsync(bucket, key, data, contentLength, contentType, metadata, null, null, cancellationToken).ConfigureAwait(false);
        return result.ETag;
    }

    /// <inheritdoc />
    public async Task<(string ETag, string VersionId)> PutLockedObjectAsync(
        string bucket, string key, Stream data, long contentLength, string? contentType,
        Dictionary<string, string>? metadata, LegalHold? hold, Retention? retention,
        CancellationToken cancellationToken = default)
        => await PutLockedObjectCoreAsync(bucket, key, data, contentLength, contentType, metadata, hold, retention, null, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<(string ETag, string? VersionId)> PutObjectWithChecksumAsync(
        string bucket, string key, Stream data, long contentLength, string? contentType,
        Dictionary<string, string>? metadata, ObjectChecksum checksum,
        LegalHold? hold, Retention? retention, CancellationToken cancellationToken = default)
    {
        if (checksum == null) throw new ArgumentNullException(nameof(checksum));
        var result = await PutLockedObjectCoreAsync(bucket, key, data, contentLength, contentType, metadata, hold, retention, checksum, cancellationToken).ConfigureAwait(false);
        return (result.ETag, result.VersionId);
    }

    private async Task<(string ETag, string VersionId)> PutLockedObjectCoreAsync(
        string bucket, string key, Stream data, long contentLength, string? contentType,
        Dictionary<string, string>? metadata, LegalHold? hold, Retention? retention,
        ObjectChecksum? checksum, CancellationToken cancellationToken)
    {
        InMemoryProviderContext.ValidateObjectKey(key);
        if (data == null)
            throw new ArgumentNullException(nameof(data));

        var b = _Context.GetBucket(bucket);
        byte[] bytes = await _Context.ReadStreamBytesAsync(data, contentLength, cancellationToken).ConfigureAwait(false);
        string etag = ETagHelper.ComputeETag(bytes);
        string versionId;
        long newBytes = bytes.LongLength;
        long replacedBytes = 0;
        lock (_Context._BucketLifecycleLock)
        {
            if (!ReferenceEquals(_Context.GetBucket(bucket), b))
                throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
            bool versioningEnabled = _Context.GetBucketVersioning(bucket).Status == VersioningStatusEnum.Enabled;
            var version = new ObjectVersionEntry
            {
                VersionId = versioningEnabled ? Guid.NewGuid().ToString("N") : "null",
                IsDeleteMarker = false,
                Data = bytes,
                ETag = etag,
                Checksum = CopyChecksum(checksum),
                LastModified = DateTime.UtcNow,
                ContentType = string.IsNullOrEmpty(contentType) ? Constants.ContentTypeOctetStream : contentType!,
                Metadata = metadata != null ? new Dictionary<string, string>(metadata, StringComparer.OrdinalIgnoreCase) : null,
            };
            _Context.ApplyObjectLock(bucket, version, hold, retention);
            versionId = version.VersionId;
            var o = b.GetOrAdd(key, _ => new StoredObject());
            lock (o.SyncRoot)
            {
                replacedBytes = version.VersionId == "null"
                    ? o.Versions.Where(entry => entry.VersionId == "null").Sum(entry => entry.Data?.LongLength ?? 0)
                    : 0;
                _Context.EnsureCapacity(newBytes - replacedBytes);
                InMemoryObjectVersions.Add(o, version);
                _Context.ApplyStoredBytesDelta(newBytes - replacedBytes);
            }
        }

        return (etag, versionId);
    }

    private static ObjectChecksum? CopyChecksum(ObjectChecksum? checksum) =>
        checksum == null ? null : new ObjectChecksum { Algorithm = checksum.Algorithm, Value = checksum.Value, Type = checksum.Type };

    /// <inheritdoc />
    public Task DeleteObjectAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        DeleteObject(bucket, key, versionId);
        return Task.CompletedTask;
    }

    private Deleted DeleteObject(string bucket, string key, string? versionId)
    {
        lock (_Context._BucketLifecycleLock)
        {
            var b = _Context.GetBucket(bucket);
            var versioning = _Context.GetBucketVersioning(bucket);
            bool versioningEnabled = versioning.Status == VersioningStatusEnum.Enabled;
            bool versioningSuspended = !versioningEnabled && _Context.HasBucketBeenVersioned(bucket);
            if (!b.TryGetValue(key, out var o))
            {
                if (!string.IsNullOrEmpty(versionId) || (!versioningEnabled && !versioningSuspended))
                    return new Deleted(key, versionId!);
                o = b.GetOrAdd(key, _ => new StoredObject());
            }
            lock (o.SyncRoot)
            {
                if (versionId != null && versionId.Length != 0)
                {
                    int index = o.Versions.FindIndex(v => string.Equals(v.VersionId, versionId, StringComparison.Ordinal));
                    if (index < 0)
                        return new Deleted(key, versionId);
                    EnsureVersionCanBeDeleted(o.Versions[index]);
                    long removedBytes = o.Versions[index].Data?.LongLength ?? 0;
                    bool wasDeleteMarker = o.Versions[index].IsDeleteMarker;
                    o.Versions.RemoveAt(index);
                    if (removedBytes > 0)
                        _Context.RemoveStoredBytes(removedBytes);
                    if (o.Versions.Count == 0)
                        b.TryRemove(key, out _);
                    return new Deleted(key, versionId, wasDeleteMarker, wasDeleteMarker ? versionId : null!);
                }
                if (!versioningEnabled && !versioningSuspended)
                {
                    // Non-versioned bucket: remove the null version if present
                    long removedBytes = 0;
                    var nullVersion = o.Versions.FirstOrDefault(v => v.VersionId == "null");
                    if (nullVersion != null)
                    {
                        removedBytes = nullVersion.Data?.LongLength ?? 0;
                        o.Versions.Remove(nullVersion);
                    }
                    if (removedBytes > 0)
                        _Context.RemoveStoredBytes(removedBytes);
                    b.TryRemove(key, out _);
                    return new Deleted(key);
                }
                // Versioned or suspended: add a delete marker replacing the null version
                long replacedBytes = o.Versions.Where(v => v.VersionId == "null").Sum(v => v.Data?.LongLength ?? 0);
                string markerVersionId = versioningEnabled ? Guid.NewGuid().ToString("N") : "null";
                InMemoryObjectVersions.Add(o, new ObjectVersionEntry
                {
                    VersionId = markerVersionId,
                    IsDeleteMarker = true,
                    Data = null,
                    ETag = "\"\"",
                    LastModified = DateTime.UtcNow,
                    ContentType = Constants.ContentTypeOctetStream,
                    Metadata = null
                });
                if (replacedBytes > 0)
                    _Context.RemoveStoredBytes(replacedBytes);
                return new Deleted(key, deleteMarker: true, deleteMarkerVersionId: markerVersionId);
            }
        }
    }

    /// <inheritdoc />
    public Task<DeleteResult> DeleteMultipleObjectsAsync(string bucket, DeleteMultiple request, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        var result = new DeleteResult();

        if (request?.Objects != null)
        {
            foreach (var item in request.Objects)
            {
                if (!string.IsNullOrEmpty(item.Key))
                {
                    try
                    {
                        result.DeletedObjects.Add(DeleteObject(bucket, item.Key, item.VersionId));
                    }
                    catch (S3Exception ex) when (ex.Error?.Code == ErrorCode.AccessDenied)
                    {
                        result.Errors.Add(new Error(ErrorCode.AccessDenied, ex.Error.Message)
                        {
                            Key = item.Key,
                            VersionId = item.VersionId
                        });
                    }
                }
            }
        }

        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<CopyObjectResult> CopyObjectAsync(
        string srcBucket,
        string srcKey,
        string destBucket,
        string destKey,
        string? sourceVersionId = null,
        string? serverSideEncryption = null,
        string? serverSideEncryptionCustomerAlgorithm = null,
        string? serverSideEncryptionCustomerKey = null,
        string? serverSideEncryptionCustomerKeyMd5 = null,
        string? serverSideEncryptionAwsKmsKeyId = null,
        CancellationToken cancellationToken = default)
        => CopyObjectAsync(
            srcBucket, srcKey, destBucket, destKey,
            metadata: null,
            sourceVersionId: sourceVersionId,
            serverSideEncryption: serverSideEncryption,
            serverSideEncryptionCustomerAlgorithm: serverSideEncryptionCustomerAlgorithm,
            serverSideEncryptionCustomerKey: serverSideEncryptionCustomerKey,
            serverSideEncryptionCustomerKeyMd5: serverSideEncryptionCustomerKeyMd5,
            serverSideEncryptionAwsKmsKeyId: serverSideEncryptionAwsKmsKeyId,
            cancellationToken: cancellationToken);

    /// <inheritdoc />
    public Task<CopyObjectResult> CopyObjectAsync(
        string srcBucket,
        string srcKey,
        string destBucket,
        string destKey,
        Dictionary<string, string>? metadata,
        string? sourceVersionId = null,
        string? serverSideEncryption = null,
        string? serverSideEncryptionCustomerAlgorithm = null,
        string? serverSideEncryptionCustomerKey = null,
        string? serverSideEncryptionCustomerKeyMd5 = null,
        string? serverSideEncryptionAwsKmsKeyId = null,
        CancellationToken cancellationToken = default)
    {
        RejectServerSideEncryption(serverSideEncryption, serverSideEncryptionCustomerAlgorithm,
            serverSideEncryptionCustomerKey, serverSideEncryptionCustomerKeyMd5, serverSideEncryptionAwsKmsKeyId);
        return CopyLockedObjectAsync(srcBucket, srcKey, destBucket, destKey, metadata, sourceVersionId, null, null, cancellationToken);
    }

    /// <inheritdoc />
    public Task<CopyObjectResult> CopyLockedObjectAsync(
        string srcBucket, string srcKey, string destBucket, string destKey,
        Dictionary<string, string>? metadata, string? sourceVersionId, LegalHold? hold, Retention? retention,
        CancellationToken cancellationToken = default)
    {
        InMemoryProviderContext.ValidateObjectKey(destKey);
        var srcB = _Context.GetBucket(srcBucket);
        if (!srcB.TryGetValue(srcKey, out var srcObj))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));

        var srcVersion = _Context.GetObjectVersion(srcBucket, srcKey, sourceVersionId);
        if (srcVersion == null || srcVersion.IsDeleteMarker)
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));

        Tagging? sourceTags;
        AccessControlPolicy? sourceAcl;
        lock (srcObj.SyncRoot)
        {
            sourceTags = srcVersion.Tags != null ? S3MetadataHelper.CopyTags(srcVersion.Tags) : null;
            sourceAcl = srcVersion.Acl != null ? S3MetadataHelper.CopyAcl(srcVersion.Acl) : null;
        }

        if (_Context.MaxObjectSize is long maxObjectSize)
        {
            long sourceLength = srcVersion.Data?.Length ?? 0;
            if (sourceLength > maxObjectSize)
                throw new S3Exception(new Error(ErrorCode.EntityTooLarge));
        }

        var destB = _Context.GetBucket(destBucket);
        var destVersion = new ObjectVersionEntry
        {
            IsDeleteMarker = false,
            Data = srcVersion.Data != null ? (byte[])srcVersion.Data.Clone() : null,
            ETag = srcVersion.ETag,
            Checksum = srcVersion.Checksum?.Type == "COMPOSITE"
                ? new ObjectChecksum { Algorithm = srcVersion.Checksum.Algorithm, Value = MultipartChecksumService.Calculate(srcVersion.Checksum.Algorithm, srcVersion.Data!), Type = "FULL_OBJECT" }
                : CopyChecksum(srcVersion.Checksum),
            LastModified = DateTime.UtcNow,
            ContentType = srcVersion.ContentType,
            Metadata = metadata != null
                ? new Dictionary<string, string>(metadata, StringComparer.OrdinalIgnoreCase)
                : (srcVersion.Metadata != null ? new Dictionary<string, string>(srcVersion.Metadata, StringComparer.OrdinalIgnoreCase) : null),
            Tags = sourceTags,
            Acl = sourceAcl,
            ServerSideEncryption = srcVersion.ServerSideEncryption,
            ServerSideEncryptionCustomerAlgorithm = srcVersion.ServerSideEncryptionCustomerAlgorithm,
            ServerSideEncryptionAwsKmsKeyId = srcVersion.ServerSideEncryptionAwsKmsKeyId
        };

        Tagging? destTags = destVersion.Tags != null ? SerializationHelper.CopyObject(destVersion.Tags) : null;
        long newBytes = destVersion.Data?.LongLength ?? 0;
        long replacedBytes = 0;
        lock (_Context._BucketLifecycleLock)
        {
            if (!ReferenceEquals(_Context.GetBucket(destBucket), destB))
                throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
            destVersion.VersionId = _Context.GetBucketVersioning(destBucket).Status == VersioningStatusEnum.Enabled
                ? Guid.NewGuid().ToString("N")
                : "null";
            _Context.ApplyObjectLock(destBucket, destVersion, hold, retention);
            var destObj = destB.GetOrAdd(destKey, _ => new StoredObject());
            lock (destObj.SyncRoot)
            {
                replacedBytes = destVersion.VersionId == "null"
                    ? destObj.Versions.Where(entry => entry.VersionId == "null").Sum(entry => entry.Data?.LongLength ?? 0)
                    : 0;
                _Context.EnsureCapacity(newBytes - replacedBytes);
                InMemoryObjectVersions.Add(destObj, destVersion);
                destObj.Tags = destTags;
                _Context.ApplyStoredBytesDelta(newBytes - replacedBytes);
            }
        }

        var result = new CopyObjectResult(destVersion.ETag, destVersion.LastModified);
        result.VersionId = destVersion.VersionId;
        return Task.FromResult(result);
    }

    private static void RejectServerSideEncryption(
        string? serverSideEncryption,
        string? serverSideEncryptionCustomerAlgorithm,
        string? serverSideEncryptionCustomerKey,
        string? serverSideEncryptionCustomerKeyMd5,
        string? serverSideEncryptionAwsKmsKeyId)
    {
        if (!string.IsNullOrEmpty(serverSideEncryption) ||
            !string.IsNullOrEmpty(serverSideEncryptionCustomerAlgorithm) ||
            !string.IsNullOrEmpty(serverSideEncryptionCustomerKey) ||
            !string.IsNullOrEmpty(serverSideEncryptionCustomerKeyMd5) ||
            !string.IsNullOrEmpty(serverSideEncryptionAwsKmsKeyId))
        {
            throw new S3Exception(new Error(ErrorCode.NotImplemented,
                "Server-side encryption is not supported by the in-memory backend."));
        }
    }
}
