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

internal sealed class ObjectLockOperations : IS3ObjectLockBackend, IS3ObjectLockOperationProvider
{
    /// <inheritdoc />
    public Task<ObjectLockConfiguration> GetObjectLockConfigurationAsync(string bucket, CancellationToken cancellationToken = default)
    {
        lock (_Context._BucketLifecycleLock)
        {
            _Context.GetBucket(bucket);
            if (!_Context._BucketMeta.TryGetValue(bucket, out var meta) || meta.ObjectLock == null)
                throw new S3Exception(new Error(ErrorCode.ObjectLockConfigurationNotFoundError));
            return Task.FromResult(CopyLockConfiguration(meta.ObjectLock));
        }
    }

    /// <inheritdoc />
    public Task SetObjectLockConfigurationAsync(string bucket, ObjectLockConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ObjectLockConfiguration snapshot = ObjectLockPolicy.CopyConfiguration(configuration);
        lock (_Context._BucketLifecycleLock)
        {
            _Context.GetBucket(bucket);
            var meta = _Context._BucketMeta.GetOrAdd(bucket, _ => new StoredBucketMeta());
            lock (meta.SyncRoot)
            {
                meta.ObjectLock = snapshot;
                meta.Versioning = new VersioningConfiguration { Status = VersioningStatusEnum.Enabled };
                meta.HasBeenVersioned = true;
            }
        }
        return Task.CompletedTask;
    }

    private static ObjectLockConfiguration CopyLockConfiguration(ObjectLockConfiguration source)
    {
        var rule = source.Rule?.DefaultRetention;
        return new ObjectLockConfiguration
        {
            ObjectLockEnabled = source.ObjectLockEnabled,
            Rule = source.Rule == null ? null : new ObjectLockRule
            {
                DefaultRetention = rule == null ? null : new DefaultRetention
                {
                    Mode = rule.Mode,
                    Days = rule.Days,
                    Years = rule.Years,
                    DefaultEventHold = rule.DefaultEventHold == null ? null : new EventHoldDuration
                    {
                        Days = rule.DefaultEventHold.Days,
                        Years = rule.DefaultEventHold.Years
                    }
                }
            }
        };
    }

    /// <inheritdoc />
    public Task CreateLockedBucketAsync(string bucket, CreateBucketConfiguration? configuration, CancellationToken cancellationToken = default)
    {
        BucketNameValidator.Validate(bucket);
        lock (_Context._BucketLifecycleLock)
        {
            if (!_Context._Buckets.TryAdd(bucket, new ConcurrentDictionary<string, StoredObject>(StringComparer.Ordinal)))
                throw new S3Exception(new Error(ErrorCode.BucketAlreadyOwnedByYou));
            _Context._BucketMeta[bucket] = new StoredBucketMeta
            {
                ObjectLock = new ObjectLockConfiguration { ObjectLockEnabled = "Enabled" },
                Versioning = new VersioningConfiguration { Status = VersioningStatusEnum.Enabled },
                HasBeenVersioned = true
            };
        }
        return Task.CompletedTask;
    }

    private readonly InMemoryProviderContext _Context;

    private readonly ObjectOperations _Objects;
    private readonly MultipartOperations _Multipart;

    public ObjectLockOperations(InMemoryProviderContext context, ObjectOperations objects, MultipartOperations multipart)
    {
        _Context = context;
        _Objects = objects;
        _Multipart = multipart;
    }

    public Task<(string ETag, string VersionId)> PutLockedObjectAsync(
        string bucket, string key, Stream data, long contentLength, string? contentType,
        Dictionary<string, string>? metadata, LegalHold? hold, Retention? retention, CancellationToken cancellationToken = default)
        => _Objects.PutLockedObjectAsync(bucket, key, data, contentLength, contentType, metadata, hold, retention, cancellationToken);

    public Task<CopyObjectResult> CopyLockedObjectAsync(
        string srcBucket, string srcKey, string destBucket, string destKey, Dictionary<string, string>? metadata,
        string? sourceVersionId, LegalHold? hold, Retention? retention, CancellationToken cancellationToken = default)
        => _Objects.CopyLockedObjectAsync(srcBucket, srcKey, destBucket, destKey, metadata, sourceVersionId, hold, retention, cancellationToken);

    public Task<InitiateMultipartUploadResult> CreateLockedMultipartUploadAsync(
        string bucket, string key, LegalHold? hold, Retention? retention, CancellationToken cancellationToken = default)
        => _Multipart.CreateLockedMultipartUploadAsync(bucket, key, hold, retention, cancellationToken);

    /// <inheritdoc />
    public Task<LegalHold> GetLegalHoldAsync(string bucket, string key, CancellationToken cancellationToken = default)
        => GetLegalHoldAsync(bucket, key, null, cancellationToken);

    /// <inheritdoc />
    public Task SetLegalHoldAsync(string bucket, string key, LegalHold legalHold, CancellationToken cancellationToken = default)
        => SetLegalHoldAsync(bucket, key, null, legalHold, cancellationToken);

    /// <inheritdoc />
    public Task<Retention> GetRetentionAsync(string bucket, string key, CancellationToken cancellationToken = default)
        => GetRetentionAsync(bucket, key, null, cancellationToken);

    /// <inheritdoc />
    public Task SetRetentionAsync(string bucket, string key, Retention retention, CancellationToken cancellationToken = default)
        => SetRetentionAsync(bucket, key, null, retention, cancellationToken);

    /// <inheritdoc />
    public Task<LegalHold> GetLegalHoldAsync(string bucket, string key, string? versionId, CancellationToken cancellationToken = default)
    {
        lock (_Context._BucketLifecycleLock)
        {
            var (obj, version) = GetLockVersion(bucket, key, versionId);
            lock (obj.SyncRoot)
                return Task.FromResult(new LegalHold(version.LegalHold?.Status ?? "OFF"));
        }
    }

    /// <inheritdoc />
    public Task SetLegalHoldAsync(string bucket, string key, string? versionId, LegalHold legalHold, CancellationToken cancellationToken = default)
    {
        LegalHold snapshot = ObjectLockPolicy.CopyLegalHold(legalHold);
        lock (_Context._BucketLifecycleLock)
        {
            var (obj, version) = GetLockVersion(bucket, key, versionId);
            lock (obj.SyncRoot)
                version.LegalHold = snapshot;
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<Retention> GetRetentionAsync(string bucket, string key, string? versionId, CancellationToken cancellationToken = default)
    {
        lock (_Context._BucketLifecycleLock)
        {
            var (obj, version) = GetLockVersion(bucket, key, versionId);
            lock (obj.SyncRoot)
            {
                var retention = version.Retention;
                return Task.FromResult(retention == null
                    ? new Retention()
                    : new Retention(retention.Mode, retention.RetainUntilDate));
            }
        }
    }

    /// <inheritdoc />
    public Task SetRetentionAsync(string bucket, string key, string? versionId, Retention retention, CancellationToken cancellationToken = default)
    {
        Retention snapshot = ObjectLockPolicy.CopyRetention(retention);
        lock (_Context._BucketLifecycleLock)
        {
            var (obj, version) = GetLockVersion(bucket, key, versionId);
            lock (obj.SyncRoot)
            {
                ObjectLockPolicy.ValidateRetentionChange(version.Retention, snapshot);
                version.Retention = snapshot;
            }
        }
        return Task.CompletedTask;
    }

    private (StoredObject Object, ObjectVersionEntry Version) GetLockVersion(string bucket, string key, string? versionId)
    {
        var objects = _Context.GetBucket(bucket);
        if (!objects.TryGetValue(key, out var obj))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        lock (obj.SyncRoot)
        {
            var version = InMemoryObjectVersions.Find(obj, versionId);
            if (version == null || version.IsDeleteMarker)
                throw new S3Exception(new Error(string.IsNullOrEmpty(versionId) ? ErrorCode.NoSuchKey : ErrorCode.NoSuchVersion));
            if (!_Context._BucketMeta.TryGetValue(bucket, out var meta) || meta.ObjectLock == null)
                throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Object Lock is not enabled for this bucket."));
            return (obj, version);
        }
    }
}
