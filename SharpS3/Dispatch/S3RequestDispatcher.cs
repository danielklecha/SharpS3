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

        if (!req.TryBeginDispatch())
            throw new InvalidOperationException("The S3 request is already being dispatched or was abandoned.");

        RequestTelemetry? rt = req.TakeTelemetry();
        using IDisposable telemetryScope = RequestTelemetry.Push(rt);
        try
        {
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
                leases.Exists(lease => ((RequestLimiter.Lease)lease).HoldsSlot))
                result.BodyStream = new LeaseReleasingStream(result.BodyStream, leases);
            else
                ReleaseLeases(leases);
            rt?.Complete(result.StatusCode);
            return result;
        }
        catch (Exception ex)
        {
            rt?.MarkException(ex, S3ServerTelemetryNames.StageInternal);
            rt?.Complete(ex);
            throw;
        }
        finally
        {
            req.EndDispatch();
        }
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
        RequestTelemetry? rt = RequestTelemetry.Current;

        // 1. If signature validation is deferred, run PreRequestHandler first
        if (!_Settings.ValidateSignaturesBeforePreRequestHandler && _Settings.PreRequestHandler != null)
        {
            S3ServerResponse? preResponse;
            using (TelemetryStage? preStage = rt?.StartCallback(
                S3ServerTelemetryNames.StagePreRequestHandler,
                S3ServerTelemetryNames.StagePreRequestHandler))
            {
                try
                {
                    preResponse = await _Settings.PreRequestHandler(req).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    TelemetryStage.Fail(preStage, ex);
                    throw;
                }
            }

            if (preResponse != null)
            {
                if (rt != null)
                {
                    rt.Handler = S3ServerTelemetryNames.HandlerPreRequest;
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
            S3ServerResponse? preResponse;
            using (TelemetryStage? preStage = rt?.StartCallback(
                S3ServerTelemetryNames.StagePreRequestHandler,
                S3ServerTelemetryNames.StagePreRequestHandler))
            {
                try
                {
                    preResponse = await _Settings.PreRequestHandler(req).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    TelemetryStage.Fail(preStage, ex);
                    throw;
                }
            }

            if (preResponse != null)
            {
                if (rt != null)
                {
                    rt.Handler = S3ServerTelemetryNames.HandlerPreRequest;
                }

                return ApplyStandardResponseHeaders(req, preResponse);
            }
        }

        // 4. AuthenticatedRequestHandler hook
        if (_Settings.AuthenticatedRequestHandler != null)
        {
            S3ServerResponse? authResponse;
            using (TelemetryStage? authStage = rt?.StartCallback(
                S3ServerTelemetryNames.StageAuthenticatedRequestHandler,
                S3ServerTelemetryNames.StageAuthenticatedRequestHandler))
            {
                try
                {
                    authResponse = await _Settings.AuthenticatedRequestHandler(req).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    TelemetryStage.Fail(authStage, ex);
                    throw;
                }
            }

            if (authResponse != null)
            {
                if (rt != null)
                {
                    rt.Handler = S3ServerTelemetryNames.HandlerAuthenticatedRequest;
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
            if (rt != null)
                rt.Handler = S3ServerTelemetryNames.HandlerCallback;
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
                using (TelemetryStage? postStage = rt?.StartCallback(
                    S3ServerTelemetryNames.StagePostRequestHandler,
                    S3ServerTelemetryNames.StagePostRequestHandler))
                {
                    try
                    {
                        await _Settings.PostRequestHandler(req, response).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        TelemetryStage.Fail(postStage, ex);
                        throw;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            response.Dispose();
            rt?.MarkException(ex, S3ServerTelemetryNames.StageCallback);
            throw;
        }

        return response;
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

    private static T RequireStorageService<T>(T? service, string operation) where T : class =>
        service ?? throw new S3Exception(new Error(ErrorCode.NotImplemented,
            $"The storage backend does not support {operation}."));

    private bool SupportsMultipartChecksums => _Backend.MultipartChecksums != null;

    private IS3MultipartChecksumBackend RequireMultipartChecksums()
    {
        IS3MultipartChecksumBackend? backend = _Backend.MultipartChecksums;
        if (backend != null)
            return backend;
        throw new S3Exception(new Error(ErrorCode.NotImplemented, "Multipart checksums are not supported by this backend."));
    }

    private IS3ObjectLockBackend RequireObjectLock()
    {
        IS3ObjectLockBackend? backend = _Backend.ObjectLock;
        if (backend != null)
            return backend;
        throw new S3Exception(new Error(ErrorCode.NotImplemented, "Object Lock is not supported by this backend."));
    }
}

