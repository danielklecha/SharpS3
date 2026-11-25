namespace SharpS3.Auth;

using System;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3;

/// <summary>
/// Authenticates incoming S3 requests by validating AWS Signature Version 4 or Version 2 signatures against server credentials.
/// </summary>
public static class S3RequestAuthenticator
{
    /// <summary>
    /// Validates the AWS signature on an incoming request using the configured authentication settings.
    /// </summary>
    /// <param name="request">The incoming S3 request.</param>
    /// <param name="settings">The server configuration settings.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous validation operation.</returns>
    public static Task ValidateSignatureAsync(S3Request request, SharpS3Settings settings, CancellationToken cancellationToken = default)
    {
        return ValidateSignatureAsync(request, settings, null, cancellationToken);
    }

    /// <summary>
    /// Validates the AWS signature on an incoming request using the configured authentication settings and records telemetry.
    /// </summary>
    /// <param name="request">The incoming S3 request.</param>
    /// <param name="settings">The server configuration settings.</param>
    /// <param name="rt">Optional request telemetry context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous validation operation.</returns>
    internal static async Task ValidateSignatureAsync(S3Request request, SharpS3Settings settings, RequestTelemetry? rt, CancellationToken cancellationToken = default)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        if (settings == null) throw new ArgumentNullException(nameof(settings));

        if (string.IsNullOrEmpty(request.Authorization) && string.IsNullOrEmpty(request.Signature))
        {
            // Check if anonymous access is permitted
            if (settings.IsAnonymousRequestAllowedAsync != null &&
                await settings.IsAnonymousRequestAllowedAsync(request).ConfigureAwait(false))
            {
                rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeAnonymous);
                return;
            }

            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsigned);
            throw new S3Exception(new Error(ErrorCode.AccessDenied));
        }

        string? accessKey = request.AccessKey;
        if (string.IsNullOrEmpty(accessKey))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnknownKey);
            throw new S3Exception(new Error(ErrorCode.AccessDenied));
        }

        string? secretKey = null;
        if (settings.GetSecretKeyAsync != null)
        {
            secretKey = await settings.GetSecretKeyAsync(accessKey!).ConfigureAwait(false);
        }
        else if (settings.Credentials.TryGetValue(accessKey!, out var configuredSecret))
        {
            secretKey = configuredSecret;
        }

        if (string.IsNullOrEmpty(secretKey))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnknownKey);
            throw new S3Exception(new Error(ErrorCode.AccessDenied));
        }

        switch (request.SignatureVersion)
        {
            case S3SignatureVersion.Version4:
                ValidateV4Signature(request, secretKey!, settings, rt);
                break;

            case S3SignatureVersion.Version2:
                if (!settings.EnableSignatureV2)
                {
                    rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
                    throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch));
                }
                ValidateV2Signature(request, secretKey!, rt);
                break;

            default:
                rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
                throw new S3Exception(new Error(ErrorCode.AccessDenied));
        }
    }

    /// <summary>
    /// Validates an AWS Signature Version 4 on an incoming request.
    /// </summary>
    /// <param name="request">The incoming S3 request.</param>
    /// <param name="secretKey">The secret access key matching the request access key.</param>
    /// <param name="settings">The server configuration settings.</param>
    public static void ValidateV4Signature(S3Request request, string secretKey, SharpS3Settings settings)
    {
        ValidateV4Signature(request, secretKey, settings, null);
    }

    /// <summary>
    /// Validates an AWS Signature Version 4 on an incoming request.
    /// </summary>
    /// <param name="request">The incoming S3 request.</param>
    /// <param name="secretKey">The secret access key matching the request access key.</param>
    /// <param name="settings">The server configuration settings.</param>
    /// <param name="rt">Optional request telemetry context.</param>
    internal static void ValidateV4Signature(S3Request request, string secretKey, SharpS3Settings settings, RequestTelemetry? rt)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        if (secretKey == null) throw new ArgumentNullException(nameof(secretKey));
        if (settings == null) throw new ArgumentNullException(nameof(settings));

        string timestamp = request.Date ?? DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture);

        // 1. Presigned URL expiration validation
        if (!string.IsNullOrEmpty(request.Expires))
        {
            if (!long.TryParse(request.Expires, NumberStyles.Integer, CultureInfo.InvariantCulture, out long expiresSeconds) || expiresSeconds < 0)
            {
                rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
                throw new S3Exception(new Error(ErrorCode.AccessDenied) { Message = "Invalid expiration." });
            }

            if (TryParseSigV4Timestamp(timestamp, out DateTime reqTime))
            {
                if (DateTime.UtcNow > reqTime.AddSeconds(expiresSeconds))
                {
                    rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
                    throw new S3Exception(new Error(ErrorCode.AccessDenied) { Message = "Request has expired." });
                }
            }
        }
        else if (settings.ValidateTimestampSkew)
        {
            // 2. Clock skew verification for header-authenticated requests
            if (TryParseSigV4Timestamp(timestamp, out DateTime reqTime))
            {
                if (Math.Abs((DateTime.UtcNow - reqTime).TotalMinutes) > settings.MaxClockSkew.TotalMinutes)
                {
                    rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
                    throw new S3Exception(new Error(ErrorCode.RequestTimeTooSkewed));
                }
            }
        }

        string? contentSha256 = request.ContentSha256;
        AwsPayloadHashMode payloadHashMode = AwsPayloadHashMode.Signed;
        string? precomputedHash = null;

        if (!string.IsNullOrEmpty(contentSha256))
        {
            if (contentSha256!.Equals("STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER", StringComparison.OrdinalIgnoreCase))
                payloadHashMode = AwsPayloadHashMode.StreamingSignedTrailer;
            else if (contentSha256!.Equals("STREAMING-AWS4-HMAC-SHA256-PAYLOAD", StringComparison.OrdinalIgnoreCase))
                payloadHashMode = AwsPayloadHashMode.StreamingSigned;
            else if (contentSha256!.Equals("STREAMING-UNSIGNED-PAYLOAD-TRAILER", StringComparison.OrdinalIgnoreCase))
                payloadHashMode = AwsPayloadHashMode.IsStreaming;
            else if (contentSha256!.Equals("UNSIGNED-PAYLOAD", StringComparison.OrdinalIgnoreCase))
                payloadHashMode = AwsPayloadHashMode.Unsigned;
            else
                precomputedHash = contentSha256;
        }
        else if (!string.IsNullOrEmpty(request.Expires) || string.IsNullOrEmpty(request.Authorization))
        {
            // SigV4 presigned URL payload hash default
            payloadHashMode = AwsPayloadHashMode.Unsigned;
            precomputedHash = "UNSIGNED-PAYLOAD";
        }

        string sigFullUrl = BuildSignatureUrl(request);

        var result = new AwsSignatureV4(
            timestamp,
            request.HttpMethod,
            sigFullUrl,
            request.AccessKey!,
            secretKey,
            request.Region ?? "us-east-1",
            "s3",
            request.Headers,
            request.SignedHeaders,
            null,
            payloadHashMode,
            precomputedHash);

        if (!ConstantTimeHelper.FixedTimeEqualsHex(result.Signature, request.Signature))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch));
        }

        rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeSuccess);

        if (request.Chunked && request.BodyStream is Streams.AwsChunkedDecodingStream chunkStream && result.SigningKeyBytes != null)
        {
            string dateStr = timestamp.Length >= 8 ? timestamp.Substring(0, 8) : timestamp;
            var chunkSigner = new AwsChunkSigner(
                dateStr,
                request.Region ?? "us-east-1",
                "s3",
                result.SigningKeyBytes,
                request.Signature!);
            chunkStream.AttachSigner(chunkSigner);
        }
    }

    /// <summary>
    /// Validates an AWS Signature Version 2 on an incoming request.
    /// </summary>
    /// <param name="request">The incoming S3 request.</param>
    /// <param name="secretKey">The secret access key matching the request access key.</param>
    public static void ValidateV2Signature(S3Request request, string secretKey)
    {
        ValidateV2Signature(request, secretKey, null);
    }

    /// <summary>
    /// Validates an AWS Signature Version 2 on an incoming request.
    /// </summary>
    /// <param name="request">The incoming S3 request.</param>
    /// <param name="secretKey">The secret access key matching the request access key.</param>
    /// <param name="rt">Optional request telemetry context.</param>
    internal static void ValidateV2Signature(S3Request request, string secretKey, RequestTelemetry? rt)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        if (secretKey == null) throw new ArgumentNullException(nameof(secretKey));

        try
        {
            AwsSignatureV2.Validate(request, secretKey);
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeSuccess);
        }
        catch (S3Exception)
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            throw;
        }
    }

    /// <summary>
    /// Attempts to parse an ISO8601 or standard HTTP timestamp for SigV4 validation.
    /// </summary>
    /// <param name="timestamp">Timestamp string.</param>
    /// <param name="dt">Parsed UTC date and time.</param>
    /// <returns><c>true</c> if parsed successfully; otherwise, <c>false</c>.</returns>
    public static bool TryParseSigV4Timestamp(string timestamp, out DateTime dt)
    {
        if (DateTime.TryParseExact(timestamp, Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
            return true;
        if (DateTime.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
            return true;
        dt = default;
        return false;
    }

    /// <summary>
    /// Builds the canonical URL for signature computation.
    /// </summary>
    /// <param name="request">The incoming S3 request.</param>
    /// <returns>The constructed URL string.</returns>
    public static string BuildSignatureUrl(S3Request request)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));

        string host = request.Host ?? request.Hostname ?? "localhost";
        string path = request.RawPath;
        if (!path.StartsWith("/")) path = "/" + path;

        var sb = new StringBuilder();
        sb.Append("http://").Append(host).Append(path);

        if (request.QueryParameters.Count > 0)
        {
            sb.Append('?');
            bool first = true;
            foreach (var kvp in request.QueryParameters)
            {
                if (kvp.Key.Equals("X-Amz-Signature", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!first) sb.Append('&');
                first = false;
                sb.Append(kvp.Key);
                if (!string.IsNullOrEmpty(kvp.Value))
                {
                    sb.Append('=').Append(Uri.EscapeDataString(kvp.Value));
                }
            }
        }

        return sb.ToString();
    }
}
