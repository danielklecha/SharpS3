namespace SharpS3.Storage.MemoryStorage;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using SharpS3.Models;

internal class ObjectVersionEntry
{
    /// <summary>
    /// Gets or sets the version identifier.
    /// </summary>
    public string VersionId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether this is a delete marker.
    /// </summary>
    public bool IsDeleteMarker { get; set; } = false;

    /// <summary>
    /// Gets or sets the binary payload of the stored object (null for delete markers).
    /// </summary>
    public byte[]? Data { get; set; }

    /// <summary>
    /// Gets or sets the entity tag (ETag) of the stored object.
    /// </summary>
    public string ETag { get; set; } = "\"\"";

    public ObjectChecksum? Checksum { get; set; }

    /// <summary>
    /// Gets or sets the timestamp when the object was last modified.
    /// </summary>
    public DateTime LastModified { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Gets or sets the MIME content type of the stored object.
    /// </summary>
    public string ContentType { get; set; } = Constants.ContentTypeOctetStream;

    /// <summary>
    /// Gets or sets the user-defined metadata dictionary.
    /// </summary>
    public Dictionary<string, string>? Metadata { get; set; }

    /// <summary>
    /// Gets or sets the object tagging set.
    /// </summary>
    public Tagging? Tags { get; set; }

    /// <summary>
    /// Gets or sets the object legal hold status.
    /// </summary>
    public LegalHold? LegalHold { get; set; }

    /// <summary>
    /// Gets or sets the object retention configuration.
    /// </summary>
    public Retention? Retention { get; set; }

    /// <summary>
    /// Gets or sets the access control policy for the stored object.
    /// </summary>
    public AccessControlPolicy? Acl { get; set; }

    /// <summary>
    /// Gets or sets the server-side encryption algorithm.
    /// </summary>
    public string? ServerSideEncryption { get; set; }

    /// <summary>
    /// Gets or sets the server-side encryption customer algorithm.
    /// </summary>
    public string? ServerSideEncryptionCustomerAlgorithm { get; set; }

    /// <summary>
    /// Gets or sets the server-side encryption KMS key ID.
    /// </summary>
    public string? ServerSideEncryptionAwsKmsKeyId { get; set; }
}

