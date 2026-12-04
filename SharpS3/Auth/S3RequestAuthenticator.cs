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
                $"Authenticated request {request.RequestId} as '{request.Principal!.AccessKey ?? "anonymous"}'.");
        }
        catch (S3Exception ex) when (AuthenticationFailureLimiter.IsAuthenticationFailure(ex))
        {
            SharpS3Log.Write(settings, l => l.SignatureV4Validation, () =>
                $"Authentication failed for request {request.RequestId} (claimed key '{claimedIdentity}'): {ex.Error!.Code} {ex.Error.Message}");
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
        AwsSignatureV4Validator.Validate(request, secretKey, settings, rt);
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
