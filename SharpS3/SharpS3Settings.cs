namespace SharpS3;

using System;
using System.Threading.Tasks;
using SharpS3.Protocol;

/// <summary>
/// Configuration settings for the SharpS3 engine.
/// </summary>
public class SharpS3Settings
{
    /// <summary>
    /// Enable or disable AWS signature validation. Defaults to true and must be explicitly
    /// disabled for an isolated development/test environment.
    /// </summary>
    public bool EnableSignatures { get; set; } = true;

    /// <summary>
    /// Gets or sets whether authenticated body-bearing requests may use
    /// <c>UNSIGNED-PAYLOAD</c>. Defaults to false because SigV4 then does not authenticate
    /// request bytes.
    /// </summary>
    public bool AllowUnsignedPayloads { get; set; }

    /// <summary>
    /// Gets or sets whether presigned (query-string authenticated) uploads may use <c>UNSIGNED-PAYLOAD</c>.
    /// Defaults to true because Amazon S3 presigned PUT/POST URLs never sign the body; the URL signature still
    /// authenticates the method, path, query and signed headers. Set to false to require a signed payload hash.
    /// </summary>
    public bool AllowUnsignedPresignedPayloads { get; set; } = true;

    /// <summary>
    /// When true, suffix range requests (Range: bytes=-N) route to ObjectReadRange with RangeSuffixLength set.
    /// Default is true.
    /// </summary>
    public bool RouteSuffixRangesToReadRange { get; set; } = true;

    /// <summary>
    /// When true, standard CORS headers are emitted for requests carrying an Origin header.
    /// </summary>
    public bool EmitCorsHeaders { get; set; } = false;

    /// <summary>
    /// Optional allowed CORS origins. If populated, Access-Control-Allow-Origin only reflects matches from this list.
    /// If empty, wildcard '*' is used when EmitCorsHeaders is true.
    /// </summary>
    public System.Collections.Generic.List<string> AllowedCorsOrigins { get; set; } = new();

    /// <summary>
    /// When true, validates request timestamps against MaxClockSkew. Header-authenticated requests are checked
    /// in both directions; presigned requests may not be dated beyond the allowed future skew.
    /// Defaults to true in production to prevent replay attacks.
    /// </summary>
    public bool ValidateTimestampSkew { get; set; } = true;

    /// <summary>
    /// Maximum allowed clock skew between request timestamp and server time when ValidateTimestampSkew is true.
    /// Default is 15 minutes per AWS S3 specification.
    /// </summary>
    public TimeSpan MaxClockSkew { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// When true (default), virtual-hosted bucket routing is restricted to configured BaseDomains and every other
    /// hostname is treated as path-style. When false, a hostname that matches no base domain is split at its first
    /// dot and the first label is used as the bucket name, which misroutes hosts such as <c>api.example.com</c>.
    /// </summary>
    public bool RestrictVirtualHostingToBaseDomains { get; set; } = true;

    /// <summary>
    /// Base domains for virtual-hosted bucket routing (e.g. "s3.amazonaws.com").
    /// If the request hostname is not in BaseDomains, the first segment before the dot is assumed
    /// to be the subdomain representing the bucket/folder in structure, and the remainder is the domain without subdomain.
    /// Can be populated directly or loaded from configuration (e.g. SharpS3:BaseDomains).
    /// </summary>
    public System.Collections.Generic.List<string> BaseDomains { get; set; } = new();

    /// <summary>
    /// Function to resolve base domains for virtual-hosted bucket routing (e.g., bucket.s3.domain.com -> s3.domain.com).
    /// If null, BaseDomains list and fallback logic are used.
    /// </summary>
    public Func<string, string?>? FindMatchingBaseDomain { get; set; }

    /// <summary>
    /// Resolves the matching base domain for a given hostname.
    /// If hostname is not in BaseDomains, assumes domain without subdomain and subdomain is folder in structure.
    /// </summary>
    /// <param name="hostname">Request hostname without port.</param>
    /// <returns>The matched base domain, or null if none matched.</returns>
    public string? GetMatchingBaseDomain(string hostname)
    {
        if (FindMatchingBaseDomain != null)
        {
            return FindMatchingBaseDomain(hostname);
        }

        if (string.IsNullOrWhiteSpace(hostname))
            return null;

        // If hostname is directly in BaseDomains, it is the domain itself without a subdomain (PathStyle)
        foreach (var baseDomain in BaseDomains)
        {
            if (string.IsNullOrWhiteSpace(baseDomain))
                continue;
            string domain = baseDomain.Trim().TrimStart('.');
            if (hostname.Equals(domain, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        // Check if hostname matches any configured base domain suffix (e.g. bucket.s3.amazonaws.com -> s3.amazonaws.com)
        foreach (var baseDomain in BaseDomains)
        {
            if (string.IsNullOrWhiteSpace(baseDomain))
                continue;
            string domain = baseDomain.Trim().TrimStart('.');
            if (hostname.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase))
            {
                return domain;
            }
        }

        if (hostname.EndsWith(".", StringComparison.Ordinal))
            return null;

        // "bucket.localhost" is unambiguous and always resolves virtual-hosted for local development.
        if (hostname.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) && hostname.Length > ".localhost".Length)
            return "localhost";

        // If RestrictVirtualHostingToBaseDomains is false, fallback to assuming subdomain is bucket and domain is base domain.
        if (!RestrictVirtualHostingToBaseDomains)
        {
            int firstDot = hostname.IndexOf('.');
            if (firstDot > 0 && firstDot < hostname.Length - 1)
            {
                return hostname.Substring(firstDot + 1);
            }
        }

        return null;
    }

    /// <summary>
    /// Known access keys and secret access keys for signature validation.
    /// Used when GetSecretKeyAsync is not explicitly specified.
    /// Can be populated directly or loaded from configuration (e.g. SharpS3:Credentials).
    /// </summary>
    public System.Collections.Generic.Dictionary<string, string> Credentials { get; set; } = new(System.StringComparer.Ordinal);

    /// <summary>
    /// Asynchronous function to retrieve the secret key corresponding to an AWS access key.
    /// Required when EnableSignatures is true and Credentials dictionary does not contain the key.
    /// </summary>
    public Func<string, Task<string?>>? GetSecretKeyAsync { get; set; }

    /// <summary>
    /// Determines whether an anonymous request without credentials is permitted.
    /// </summary>
    public Func<IS3Request, Task<bool>>? IsAnonymousRequestAllowedAsync { get; set; }

    /// <summary>
    /// When true (default), signature validation runs before PreRequestHandler, so PreRequestHandler only sees authenticated
    /// (or anonymously permitted) requests. When false, PreRequestHandler runs first and sees unauthenticated input.
    /// Has no effect when EnableSignatures is false.
    /// </summary>
    public bool ValidateSignaturesBeforePreRequestHandler { get; set; } = true;

    /// <summary>
    /// Optional pre-request hook. Return an S3ServerResponse to short-circuit and send an immediate response.
    /// </summary>
    public Func<IS3Request, Task<S3ServerResponse?>>? PreRequestHandler { get; set; }

    /// <summary>
    /// Callback method invoked after signature validation (when EnableSignatures is true) and before the request is routed
    /// to an operation handler. Return an S3ServerResponse to terminate the request, or null to continue routing.
    /// </summary>
    public Func<IS3Request, Task<S3ServerResponse?>>? AuthenticatedRequestHandler { get; set; }

    /// <summary>
    /// Callback method invoked when no matching S3 API handler could be found or for custom fallback handling.
    /// </summary>
    public Func<IS3Request, Task<S3ServerResponse?>>? DefaultRequestHandler { get; set; }

    /// <summary>
    /// Optional post-request hook invoked after a response has been generated.
    /// </summary>
    public Func<IS3Request, S3ServerResponse, Task>? PostRequestHandler { get; set; }

    /// <summary>
    /// Logging settings.
    /// </summary>
    public LoggingSettings Logging { get; set; } = new();

    /// <summary>
    /// Operation limits (payload size, max parts, etc.).
    /// </summary>
    public OperationLimitsSettings OperationLimits { get; set; } = new();

    /// <summary>
    /// OpenTelemetry settings.
    /// </summary>
    public S3ServerTelemetrySettings Telemetry { get; set; } = new();

    /// <summary>
    /// Custom logger delegate.
    /// </summary>
    public Action<string>? Logger { get; set; }

    /// <summary>
    /// Gets or sets the directory used to stage request bodies while their checksums or signatures are verified.
    /// Null uses the system temporary directory. Use a private directory with sufficient capacity in production,
    /// because staged files contain uploaded object data until verification completes.
    /// </summary>
    public string? PayloadStagingDirectory { get; set; }

    /// <summary>
    /// Gets or sets the largest declared request body, in bytes, that is staged in memory instead of on disk
    /// during verification. Default is 1 MiB; 0 always stages on disk.
    /// </summary>
    public long PayloadMemoryStagingThreshold
    {
        get => _PayloadMemoryStagingThreshold;
        set
        {
            if (value < 0 || value > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(PayloadMemoryStagingThreshold));
            _PayloadMemoryStagingThreshold = value;
        }
    }

    private long _PayloadMemoryStagingThreshold = 1024 * 1024;

    /// <summary>
    /// Reserved server-side encryption settings. Non-default values are rejected when the server or dispatcher is
    /// constructed and while requests are processed.
    /// </summary>
    public SseSettings Sse { get; set; } = new();

    /// <summary>
    /// Key encoding service for S3 wire protocol (client and server).
    /// Defaults to <see cref="KeyEncodingService"/> which implements AWS S3 compatible encoding.
    /// </summary>
    public IKeyEncodingService? KeyEncodingService { get; set; }

    internal void ValidateConfiguration()
    {
        if (Sse == null)
            throw new ArgumentNullException(nameof(Sse));

        Sse.ValidateConfiguration();
    }
}
