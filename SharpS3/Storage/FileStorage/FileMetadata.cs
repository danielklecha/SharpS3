namespace SharpS3.Storage.FileStorage;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Serialization;

/// <summary>
/// Represents metadata persisted alongside a stored file object.
/// </summary>
[XmlRoot(ElementName = "FileMetadata")]
public class FileMetadata
{
    /// <summary>
    /// Gets or sets the MIME type of the stored file.
    /// </summary>
    [XmlElement(ElementName = "ContentType")]
    public string ContentType { get; set; } = Constants.ContentTypeOctetStream;

    /// <summary>
    /// Gets or sets the entity tag (ETag) of the stored file.
    /// </summary>
    [XmlElement(ElementName = "ETag")]
    public string ETag { get; set; } = "\"\"";

    /// <summary>Verified checksum stored with the object.</summary>
    [XmlElement(ElementName = "Checksum")]
    public ObjectChecksum? Checksum { get; set; }

    /// <summary>
    /// Gets or sets the timestamp when the file was last modified.
    /// </summary>
    [XmlElement(ElementName = "LastModified")]
    public DateTime LastModified { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Gets or sets the user metadata dictionary associated with the object.
    /// </summary>
    [XmlIgnore]
    public Dictionary<string, string> UserMetadata { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets or sets the array of metadata entries used for XML serialization.
    /// </summary>
    [XmlArray(ElementName = "UserMetadata")]
    [XmlArrayItem(ElementName = "Entry")]
    public MetadataEntry[] UserMetadataEntries
    {
        get => UserMetadata?.Select(kv => new MetadataEntry { Key = kv.Key, Value = kv.Value }).ToArray() ?? Array.Empty<MetadataEntry>();
        set
        {
            UserMetadata ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            UserMetadata.Clear();
            if (value != null)
            {
                foreach (var entry in value)
                {
                    if (entry.Key != null)
                        UserMetadata[entry.Key] = entry.Value ?? string.Empty;
                }
            }
        }
    }

    /// <summary>
    /// Gets or sets the object tagging set.
    /// </summary>
    [XmlElement(ElementName = "Tagging")]
    public Tagging? Tags { get; set; }

    /// <summary>
    /// Gets or sets the object legal hold status.
    /// </summary>
    [XmlElement(ElementName = "LegalHold")]
    public LegalHold? LegalHold { get; set; }

    /// <summary>
    /// Gets or sets the object retention configuration.
    /// </summary>
    [XmlElement(ElementName = "Retention")]
    public Retention? Retention { get; set; }

    /// <summary>
    /// Gets or sets the access control policy for the file.
    /// </summary>
    [XmlElement(ElementName = "AccessControlPolicy")]
    public AccessControlPolicy? Acl { get; set; }
}
