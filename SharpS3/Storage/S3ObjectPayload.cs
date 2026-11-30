namespace SharpS3.Storage;

using System;
using System.Collections.Generic;
using System.IO;
using SharpS3.Models;

/// <summary>
/// Represents an object retrieved from an S3 storage backend, including its data stream and headers.
/// </summary>
/// <remarks>
/// <para><strong>Stream ownership transfer:</strong> when <see cref="Stream"/> is assigned to
/// <see cref="SharpS3.Protocol.S3ServerResponse.BodyStream"/> (as done by
/// <see cref="SharpS3.Dispatch.S3RequestDispatcher"/> for
/// <see cref="SharpS3.Models.S3RequestType.ObjectRead"/> and
/// <see cref="SharpS3.Models.S3RequestType.ObjectReadRange"/>), ownership of the underlying stream transfers
/// to the response. Do <strong>not</strong> dispose the <see cref="S3ObjectPayload"/> separately in that case;
/// disposing the <see cref="SharpS3.Protocol.S3ServerResponse"/> closes the stream, which for file-backed
/// backends (e.g. <see cref="SharpS3.Storage.FileStorage.FileSystemStorageBackend"/>) releases the <see cref="System.IO.FileStream"/>.
/// Failing to dispose the response leaks file handles.</para>
/// </remarks>
public class S3ObjectPayload : IDisposable
{
    /// <summary>
    /// Content data stream.
    /// </summary>
    public Stream Stream { get; set; } = Stream.Null;

    /// <summary>
    /// Content length in bytes.
    /// </summary>
    public long ContentLength { get; set; }

    /// <summary>
    /// MIME content type.
    /// </summary>
    public string? ContentType { get; set; } = Constants.ContentTypeOctetStream;

    /// <summary>
    /// Entity tag (ETag).
    /// </summary>
    public string? ETag { get; set; }

    /// <summary>Verified checksum stored with this object version.</summary>
    public ObjectChecksum? Checksum { get; set; }

    /// <summary>
    /// Last modified timestamp in UTC.
    /// </summary>
    public DateTime LastModified { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Total size of the underlying object (relevant for HTTP 206 Partial Content range responses).
    /// </summary>
    public long? TotalSize { get; set; }

    /// <summary>
    /// Range start byte offset, if a range was requested.
    /// </summary>
    public long? RangeStart { get; set; }

    /// <summary>
    /// Range end byte offset, if a range was requested.
    /// </summary>
    public long? RangeEnd { get; set; }

    /// <summary>
    /// User metadata and custom headers.
    /// </summary>
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Server-side encryption algorithm used (x-amz-server-side-encryption).
    /// </summary>
    public string? ServerSideEncryption { get; set; }

    /// <summary>
    /// Server-side encryption customer algorithm (x-amz-server-side-encryption-customer-algorithm).
    /// </summary>
    public string? ServerSideEncryptionCustomerAlgorithm { get; set; }

    /// <summary>
    /// Server-side encryption KMS key ID (x-amz-server-side-encryption-aws-kms-key-id).
    /// </summary>
    public string? ServerSideEncryptionAwsKmsKeyId { get; set; }

    /// <summary>
    /// Disposes <see cref="Stream"/> if not <see cref="Stream.Null"/>.
    /// </summary>
    /// <remarks>
    /// Only call this directly when the payload's stream has <strong>not</strong> been transferred to an
    /// <see cref="SharpS3.Protocol.S3ServerResponse"/> via <see cref="SharpS3.Protocol.S3ServerResponse.BodyStream"/>.
    /// If the stream was assigned to a response, dispose the response instead (it will close this stream).
    /// Disposing both would attempt to close an already-disposed stream.
    /// </remarks>
    public void Dispose()
    {
        if (Stream != Stream.Null)
        {
            Stream.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}

