namespace SharpS3.Storage.MemoryStorage;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using SharpS3.Models;

internal class StoredPart
{
    /// <summary>
    /// Gets or sets the part number.
    /// </summary>
    public int PartNumber { get; set; }

    /// <summary>
    /// Gets or sets the binary payload of the part.
    /// </summary>
    public byte[] Data { get; set; } = Array.Empty<byte>();

    /// <summary>
    /// Gets or sets the entity tag (ETag) of the part.
    /// </summary>
    public string ETag { get; set; } = "\"\"";

    public ObjectChecksum? Checksum { get; set; }

    /// <summary>
    /// Gets or sets the timestamp when the part was uploaded.
    /// </summary>
    public DateTime LastModified { get; set; } = DateTime.UtcNow;
}

