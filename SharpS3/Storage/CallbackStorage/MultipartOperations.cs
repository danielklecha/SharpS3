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

internal sealed class MultipartOperations(CallbackProviderContext context) : IS3MultipartOperationProvider
{
    private readonly CallbackProviderContext _Context = context;

    /// <inheritdoc />
    public Task<InitiateMultipartUploadResult> CreateMultipartUploadAsync(string bucket, string key, CancellationToken cancellationToken = default)
        => (_Context.CreateMultipartUpload ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.CreateMultipartUpload)))(bucket, key, cancellationToken);

    /// <inheritdoc />
    public Task<string> UploadPartAsync(string bucket, string key, string uploadId, int partNumber, Stream data, long contentLength, CancellationToken cancellationToken = default)
        => (_Context.UploadPart ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.UploadPart)))(bucket, key, uploadId, partNumber, data, contentLength, cancellationToken);

    /// <inheritdoc />
    public Task<CopyPartResult> UploadPartCopyAsync(string srcBucket, string srcKey, string destBucket, string destKey, string uploadId, int partNumber, string? sourceVersionId = null, long? rangeStart = null, long? rangeEnd = null, CancellationToken cancellationToken = default)
        => (_Context.UploadPartCopy ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.UploadPartCopy)))(srcBucket, srcKey, destBucket, destKey, uploadId, partNumber, sourceVersionId, rangeStart, rangeEnd, cancellationToken);

    /// <inheritdoc />
    public Task<CompleteMultipartUploadResult> CompleteMultipartUploadAsync(string bucket, string key, string uploadId, CompleteMultipartUpload parts, CancellationToken cancellationToken = default)
        => (_Context.CompleteMultipartUpload ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.CompleteMultipartUpload)))(bucket, key, uploadId, parts, cancellationToken);

    /// <inheritdoc />
    public Task AbortMultipartUploadAsync(string bucket, string key, string uploadId, CancellationToken cancellationToken = default)
        => (_Context.AbortMultipartUpload ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.AbortMultipartUpload)))(bucket, key, uploadId, cancellationToken);

    /// <inheritdoc />
    public Task<ListPartsResult> ListPartsAsync(string bucket, string key, string uploadId, CancellationToken cancellationToken = default)
        => (_Context.ListParts ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.ListParts)))(bucket, key, uploadId, cancellationToken);
}
