namespace SharpS3.Protocol;

/// <summary>
/// Defines constants for HTTP headers, date/time formats, and MIME content types used in Amazon S3 protocol handling.
/// References:
/// - RFC 7231 / RFC 1123 / IMF-fixdate: HTTP date/time formatting.
/// - AWS Signature Version 4 Documentation: Task 1: Create a Canonical Request and ISO 8601 basic format (yyyyMMdd'T'HHmmss'Z').
/// - Amazon Simple Storage Service (S3) REST API Reference: Common Request and Response Headers.
/// </summary>
internal static class Constants
{
    /// <summary>
    /// Verbose date/time format used in standard HTTP response headers (e.g. "Last-Modified", "Date").
    /// Compliant with RFC 7231 Section 7.1.1.1 (IMF-fixdate) and RFC 1123 format (e.g. "Sun, 06 Nov 1994 08:49:37 GMT").
    /// </summary>
    internal const string AmazonTimestampFormatVerbose = "ddd, dd MMM yyyy HH:mm:ss 'GMT'";

    /// <summary>
    /// Compact ISO 8601 basic date-time format without punctuation used in the AWS Signature Version 4 "x-amz-date" header.
    /// Reference: AWS Signature Version 4 Specification - ISO 8601 Basic Format (e.g. "20130524T000000Z").
    /// </summary>
    internal const string AmazonTimestampFormatCompact = "yyyyMMddTHHmmssZ";

    /// <summary>
    /// Compact ISO 8601 basic date format without punctuation used in the AWS Signature Version 4 credential scope.
    /// Reference: AWS Signature Version 4 Specification - Credential Scope Date (e.g. "20130524").
    /// </summary>
    internal const string AmazonDatestampFormat = "yyyyMMdd";

    /// <summary>
    /// Header specifying the storage class for an object (e.g., STANDARD, GLACIER, DEEP_ARCHIVE).
    /// Reference: Amazon S3 REST API - Common Request/Response Headers ("x-amz-storage-class").
    /// </summary>
    internal const string HeaderStorageClass = "x-amz-storage-class";

    /// <summary>
    /// Standard HTTP header indicating the date and time at which the object was last modified.
    /// Reference: RFC 7232 Section 2.2 / RFC 9110 Section 8.8.2 ("Last-Modified").
    /// </summary>
    internal const string HeaderLastModified = "Last-Modified";

    /// <summary>
    /// S3 response header uniquely identifying the request for debugging and tracking.
    /// Reference: Amazon S3 REST API - Common Response Headers ("x-amz-request-id").
    /// </summary>
    internal const string HeaderRequestId = "x-amz-request-id";

    /// <summary>
    /// S3 response header containing extended debugging and host trace token information.
    /// Reference: Amazon S3 REST API - Common Response Headers ("x-amz-id-2").
    /// </summary>
    internal const string HeaderTraceId = "x-amz-id-2";

    /// <summary>
    /// S3 response header indicating the AWS region where the bucket resides.
    /// Reference: Amazon S3 REST API - Response Headers ("x-amz-bucket-region").
    /// </summary>
    internal const string HeaderBucketRegion = "x-amz-bucket-region";

    /// <summary>
    /// Standard HTTP response header representing the entity tag (usually hex MD5 or multipart hash).
    /// Reference: RFC 7232 Section 2.3 / RFC 9110 Section 8.8.3 ("ETag").
    /// </summary>
    internal const string HeaderETag = "ETag";

    /// <summary>
    /// Standard HTTP header controlling persistent connection options.
    /// Reference: RFC 7230 Section 6.1 ("Connection").
    /// </summary>
    internal const string HeaderConnection = "Connection";

    /// <summary>
    /// Standard HTTP header indicating that the server accepts byte range requests.
    /// Reference: RFC 7233 Section 2.3 ("Accept-Ranges").
    /// </summary>
    internal const string HeaderAcceptRanges = "Accept-Ranges";

    /// <summary>
    /// S3 header indicating the restoration status of an archived object (e.g., ongoing-request, expiry-date).
    /// Reference: Amazon S3 REST API - Object Restoration Headers ("x-amz-restore").
    /// </summary>
    internal const string HeaderRestore = "x-amz-restore";

    /// <summary>
    /// S3 header indicating the S3 output path where restored object content was saved.
    /// Reference: Amazon S3 REST API - Object Restoration Headers ("x-amz-restore-output-path").
    /// </summary>
    internal const string HeaderRestoreOutputPath = "x-amz-restore-output-path";

    /// <summary>
    /// Standard MIME content type for XML payloads used in S3 requests and responses.
    /// Reference: RFC 7303 - XML Media Types ("application/xml").
    /// </summary>
    internal const string ContentTypeXml = "application/xml";

    /// <summary>
    /// Standard MIME content type for plain text data.
    /// Reference: RFC 2046 - Multipurpose Internet Mail Extensions ("text/plain").
    /// </summary>
    internal const string ContentTypeText = "text/plain";

    /// <summary>
    /// Standard MIME content type for arbitrary binary byte streams.
    /// Reference: RFC 2046 - Multipurpose Internet Mail Extensions ("application/octet-stream").
    /// </summary>
    internal const string ContentTypeOctetStream = "application/octet-stream";
}
