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

internal sealed class BucketMetadataOperations(CallbackProviderContext context) : IS3BucketMetadataOperationProvider,
    IS3GetBucketPolicyService, IS3PutBucketPolicyService, IS3DeleteBucketPolicyService
{
    private readonly CallbackProviderContext _Context = context;

    /// <inheritdoc />
    public Task<AccessControlPolicy> GetBucketAclAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.GetBucketAcl ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.GetBucketAcl)))(bucket, cancellationToken);

    /// <inheritdoc />
    public Task SetBucketAclAsync(string bucket, AccessControlPolicy acl, CancellationToken cancellationToken = default)
        => (_Context.SetBucketAcl ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.SetBucketAcl)))(bucket, acl, cancellationToken);

    /// <inheritdoc />
    public Task DeleteBucketAclAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.DeleteBucketAcl ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.DeleteBucketAcl)))(bucket, cancellationToken);

    /// <inheritdoc />
    public Task<Tagging> GetBucketTagsAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.GetBucketTags ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.GetBucketTags)))(bucket, cancellationToken);

    /// <inheritdoc />
    public Task SetBucketTagsAsync(string bucket, Tagging tagging, CancellationToken cancellationToken = default)
        => (_Context.SetBucketTags ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.SetBucketTags)))(bucket, tagging, cancellationToken);

    /// <inheritdoc />
    public Task DeleteBucketTagsAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.DeleteBucketTags ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.DeleteBucketTags)))(bucket, cancellationToken);

    /// <inheritdoc />
    public Task<VersioningConfiguration> GetBucketVersioningAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.GetBucketVersioning ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.GetBucketVersioning)))(bucket, cancellationToken);

    /// <inheritdoc />
    public Task SetBucketVersioningAsync(string bucket, VersioningConfiguration configuration, CancellationToken cancellationToken = default)
        => (_Context.SetBucketVersioning ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.SetBucketVersioning)))(bucket, configuration, cancellationToken);

    /// <inheritdoc />
    public Task<WebsiteConfiguration> GetBucketWebsiteAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.GetBucketWebsite ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.GetBucketWebsite)))(bucket, cancellationToken);

    /// <inheritdoc />
    public Task SetBucketWebsiteAsync(string bucket, WebsiteConfiguration configuration, CancellationToken cancellationToken = default)
        => (_Context.SetBucketWebsite ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.SetBucketWebsite)))(bucket, configuration, cancellationToken);

    /// <inheritdoc />
    public Task DeleteBucketWebsiteAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.DeleteBucketWebsite ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.DeleteBucketWebsite)))(bucket, cancellationToken);

    /// <inheritdoc />
    public Task<BucketLoggingStatus> GetBucketLoggingAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.GetBucketLogging ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.GetBucketLogging)))(bucket, cancellationToken);

    /// <inheritdoc />
    public Task SetBucketLoggingAsync(string bucket, BucketLoggingStatus loggingStatus, CancellationToken cancellationToken = default)
        => (_Context.SetBucketLogging ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.SetBucketLogging)))(bucket, loggingStatus, cancellationToken);

    /// <inheritdoc />
    public Task<string> GetBucketPolicyAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.GetBucketPolicy ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.GetBucketPolicy)))(bucket, cancellationToken);

    /// <inheritdoc />
    public Task PutBucketPolicyAsync(string bucket, string policy, CancellationToken cancellationToken = default)
        => (_Context.PutBucketPolicy ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.PutBucketPolicy)))(bucket, policy, cancellationToken);

    /// <inheritdoc />
    public Task DeleteBucketPolicyAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.DeleteBucketPolicy ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.DeleteBucketPolicy)))(bucket, cancellationToken);
}
