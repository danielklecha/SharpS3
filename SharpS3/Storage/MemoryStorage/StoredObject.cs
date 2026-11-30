namespace SharpS3.Storage.MemoryStorage;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using SharpS3.Models;

internal class StoredObject
{
    public object SyncRoot { get; } = new();

    /// <summary>
    /// Gets or sets all versions of the object, ordered by LastModified (newest first).
    /// </summary>
    public List<ObjectVersionEntry> Versions { get; set; } = new();

    /// <summary>
    /// Gets or sets the object tagging set.
    /// </summary>
    public Tagging? Tags { get; set; }

    /// <summary>
    /// Gets or sets the access control policy for the stored object.
    /// </summary>
    public AccessControlPolicy? Acl { get; set; }
}

