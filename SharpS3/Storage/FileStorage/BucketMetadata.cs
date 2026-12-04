namespace SharpS3.Storage.FileStorage;

using System.Xml.Serialization;

/// <summary>
/// Represents configuration and metadata persisted for an S3 bucket on disk.
/// </summary>
[XmlRoot(ElementName = "BucketMetadata")]
public class BucketMetadata
{
    /// <summary>
    /// Gets or sets the access control policy for the bucket.
    /// </summary>
    [XmlElement(ElementName = "AccessControlPolicy")]
    public AccessControlPolicy? Acl { get; set; }

    /// <summary>
    /// Gets or sets the bucket tagging configuration.
    /// </summary>
    [XmlElement(ElementName = "Tagging")]
    public Tagging? Tags { get; set; }

    /// <summary>
    /// Gets or sets the bucket versioning configuration.
    /// </summary>
    [XmlElement(ElementName = "VersioningConfiguration")]
    public VersioningConfiguration? Versioning { get; set; }

    /// <summary>
    /// Gets or sets the bucket website configuration.
    /// </summary>
    [XmlElement(ElementName = "WebsiteConfiguration")]
    public WebsiteConfiguration? Website { get; set; }

    /// <summary>
    /// Gets or sets the bucket logging status.
    /// </summary>
    [XmlElement(ElementName = "BucketLoggingStatus")]
    public BucketLoggingStatus? Logging { get; set; }

    /// <summary>
    /// Gets or sets the region requested when the bucket was created, or null for the default region.
    /// </summary>
    [XmlElement(ElementName = "LocationConstraint")]
    public string? Location { get; set; }

    /// <summary>
    /// Gets or sets the bucket policy document (JSON).
    /// </summary>
    [XmlElement(ElementName = "Policy")]
    public string? Policy { get; set; }
}
