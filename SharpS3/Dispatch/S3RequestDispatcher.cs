namespace SharpS3.Dispatch;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Serialization;
using SharpS3.Storage;
using SharpS3.Streams;

/// <summary>
/// Dispatches parsed IS3Request instances to the corresponding IS3StorageBackend operations
/// and formats the resulting S3ServerResponse.
/// </summary>
public partial class S3RequestDispatcher
{
    private readonly IS3StorageBackend _Backend;
    private readonly SharpS3Settings _Settings;
    private readonly RequestLimiter _RequestLimiter;
    private readonly IS3Authorizer _Authorizer;
    private readonly ObjectKeyLocks _KeyLocks = new();

    /// <summary>
    /// Storage backend associated with this dispatcher.
    /// </summary>
    public IS3StorageBackend Backend => _Backend;

    /// <summary>
    /// Server settings associated with this dispatcher.
    /// </summary>
    public SharpS3Settings Settings => _Settings;

    /// <summary>
    /// Authorizer applied to signed and anonymously permitted requests when signatures are enabled.
    /// </summary>
    public IS3Authorizer Authorizer => _Authorizer;

    /// <summary>
    /// Initializes a new S3RequestDispatcher with a storage backend and optional settings.
    /// </summary>
    /// <param name="backend">Storage backend.</param>
    /// <param name="settings">Server settings. Defaults fail closed with signatures enabled.</param>
    /// <param name="authorizer">Request authorizer. Defaults to <see cref="S3AclAuthorizer"/> over the backend.</param>
    public S3RequestDispatcher(IS3StorageBackend backend, SharpS3Settings? settings = null, IS3Authorizer? authorizer = null)
    {
        _Backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _Settings = settings ?? new SharpS3Settings
        {
            EnableSignatures = true,
            ValidateSignaturesBeforePreRequestHandler = true
        };
        _Settings.ValidateConfiguration();
        _RequestLimiter = new RequestLimiter(_Settings);
        _Authorizer = authorizer ?? new S3AclAuthorizer(_Backend);
    }

    /// <summary>
    /// Dispatches an S3 request to the storage backend and returns an S3ServerResponse.
    /// </summary>
    public async Task<S3ServerResponse> DispatchAsync(IS3Request genericRequest, CancellationToken cancellationToken = default)
    {
        if (genericRequest is not S3Request req)
            throw new ArgumentException("Request must be of type S3Request", nameof(genericRequest));

        _Settings.ValidateConfiguration();
        RejectUnsupportedEncryptionHeaders(req);
        RejectUnsupportedObjectLockRequest(req);
        RejectUnsupportedChecksumOperations(req);
        ValidateDeclaredRequestBodySize(req);
        var leases = new List<IDisposable>
        {
            await _RequestLimiter.AcquireAsync(req, cancellationToken).ConfigureAwait(false)
        };
        S3ServerResponse result;
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            result = await DispatchCoreAsync(req, leases, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (AwsChunkedErrors.IsRequestError(ex))
        {
            ReleaseLeases(leases);
            LogRequest(req, "IncompleteOrMalformedBody", started);
            throw new S3Exception(new Error(ex is EndOfStreamException ? ErrorCode.IncompleteBody : ErrorCode.InvalidRequest, ex.Message), ex);
        }
        catch (Exception ex)
        {
            ReleaseLeases(leases);
            LogRequest(req, ex is S3Exception s3 ? s3.Error?.Code.ToString() ?? "S3Error" : ex.GetType().Name, started);
            throw;
        }

        LogRequest(req, result.StatusCode.ToString(CultureInfo.InvariantCulture), started);

        // Concurrency leases stay held until the host finishes streaming and disposes the response body.
        if (result.BodyStream != null && result.BodyStream != Stream.Null &&
            leases.Exists(lease => lease is RequestLimiter.Lease { HoldsSlot: true }))
            result.BodyStream = new LeaseReleasingStream(result.BodyStream, leases);
        else
            ReleaseLeases(leases);
        return result;
    }

    private void LogRequest(S3Request req, string outcome, System.Diagnostics.Stopwatch started) =>
        SharpS3Log.Write(_Settings, l => l.HttpRequests, () =>
            $"{req.HttpMethod} {req.RawPath} [{req.RequestType}] principal='{req.Principal?.AccessKey ?? (req.Principal != null ? "anonymous" : "-")}' -> {outcome} in {started.ElapsedMilliseconds} ms (request {req.RequestId})");

    private static void ReleaseLeases(List<IDisposable> leases)
    {
        for (int i = leases.Count - 1; i >= 0; i--)
            leases[i].Dispose();
    }

    private async Task<S3ServerResponse> DispatchCoreAsync(S3Request req, List<IDisposable> leases, CancellationToken cancellationToken)
    {
        try
        {
            RequestTelemetry? rt = RequestTelemetry.Current;

            // 1. If signature validation is deferred, run PreRequestHandler first
            if (!_Settings.ValidateSignaturesBeforePreRequestHandler && _Settings.PreRequestHandler != null)
            {
                var preResponse = await _Settings.PreRequestHandler(req).ConfigureAwait(false);
                if (preResponse != null)
                {
                    if (rt != null)
                    {
                        rt.Handler = S3ServerTelemetryNames.HandlerPreRequest;
                        rt.Complete(preResponse.StatusCode);
                    }

                    return ApplyStandardResponseHeaders(req, preResponse);
                }
            }

            // 2. Validate signatures if enabled and not already validated (CORS preflight OPTIONS requests are unsigned by specification)
            if (_Settings.EnableSignatures && !req.IsSignatureValidated && req.RequestType != S3RequestType.Options)
            {
                using (var sigStage = rt?.StartStage(S3ServerTelemetryNames.StageSignatureValidation))
                {
                    try
                    {
                        await S3RequestAuthenticator.ValidateSignatureAsync(req, _Settings, rt, cancellationToken).ConfigureAwait(false);
                        req.IsSignatureValidated = true;
                    }
                    catch (Exception ex)
                    {
                        TelemetryStage.Fail(sigStage, ex);
                        throw;
                    }
                }
            }

            // 3. If ValidateSignaturesBeforePreRequestHandler is true, run PreRequestHandler after signature validation
            if (_Settings.ValidateSignaturesBeforePreRequestHandler && _Settings.PreRequestHandler != null)
            {
                var preResponse = await _Settings.PreRequestHandler(req).ConfigureAwait(false);
                if (preResponse != null)
                {
                    if (rt != null)
                    {
                        rt.Handler = S3ServerTelemetryNames.HandlerPreRequest;
                        rt.Complete(preResponse.StatusCode);
                    }

                    return ApplyStandardResponseHeaders(req, preResponse);
                }
            }

            // 4. AuthenticatedRequestHandler hook
            if (_Settings.AuthenticatedRequestHandler != null)
            {
                var authResponse = await _Settings.AuthenticatedRequestHandler(req).ConfigureAwait(false);
                if (authResponse != null)
                {
                    if (rt != null)
                    {
                        rt.Handler = S3ServerTelemetryNames.HandlerAuthenticatedRequest;
                        rt.Complete(authResponse.StatusCode);
                    }

                    return ApplyStandardResponseHeaders(req, authResponse);
                }
            }

            var objectResources = new List<(string Bucket, string Key)>();
            bool stagesObjectCommit = req.RequestType == S3RequestType.ObjectWrite ||
                req.RequestType == S3RequestType.ObjectCompleteMultipartUpload;
            if (!stagesObjectCommit && !string.IsNullOrEmpty(req.Bucket) && !string.IsNullOrEmpty(req.Key))
                objectResources.Add((req.Bucket!, req.Key!));
            if (!string.IsNullOrEmpty(req.CopySourceBucket) && !string.IsNullOrEmpty(req.CopySourceKey))
                objectResources.Add((req.CopySourceBucket!, req.CopySourceKey!));
            using IDisposable objectLease = await _KeyLocks.AcquireManyAsync(objectResources, cancellationToken).ConfigureAwait(false);

            await AuthorizeAsync(req, cancellationToken).ConfigureAwait(false);

            if (_Settings.EnableSignatures)
                leases.Add(_RequestLimiter.AcquireAuthenticatedClient(req, cancellationToken));

            S3ServerResponse response;
            try
            {
                response = await InternalDispatchAsync(req, rt, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                rt?.MarkException(ex, S3ServerTelemetryNames.StageCallback);
                throw;
            }

            try
            {
                ApplyStandardResponseHeaders(req, response);

                // Check post-request hook
                if (_Settings.PostRequestHandler != null)
                {
                    await _Settings.PostRequestHandler(req, response).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                response.Dispose();
                rt?.MarkException(ex, S3ServerTelemetryNames.StageCallback);
                throw;
            }

            rt?.Complete(response.StatusCode);
            return response;
        }
        finally
        {
            RequestTelemetry.Current = null;
        }
    }

    private S3ServerResponse ApplyStandardResponseHeaders(S3Request req, S3ServerResponse response)
    {
        if (!string.IsNullOrEmpty(req.RequestId) && !response.Headers.ContainsKey("x-amz-request-id"))
        {
            response.Headers["x-amz-request-id"] = req.RequestId;
        }
        if (!string.IsNullOrEmpty(req.TraceId) && !response.Headers.ContainsKey("x-amz-id-2"))
        {
            response.Headers["x-amz-id-2"] = req.TraceId;
        }
        if (_Settings.EmitCorsHeaders && req.HeaderExists("origin"))
        {
            string origin = req.RetrieveHeaderValue("origin") ?? "*";
            string? allowedOrigin = "*";
            if (_Settings.AllowedCorsOrigins != null && _Settings.AllowedCorsOrigins.Count > 0)
            {
                allowedOrigin = _Settings.AllowedCorsOrigins.Contains("*") || _Settings.AllowedCorsOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)
                    ? origin
                    : null;
            }

            if (!string.IsNullOrEmpty(allowedOrigin))
            {
                if (!response.Headers.ContainsKey("Access-Control-Allow-Origin"))
                    response.Headers["Access-Control-Allow-Origin"] = allowedOrigin!;
                if (!response.Headers.ContainsKey("Access-Control-Allow-Methods"))
                    response.Headers["Access-Control-Allow-Methods"] = "GET, PUT, POST, DELETE, HEAD, OPTIONS";
                if (!response.Headers.ContainsKey("Access-Control-Allow-Headers"))
                    response.Headers["Access-Control-Allow-Headers"] = "*";
                if (!response.Headers.ContainsKey("Access-Control-Expose-Headers"))
                    response.Headers["Access-Control-Expose-Headers"] = "ETag, x-amz-request-id, x-amz-id-2, Content-Length, Content-Type, Last-Modified";
                if (!response.Headers.ContainsKey("Access-Control-Max-Age"))
                    response.Headers["Access-Control-Max-Age"] = "86400";
            }
        }
        return response;
    }

    private async Task<S3ServerResponse> InternalDispatchAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        using var callbackStage = rt?.StartCallback(req.RequestType.ToString());
        switch (req.RequestType)
            {
                #region Service

                case S3RequestType.ServiceExists:
                    return CreateEmptyResponse(200, ("x-amz-bucket-region", "us-east-1"));

                case S3RequestType.ListBuckets:
                    var buckets = await RequireStorageService(_Backend.ListBucketsService, nameof(IS3StorageBackend.ListBucketsService)).ListBucketsAsync(req, cancellationToken).ConfigureAwait(false);
                    if (_Settings.EnableSignatures && req.Principal is { IsAnonymous: false } listPrincipal)
                    {
                        var owned = new List<Bucket>();
                        foreach (Bucket bucket in buckets.Buckets?.BucketList ?? new List<Bucket>())
                        {
                            if (await _Authorizer.IsBucketOwnerAsync(bucket.Name, listPrincipal, cancellationToken).ConfigureAwait(false))
                                owned.Add(bucket);
                        }
                        buckets = new ListAllMyBucketsResult(S3AclPolicyBuilder.CreateOwner(listPrincipal.AccessKey!), new Buckets(owned));
                    }
                    return CreateXmlResponse(200, buckets);

                #endregion

                #region Bucket

                case S3RequestType.BucketExists:
                    return await HandleBucketExistsAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketWrite:
                    return await HandleBucketWriteAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketReadObjectLock:
                    return await HandleBucketReadObjectLockAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketWriteObjectLock:
                    return await HandleBucketWriteObjectLockAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketDelete:
                    return await HandleBucketDeleteAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketRead:
                    return await HandleBucketReadAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketReadLocation:
                    return await HandleBucketReadLocationAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketReadVersions:
                    return await HandleBucketReadVersionsAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketReadMultipartUploads:
                    return await HandleBucketReadMultipartUploadsAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketReadAcl:
                    return await HandleBucketReadAclAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketWriteAcl:
                    return await HandleBucketWriteAclAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketDeleteAcl:
                    return await HandleBucketDeleteAclAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketReadTags:
                    return await HandleBucketReadTagsAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketWriteTags:
                    return await HandleBucketWriteTagsAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketDeleteTags:
                    return await HandleBucketDeleteTagsAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketReadVersioning:
                    return await HandleBucketReadVersioningAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketWriteVersioning:
                    return await HandleBucketWriteVersioningAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketReadWebsite:
                    return await HandleBucketReadWebsiteAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketWriteWebsite:
                    return await HandleBucketWriteWebsiteAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketDeleteWebsite:
                    return await HandleBucketDeleteWebsiteAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketReadLogging:
                    return await HandleBucketReadLoggingAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.BucketWriteLogging:
                    return await HandleBucketWriteLoggingAsync(req, rt, cancellationToken).ConfigureAwait(false);

                #endregion

                #region Object

                case S3RequestType.ObjectExists:
                    return await HandleObjectExistsAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectRead:
                    return await HandleObjectReadAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectReadRange:
                    return await HandleObjectReadRangeAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectWrite:
                    return await HandleObjectWriteAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectCopy:
                    return await HandleObjectCopyAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectDelete:
                    return await HandleObjectDeleteAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectDeleteMultiple:
                    return await HandleObjectDeleteMultipleAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectDeleteAcl:
                    return await HandleObjectDeleteAclAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectReadLegalHold:
                    return await HandleObjectReadLegalHoldAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectWriteLegalHold:
                    return await HandleObjectWriteLegalHoldAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectReadRetention:
                    return await HandleObjectReadRetentionAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectWriteRetention:
                    return await HandleObjectWriteRetentionAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectRestore:
                    return await HandleObjectRestoreAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectSelectContent:
                    throw new S3Exception(new Error(ErrorCode.NotImplemented,
                        "SelectObjectContent is not supported."));

                #endregion

                #region Multipart-Uploads

                case S3RequestType.ObjectCreateMultipartUpload:
                    return await HandleObjectCreateMultipartUploadAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectUploadPart:
                    return await HandleObjectUploadPartAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectUploadPartCopy:
                    return await HandleObjectUploadPartCopyAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectCompleteMultipartUpload:
                    return await HandleObjectCompleteMultipartUploadAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectAbortMultipartUpload:
                    return await HandleObjectAbortMultipartUploadAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectReadParts:
                    return await HandleObjectReadPartsAsync(req, rt, cancellationToken).ConfigureAwait(false);

                #endregion

                #region Tags-and-Acl

                case S3RequestType.ObjectReadTags:
                    return await HandleObjectReadTagsAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectWriteTags:
                    return await HandleObjectWriteTagsAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectDeleteTags:
                    return await HandleObjectDeleteTagsAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectReadAcl:
                    return await HandleObjectReadAclAsync(req, rt, cancellationToken).ConfigureAwait(false);

                case S3RequestType.ObjectWriteAcl:
                    return await HandleObjectWriteAclAsync(req, rt, cancellationToken).ConfigureAwait(false);

                #endregion

                case S3RequestType.Options:
                    return CreateEmptyResponse(200);

                case S3RequestType.Unsupported:
                    if (_Settings.DefaultRequestHandler != null)
                    {
                        var customResponse = await _Settings.DefaultRequestHandler(req).ConfigureAwait(false);
                        if (customResponse != null) return customResponse;
                    }
                    throw new S3Exception(new Error(ErrorCode.NotImplemented,
                        "The requested sub-resource is not supported."));

                default:
                    if (_Settings.DefaultRequestHandler != null)
                    {
                        var defaultResponse = await _Settings.DefaultRequestHandler(req).ConfigureAwait(false);
                        if (defaultResponse != null) return defaultResponse;
                    }
                    throw new S3Exception(new Error(ErrorCode.InvalidRequest));

            }
    }

    private static T RequireStorageService<T>(T? service, string operation) where T : class =>
        service ?? throw new S3Exception(new Error(ErrorCode.NotImplemented,
            $"The storage backend does not support {operation}."));

    private bool SupportsMultipartChecksums => _Backend.MultipartChecksums != null;

    private IS3MultipartChecksumBackend RequireMultipartChecksums() =>
        _Backend.MultipartChecksums ??
        throw new S3Exception(new Error(ErrorCode.NotImplemented, "Multipart checksums are not supported by this backend."));

    private IS3ObjectLockBackend RequireObjectLock() =>
        _Backend.ObjectLock ??
        throw new S3Exception(new Error(ErrorCode.NotImplemented, "Object Lock is not supported by this backend."));

}
