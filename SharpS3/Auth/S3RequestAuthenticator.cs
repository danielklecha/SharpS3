namespace SharpS3.Auth;

using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3;

/// <summary>
/// Authenticates incoming S3 requests by validating AWS Signature Version 4 signatures against server credentials.
/// Signature Version 2 is no longer supported.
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

        // Requests without a claimed key are not throttled here: a shared "anonymous" bucket would let any client
        // block all anonymous traffic. Throttle unauthenticated clients by network address in the host instead.
        AuthenticationFailureLimiter? failureLimiter = string.IsNullOrEmpty(request.AccessKey)
            ? null
            : AuthenticationFailureLimiter.For(settings);
        string claimedIdentity = string.IsNullOrEmpty(request.AccessKey) ? "anonymous" : request.AccessKey!;
        failureLimiter?.ThrowIfBlocked(claimedIdentity, settings);
        try
        {
            await ValidateSignatureCoreAsync(request, settings, rt).ConfigureAwait(false);
            SharpS3Log.Write(settings, l => l.SignatureV4Validation, () =>
                $"Authenticated request {request.RequestId} as '{request.Principal?.AccessKey ?? "anonymous"}'.");
        }
        catch (S3Exception ex) when (AuthenticationFailureLimiter.IsAuthenticationFailure(ex))
        {
            SharpS3Log.Write(settings, l => l.SignatureV4Validation, () =>
                $"Authentication failed for request {request.RequestId} (claimed key '{claimedIdentity}'): {ex.Error?.Code} {ex.Error?.Message}");
            failureLimiter?.RecordFailure(claimedIdentity, settings);
            throw;
        }
    }

    private static async Task ValidateSignatureCoreAsync(S3Request request, SharpS3Settings settings, RequestTelemetry? rt)
    {
        if (string.IsNullOrEmpty(request.Authorization) && string.IsNullOrEmpty(request.Signature))
        {
            // Check if anonymous access is permitted
            // Identity claims from an unsigned request (e.g. X-Amz-Credential without a signature) are untrusted.
            request.AccessKey = null;
            if (settings.IsAnonymousRequestAllowedAsync != null &&
                await settings.IsAnonymousRequestAllowedAsync(request).ConfigureAwait(false))
            {
                request.Principal = S3Principal.Anonymous;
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
            throw new S3Exception(new Error(ErrorCode.InvalidAccessKeyId));
        }

        if (request.SignatureVersion != S3SignatureVersion.Version4)
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
            throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch, "AWS Signature Version 2 is no longer supported. Use Signature Version 4."));
        }

        ValidateV4Signature(request, secretKey!, settings, rt);
        request.Principal = S3Principal.ForAccessKey(accessKey!);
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

        bool hasDeclaredCredential =
            !string.IsNullOrEmpty(request.Authorization) ||
            request.QueryParameters.Keys.Any(key =>
                key.Equals("X-Amz-Credential", StringComparison.OrdinalIgnoreCase));
        bool hasQueryCredential = request.QueryParameters.Keys.Any(key =>
            key.Equals("X-Amz-Credential", StringComparison.OrdinalIgnoreCase));

        if (hasQueryCredential &&
            (!string.Equals(request.SigningAlgorithm, "AWS4-HMAC-SHA256", StringComparison.Ordinal) ||
             string.IsNullOrEmpty(request.Expires)))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            throw new S3Exception(new Error(ErrorCode.AuthorizationHeaderMalformed,
                "Presigned requests require X-Amz-Algorithm and X-Amz-Expires."));
        }

        if (string.IsNullOrWhiteSpace(request.Date) && hasDeclaredCredential)
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            throw new S3Exception(new Error(ErrorCode.AuthorizationHeaderMalformed,
                "A SigV4 timestamp is required."));
        }

        string timestamp = request.Date ??
            DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture);
        if (!TryParseSigV4Timestamp(timestamp, out DateTime parsedTimestamp))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            throw new S3Exception(new Error(ErrorCode.AuthorizationHeaderMalformed,
                "The SigV4 timestamp is invalid."));
        }

        DateTime utcNow = DateTime.UtcNow;

        // 1. Presigned URL expiration validation
        if (!string.IsNullOrEmpty(request.Expires))
        {
            if (!long.TryParse(request.Expires, NumberStyles.Integer, CultureInfo.InvariantCulture, out long expiresSeconds) || expiresSeconds < 0)
            {
                rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
                throw new S3Exception(new Error(ErrorCode.AccessDenied) { Message = "Invalid expiration." });
            }
            if (expiresSeconds > 604800)
            {
                throw new S3Exception(new Error(ErrorCode.AccessDenied,
                    "X-Amz-Expires cannot exceed seven days."));
            }

            if (settings.ValidateTimestampSkew && parsedTimestamp > utcNow &&
                parsedTimestamp - utcNow > settings.MaxClockSkew)
            {
                rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
                throw new S3Exception(new Error(ErrorCode.RequestTimeTooSkewed, "The presigned request is not yet valid."));
            }

            // Subtraction avoids overflowing when a malformed timestamp is near DateTime.MaxValue.
            if (utcNow - parsedTimestamp > TimeSpan.FromSeconds(expiresSeconds))
            {
                rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
                throw new S3Exception(new Error(ErrorCode.AccessDenied) { Message = "Request has expired." });
            }
        }
        else if (settings.ValidateTimestampSkew)
        {
            // 2. Clock skew verification for header-authenticated requests
            if (Math.Abs((utcNow - parsedTimestamp).TotalMinutes) > settings.MaxClockSkew.TotalMinutes)
            {
                rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
                throw new S3Exception(new Error(ErrorCode.RequestTimeTooSkewed));
            }
        }

        if (hasDeclaredCredential && (string.IsNullOrEmpty(request.CredentialScopeDate) ||
            string.IsNullOrEmpty(request.Region) ||
            !string.Equals(request.CredentialScopeService, "s3", StringComparison.Ordinal) ||
            !string.Equals(request.CredentialScopeTerminator, "aws4_request", StringComparison.Ordinal) ||
            !string.Equals(
                request.CredentialScopeDate,
                parsedTimestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                StringComparison.Ordinal)))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            throw new S3Exception(new Error(ErrorCode.AuthorizationHeaderMalformed,
                "The SigV4 credential scope is invalid."));
        }

        if (hasDeclaredCredential &&
            !string.IsNullOrEmpty(request.SigningAlgorithm) &&
            !string.Equals(request.SigningAlgorithm, "AWS4-HMAC-SHA256", StringComparison.Ordinal))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            throw new S3Exception(new Error(ErrorCode.AuthorizationHeaderMalformed,
                "The SigV4 signing algorithm is invalid."));
        }

        if (hasDeclaredCredential && (string.IsNullOrEmpty(request.Host) ||
            request.SignedHeaders == null ||
            !request.SignedHeaders.Contains("host", StringComparer.OrdinalIgnoreCase)))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            throw new S3Exception(new Error(ErrorCode.AuthorizationHeaderMalformed,
                "The host header is required and must be signed."));
        }

        string? contentSha256 = request.ContentSha256;
        AwsPayloadHashMode payloadHashMode = AwsPayloadHashMode.Signed;
        string? precomputedHash = null;
        bool hasAuthenticatedBody =
            hasDeclaredCredential &&
            (request.HttpMethod.Equals("PUT", StringComparison.Ordinal) ||
             request.HttpMethod.Equals("POST", StringComparison.Ordinal) ||
             request.HttpMethod.Equals("PATCH", StringComparison.Ordinal));

        // Presigned requests carry no payload hash header; they default to UNSIGNED-PAYLOAD below.
        if (hasAuthenticatedBody && !hasQueryCredential && string.IsNullOrWhiteSpace(contentSha256))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
            throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch,
                "Authenticated body-bearing requests require x-amz-content-sha256."));
        }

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
        if (!string.IsNullOrEmpty(request.Authorization) &&
            !settings.AllowUnsignedPayloads &&
            (request.HttpMethod.Equals("PUT", StringComparison.Ordinal) ||
             request.HttpMethod.Equals("POST", StringComparison.Ordinal) ||
             request.HttpMethod.Equals("PATCH", StringComparison.Ordinal)) &&
            (payloadHashMode == AwsPayloadHashMode.Unsigned || payloadHashMode == AwsPayloadHashMode.IsStreaming))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
            throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch,
                "Authenticated body-bearing requests must sign or cryptographically hash their payload."));
        }
        if (hasQueryCredential &&
            !settings.AllowUnsignedPresignedPayloads &&
            hasAuthenticatedBody &&
            (payloadHashMode == AwsPayloadHashMode.Unsigned || payloadHashMode == AwsPayloadHashMode.IsStreaming))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
            throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch,
                "Presigned body-bearing requests must cryptographically hash their payload."));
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
            precomputedHash,
            requireHostHeader: hasDeclaredCredential);

        if (!ConstantTimeHelper.FixedTimeEqualsHex(result.Signature, request.Signature))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            SharpS3Log.Write(settings, l => l.SignatureV4Validation, () =>
                $"Signature mismatch. Canonical request:\n{result.CanonicalRequest}\nString to sign:\n{result.StringToSign}");
            throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch));
        }

        if (hasDeclaredCredential)
        {
            // Unsigned x-amz-* headers could otherwise be injected into a signed or presigned request
            // (for example x-amz-copy-source turning a presigned PUT into a server-side copy).
            foreach (string header in request.Headers.Keys)
            {
                if (header.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase) &&
                    !request.SignedHeaders.Contains(header.ToLowerInvariant(), StringComparer.Ordinal))
                {
                    rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
                    throw new S3Exception(new Error(ErrorCode.AccessDenied,
                        "There were headers present in the request which were not signed: " + header.ToLowerInvariant()));
                }
            }
        }

        rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeSuccess);

        if (request.Chunked &&
            request.BodyStream is Streams.AwsChunkedDecodingStream chunkStream &&
            result.SigningKeyBytes != null &&
            (payloadHashMode == AwsPayloadHashMode.StreamingSigned ||
             payloadHashMode == AwsPayloadHashMode.StreamingSignedTrailer))
        {
            var chunkSigner = new AwsChunkSigner(
                timestamp,
                request.Region ?? "us-east-1",
                "s3",
                result.SigningKeyBytes,
                request.Signature!);
            chunkStream.AttachSigner(
                chunkSigner,
                requireTrailerSignature: payloadHashMode == AwsPayloadHashMode.StreamingSignedTrailer);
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
        if (DateTime.TryParseExact(timestamp, "r", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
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
                sb.Append(AwsSignatureV4.UriEncode(kvp.Key, encodeSlash: true));
                sb.Append('=').Append(AwsSignatureV4.UriEncode(kvp.Value ?? string.Empty, encodeSlash: true));
            }
        }

        return sb.ToString();
    }
}
