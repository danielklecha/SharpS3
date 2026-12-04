namespace SharpS3.Storage.FileStorage;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Serialization;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Streams;

internal sealed class BucketMetadataOperations : IS3BucketMetadataOperationProvider,
    IS3GetBucketPolicyService, IS3PutBucketPolicyService, IS3DeleteBucketPolicyService
{
    private readonly FileSystemProviderContext _Context;

    public BucketMetadataOperations(FileSystemProviderContext context) => _Context = context;

    public Task<AccessControlPolicy> GetBucketAclAsync(string bucket, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        var metadata = _Context.ReadBucketMeta(path);
        return Task.FromResult(metadata.Acl ?? S3MetadataHelper.CreateDefaultPolicy(_Context.DefaultOwner));
    }

    public async Task SetBucketAclAsync(string bucket, AccessControlPolicy acl, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        await _Context.UpdateBucketMetaAsync(path, metadata => metadata.Acl = acl, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBucketAclAsync(string bucket, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        await _Context.UpdateBucketMetaAsync(path, metadata => metadata.Acl = null, cancellationToken).ConfigureAwait(false);
    }

    public Task<Tagging> GetBucketTagsAsync(string bucket, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        var metadata = _Context.ReadBucketMeta(path);
        if (metadata.Tags != null) return Task.FromResult(metadata.Tags);
        throw new S3Exception(new Error(ErrorCode.NoSuchTagSet));
    }

    public async Task SetBucketTagsAsync(string bucket, Tagging tags, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        await _Context.UpdateBucketMetaAsync(path, metadata => metadata.Tags = tags, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBucketTagsAsync(string bucket, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        await _Context.UpdateBucketMetaAsync(path, metadata => metadata.Tags = null, cancellationToken).ConfigureAwait(false);
    }

    public Task<VersioningConfiguration> GetBucketVersioningAsync(string bucket, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        var metadata = _Context.ReadBucketMeta(path);
        return Task.FromResult(metadata.Versioning ?? new VersioningConfiguration());
    }

    public async Task SetBucketVersioningAsync(string bucket, VersioningConfiguration configuration, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        if (configuration.Status == VersioningStatusEnum.Enabled)
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "Object versioning is not supported by the filesystem backend."));
        await _Context.UpdateBucketMetaAsync(path, metadata => metadata.Versioning = configuration, cancellationToken).ConfigureAwait(false);
    }

    public Task<WebsiteConfiguration> GetBucketWebsiteAsync(string bucket, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        var metadata = _Context.ReadBucketMeta(path);
        if (metadata.Website != null) return Task.FromResult(metadata.Website);
        throw new S3Exception(new Error(ErrorCode.NoSuchWebsiteConfiguration));
    }

    public async Task SetBucketWebsiteAsync(string bucket, WebsiteConfiguration configuration, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        await _Context.UpdateBucketMetaAsync(path, metadata => metadata.Website = configuration, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBucketWebsiteAsync(string bucket, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        await _Context.UpdateBucketMetaAsync(path, metadata => metadata.Website = null, cancellationToken).ConfigureAwait(false);
    }

    public Task<BucketLoggingStatus> GetBucketLoggingAsync(string bucket, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        var metadata = _Context.ReadBucketMeta(path);
        return Task.FromResult(metadata.Logging ?? new BucketLoggingStatus());
    }

    public async Task SetBucketLoggingAsync(string bucket, BucketLoggingStatus logging, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        await _Context.UpdateBucketMetaAsync(path, metadata => metadata.Logging = logging, cancellationToken).ConfigureAwait(false);
    }

    public Task<string> GetBucketPolicyAsync(string bucket, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        var metadata = _Context.ReadBucketMeta(path);
        return Task.FromResult(metadata.Policy ?? string.Empty);
    }

    public async Task PutBucketPolicyAsync(string bucket, string policy, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        await _Context.UpdateBucketMetaAsync(path, metadata => metadata.Policy = policy, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBucketPolicyAsync(string bucket, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        await _Context.UpdateBucketMetaAsync(path, metadata => metadata.Policy = null, cancellationToken).ConfigureAwait(false);
    }
}
