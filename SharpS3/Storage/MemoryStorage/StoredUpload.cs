namespace SharpS3.Storage.MemoryStorage;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using SharpS3.Models;

internal class StoredUpload
{
    /// <summary>
    /// Gets or sets the multipart upload identifier.
    /// </summary>
    public string UploadId { get; set; } = "";

    /// <summary>
    /// Gets or sets the destination bucket name.
    /// </summary>
    public string Bucket { get; set; } = "";

    /// <summary>
    /// Gets or sets the object key.
    /// </summary>
    public string Key { get; set; } = "";

    /// <summary>
    /// Gets or sets the timestamp when the upload was initiated.
    /// </summary>
    public DateTime Initiated { get; set; } = DateTime.UtcNow;

    public LegalHold? LegalHold { get; set; }

    public Retention? Retention { get; set; }

    public MultipartChecksumOptions? ChecksumOptions { get; set; }
    public string? ContentType { get; set; }
    public Dictionary<string, string>? Metadata { get; set; }
    public AccessControlPolicy? Acl { get; set; }
    public Tagging? Tags { get; set; }

    /// <summary>
    /// Gets the collection of uploaded parts indexed by part number.
    /// </summary>
    public ConcurrentDictionary<int, StoredPart> Parts { get; } = new();

    /// <summary>
    /// Total payload bytes of all parts in this upload.
    /// Maintained alongside part mutations so completion/abort accounting is O(1).
    /// </summary>
    public long StoredBytes;
}

