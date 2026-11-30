namespace SharpS3.Storage.FileStorage;

using System.Xml.Serialization;

/// <summary>
/// Represents a key-value pair of user metadata for XML serialization.
/// </summary>
public class MetadataEntry
{
    /// <summary>
    /// Gets or sets the metadata key name.
    /// </summary>
    [XmlAttribute(AttributeName = "Key")]
    public string Key { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the metadata value.
    /// </summary>
    [XmlText]
    public string Value { get; set; } = string.Empty;
}
