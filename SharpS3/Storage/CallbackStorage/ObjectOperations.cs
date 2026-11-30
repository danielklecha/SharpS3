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

internal sealed class ObjectOperations(CallbackProviderContext context) : IS3ObjectDataOperationProvider
{
    private readonly CallbackProviderContext _Context = context;

    /// <inheritdoc />
    public Task<ObjectMetadata?> GetObjectMetadataAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
        => (_Context.GetObjectMetadata ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.GetObjectMetadata)))(bucket, key, versionId, cancellationToken);

    /// <inheritdoc />
    public Task<S3ObjectPayload> GetObjectAsync(string bucket, string key, long? rangeStart = null, long? rangeEnd = null, string? versionId = null, CancellationToken cancellationToken = default)
        => (_Context.GetObject ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.GetObject)))(bucket, key, rangeStart, rangeEnd, versionId, cancellationToken);

    /// <inheritdoc />
    public Task<string> PutObjectAsync(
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
        => (_Context.PutObject ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.PutObject)))(bucket, key, data, contentLength, contentType, metadata, serverSideEncryption, serverSideEncryptionCustomerAlgorithm, serverSideEncryptionCustomerKey, serverSideEncryptionCustomerKeyMd5, serverSideEncryptionAwsKmsKeyId, cancellationToken);

    /// <inheritdoc />
    public Task DeleteObjectAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
        => (_Context.DeleteObject ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.DeleteObject)))(bucket, key, versionId, cancellationToken);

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
        if (_Context.CopyObjectWithMetadata != null)
            return _Context.CopyObjectWithMetadata(srcBucket, srcKey, destBucket, destKey, metadata, sourceVersionId, serverSideEncryption, serverSideEncryptionCustomerAlgorithm, serverSideEncryptionCustomerKey, serverSideEncryptionCustomerKeyMd5, serverSideEncryptionAwsKmsKeyId, cancellationToken);
        if (_Context.CopyObject != null && metadata == null)
            return _Context.CopyObject(srcBucket, srcKey, destBucket, destKey, sourceVersionId, serverSideEncryption, serverSideEncryptionCustomerAlgorithm, serverSideEncryptionCustomerKey, serverSideEncryptionCustomerKeyMd5, serverSideEncryptionAwsKmsKeyId, cancellationToken);
        throw CallbackProviderContext.MissingCallback(nameof(_Context.CopyObjectWithMetadata));
    }

    /// <inheritdoc />
    public Task<DeleteResult> DeleteMultipleObjectsAsync(string bucket, DeleteMultiple objects, CancellationToken cancellationToken = default)
        => (_Context.DeleteMultipleObjects ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.DeleteMultipleObjects)))(bucket, objects, cancellationToken);
}
