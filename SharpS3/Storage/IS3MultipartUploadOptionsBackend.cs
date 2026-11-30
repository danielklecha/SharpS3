namespace SharpS3.Storage;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Models;

/// <summary>
/// Object attributes captured when a multipart upload is created and applied to the object when it completes.
/// </summary>
public sealed class MultipartUploadOptions
{
    /// <summary>Content type of the completed object, or null for the default.</summary>
    public string? ContentType { get; set; }

    /// <summary>
    /// User metadata and system metadata (see <see cref="S3SystemMetadata"/>) stored with the completed object.
    /// </summary>
    public Dictionary<string, string>? Metadata { get; set; }

    /// <summary>Checksum configuration, or null when the upload is not checksummed.</summary>
    public MultipartChecksumOptions? Checksum { get; set; }

    /// <summary>Object Lock legal hold to apply, or null.</summary>
    public LegalHold? LegalHold { get; set; }

    /// <summary>Object Lock retention to apply, or null.</summary>
    public Retention? Retention { get; set; }

    /// <summary>Access control policy for the completed object, or null for the backend default.</summary>
    public AccessControlPolicy? Acl { get; set; }

    /// <summary>Tags for the completed object, or null.</summary>
    public Tagging? Tagging { get; set; }
}

/// <summary>
/// Optional capability that creates multipart uploads with object attributes (content type, metadata, ACL, tags,
/// checksum and Object Lock settings) persisted until completion. Backends without it complete uploads with
/// default attributes.
/// </summary>
public interface IS3MultipartUploadOptionsBackend
{
    /// <summary>Creates a multipart upload whose completed object receives the supplied attributes.</summary>
    Task<InitiateMultipartUploadResult> CreateMultipartUploadAsync(string bucket, string key,
        MultipartUploadOptions options, CancellationToken cancellationToken = default);
}
