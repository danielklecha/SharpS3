namespace SharpS3.Storage;

using System;
using SharpS3.Models;

/// <summary>Checksum algorithm and type selected when a multipart upload is initiated.</summary>
public sealed class MultipartChecksumOptions
{
    /// <summary>Validates an S3 multipart checksum algorithm and type.</summary>
    public MultipartChecksumOptions(string algorithm, string? type = null)
    {
        if (string.IsNullOrWhiteSpace(algorithm))
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "A checksum algorithm is required."));
        Algorithm = algorithm.ToUpperInvariant();
        using (var calculator = new ChecksumCalculator(Algorithm)) { }
        Type = string.IsNullOrEmpty(type)
            ? (Algorithm == "CRC64NVME" ? "FULL_OBJECT" : "COMPOSITE")
            : type!.ToUpperInvariant();
        bool valid = Type == "FULL_OBJECT"
            ? Algorithm == "CRC32" || Algorithm == "CRC32C" || Algorithm == "CRC64NVME"
            : Type == "COMPOSITE" && Algorithm != "CRC64NVME";
        if (!valid)
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "The checksum algorithm and type combination is not supported."));
    }

    /// <summary>Gets the checksum algorithm.</summary>
    public string Algorithm { get; }

    /// <summary>Gets FULL_OBJECT or COMPOSITE.</summary>
    public string Type { get; }
}
