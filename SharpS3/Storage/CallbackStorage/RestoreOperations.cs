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

internal sealed class RestoreOperations(CallbackProviderContext context) : IS3ObjectRestoreBackend
{
    private readonly CallbackProviderContext _Context = context;

    /// <inheritdoc />
    public Task<RestoreObjectResult> RestoreObjectAsync(string bucket, string key, RestoreRequest request, CancellationToken cancellationToken = default)
        => (_Context.RestoreObject ?? throw CallbackProviderContext.MissingCallback(nameof(_Context.RestoreObject)))(bucket, key, request, cancellationToken);
}
