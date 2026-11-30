namespace SharpS3.Storage;

using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Models;

/// <summary>
/// Stores an object and an already verified upload checksum in the same provider operation.
/// The caller must verify the checksum against the supplied stream before invoking this interface.
/// </summary>
public interface IS3ChecksumPutBackend
{
    /// <summary>Stores an object and checksum as one provider operation.</summary>
    Task<(string ETag, string? VersionId)> PutObjectWithChecksumAsync(
        string bucket, string key, Stream data, long contentLength, string? contentType,
        Dictionary<string, string>? metadata, ObjectChecksum checksum,
        LegalHold? hold, Retention? retention, CancellationToken cancellationToken = default);
}
