namespace SharpS3.Models;

/// <summary>A verified full-object upload checksum.</summary>
public class ObjectChecksum
{
    /// <summary>Checksum algorithm, such as CRC32 or SHA256.</summary>
    public string Algorithm { get; set; } = string.Empty;

    /// <summary>Base64-encoded checksum value.</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>Checksum type, FULL_OBJECT or COMPOSITE, when specified.</summary>
    public string? Type { get; set; }
}
