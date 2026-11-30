namespace SharpS3.Protocol;

using System;
using System.Net;
using System.Text.RegularExpressions;

/// <summary>
/// Validates S3 bucket names according to AWS S3 naming rules (RFC 1123 + S3-specific constraints).
/// </summary>
/// <remarks>
/// Rules per AWS S3 documentation:
/// - 3-63 characters long
/// - Lowercase only (no uppercase)
/// - No underscores
/// - No consecutive periods
/// - Not IP address format
/// - Must start and end with alphanumeric
/// - Can contain hyphens but not at start/end
/// - DNS compatible
/// </remarks>
public static class BucketNameValidator
{
    private static readonly Regex ValidBucketNameRegex = new(
        @"^[a-z0-9]([a-z0-9\-\.]{1,61})?[a-z0-9]$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Validates a bucket name according to S3 naming rules.
    /// </summary>
    /// <param name="bucketName">The bucket name to validate.</param>
    /// <exception cref="S3Exception">Thrown if bucket name is invalid.</exception>
    public static void Validate(string bucketName)
    {
        if (string.IsNullOrWhiteSpace(bucketName))
        {
            throw new S3Exception(new Error(ErrorCode.InvalidBucketName, "Bucket name cannot be empty."));
        }

        if (bucketName.Length < 3 || bucketName.Length > 63)
        {
            throw new S3Exception(new Error(ErrorCode.InvalidBucketName, 
                "Bucket name must be between 3 and 63 characters long."));
        }

        // Check for uppercase
        if (bucketName != bucketName.ToLowerInvariant())
        {
            throw new S3Exception(new Error(ErrorCode.InvalidBucketName, 
                "Bucket name must be lowercase only."));
        }

        // Check for underscores
        if (bucketName.Contains('_'))
        {
            throw new S3Exception(new Error(ErrorCode.InvalidBucketName, 
                "Bucket name cannot contain underscores."));
        }

        // Check for consecutive periods
        if (bucketName.Contains(".."))
        {
            throw new S3Exception(new Error(ErrorCode.InvalidBucketName, 
                "Bucket name cannot contain consecutive periods."));
        }

        // Check IP address format (e.g., 192.168.1.1)
        if (IPAddress.TryParse(bucketName, out _))
        {
            throw new S3Exception(new Error(ErrorCode.InvalidBucketName, 
                "Bucket name cannot be in IP address format."));
        }

        // Regex validation for DNS compatibility
        if (!ValidBucketNameRegex.IsMatch(bucketName))
        {
            throw new S3Exception(new Error(ErrorCode.InvalidBucketName, 
                "Bucket name must start and end with alphanumeric character, and can only contain lowercase letters, numbers, hyphens, and periods."));
        }

        // Additional reserved naming patterns from the S3 general purpose bucket rules.
        if (bucketName.StartsWith("xn--", StringComparison.Ordinal) ||
            bucketName.StartsWith("sthree-", StringComparison.Ordinal) ||
            bucketName.StartsWith("amzn-s3-demo-", StringComparison.Ordinal) ||
            bucketName.EndsWith("-s3alias", StringComparison.Ordinal) ||
            bucketName.EndsWith("--ol-s3", StringComparison.Ordinal) ||
            bucketName.EndsWith(".mrap", StringComparison.Ordinal) ||
            bucketName.EndsWith("--x-s3", StringComparison.Ordinal) ||
            bucketName.EndsWith("--table-s3", StringComparison.Ordinal))
        {
            throw new S3Exception(new Error(ErrorCode.InvalidBucketName, 
                "Bucket name uses a prefix or suffix reserved by Amazon S3."));
        }
    }

    /// <summary>
    /// Checks if a bucket name is valid without throwing.
    /// </summary>
    public static bool IsValid(string bucketName)
    {
        try
        {
            Validate(bucketName);
            return true;
        }
        catch (S3Exception)
        {
            return false;
        }
    }
}