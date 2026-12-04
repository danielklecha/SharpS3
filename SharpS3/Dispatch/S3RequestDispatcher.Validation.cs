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

public partial class S3RequestDispatcher
{
    private static string? SingleChecksumHeader(S3Request request, string header)
    {
        if (!request.Headers.TryGetValue(header, out var values)) return null;
        if (values.Length != 1 || string.IsNullOrWhiteSpace(values[0]))
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Checksum headers must have one non-empty value."));
        return values[0].Trim();
    }

    private static ObjectChecksum? ReadCompletionChecksum(S3Request request)
    {
        ObjectChecksum? result = null;
        foreach (string algorithm in new[] { "CRC32", "CRC32C", "CRC64NVME", "SHA1", "SHA256" })
        {
            string? value = SingleChecksumHeader(request, "x-amz-checksum-" + algorithm.ToLowerInvariant());
            if (value == null) continue;
            if (result != null)
                throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Only one completion checksum may be supplied."));
            result = new ObjectChecksum { Algorithm = algorithm, Value = value };
        }
        return result;
    }

    private static void RejectUnsupportedPartChecksums(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != 2 ||
                !reader.LocalName.StartsWith("Checksum", StringComparison.Ordinal)) continue;
            if (reader.LocalName != "ChecksumCRC32" && reader.LocalName != "ChecksumCRC32C" &&
                reader.LocalName != "ChecksumCRC64NVME" && reader.LocalName != "ChecksumSHA1" &&
                reader.LocalName != "ChecksumSHA256")
                throw new S3Exception(new Error(ErrorCode.NotImplemented, "The multipart part checksum algorithm is not supported."));
        }
    }

    private void RejectUnsupportedChecksumOperations(S3Request request)
    {
        bool upload = request.RequestType == S3RequestType.ObjectWrite || request.RequestType == S3RequestType.ObjectUploadPart ||
            request.RequestType == S3RequestType.BucketWrite || request.RequestType == S3RequestType.BucketWriteObjectLock ||
            request.RequestType == S3RequestType.BucketWriteAcl || request.RequestType == S3RequestType.BucketWriteTags ||
            request.RequestType == S3RequestType.BucketWriteVersioning || request.RequestType == S3RequestType.BucketWriteWebsite ||
            request.RequestType == S3RequestType.BucketWriteLogging || request.RequestType == S3RequestType.ObjectDeleteMultiple ||
            request.RequestType == S3RequestType.ObjectWriteLegalHold || request.RequestType == S3RequestType.ObjectWriteRetention ||
            request.RequestType == S3RequestType.ObjectRestore || request.RequestType == S3RequestType.ObjectWriteTags ||
            request.RequestType == S3RequestType.ObjectWriteAcl;
        string? trailer = request.RetrieveHeaderValue("x-amz-trailer");
        if (!upload && trailer != null)
        {
            foreach (string name in trailer.Split(','))
                if (name.Trim().StartsWith("x-amz-checksum-", StringComparison.OrdinalIgnoreCase))
                    throw new S3Exception(new Error(ErrorCode.NotImplemented, "Checksum trailers are not supported for this request."));
        }
        foreach (string header in request.Headers.Keys)
        {
            if (header.Equals("x-amz-checksum-mode", StringComparison.OrdinalIgnoreCase))
            {
                bool objectRead = request.RequestType == S3RequestType.ObjectRead ||
                    request.RequestType == S3RequestType.ObjectReadRange || request.RequestType == S3RequestType.ObjectExists;
                string[] values = request.Headers[header];
                if (!objectRead || values.Length != 1 || !values[0].Equals("ENABLED", StringComparison.OrdinalIgnoreCase))
                    throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Invalid checksum mode."));
                continue;
            }
            bool create = request.RequestType == S3RequestType.ObjectCreateMultipartUpload;
            bool complete = request.RequestType == S3RequestType.ObjectCompleteMultipartUpload;
            bool knownChecksum = header.Equals("x-amz-checksum-crc32", StringComparison.OrdinalIgnoreCase) ||
                header.Equals("x-amz-checksum-crc32c", StringComparison.OrdinalIgnoreCase) ||
                header.Equals("x-amz-checksum-crc64nvme", StringComparison.OrdinalIgnoreCase) ||
                header.Equals("x-amz-checksum-sha1", StringComparison.OrdinalIgnoreCase) ||
                header.Equals("x-amz-checksum-sha256", StringComparison.OrdinalIgnoreCase);
            if (SupportsMultipartChecksums &&
                ((create && (header.Equals("x-amz-checksum-algorithm", StringComparison.OrdinalIgnoreCase) || header.Equals("x-amz-checksum-type", StringComparison.OrdinalIgnoreCase))) ||
                 (complete && (knownChecksum || header.Equals("x-amz-checksum-type", StringComparison.OrdinalIgnoreCase)))))
                continue;
            if (header.Equals("x-amz-checksum-type", StringComparison.OrdinalIgnoreCase) ||
                header.Equals("x-amz-checksum-algorithm", StringComparison.OrdinalIgnoreCase) ||
                (!upload && (header.StartsWith("x-amz-checksum-", StringComparison.OrdinalIgnoreCase) ||
                             header.Equals("x-amz-sdk-checksum-algorithm", StringComparison.OrdinalIgnoreCase))))
                throw new S3Exception(new Error(ErrorCode.NotImplemented, "Checksum operations are not supported for this request."));
        }
    }

    private static void RejectUnsupportedEncryptionHeaders(S3Request request)
    {
        const string encryptionHeader = "x-amz-server-side-encryption";
        const string copySourceEncryptionHeader = "x-amz-copy-source-server-side-encryption";
        foreach (string header in request.Headers.Keys)
        {
            if (header.Equals(encryptionHeader, StringComparison.OrdinalIgnoreCase) ||
                header.StartsWith(encryptionHeader + "-", StringComparison.OrdinalIgnoreCase) ||
                header.Equals(copySourceEncryptionHeader, StringComparison.OrdinalIgnoreCase) ||
                header.StartsWith(copySourceEncryptionHeader + "-", StringComparison.OrdinalIgnoreCase))
            {
                throw new S3Exception(new Error(ErrorCode.NotImplemented,
                    "Server-side encryption request headers are not supported."));
            }
        }
    }

    private void RejectUnsupportedObjectLockRequest(S3Request request)
    {
        if (request.QuerystringExists("object-lock") &&
            request.RequestType != S3RequestType.BucketReadObjectLock &&
            request.RequestType != S3RequestType.BucketWriteObjectLock)
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "Bucket Object Lock configuration is not supported."));

        foreach (string header in request.Headers.Keys)
        {
            bool isLockHeader = header.Equals("x-amz-object-lock-mode", StringComparison.OrdinalIgnoreCase) ||
                header.Equals("x-amz-object-lock-retain-until-date", StringComparison.OrdinalIgnoreCase) ||
                header.Equals("x-amz-object-lock-legal-hold", StringComparison.OrdinalIgnoreCase);
            if (isLockHeader && _Backend.ObjectLock != null &&
                (request.RequestType == S3RequestType.ObjectWrite || request.RequestType == S3RequestType.ObjectCopy ||
                 request.RequestType == S3RequestType.ObjectCreateMultipartUpload))
                continue;
            if (header.Equals("x-amz-bucket-object-lock-enabled", StringComparison.OrdinalIgnoreCase) &&
                request.RequestType == S3RequestType.BucketWrite && _Backend.ObjectLock != null)
                continue;
            if (header.StartsWith("x-amz-object-lock-", StringComparison.OrdinalIgnoreCase) ||
                header.Equals("x-amz-bucket-object-lock-enabled", StringComparison.OrdinalIgnoreCase) ||
                header.Equals("x-amz-bypass-governance-retention", StringComparison.OrdinalIgnoreCase))
                throw new S3Exception(new Error(ErrorCode.NotImplemented, "Object Lock request headers are not supported."));
        }
    }

    private static void ValidateLocationConstraint(string? location)
    {
        if (location == null || location == "EU")
            return;
        // S3 rejects an explicit us-east-1 constraint as well as malformed region names.
        bool valid = location.Length > 0 && location.Length <= 64 && location != "us-east-1";
        foreach (char c in location)
            valid &= (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-';
        if (!valid)
            throw new S3Exception(new Error(ErrorCode.InvalidLocationConstraint));
    }

    private async Task EvaluateWritePreconditionsAsync(S3Request req, CancellationToken cancellationToken)
    {
        var existingMeta = await RequireStorageService(_Backend.GetObjectMetadataService, nameof(IS3StorageBackend.GetObjectMetadataService)).GetObjectMetadataAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false);
        if (existingMeta != null)
            EvaluateConditionalHeaders(req, existingMeta.ETag, existingMeta.LastModified, out _);
        else if (req.IfMatch != null && req.IfMatch.Count > 0)
            throw new S3Exception(new Error(ErrorCode.PreconditionFailed));
    }

    /// <summary>
    /// Evaluates standard HTTP conditional headers (If-Match, If-Unmodified-Since, If-None-Match, If-Modified-Since)
    /// following RFC 9110 §13.2.2 precedence rules.
    /// </summary>
    internal static void EvaluateConditionalHeaders(S3Request req, string? etag, DateTime lastModified, out bool notModified) =>
        ConditionalHeaderEvaluator.EvaluateConditionalHeaders(req, etag, lastModified, out notModified);

    /// <summary>
    /// Evaluates S3 copy-source conditional headers (x-amz-copy-source-if-*) following RFC 9110 precedence rules.
    /// </summary>
    internal static void EvaluateCopySourceConditionalHeaders(S3Request req, string? etag, DateTime lastModified) =>
        ConditionalHeaderEvaluator.EvaluateCopySourceConditionalHeaders(req, etag, lastModified);

    private static (LegalHold? Hold, Retention? Retention) ParseObjectLockHeaders(S3Request request)
    {
        string? status = request.RetrieveHeaderValue("x-amz-object-lock-legal-hold");
        string? mode = request.RetrieveHeaderValue("x-amz-object-lock-mode");
        string? until = request.RetrieveHeaderValue("x-amz-object-lock-retain-until-date");
        if (request.HeaderExists("x-amz-object-lock-legal-hold") && status != "ON" && status != "OFF")
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Invalid legal hold status."));
        LegalHold? hold = status == null ? null : new LegalHold(status);
        Retention? retention = null;
        if (request.HeaderExists("x-amz-object-lock-mode") || request.HeaderExists("x-amz-object-lock-retain-until-date"))
        {
            RetentionModeEnum retentionMode = mode switch
            {
                "GOVERNANCE" => RetentionModeEnum.Governance,
                "COMPLIANCE" => RetentionModeEnum.Compliance,
                _ => RetentionModeEnum.None
            };
            if (retentionMode == RetentionModeEnum.None || !DateTimeOffset.TryParse(
                until, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
                throw new S3Exception(new Error(ErrorCode.InvalidArgument, "A retention mode and retain-until date are required."));
            retention = new Retention(retentionMode, date.UtcDateTime);
        }
        return (hold, retention);
    }
}
