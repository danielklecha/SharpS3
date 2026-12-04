namespace SharpS3.Auth;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Streams;

/// <summary>
/// Validates AWS Signature Version 4 on incoming requests.
/// This class encapsulates all SigV4 validation logic extracted from S3RequestAuthenticator.
/// </summary>
internal static class AwsSignatureV4Validator
{
    /// <summary>
    /// Validates an AWS Signature Version 4 on an incoming request.
    /// </summary>
    /// <param name="request">The incoming S3 request.</param>
    /// <param name="secretKey">The secret access key matching the request access key.</param>
    /// <param name="settings">The server configuration settings.</param>
    /// <param name="rt">Optional request telemetry context.</param>
    internal static void Validate(S3Request request, string secretKey, SharpS3Settings settings, RequestTelemetry? rt)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        if (secretKey == null) throw new ArgumentNullException(nameof(secretKey));
        if (settings == null) throw new ArgumentNullException(nameof(settings));

        bool hasDeclaredCredential = HasDeclaredCredential(request);
        bool hasQueryCredential = HasQueryCredential(request);

        ValidatePresignedRequirements(request, hasQueryCredential, rt);
        
        string timestamp = GetTimestamp(request, hasDeclaredCredential);
        if (!S3RequestAuthenticator.TryParseSigV4Timestamp(timestamp, out DateTime parsedTimestamp))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            throw new S3Exception(new Error(ErrorCode.AuthorizationHeaderMalformed,
                "The SigV4 timestamp is invalid."));
        }

        DateTime utcNow = DateTime.UtcNow;
        ValidateTimestampAndExpiration(request, parsedTimestamp, utcNow, hasQueryCredential, settings, rt);
        ValidateCredentialScope(request, hasDeclaredCredential, parsedTimestamp, rt);
        ValidateSigningAlgorithm(request, hasDeclaredCredential, rt);
        ValidateHostHeader(request, hasDeclaredCredential, rt);

        var payloadInfo = DeterminePayloadHashMode(request, hasDeclaredCredential, hasQueryCredential, settings, rt);
        ValidatePayloadRequirements(request, hasDeclaredCredential, hasQueryCredential, settings, payloadInfo.PayloadHashMode, rt);

        string sigFullUrl = S3RequestAuthenticator.BuildSignatureUrl(request);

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
            payloadInfo.PayloadHashMode,
            payloadInfo.PrecomputedHash,
            requireHostHeader: hasDeclaredCredential);

        ValidateSignature(result, request, settings, rt);
        ValidateSignedHeaders(request, hasDeclaredCredential, rt);

        rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeSuccess);

        AttachChunkSignerIfNeeded(request, result, payloadInfo.PayloadHashMode);
    }

    private static bool HasDeclaredCredential(S3Request request)
    {
        return !string.IsNullOrEmpty(request.Authorization) ||
            request.QueryParameters.Keys.Any(key =>
                key.Equals("X-Amz-Credential", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasQueryCredential(S3Request request)
    {
        return request.QueryParameters.Keys.Any(key =>
            key.Equals("X-Amz-Credential", StringComparison.OrdinalIgnoreCase));
    }

    private static void ValidatePresignedRequirements(S3Request request, bool hasQueryCredential, RequestTelemetry? rt)
    {
        if (hasQueryCredential &&
            (!string.Equals(request.SigningAlgorithm, "AWS4-HMAC-SHA256", StringComparison.Ordinal) ||
             string.IsNullOrEmpty(request.Expires)))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            throw new S3Exception(new Error(ErrorCode.AuthorizationHeaderMalformed,
                "Presigned requests require X-Amz-Algorithm and X-Amz-Expires."));
        }
    }

    private static string GetTimestamp(S3Request request, bool hasDeclaredCredential)
    {
        if (string.IsNullOrWhiteSpace(request.Date) && hasDeclaredCredential)
        {
            throw new S3Exception(new Error(ErrorCode.AuthorizationHeaderMalformed,
                "A SigV4 timestamp is required."));
        }
        return request.Date ??
            DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture);
    }

    private static void ValidateTimestampAndExpiration(S3Request request, DateTime parsedTimestamp, DateTime utcNow, bool hasQueryCredential, SharpS3Settings settings, RequestTelemetry? rt)
    {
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
    }

    private static void ValidateCredentialScope(S3Request request, bool hasDeclaredCredential, DateTime parsedTimestamp, RequestTelemetry? rt)
    {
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
    }

    private static void ValidateSigningAlgorithm(S3Request request, bool hasDeclaredCredential, RequestTelemetry? rt)
    {
        if (hasDeclaredCredential &&
            !string.IsNullOrEmpty(request.SigningAlgorithm) &&
            !string.Equals(request.SigningAlgorithm, "AWS4-HMAC-SHA256", StringComparison.Ordinal))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            throw new S3Exception(new Error(ErrorCode.AuthorizationHeaderMalformed,
                "The SigV4 signing algorithm is invalid."));
        }
    }

    private static void ValidateHostHeader(S3Request request, bool hasDeclaredCredential, RequestTelemetry? rt)
    {
        if (hasDeclaredCredential && (string.IsNullOrEmpty(request.Host) ||
            request.SignedHeaders == null ||
            !request.SignedHeaders.Contains("host", StringComparer.OrdinalIgnoreCase)))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            throw new S3Exception(new Error(ErrorCode.AuthorizationHeaderMalformed,
                "The host header is required and must be signed."));
        }
    }

    private static (AwsPayloadHashMode PayloadHashMode, string? PrecomputedHash) DeterminePayloadHashMode(S3Request request, bool hasDeclaredCredential, bool hasQueryCredential, SharpS3Settings settings, RequestTelemetry? rt)
    {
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

        return (payloadHashMode, precomputedHash);
    }

    private static void ValidatePayloadRequirements(S3Request request, bool hasDeclaredCredential, bool hasQueryCredential, SharpS3Settings settings, AwsPayloadHashMode payloadHashMode, RequestTelemetry? rt)
    {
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
            (request.HttpMethod.Equals("PUT", StringComparison.Ordinal) ||
             request.HttpMethod.Equals("POST", StringComparison.Ordinal) ||
             request.HttpMethod.Equals("PATCH", StringComparison.Ordinal)) &&
            (payloadHashMode == AwsPayloadHashMode.Unsigned || payloadHashMode == AwsPayloadHashMode.IsStreaming))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
            throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch,
                "Presigned body-bearing requests must cryptographically hash their payload."));
        }
    }

    private static void ValidateSignature(AwsSignatureV4 result, S3Request request, SharpS3Settings settings, RequestTelemetry? rt)
    {
        if (!ConstantTimeHelper.FixedTimeEqualsHex(result.Signature, request.Signature))
        {
            rt?.MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            SharpS3Log.Write(settings, l => l.SignatureV4Validation, () =>
                $"Signature mismatch. Canonical request:\n{result.CanonicalRequest}\nString to sign:\n{result.StringToSign}");
            throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch));
        }
    }

    private static void ValidateSignedHeaders(S3Request request, bool hasDeclaredCredential, RequestTelemetry? rt)
    {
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
    }

    private static void AttachChunkSignerIfNeeded(S3Request request, AwsSignatureV4 result, AwsPayloadHashMode payloadHashMode)
    {
        if (request.Chunked &&
            request.BodyStream is Streams.AwsChunkedDecodingStream chunkStream &&
            result.SigningKeyBytes != null &&
            (payloadHashMode == AwsPayloadHashMode.StreamingSigned ||
             payloadHashMode == AwsPayloadHashMode.StreamingSignedTrailer))
        {
            var chunkSigner = new AwsChunkSigner(
                request.Date!,
                request.Region ?? "us-east-1",
                "s3",
                result.SigningKeyBytes,
                request.Signature!);
            chunkStream.AttachSigner(
                chunkSigner,
                requireTrailerSignature: payloadHashMode == AwsPayloadHashMode.StreamingSignedTrailer);
        }
    }
}
