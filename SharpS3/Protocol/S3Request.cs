namespace SharpS3.Protocol;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Serialization;

/// <summary>
/// Parsed Amazon S3 request containing all extracted metadata, query parameters, headers, and body stream.
/// </summary>
public class S3Request : IS3Request
{
    internal RequestTelemetry? Telemetry
    {
        get { return Volatile.Read(ref _Telemetry); }
        set { Interlocked.Exchange(ref _Telemetry, value); }
    }

    private RequestTelemetry? _Telemetry;
    private int _DispatchState;

    #region Public-Properties

    /// <summary>
    /// Unique identifier for this request.
    /// </summary>
    public string RequestId { get; set; } = "req_" + Guid.NewGuid().ToString("N");

    /// <summary>
    /// Trace identifier.
    /// </summary>
    public string TraceId { get; set; } = "trace_" + Guid.NewGuid().ToString("N");

    /// <summary>
    /// HTTP method (GET, PUT, POST, DELETE, HEAD).
    /// </summary>
    public string HttpMethod { get; private set; }

    /// <summary>
    /// Raw requested path.
    /// </summary>
    public string RawPath { get; private set; }

    /// <summary>
    /// Classified S3 request type.
    /// </summary>
    public S3RequestType RequestType { get; internal set; } = S3RequestType.Unknown;

    /// <summary>
    /// Style of request (PathStyle or VirtualHostedStyle).
    /// </summary>
    public S3RequestStyle RequestStyle { get; internal set; } = S3RequestStyle.Unknown;

    /// <summary>
    /// Indicates if payload transfer is chunked.
    /// </summary>
    public bool Chunked { get; internal set; } = false;

    /// <summary>
    /// AWS region extracted from auth header.
    /// </summary>
    public string? Region { get; internal set; }

    /// <summary>
    /// Date portion supplied in the SigV4 credential scope.
    /// </summary>
    public string? CredentialScopeDate { get; internal set; }

    /// <summary>
    /// Service supplied in the SigV4 credential scope.
    /// </summary>
    public string? CredentialScopeService { get; internal set; }

    /// <summary>
    /// Terminal value supplied in the SigV4 credential scope.
    /// </summary>
    public string? CredentialScopeTerminator { get; internal set; }

    /// <summary>
    /// Signing algorithm supplied by a presigned request.
    /// </summary>
    public string? SigningAlgorithm { get; internal set; }

    /// <summary>
    /// Request hostname.
    /// </summary>
    public string? Hostname { get; internal set; }

    /// <summary>
    /// Host header value.
    /// </summary>
    public string? Host { get; internal set; }

    /// <summary>
    /// Base domain for virtual hosted style.
    /// </summary>
    public string? BaseDomain { get; internal set; }

    /// <summary>
    /// Target bucket name.
    /// </summary>
    public string? Bucket { get; internal set; }

    /// <summary>
    /// Target object key.
    /// </summary>
    public string? Key { get; internal set; }

    /// <summary>
    /// Prefix query parameter.
    /// </summary>
    public string? Prefix { get; set; }

    /// <summary>
    /// Delimiter query parameter.
    /// </summary>
    public string? Delimiter { get; set; }

    /// <summary>
    /// Marker query parameter.
    /// </summary>
    public string? Marker { get; set; }

    /// <summary>
    /// Part number query parameter.
    /// </summary>
    public int PartNumber { get; set; } = 0;

    /// <summary>
    /// Part number marker query parameter.
    /// </summary>
    public int PartNumberMarker { get; set; } = 0;

    /// <summary>
    /// Max keys query parameter.
    /// </summary>
    public int MaxKeys { get; set; } = 1000;

    /// <summary>
    /// Max parts query parameter.
    /// </summary>
    public int MaxParts { get; set; } = 1000;

    /// <summary>
    /// Max uploads query parameter.
    /// </summary>
    public int MaxUploads { get; set; } = 1000;

    /// <summary>
    /// Version ID query parameter.
    /// </summary>
    public string? VersionId { get; set; }

    /// <summary>
    /// Upload ID query parameter.
    /// </summary>
    public string? UploadId { get; set; }

    /// <summary>
    /// Continuation token query parameter (ListObjectsV2).
    /// </summary>
    public string? ContinuationToken { get; set; }

    /// <summary>
    /// Start after query parameter (ListObjectsV2).
    /// </summary>
    public string? StartAfter { get; set; }

    /// <summary>
    /// Key marker query parameter.
    /// </summary>
    public string? KeyMarker { get; set; }

    /// <summary>
    /// Version ID marker query parameter.
    /// </summary>
    public string? VersionIdMarker { get; set; }

    /// <summary>
    /// Upload ID marker query parameter.
    /// </summary>
    public string? UploadIdMarker { get; set; }

    /// <summary>
    /// Fetch owner boolean (ListObjectsV2).
    /// </summary>
    public bool FetchOwner { get; set; } = false;

    /// <summary>
    /// Encoding type query parameter.
    /// </summary>
    public string? EncodingType { get; set; }

    /// <summary>
    /// Authorization header value.
    /// </summary>
    public string? Authorization { get; internal set; }

    /// <summary>
    /// Extracted AWS Access Key ID.
    /// </summary>
    public string? AccessKey { get; internal set; }

    /// <summary>
    /// Extracted signature.
    /// </summary>
    public string? Signature { get; internal set; }

    /// <summary>
    /// Extracted expiration for signed URLs.
    /// </summary>
    public string? Expires { get; internal set; }

    /// <summary>
    /// Signature version.
    /// </summary>
    public S3SignatureVersion SignatureVersion { get; internal set; } = S3SignatureVersion.Unknown;

    /// <summary>
    /// List of signed header names.
    /// </summary>
    public List<string> SignedHeaders { get; internal set; } = new();

    /// <summary>
    /// Content type header.
    /// </summary>
    public string? ContentType { get; set; }

    /// <summary>
    /// Content MD5 header.
    /// </summary>
    public string? ContentMd5 { get; internal set; }

    /// <summary>
    /// Content SHA256 header (SigV4).
    /// </summary>
    public string? ContentSha256 { get; internal set; }

    /// <summary>
    /// Server-side encryption algorithm (x-amz-server-side-encryption).
    /// Values: "AES256", "aws:kms"
    /// </summary>
    public string? ServerSideEncryption { get; set; }

    /// <summary>
    /// Server-side encryption customer algorithm (x-amz-server-side-encryption-customer-algorithm).
    /// Value: "AES256"
    /// </summary>
    public string? ServerSideEncryptionCustomerAlgorithm { get; set; }

    /// <summary>
    /// Server-side encryption customer key (x-amz-server-side-encryption-customer-key).
    /// Base64-encoded 256-bit encryption key.
    /// </summary>
    public string? ServerSideEncryptionCustomerKey { get; set; }

    /// <summary>
    /// Server-side encryption customer key MD5 (x-amz-server-side-encryption-customer-key-MD5).
    /// Base64-encoded MD5 of the encryption key.
    /// </summary>
    public string? ServerSideEncryptionCustomerKeyMd5 { get; set; }

    /// <summary>
    /// Server-side encryption KMS key ID (x-amz-server-side-encryption-aws-kms-key-id).
    /// </summary>
    public string? ServerSideEncryptionAwsKmsKeyId { get; set; }

    /// <summary>
    /// Date header.
    /// </summary>
    public string? Date { get; internal set; }

    /// <summary>
    /// Range start offset.
    /// </summary>
    public long? RangeStart { get; set; }

    /// <summary>
    /// Range end offset.
    /// </summary>
    public long? RangeEnd { get; set; }

    /// <summary>
    /// Range suffix length.
    /// </summary>
    public long? RangeSuffixLength { get; set; }

    /// <summary>
    /// Copy source bucket.
    /// </summary>
    public string? CopySourceBucket { get; internal set; }

    /// <summary>
    /// Copy source key.
    /// </summary>
    public string? CopySourceKey { get; internal set; }

    /// <summary>
    /// Copy source version ID.
    /// </summary>
    public string? CopySourceVersionId { get; internal set; }

    /// <summary>
    /// Copy source range start.
    /// </summary>
    public long? CopySourceRangeStart { get; set; }

    /// <summary>
    /// Copy source range end.
    /// </summary>
    public long? CopySourceRangeEnd { get; set; }

    /// <summary>
    /// Conditional headers parsed from the request.
    /// </summary>
    public List<string>? IfMatch { get; set; }

    /// <summary>
    /// Gets or sets the entity tags from the If-None-Match header.
    /// </summary>
    public List<string>? IfNoneMatch { get; set; }

    /// <summary>
    /// Gets or sets the timestamp from the If-Modified-Since header.
    /// </summary>
    public DateTime? IfModifiedSince { get; set; }

    /// <summary>
    /// Gets or sets the timestamp from the If-Unmodified-Since header.
    /// </summary>
    public DateTime? IfUnmodifiedSince { get; set; }

    /// <summary>
    /// Copy-source conditional headers parsed from x-amz-copy-source-if-* headers.
    /// </summary>
    public List<string>? CopySourceIfMatch { get; set; }

    /// <summary>
    /// Gets or sets the entity tags from the x-amz-copy-source-if-none-match header.
    /// </summary>
    public List<string>? CopySourceIfNoneMatch { get; set; }

    /// <summary>
    /// Gets or sets the timestamp from the x-amz-copy-source-if-modified-since header.
    /// </summary>
    public DateTime? CopySourceIfModifiedSince { get; set; }

    /// <summary>
    /// Gets or sets the timestamp from the x-amz-copy-source-if-unmodified-since header.
    /// </summary>
    public DateTime? CopySourceIfUnmodifiedSince { get; set; }

    /// <summary>
    /// User metadata or contextual object attached to this request.
    /// </summary>
    public object? Metadata { get; set; }

    internal bool TryBeginDispatch()
    {
        return Interlocked.CompareExchange(ref _DispatchState, 1, 0) == 0;
    }

    internal void EndDispatch()
    {
        Interlocked.CompareExchange(ref _DispatchState, 0, 1);
    }

    internal RequestTelemetry? TakeTelemetry()
    {
        return Interlocked.Exchange(ref _Telemetry, null);
    }

    /// <summary>
    /// Abandons an accepted request that will not be dispatched, completing any open request telemetry.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref _DispatchState, 2, 0) == 0)
            TakeTelemetry()?.Complete(499);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Indicates whether signature validation has already completed successfully for this request.
    /// </summary>
    public bool IsSignatureValidated { get; internal set; }

    /// <summary>
    /// Identity established by signature validation, or null when signatures are disabled or not yet validated.
    /// </summary>
    public SharpS3.Auth.S3Principal? Principal { get; internal set; }

    /// <summary>
    /// Deferred validation error.
    /// </summary>
    public S3Exception? ValidationError { get; private set; }

    /// <summary>
    /// Read-only dictionary of incoming HTTP headers.
    /// </summary>
    public IReadOnlyDictionary<string, string[]> Headers { get; }

    /// <summary>
    /// Decoded content length when aws-chunked transfer encoding is used (x-amz-decoded-content-length).
    /// </summary>
    public long? DecodedContentLength { get; internal set; }

    /// <summary>
    /// Maximum number of entries that a storage backend may enumerate for one listing.
    /// Values less than or equal to zero disable the cap.
    /// </summary>
    internal long MaxListObjectsEntries { get; set; }

    /// <summary>
    /// Read-only dictionary of incoming query string parameters.
    /// </summary>
    public IReadOnlyDictionary<string, string> QueryParameters { get; }

    /// <summary>
    /// Unbuffered body stream.
    /// </summary>
    public Stream BodyStream { get; internal set; }

    #endregion

    #region Private-Members

    private readonly SharpS3Settings _Settings;
    private bool _CopySourceHeaderPresent = false;

    #endregion

    #region Constructor

    /// <summary>
    /// Instantiates an S3Request from raw HTTP components.
    /// </summary>
    public S3Request(
        string httpMethod,
        string path,
        IReadOnlyDictionary<string, string> queryParameters,
        IReadOnlyDictionary<string, string[]> headers,
        Stream bodyStream,
        SharpS3Settings? settings = null)
    {
        HttpMethod = httpMethod?.ToUpperInvariant() ?? throw new ArgumentNullException(nameof(httpMethod));
        RawPath = path ?? "/";
        QueryParameters = ToOrdinalDictionary(queryParameters);
        Headers = ToCaseInsensitiveDictionary(headers);
        BodyStream = bodyStream ?? Stream.Null;
        _Settings = settings ?? new SharpS3Settings();
        MaxListObjectsEntries = _Settings.OperationLimits.MaxListObjectsEntries;

        Parse();
    }

    #endregion

    #region Query-and-Header-Helpers

    /// <summary>
    /// Determines whether the specified query parameter key exists in the request.
    /// </summary>
    public bool QuerystringExists(string key) =>
        QueryParameters.ContainsKey(key);

    /// <summary>
    /// Determines whether any of the specified query parameter keys exist in the request.
    /// </summary>
    public bool QuerystringExistsAny(params string[] keys)
    {
        foreach (var k in keys)
            if (QueryParameters.ContainsKey(k)) return true;
        return false;
    }

    /// <summary>
    /// Retrieves the value of the specified query parameter, or null if not found.
    /// </summary>
    public string? RetrieveQueryValue(string key) =>
        QueryParameters.TryGetValue(key, out var val) ? val : null;

    /// <summary>
    /// Retrieves the value of the first matching query parameter from the provided keys, or null if none match.
    /// </summary>
    public string? RetrieveFirstQueryValue(params string[] keys)
    {
        foreach (var k in keys)
            if (QueryParameters.TryGetValue(k, out var val)) return val;
        return null;
    }

    /// <summary>
    /// Attempts to parse and retrieve an integer from the first matching query parameter key.
    /// </summary>
    public bool TryRetrieveQueryInt(out int value, params string[] keys)
    {
        string? raw = RetrieveFirstQueryValue(keys);
        if (!string.IsNullOrEmpty(raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;
        value = 0;
        return false;
    }

    /// <summary>
    /// Determines whether the specified header exists in the request.
    /// </summary>
    public bool HeaderExists(string key) =>
        Headers.ContainsKey(key);

    /// <summary>
    /// Retrieves the first value of the specified header, or null if not present.
    /// </summary>
    public string? RetrieveHeaderValue(string key)
    {
        if (Headers.TryGetValue(key, out var vals) && vals.Length > 0)
            return vals[0];
        return null;
    }

    /// <summary>
    /// Retrieves the first value of the specified header if it exists, or null.
    /// </summary>
    public string? RetrieveHeaderValueIfExists(string key) =>
        RetrieveHeaderValue(key);

    /// <summary>
    /// Reroutes a suffix-only byte range request to an object read request when backend resolution requires full object context.
    /// </summary>
    internal void RouteSuffixRangeAsObjectRead()
    {
        if (RequestType == S3RequestType.ObjectReadRange
            && RangeStart == null
            && RangeSuffixLength != null)
        {
            RequestType = S3RequestType.ObjectRead;
        }
    }

    #endregion

    #region Parsing-Pipeline

    private void Parse()
    {
        #region Headers

        Host = RetrieveHeaderValue("host");
        ContentType = RetrieveHeaderValue("content-type");
        ContentMd5 = RetrieveHeaderValue("content-md5");
        Date = RetrieveHeaderValue("x-amz-date") ?? RetrieveHeaderValue("date");
        // Request and trace identifiers are generated server-side; client-supplied values are never echoed
        // into responses or logs.

        ContentSha256 = RetrieveHeaderValue("x-amz-content-sha256");

        // Parse Server-Side Encryption headers
        ServerSideEncryption = RetrieveHeaderValue("x-amz-server-side-encryption");
        ServerSideEncryptionCustomerAlgorithm = RetrieveHeaderValue("x-amz-server-side-encryption-customer-algorithm");
        ServerSideEncryptionCustomerKey = RetrieveHeaderValue("x-amz-server-side-encryption-customer-key");
        ServerSideEncryptionCustomerKeyMd5 = RetrieveHeaderValue("x-amz-server-side-encryption-customer-key-md5");
        ServerSideEncryptionAwsKmsKeyId = RetrieveHeaderValue("x-amz-server-side-encryption-aws-kms-key-id");

        string? contentEncoding = RetrieveHeaderValue("content-encoding");
        if ((!string.IsNullOrEmpty(ContentSha256) && ContentSha256!.IndexOf("streaming", StringComparison.OrdinalIgnoreCase) >= 0)
            || (!string.IsNullOrEmpty(contentEncoding) && contentEncoding!.IndexOf("aws-chunked", StringComparison.OrdinalIgnoreCase) >= 0))
        {
            Chunked = true;
            BodyStream = new SharpS3.Streams.AwsChunkedDecodingStream(BodyStream);
        }

        string? decodedCl = RetrieveHeaderValue("x-amz-decoded-content-length");
        if (!string.IsNullOrEmpty(decodedCl) && long.TryParse(decodedCl, NumberStyles.Integer, CultureInfo.InvariantCulture, out long dcl))
        {
            DecodedContentLength = dcl;
        }

        Authorization = RetrieveHeaderValue("authorization");
        ParseAuthorizationHeader();

        string? rangeHeader = RetrieveHeaderValue("range");
        if (!string.IsNullOrEmpty(rangeHeader))
        {
            if (TryParseRangeHeader(rangeHeader!, out var start, out var end, out var suffix))
            {
                RangeStart = start;
                RangeEnd = end;
                RangeSuffixLength = suffix;
            }
        }

        string? copySource = RetrieveHeaderValue("x-amz-copy-source");
        if (!string.IsNullOrEmpty(copySource) && HttpMethod == "PUT")
        {
            _CopySourceHeaderPresent = true;
            try
            {
                ParseCopySourceHeader(copySource!);
                string? copySourceRange = RetrieveHeaderValue("x-amz-copy-source-range");
                if (!string.IsNullOrEmpty(copySourceRange))
                    ParseCopySourceRangeHeader(copySourceRange!);
            }
            catch (S3Exception ex)
            {
                ValidationError = ex;
            }
        }

        IfMatch = ConditionalHeaderParser.ParseEntityTagList(RetrieveHeaderValueIfExists("if-match"));
        IfNoneMatch = ConditionalHeaderParser.ParseEntityTagList(RetrieveHeaderValueIfExists("if-none-match"));
        IfModifiedSince = ConditionalHeaderParser.ParseHttpDate(RetrieveHeaderValueIfExists("if-modified-since"));
        IfUnmodifiedSince = ConditionalHeaderParser.ParseHttpDate(RetrieveHeaderValueIfExists("if-unmodified-since"));

        CopySourceIfMatch = ConditionalHeaderParser.ParseEntityTagList(RetrieveHeaderValueIfExists("x-amz-copy-source-if-match"));
        CopySourceIfNoneMatch = ConditionalHeaderParser.ParseEntityTagList(RetrieveHeaderValueIfExists("x-amz-copy-source-if-none-match"));
        CopySourceIfModifiedSince = ConditionalHeaderParser.ParseHttpDate(RetrieveHeaderValueIfExists("x-amz-copy-source-if-modified-since"));
        CopySourceIfUnmodifiedSince = ConditionalHeaderParser.ParseHttpDate(RetrieveHeaderValueIfExists("x-amz-copy-source-if-unmodified-since"));

        #endregion

        #region Query-Parameters

        string? amzAlgo = RetrieveFirstQueryValue("x-amz-algorithm", "X-Amz-Algorithm");
        string? amzCred = RetrieveFirstQueryValue("x-amz-credential", "X-Amz-Credential");
        string? amzDate = RetrieveFirstQueryValue("x-amz-date", "X-Amz-Date");
        string? amzSignedHeaders = RetrieveFirstQueryValue("x-amz-signedheaders", "X-Amz-SignedHeaders");

        Date = string.IsNullOrEmpty(amzCred)
            ? Date ?? amzDate
            : amzDate ?? Date; // Presigned requests are signed over X-Amz-Date, not a transport Date header.

        if (SignatureVersion == S3SignatureVersion.Unknown && (!string.IsNullOrEmpty(amzAlgo) || !string.IsNullOrEmpty(amzCred)))
        {
            SigningAlgorithm = amzAlgo;
            SignatureVersion = S3SignatureVersion.Version4;
            if (!string.IsNullOrEmpty(amzCred))
            {
                string[] parts = amzCred!.Split('/');
                if (parts.Length != 5 || parts.Any(string.IsNullOrWhiteSpace))
                {
                    throw new S3Exception(new Error(ErrorCode.AuthorizationHeaderMalformed));
                }
                AccessKey = parts[0].Trim();
                CredentialScopeDate = parts[1].Trim();
                Region = parts[2].Trim();
                CredentialScopeService = parts[3].Trim();
                CredentialScopeTerminator = parts[4].Trim();
            }
            if (!string.IsNullOrEmpty(amzSignedHeaders))
            {
                SignedHeaders = amzSignedHeaders!.Split(';').Select(s => s.Trim().ToLowerInvariant()).ToList();
            }
        }

        AccessKey = AccessKey ?? RetrieveFirstQueryValue("awsaccesskeyid", "AWSAccessKeyId");
        Signature = Signature ?? RetrieveFirstQueryValue("signature", "Signature", "X-Amz-Signature");
        string? expires = RetrieveFirstQueryValue("expires", "Expires", "X-Amz-Expires");
        Expires = expires;

        ContinuationToken = RetrieveQueryValue("continuation-token");
        StartAfter = RetrieveQueryValue("start-after");
        FetchOwner = string.Equals(RetrieveQueryValue("fetch-owner"), "true", StringComparison.OrdinalIgnoreCase);
        Delimiter = RetrieveQueryValue("delimiter");
        Marker = RetrieveQueryValue("marker");
        Prefix = RetrieveQueryValue("prefix");
        UploadId = RetrieveFirstQueryValue("uploadid", "uploadId", "UploadId");
        VersionId = RetrieveFirstQueryValue("versionid", "versionId", "VersionId");

        MaxKeys = RetrieveNonNegativeQueryInt(MaxKeys, "max-keys");
        MaxParts = RetrieveNonNegativeQueryInt(MaxParts, "max-parts", "maxParts", "MaxParts");
        if (TryRetrieveQueryInt(out int partNum, "partnumber", "partNumber", "PartNumber")) PartNumber = partNum;
        PartNumberMarker = RetrieveNonNegativeQueryInt(PartNumberMarker, "part-number-marker", "partNumberMarker", "PartNumberMarker");
        MaxUploads = RetrieveNonNegativeQueryInt(MaxUploads, "max-uploads");

        KeyMarker = RetrieveQueryValue("key-marker");
        VersionIdMarker = RetrieveQueryValue("version-id-marker");
        UploadIdMarker = RetrieveQueryValue("upload-id-marker");
        EncodingType = RetrieveQueryValue("encoding-type");

        #endregion

        #region Hostname-and-Path

        ParseHostnameAndPath();

        #endregion

        #region Request-Type

        SetRequestType();

        #endregion
    }

    private void ParseHostnameAndPath()
    {
        int queryStart = RawPath.IndexOf('?');
        string rawPath = queryStart >= 0 ? RawPath.Substring(0, queryStart) : RawPath;

        string hostOnly = Host ?? "localhost";
        if (hostOnly.StartsWith("["))
        {
            int closeBracket = hostOnly.IndexOf(']');
            if (closeBracket > 0)
            {
                hostOnly = hostOnly.Substring(0, closeBracket + 1);
            }
        }
        else if (hostOnly.Contains(':'))
        {
            hostOnly = hostOnly.Split(':')[0];
        }

        Hostname = hostOnly;

        string cleanHost = Hostname.Trim('[', ']');
        bool isIp = IPAddress.TryParse(cleanHost, out _) || Hostname.Equals("localhost", StringComparison.OrdinalIgnoreCase);
        string? matchedBaseDomain = !isIp
            ? _Settings.GetMatchingBaseDomain(Hostname)
            : null;

        if (!isIp && !string.IsNullOrEmpty(matchedBaseDomain) && Hostname.EndsWith(matchedBaseDomain!, StringComparison.OrdinalIgnoreCase) && Hostname.Length > matchedBaseDomain!.Length)
        {
            RequestStyle = S3RequestStyle.VirtualHostedStyle;
            BaseDomain = matchedBaseDomain;
            string prefix = Hostname.Substring(0, Hostname.Length - matchedBaseDomain.Length).TrimEnd('.');
            Bucket = prefix;
            BucketNameValidator.Validate(Bucket!);

            string path = rawPath.TrimStart('/');
            // ASP.NET Core already fully decodes the path except for '%2F' (which would change path segment boundaries).
            // Calling Uri.UnescapeDataString again would double-decode and corrupt keys containing literal %2F, %25, etc.
            // The correct key is obtained by splitting on '/' and using the segments as-is (single decode already done by server).
            Key = string.IsNullOrEmpty(path) ? null : string.Join("/", path.Split('/').Select(s => s));
        }
        else
        {
            RequestStyle = S3RequestStyle.PathStyle;
            string pathWithoutLeading = rawPath.TrimStart('/');
            if (string.IsNullOrEmpty(pathWithoutLeading))
            {
                Bucket = null;
                Key = null;
            }
            else
            {
                int slash = pathWithoutLeading.IndexOf('/');
                if (slash < 0)
                {
                    Bucket = pathWithoutLeading.TrimEnd('/');
                    if (!string.IsNullOrEmpty(Bucket))
                        BucketNameValidator.Validate(Bucket);
                    Key = null;
                }
                else
                {
                    Bucket = pathWithoutLeading.Substring(0, slash);
                    BucketNameValidator.Validate(Bucket);
                    string rawKey = pathWithoutLeading.Substring(slash + 1);
                    // ASP.NET Core already fully decodes the path except for '%2F'.
                    // Do not double-decode; use segments as-is.
                    Key = string.IsNullOrEmpty(rawKey) ? null : string.Join("/", rawKey.Split('/').Select(s => s));
                }
            }
        }
    }

    private void SetRequestType()
    {
        bool hasRange = HeaderExists("range") && (RangeStart != null || RangeSuffixLength != null);
        RequestType = S3RequestClassifier.Classify(
            HttpMethod,
            Bucket,
            Key,
            QuerystringExists,
            QuerystringExistsAny,
            RetrieveQueryValue,
            HeaderExists,
            hasRange,
            _CopySourceHeaderPresent);
    }

    private void ParseAuthorizationHeader()
    {
        if (string.IsNullOrEmpty(Authorization))
            return;

        string[] outer = Authorization!.Split(new[] { ' ' }, 2);
        if (outer.Length < 2) return;

        if (outer[0].Equals("AWS", StringComparison.OrdinalIgnoreCase))
        {
            // AWS Signature Version 2 is no longer supported
            throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch, "AWS Signature Version 2 is no longer supported. Use Signature Version 4."));
        }
        else if (outer[0].Equals("AWS4-HMAC-SHA256", StringComparison.OrdinalIgnoreCase))
        {
            SignatureVersion = S3SignatureVersion.Version4;
            string[] pairs = outer[1].Split(',');
            foreach (var rawPair in pairs)
            {
                string pair = rawPair.Trim();
                if (pair.StartsWith("Credential=", StringComparison.OrdinalIgnoreCase))
                {
                    string cred = pair.Substring("Credential=".Length).Trim();
                    string[] parts = cred.Split('/');
                    if (parts.Length != 5 || parts.Any(string.IsNullOrWhiteSpace))
                    {
                        throw new S3Exception(new Error(ErrorCode.AuthorizationHeaderMalformed));
                    }
                    AccessKey = parts[0].Trim();
                    CredentialScopeDate = parts[1].Trim();
                    Region = parts[2].Trim();
                    CredentialScopeService = parts[3].Trim();
                    CredentialScopeTerminator = parts[4].Trim();
                }
                else if (pair.StartsWith("SignedHeaders=", StringComparison.OrdinalIgnoreCase))
                {
                    string sh = pair.Substring("SignedHeaders=".Length).Trim();
                    SignedHeaders = sh.Split(';').Select(s => s.Trim().ToLowerInvariant()).ToList();
                }
                else if (pair.StartsWith("Signature=", StringComparison.OrdinalIgnoreCase))
                {
                    Signature = pair.Substring("Signature=".Length).Trim();
                }
            }
        }
    }

    private void ParseCopySourceHeader(string header)
    {
        string trimmed = header.Trim().TrimStart('/');
        int slash = trimmed.IndexOf('/');
        if (slash < 0)
        {
            CopySourceBucket = trimmed;
            CopySourceKey = null;
        }
        else
        {
            CopySourceBucket = trimmed.Substring(0, slash);
            string remainder = trimmed.Substring(slash + 1);
            int question = remainder.IndexOf('?');
            if (question >= 0)
            {
                // ASP.NET Core already fully decodes the path except for '%2F'. Do not double-decode.
                CopySourceKey = string.Join("/", remainder.Substring(0, question).Split('/').Select(s => s));
                string query = remainder.Substring(question + 1);
                if (query.StartsWith("versionId=", StringComparison.OrdinalIgnoreCase))
                    CopySourceVersionId = query.Substring("versionId=".Length);
            }
            else
            {
                // ASP.NET Core already fully decodes the path except for '%2F'. Do not double-decode.
                CopySourceKey = string.Join("/", remainder.Split('/').Select(s => s));
            }
        }

        if (string.IsNullOrEmpty(CopySourceBucket))
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "The copy source must specify a bucket and key."));
        BucketNameValidator.Validate(CopySourceBucket!);
    }

    private void ParseCopySourceRangeHeader(string header)
    {
        if (TryParseRangeHeader(header, out var start, out var end, out _))
        {
            CopySourceRangeStart = start;
            CopySourceRangeEnd = end;
        }
        else
        {
            throw new S3Exception(new Error(ErrorCode.InvalidArgument));
        }
    }

    /// <summary>
    /// Attempts to parse a standard HTTP Range header (e.g. "bytes=0-499") into start, end, or suffix length components.
    /// </summary>
    internal static bool TryParseRangeHeader(string header, out long? start, out long? end, out long? suffixLength)
    {
        return RangeHeaderParser.TryParse(header, out start, out end, out suffixLength);
    }

    private static Dictionary<string, TValue> ToCaseInsensitiveDictionary<TValue>(IReadOnlyDictionary<string, TValue>? source)
    {
        var dict = new Dictionary<string, TValue>(StringComparer.OrdinalIgnoreCase);
        if (source != null)
        {
            foreach (var kvp in source)
            {
                dict[kvp.Key] = kvp.Value;
            }
        }
        return dict;
    }

    private static Dictionary<string, TValue> ToOrdinalDictionary<TValue>(IReadOnlyDictionary<string, TValue>? source)
    {
        var dict = new Dictionary<string, TValue>(StringComparer.Ordinal);
        if (source != null)
        {
            foreach (var kvp in source)
            {
                dict[kvp.Key] = kvp.Value;
            }
        }
        return dict;
    }

    private int RetrieveNonNegativeQueryInt(int defaultValue, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (!QueryParameters.TryGetValue(key, out string? raw))
                continue;

            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < 0)
                throw new S3Exception(new Error(ErrorCode.InvalidArgument));

            return value;
        }

        return defaultValue;
    }

    #endregion
}
