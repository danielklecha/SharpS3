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

internal sealed class BucketMetadataOperations : IS3BucketMetadataOperationProvider
{
    private static VersioningConfiguration CopyVersioningConfiguration(VersioningConfiguration source) =>
        new(source.Status, source.MfaDelete)
        {
            IncludeStatus = source.IncludeStatus,
            IncludeMfaDelete = source.IncludeMfaDelete
        };

    private readonly InMemoryProviderContext _Context;

    public BucketMetadataOperations(InMemoryProviderContext context) => _Context = context;

    /// <inheritdoc />
    public Task<AccessControlPolicy> GetBucketAclAsync(string bucket, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        if (_Context._BucketMeta.TryGetValue(bucket, out var m))
        {
            lock (m.SyncRoot)
            {
                if (m.Acl != null)
                    return Task.FromResult(S3MetadataHelper.CopyAcl(m.Acl));
            }
        }
        return Task.FromResult(S3MetadataHelper.CreateDefaultPolicy(_Context.DefaultOwner));
    }

    /// <inheritdoc />
    public Task SetBucketAclAsync(string bucket, AccessControlPolicy acl, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        var meta = _Context._BucketMeta.GetOrAdd(bucket, _ => new StoredBucketMeta());
        lock (meta.SyncRoot)
        {
            meta.Acl = S3MetadataHelper.CopyAcl(acl);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteBucketAclAsync(string bucket, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        if (_Context._BucketMeta.TryGetValue(bucket, out var m))
        {
            lock (m.SyncRoot)
            {
                m.Acl = null;
            }
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<Tagging> GetBucketTagsAsync(string bucket, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        if (_Context._BucketMeta.TryGetValue(bucket, out var m))
        {
            lock (m.SyncRoot)
            {
                if (m.Tags != null)
                    return Task.FromResult(S3MetadataHelper.CopyTags(m.Tags));
            }
        }
        throw new S3Exception(new Error(ErrorCode.NoSuchTagSet));
    }

    /// <inheritdoc />
    public Task SetBucketTagsAsync(string bucket, Tagging tags, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        var meta = _Context._BucketMeta.GetOrAdd(bucket, _ => new StoredBucketMeta());
        lock (meta.SyncRoot)
        {
            meta.Tags = S3MetadataHelper.CopyTags(tags);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteBucketTagsAsync(string bucket, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        if (_Context._BucketMeta.TryGetValue(bucket, out var m))
        {
            lock (m.SyncRoot)
            {
                m.Tags = null;
            }
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<VersioningConfiguration> GetBucketVersioningAsync(string bucket, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        if (_Context._BucketMeta.TryGetValue(bucket, out var m))
        {
            lock (m.SyncRoot)
            {
                if (m.Versioning != null)
                    return Task.FromResult(CopyVersioningConfiguration(m.Versioning));
            }
        }
        return Task.FromResult(new VersioningConfiguration());
    }

    /// <inheritdoc />
    public Task SetBucketVersioningAsync(string bucket, VersioningConfiguration configuration, CancellationToken cancellationToken = default)
    {
        lock (_Context._BucketLifecycleLock)
        {
            _Context.GetBucket(bucket);
            var meta = _Context._BucketMeta.GetOrAdd(bucket, _ => new StoredBucketMeta());
            lock (meta.SyncRoot)
            {
                if (meta.ObjectLock != null && configuration.Status != VersioningStatusEnum.Enabled)
                    throw new S3Exception(new Error(ErrorCode.InvalidBucketState, "Versioning cannot be suspended on an Object Lock bucket."));
                meta.Versioning = CopyVersioningConfiguration(configuration);
                if (configuration.Status == VersioningStatusEnum.Enabled)
                    meta.HasBeenVersioned = true;
            }
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<WebsiteConfiguration> GetBucketWebsiteAsync(string bucket, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        if (_Context._BucketMeta.TryGetValue(bucket, out var m))
        {
            lock (m.SyncRoot)
            {
                if (m.Website != null)
                    return Task.FromResult(m.Website);
            }
        }
        throw new S3Exception(new Error(ErrorCode.NoSuchWebsiteConfiguration));
    }

    /// <inheritdoc />
    public Task SetBucketWebsiteAsync(string bucket, WebsiteConfiguration configuration, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        var meta = _Context._BucketMeta.GetOrAdd(bucket, _ => new StoredBucketMeta());
        lock (meta.SyncRoot)
        {
            meta.Website = configuration;
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteBucketWebsiteAsync(string bucket, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        if (_Context._BucketMeta.TryGetValue(bucket, out var m))
        {
            lock (m.SyncRoot)
            {
                m.Website = null;
            }
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<BucketLoggingStatus> GetBucketLoggingAsync(string bucket, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        if (_Context._BucketMeta.TryGetValue(bucket, out var m))
        {
            lock (m.SyncRoot)
            {
                if (m.Logging != null)
                    return Task.FromResult(m.Logging);
            }
        }
        return Task.FromResult(new BucketLoggingStatus());
    }

    /// <inheritdoc />
    public Task SetBucketLoggingAsync(string bucket, BucketLoggingStatus logging, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        var meta = _Context._BucketMeta.GetOrAdd(bucket, _ => new StoredBucketMeta());
        lock (meta.SyncRoot)
        {
            meta.Logging = logging;
        }
        return Task.CompletedTask;
    }
}
