namespace SharpS3.Models;

using System.Runtime.Serialization;

/// <summary>
/// S3 signature version.
/// </summary>
public enum S3SignatureVersion
{
    /// <summary>
    /// Unknown.
    /// </summary>
    [EnumMember(Value = "Unknown")]
    Unknown,
    /// <summary>
    /// Version4 (AWS Signature Version 4).
    /// </summary>
    [EnumMember(Value = "Version4")]
    Version4
}
