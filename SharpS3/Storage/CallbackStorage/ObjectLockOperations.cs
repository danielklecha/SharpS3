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

internal sealed class ObjectLockOperations(CallbackProviderContext context) : IS3ObjectLockOperationProvider
{
    private readonly CallbackProviderContext _Context = context;

    /// <inheritdoc />
    public Task<LegalHold> GetLegalHoldAsync(string bucket, string key, CancellationToken cancellationToken = default)
        => _Context.GetLegalHold != null ? _Context.GetLegalHold(bucket, key, cancellationToken) : throw new S3Exception(new Error(ErrorCode.NotImplemented));

    /// <inheritdoc />
    public Task SetLegalHoldAsync(string bucket, string key, LegalHold legalHold, CancellationToken cancellationToken = default)
        => _Context.SetLegalHold != null ? _Context.SetLegalHold(bucket, key, legalHold, cancellationToken) : throw new S3Exception(new Error(ErrorCode.NotImplemented));

    /// <inheritdoc />
    public Task<Retention> GetRetentionAsync(string bucket, string key, CancellationToken cancellationToken = default)
        => _Context.GetRetention != null ? _Context.GetRetention(bucket, key, cancellationToken) : throw new S3Exception(new Error(ErrorCode.NotImplemented));

    /// <inheritdoc />
    public Task SetRetentionAsync(string bucket, string key, Retention retention, CancellationToken cancellationToken = default)
        => _Context.SetRetention != null ? _Context.SetRetention(bucket, key, retention, cancellationToken) : throw new S3Exception(new Error(ErrorCode.NotImplemented));
}
