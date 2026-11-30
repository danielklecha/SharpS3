namespace SharpS3.Storage.CallbackStorage;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;

internal sealed class ObjectMetadataOperations(CallbackProviderContext context) : IS3ObjectMetadataOperationProvider
{
    private readonly CallbackProviderContext _Context = context;

    /// <inheritdoc />
    public Task<Tagging> GetObjectTagsAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
        => (_Context.GetObjectTags ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.GetObjectTags)))(bucket, key, versionId, cancellationToken);

    /// <inheritdoc />
    public Task SetObjectTagsAsync(string bucket, string key, Tagging tags, string? versionId = null, CancellationToken cancellationToken = default)
        => (_Context.SetObjectTags ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.SetObjectTags)))(bucket, key, tags, versionId, cancellationToken);

    /// <inheritdoc />
    public Task DeleteObjectTagsAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
        => (_Context.DeleteObjectTags ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.DeleteObjectTags)))(bucket, key, versionId, cancellationToken);

    /// <inheritdoc />
    public Task<AccessControlPolicy> GetObjectAclAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
        => (_Context.GetObjectAcl ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.GetObjectAcl)))(bucket, key, versionId, cancellationToken);

    /// <inheritdoc />
    public Task SetObjectAclAsync(string bucket, string key, AccessControlPolicy acl, string? versionId = null, CancellationToken cancellationToken = default)
        => (_Context.SetObjectAcl ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.SetObjectAcl)))(bucket, key, acl, versionId, cancellationToken);

    /// <inheritdoc />
    public Task DeleteObjectAclAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
        => (_Context.DeleteObjectAcl ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.DeleteObjectAcl)))(bucket, key, versionId, cancellationToken);
}
