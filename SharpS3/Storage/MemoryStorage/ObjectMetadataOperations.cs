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

internal sealed class ObjectMetadataOperations : IS3ObjectMetadataOperationProvider
{
    private readonly InMemoryProviderContext _Context;

    public ObjectMetadataOperations(InMemoryProviderContext context) => _Context = context;

    private static ObjectVersionEntry GetMetadataVersion(StoredObject stored, string? versionId)
    {
        ObjectVersionEntry? version = InMemoryObjectVersions.Find(stored, versionId);
        if (version == null || version.IsDeleteMarker)
            throw new S3Exception(new Error(string.IsNullOrEmpty(versionId) ? ErrorCode.NoSuchKey : ErrorCode.NoSuchVersion));
        return version;
    }

    private static bool IsLatest(StoredObject stored, ObjectVersionEntry version) =>
        stored.Versions.Count > 0 && ReferenceEquals(stored.Versions[0], version);

    /// <inheritdoc />
    public Task<Tagging> GetObjectTagsAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        var b = _Context.GetBucket(bucket);
        if (!b.TryGetValue(key, out var o)) throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        lock (o.SyncRoot)
        {
            ObjectVersionEntry version = GetMetadataVersion(o, versionId);
            return Task.FromResult(version.Tags == null ? new Tagging(new TagSet()) : S3MetadataHelper.CopyTags(version.Tags));
        }
    }

    /// <inheritdoc />
    public Task SetObjectTagsAsync(string bucket, string key, Tagging tags, string? versionId = null, CancellationToken cancellationToken = default)
    {
        var b = _Context.GetBucket(bucket);
        if (!b.TryGetValue(key, out var o)) throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        lock (o.SyncRoot)
        {
            ObjectVersionEntry version = GetMetadataVersion(o, versionId);
            Tagging snapshot = S3MetadataHelper.CopyTags(tags);
            version.Tags = snapshot;
            if (IsLatest(o, version)) o.Tags = S3MetadataHelper.CopyTags(snapshot);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteObjectTagsAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        var b = _Context.GetBucket(bucket);
        if (!b.TryGetValue(key, out var o)) throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        lock (o.SyncRoot)
        {
            ObjectVersionEntry version = GetMetadataVersion(o, versionId);
            version.Tags = null;
            if (IsLatest(o, version)) o.Tags = null;
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<AccessControlPolicy> GetObjectAclAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        var b = _Context.GetBucket(bucket);
        if (!b.TryGetValue(key, out var o)) throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        lock (o.SyncRoot)
        {
            ObjectVersionEntry version = GetMetadataVersion(o, versionId);
            return Task.FromResult(version.Acl == null ? S3MetadataHelper.CreateDefaultPolicy(_Context.DefaultOwner) : S3MetadataHelper.CopyAcl(version.Acl));
        }
    }

    /// <inheritdoc />
    public Task SetObjectAclAsync(string bucket, string key, AccessControlPolicy acl, string? versionId = null, CancellationToken cancellationToken = default)
    {
        var b = _Context.GetBucket(bucket);
        if (!b.TryGetValue(key, out var o)) throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        lock (o.SyncRoot)
        {
            ObjectVersionEntry version = GetMetadataVersion(o, versionId);
            AccessControlPolicy snapshot = S3MetadataHelper.CopyAcl(acl);
            version.Acl = snapshot;
            if (IsLatest(o, version)) o.Acl = S3MetadataHelper.CopyAcl(snapshot);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteObjectAclAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        var b = _Context.GetBucket(bucket);
        if (!b.TryGetValue(key, out var o)) throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        lock (o.SyncRoot)
        {
            ObjectVersionEntry version = GetMetadataVersion(o, versionId);
            version.Acl = null;
            if (IsLatest(o, version)) o.Acl = null;
        }
        return Task.CompletedTask;
    }
}
