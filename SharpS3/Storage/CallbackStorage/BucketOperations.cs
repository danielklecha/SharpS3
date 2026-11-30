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

internal sealed class BucketOperations(CallbackProviderContext context) : IS3BucketOperationProvider
{
    private readonly CallbackProviderContext _Context = context;

    /// <inheritdoc />
    public Task<ListAllMyBucketsResult> ListBucketsAsync(IS3Request request, CancellationToken cancellationToken = default)
        => (_Context.ListBuckets ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.ListBuckets)))(request, cancellationToken);

    /// <inheritdoc />
    public Task<bool> BucketExistsAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.BucketExists ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.BucketExists)))(bucket, cancellationToken);

    /// <inheritdoc />
    public Task CreateBucketAsync(string bucket, CreateBucketConfiguration? configuration, CancellationToken cancellationToken = default)
        => (_Context.CreateBucket ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.CreateBucket)))(bucket, configuration, cancellationToken);

    /// <inheritdoc />
    public Task DeleteBucketAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.DeleteBucket ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.DeleteBucket)))(bucket, cancellationToken);

    /// <inheritdoc />
    public Task<LocationConstraint> GetBucketLocationAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.GetBucketLocation ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.GetBucketLocation)))(bucket, cancellationToken);

    /// <inheritdoc />
    public Task<ListBucketResult> ListObjectsAsync(string bucket, S3Request request, CancellationToken cancellationToken = default)
        => (_Context.ListObjects ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.ListObjects)))(bucket, request, cancellationToken);

    /// <inheritdoc />
    public Task<ListVersionsResult> ListObjectVersionsAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.ListObjectVersions ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.ListObjectVersions)))(bucket, cancellationToken);

    /// <inheritdoc />
    public Task<ListMultipartUploadsResult> ListMultipartUploadsAsync(string bucket, CancellationToken cancellationToken = default)
        => (_Context.ListMultipartUploads ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.ListMultipartUploads)))(bucket, cancellationToken);
}
