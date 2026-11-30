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

internal sealed class ObjectMetadataOperations : IS3ObjectMetadataOperationProvider
{
    private readonly FileSystemProviderContext _Context;

    public ObjectMetadataOperations(FileSystemProviderContext context) => _Context = context;

    private static void RejectVersionId(string? versionId)
    {
        if (!string.IsNullOrEmpty(versionId))
            throw new S3Exception(new Error(ErrorCode.NoSuchVersion));
    }

    /// <inheritdoc />
    public Task<Tagging> GetObjectTagsAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        RejectVersionId(versionId);
        var (_, targetPath) = _Context.EnsureObjectExists(bucket, key);
        var meta = _Context.ReadMeta(targetPath);
        return Task.FromResult(meta?.Tags ?? new Tagging(new TagSet()));
    }

    /// <inheritdoc />
    public async Task SetObjectTagsAsync(string bucket, string key, Tagging tags, string? versionId = null, CancellationToken cancellationToken = default)
    {
        RejectVersionId(versionId);
        var (_, targetPath) = _Context.EnsureObjectExists(bucket, key);
        await _Context.UpdateMetaAsync(targetPath, meta => meta.Tags = tags, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteObjectTagsAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        RejectVersionId(versionId);
        var (_, targetPath) = _Context.EnsureObjectExists(bucket, key);
        await _Context.UpdateMetaAsync(targetPath, meta => meta.Tags = null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<AccessControlPolicy> GetObjectAclAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        RejectVersionId(versionId);
        var (_, targetPath) = _Context.EnsureObjectExists(bucket, key);
        var meta = _Context.ReadMeta(targetPath);
        return Task.FromResult(meta?.Acl ?? S3MetadataHelper.CreateDefaultPolicy(_Context.DefaultOwner));
    }

    /// <inheritdoc />
    public async Task SetObjectAclAsync(string bucket, string key, AccessControlPolicy acl, string? versionId = null, CancellationToken cancellationToken = default)
    {
        RejectVersionId(versionId);
        var (_, targetPath) = _Context.EnsureObjectExists(bucket, key);
        await _Context.UpdateMetaAsync(targetPath, meta => meta.Acl = acl, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteObjectAclAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        RejectVersionId(versionId);
        var (_, targetPath) = _Context.EnsureObjectExists(bucket, key);
        await _Context.UpdateMetaAsync(targetPath, meta => meta.Acl = null, cancellationToken).ConfigureAwait(false);
    }
}
