namespace SharpS3.Storage;

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Models;

/// <summary>
/// Optional multipart checksum capability. Implementations must atomically associate each checksum
/// with the corresponding part and validate a stable part set before committing the completed object.
/// </summary>
public interface IS3MultipartChecksumBackend
{
    /// <summary>Creates a checksummed upload, including any requested Object Lock settings.</summary>
    Task<InitiateMultipartUploadResult> CreateChecksumMultipartUploadAsync(string bucket, string key,
        MultipartChecksumOptions options, LegalHold? hold, Retention? retention, CancellationToken cancellationToken = default);

    /// <summary>Stores a part and returns its ETag and, when configured, its checksum.</summary>
    Task<Part> UploadChecksumPartAsync(string bucket, string key, string uploadId, int partNumber,
        Stream data, long contentLength, ObjectChecksum? verifiedChecksum, CancellationToken cancellationToken = default);

    /// <summary>Copies a part and returns its ETag and, when configured, its checksum.</summary>
    Task<CopyPartResult> UploadChecksumPartCopyAsync(string srcBucket, string srcKey, string destBucket,
        string destKey, string uploadId, int partNumber, string? sourceVersionId, long? rangeStart, long? rangeEnd,
        CancellationToken cancellationToken = default);

    /// <summary>Validates and completes an upload, preserving its checksum with the completed object.</summary>
    Task<CompleteMultipartUploadResult> CompleteChecksumMultipartUploadAsync(string bucket, string key,
        string uploadId, CompleteMultipartUpload parts, ObjectChecksum? expectedChecksum,
        string? checksumType, long? objectSize, CancellationToken cancellationToken = default);
}
