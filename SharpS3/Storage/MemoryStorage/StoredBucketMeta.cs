namespace SharpS3.Storage.MemoryStorage;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using SharpS3.Models;

internal class StoredBucketMeta
{
    public object SyncRoot { get; } = new();

    public DateTime CreationDate { get; set; } = DateTime.UtcNow;

    public string? Location { get; set; }

    /// <summary>
    /// Gets or sets the access control policy for the bucket.
    /// </summary>
    public AccessControlPolicy? Acl { get; set; }

    /// <summary>
    /// Gets or sets the bucket tagging configuration.
    /// </summary>
    public Tagging? Tags { get; set; }

    /// <summary>
    /// Gets or sets the bucket versioning configuration.
    /// </summary>
    public VersioningConfiguration? Versioning { get; set; }

    public bool HasBeenVersioned { get; set; }

    public ObjectLockConfiguration? ObjectLock { get; set; }

    /// <summary>
    /// Gets or sets the bucket website configuration.
    /// </summary>
    public WebsiteConfiguration? Website { get; set; }

    /// <summary>
    /// Gets or sets the bucket logging configuration.
    /// </summary>
    public BucketLoggingStatus? Logging { get; set; }

    /// <summary>
    /// Gets or sets the bucket policy document (JSON).
    /// </summary>
    public string? Policy { get; set; }
}

