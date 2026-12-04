namespace SharpS3;

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Serialization;

/// <summary>
/// Default implementation of the transport-agnostic SharpS3 protocol engine.
/// Decoupled from any web server or socket layer.
/// </summary>
public class SharpS3Server : ISharpS3Server, IDisposable
{
    private static readonly IReadOnlyDictionary<string, string> _emptyQuery = new Dictionary<string, string>();
    private static readonly IReadOnlyDictionary<string, string[]> _emptyHeaders = new Dictionary<string, string[]>();

    private readonly SharpS3Settings _Settings;

    /// <summary>
    /// Gets the telemetry manager for tracking metrics and diagnostic events.
    /// </summary>
    internal S3ServerTelemetry Telemetry { get; }

    /// <summary>
    /// Configuration settings for this S3 server engine.
    /// </summary>
    public SharpS3Settings Settings => _Settings;

    /// <summary>
    /// Initializes a new instance of SharpS3Server.
    /// </summary>
    public SharpS3Server(SharpS3Settings? settings = null)
    {
        _Settings = settings ?? new SharpS3Settings
        {
            EnableSignatures = true,
            ValidateSignaturesBeforePreRequestHandler = true
        };
        _Settings.KeyEncodingService ??= new KeyEncodingService();
        _Settings.ValidateConfiguration();
        Telemetry = new S3ServerTelemetry(_Settings.Telemetry, () => _Settings, () => true);
    }

    /// <inheritdoc />
    public async Task<IS3Request> ReceiveRequestAsync(
        string httpMethod,
        string path,
        IReadOnlyDictionary<string, string>? queryParameters = null,
        IReadOnlyDictionary<string, string[]>? headers = null,
        Stream? bodyStream = null,
        CancellationToken cancellationToken = default)
    {
        _Settings.ValidateConfiguration();
        RequestTelemetry? rt = Telemetry.BeginRequest();
        using IDisposable telemetryScope = RequestTelemetry.Push(rt);

        try
        {
            S3Request request;
            using (TelemetryStage? parseStage = rt?.StartStage(S3ServerTelemetryNames.StageParse))
            {
                try
                {
                    request = new S3Request(httpMethod, path, queryParameters ?? _emptyQuery, headers ?? _emptyHeaders, bodyStream ?? Stream.Null, _Settings);
                }
                catch (Exception ex)
                {
                    TelemetryStage.Fail(parseStage, ex);
                    throw;
                }
            }

            rt?.Describe(request);
            SharpS3Log.Write(_Settings, l => l.S3Requests, () =>
                $"Parsed {request.HttpMethod} {request.RawPath} as {request.RequestType} ({request.RequestStyle}) bucket='{request.Bucket}' key='{request.Key}'");

            if (request.ValidationError != null)
            {
                rt?.MarkException(request.ValidationError, S3ServerTelemetryNames.StageParse);
                throw request.ValidationError;
            }

            if (!_Settings.RouteSuffixRangesToReadRange)
            {
                request.RouteSuffixRangeAsObjectRead();
            }

            // Validate signatures if enabled, unless deferred to DispatchAsync for PreRequestHandler (CORS preflight OPTIONS requests are unsigned by specification)
            if (_Settings.EnableSignatures && request.RequestType != S3RequestType.Options && (_Settings.PreRequestHandler == null || _Settings.ValidateSignaturesBeforePreRequestHandler))
            {
                using (TelemetryStage? sigStage = rt?.StartStage(S3ServerTelemetryNames.StageSignatureValidation))
                {
                    try
                    {
                        await S3RequestAuthenticator.ValidateSignatureAsync(request, _Settings, rt, cancellationToken).ConfigureAwait(false);
                        request.IsSignatureValidated = true;
                    }
                    catch (Exception ex)
                    {
                        TelemetryStage.Fail(sigStage, ex);
                        throw;
                    }
                }
            }

            request.Telemetry = rt;
            return request;
        }
        catch (Exception ex)
        {
            rt?.MarkException(ex, S3ServerTelemetryNames.StageInternal);
            rt?.Complete(ex);
            throw;
        }
    }

    /// <inheritdoc />
    public Task<IS3Request> ReceiveGetRequestAsync(
        string path,
        IReadOnlyDictionary<string, string>? queryParameters = null,
        IReadOnlyDictionary<string, string[]>? headers = null,
        CancellationToken cancellationToken = default)
    {
        return ReceiveRequestAsync("GET", path, queryParameters, headers, Stream.Null, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IS3Request> ReceiveHeadRequestAsync(
        string path,
        IReadOnlyDictionary<string, string>? queryParameters = null,
        IReadOnlyDictionary<string, string[]>? headers = null,
        CancellationToken cancellationToken = default)
    {
        return ReceiveRequestAsync("HEAD", path, queryParameters, headers, Stream.Null, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IS3Request> ReceivePutRequestAsync(
        string path,
        Stream bodyStream,
        IReadOnlyDictionary<string, string>? queryParameters = null,
        IReadOnlyDictionary<string, string[]>? headers = null,
        CancellationToken cancellationToken = default)
    {
        return ReceiveRequestAsync("PUT", path, queryParameters, headers, bodyStream, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IS3Request> ReceivePostRequestAsync(
        string path,
        Stream bodyStream,
        IReadOnlyDictionary<string, string>? queryParameters = null,
        IReadOnlyDictionary<string, string[]>? headers = null,
        CancellationToken cancellationToken = default)
    {
        return ReceiveRequestAsync("POST", path, queryParameters, headers, bodyStream, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IS3Request> ReceiveDeleteRequestAsync(
        string path,
        IReadOnlyDictionary<string, string>? queryParameters = null,
        IReadOnlyDictionary<string, string[]>? headers = null,
        Stream? bodyStream = null,
        CancellationToken cancellationToken = default)
    {
        return ReceiveRequestAsync("DELETE", path, queryParameters, headers, bodyStream ?? Stream.Null, cancellationToken);
    }

    /// <inheritdoc />
    public Task<S3ServerResponse> CreateResponseAsync(
        IS3Response response,
        CancellationToken cancellationToken = default)
    {
        var serverResponse = new S3ServerResponse
        {
            StatusCode = response.StatusCode,
            ContentType = response.ContentType
        };

        if (response.Headers != null)
        {
            foreach (var kvp in response.Headers)
            {
                serverResponse.Headers[kvp.Key] = kvp.Value;
            }
        }

        if (response.BodyStream != null)
        {
            serverResponse.BodyStream = response.BodyStream;
        }

        return Task.FromResult(serverResponse);
    }

    /// <inheritdoc />
    public S3ServerResponse CreateErrorResponse(S3Exception exception, string? requestId = null)
    {
        Error error = exception?.Error ?? new Error(ErrorCode.InternalError);
        if (!string.IsNullOrEmpty(requestId))
        {
            error.RequestId = requestId!;
        }

        string xml = SerializationHelper.SerializeXml(error, true);
        byte[] bytes = Encoding.UTF8.GetBytes(xml);

        var response = new S3ServerResponse
        {
            StatusCode = exception?.HttpStatusCode ?? 500,
            ContentType = "application/xml",
            BodyStream = new MemoryStream(bytes)
        };

        response.Headers["Content-Length"] = bytes.Length.ToString();
        if (!string.IsNullOrEmpty(requestId))
        {
            response.Headers["x-amz-request-id"] = requestId!;
            response.Headers["x-amz-id-2"] = requestId!;
        }

        return response;
    }

    /// <summary>
    /// Validates the AWS signature on an incoming request using the configured authentication settings.
    /// </summary>
    internal static Task ValidateSignatureAsync(S3Request request, SharpS3Settings settings, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        return S3RequestAuthenticator.ValidateSignatureAsync(request, settings, rt, cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Telemetry.Dispose();
        GC.SuppressFinalize(this);
    }
}
