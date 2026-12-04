namespace SharpS3.Storage;

using System;
using System.Collections.Generic;
using System.Globalization;
using SharpS3.Models;

/// <summary>Shared validation and aggregation rules for multipart checksums.</summary>
public static class MultipartChecksumService
{
    /// <summary>Calculates a checksum over a byte array.</summary>
    public static string Calculate(string algorithm, byte[] data)
    {
        using var calculator = new ChecksumCalculator(algorithm);
        calculator.Append(data, 0, data.Length);
        return calculator.GetBase64();
    }

    /// <summary>Validates an optional supplied part checksum against the stored part checksum.</summary>
    public static void ValidatePart(MultipartChecksumOptions? options, Part requested, ObjectChecksum? stored)
    {
        var values = new[]
        {
            ("CRC32", requested.ChecksumCRC32), ("CRC32C", requested.ChecksumCRC32C),
            ("CRC64NVME", requested.ChecksumCRC64NVME), ("SHA1", requested.ChecksumSHA1),
            ("SHA256", requested.ChecksumSHA256)
        };
        int count = values.Count(value => !string.IsNullOrEmpty(value.Item2));
        if (count > 1)
            throw new S3Exception(new Error(ErrorCode.InvalidPart, "Only one part checksum may be supplied."));
        foreach (var (algorithm, value) in values)
        {
            if (string.IsNullOrEmpty(value)) continue;
            if (options == null || stored == null)
                throw new S3Exception(new Error(ErrorCode.NotImplemented, "Multipart checksums were not configured for this upload."));
            if (algorithm != options.Algorithm || !string.Equals(value, stored.Value, StringComparison.Ordinal))
                throw new S3Exception(new Error(ErrorCode.InvalidPart, "Part checksum does not match."));
        }
        if (options != null && (stored == null || stored.Algorithm != options.Algorithm))
            throw new S3Exception(new Error(ErrorCode.InvalidPart, "The part checksum is missing."));
    }

    /// <summary>Calculates the composite checksum over ordered, binary part digests.</summary>
    public static string CalculateComposite(MultipartChecksumOptions options, IReadOnlyList<ObjectChecksum> checksums)
    {
        if (options.Type != "COMPOSITE") throw new ArgumentException("A composite checksum is required.", nameof(options));
        using var calculator = new ChecksumCalculator(options.Algorithm);
        foreach (var checksum in checksums)
        {
            if (checksum.Algorithm != options.Algorithm)
                throw new S3Exception(new Error(ErrorCode.InvalidPart, "The part checksum algorithm does not match."));
            byte[] digest;
            try { digest = Convert.FromBase64String(checksum.Value); }
            catch (FormatException) { throw new S3Exception(new Error(ErrorCode.InvalidPart, "The part checksum is malformed.")); }
            if (digest.Length != calculator.DigestSize)
                throw new S3Exception(new Error(ErrorCode.InvalidPart, "The part checksum is malformed."));
            calculator.Append(digest, 0, digest.Length);
        }
        return calculator.GetBase64() + "-" + checksums.Count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Validates the checksum supplied in a completion request.</summary>
    public static void ValidateCompletion(MultipartChecksumOptions? options, ObjectChecksum? expected, string? type, ObjectChecksum? actual)
    {
        if (options == null)
        {
            if (expected != null || type != null)
                throw new S3Exception(new Error(ErrorCode.NotImplemented, "Multipart checksums were not configured for this upload."));
            return;
        }
        if (type != null && !string.Equals(type, options.Type, StringComparison.OrdinalIgnoreCase))
            throw new S3Exception(new Error(ErrorCode.BadDigest, "The checksum type does not match the upload."));
        if (expected != null && (actual == null ||
            !string.Equals(expected.Algorithm, options.Algorithm, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(expected.Value, actual.Value, StringComparison.Ordinal)))
            throw new S3Exception(new Error(ErrorCode.BadDigest, "The completed object checksum does not match."));
    }

    /// <summary>Sets the checksum field on a part result.</summary>
    public static void SetPartChecksum(Part part, ObjectChecksum? checksum)
    {
        if (checksum == null) return;
        switch (checksum.Algorithm)
        {
            case "CRC32": part.ChecksumCRC32 = checksum.Value; break;
            case "CRC32C": part.ChecksumCRC32C = checksum.Value; break;
            case "CRC64NVME": part.ChecksumCRC64NVME = checksum.Value; break;
            case "SHA1": part.ChecksumSHA1 = checksum.Value; break;
            case "SHA256": part.ChecksumSHA256 = checksum.Value; break;
            default: throw new S3Exception(new Error(ErrorCode.NotImplemented, "The checksum algorithm is not supported."));
        }
    }

    /// <summary>Returns the checksum supplied in a part result, if present.</summary>
    public static ObjectChecksum? GetPartChecksum(Part part)
    {
        if (!string.IsNullOrEmpty(part.ChecksumCRC32)) return new ObjectChecksum { Algorithm = "CRC32", Value = part.ChecksumCRC32 };
        if (!string.IsNullOrEmpty(part.ChecksumCRC32C)) return new ObjectChecksum { Algorithm = "CRC32C", Value = part.ChecksumCRC32C };
        if (!string.IsNullOrEmpty(part.ChecksumCRC64NVME)) return new ObjectChecksum { Algorithm = "CRC64NVME", Value = part.ChecksumCRC64NVME };
        if (!string.IsNullOrEmpty(part.ChecksumSHA1)) return new ObjectChecksum { Algorithm = "SHA1", Value = part.ChecksumSHA1 };
        if (!string.IsNullOrEmpty(part.ChecksumSHA256)) return new ObjectChecksum { Algorithm = "SHA256", Value = part.ChecksumSHA256 };
        return null;
    }

    /// <summary>Sets the checksum configuration on a list-parts result.</summary>
    public static void SetListPartsChecksumOptions(ListPartsResult result, MultipartChecksumOptions? options)
    {
        if (options == null) return;
        result.ChecksumAlgorithm = options.Algorithm switch
        {
            "CRC32" => ChecksumAlgorithmEnum.CRC32,
            "CRC32C" => ChecksumAlgorithmEnum.CRC32C,
            "CRC64NVME" => ChecksumAlgorithmEnum.CRC64NVME,
            "SHA1" => ChecksumAlgorithmEnum.SHA1,
            "SHA256" => ChecksumAlgorithmEnum.SHA256,
            _ => throw new S3Exception(new Error(ErrorCode.NotImplemented, "The checksum algorithm is not supported."))
        };
        result.IncludeChecksumAlgorithm = true;
        result.ChecksumType = options.Type;
    }

    /// <summary>Sets the checksum field on a completed upload result.</summary>
    public static void SetCompletedChecksum(CompleteMultipartUploadResult result, ObjectChecksum? checksum)
    {
        if (checksum == null) return;
        result.ChecksumType = checksum.Type;
        switch (checksum.Algorithm)
        {
            case "CRC32": result.ChecksumCRC32 = checksum.Value; break;
            case "CRC32C": result.ChecksumCRC32C = checksum.Value; break;
            case "CRC64NVME": result.ChecksumCRC64NVME = checksum.Value; break;
            case "SHA1": result.ChecksumSHA1 = checksum.Value; break;
            case "SHA256": result.ChecksumSHA256 = checksum.Value; break;
            default: throw new S3Exception(new Error(ErrorCode.NotImplemented, "The checksum algorithm is not supported."));
        }
    }

    /// <summary>Sets the checksum field on a copied part result.</summary>
    public static void SetCopyPartChecksum(CopyPartResult result, ObjectChecksum? checksum)
    {
        if (checksum == null) return;
        switch (checksum.Algorithm)
        {
            case "CRC32": result.ChecksumCRC32 = checksum.Value; break;
            case "CRC32C": result.ChecksumCRC32C = checksum.Value; break;
            case "CRC64NVME": result.ChecksumCRC64NVME = checksum.Value; break;
            case "SHA1": result.ChecksumSHA1 = checksum.Value; break;
            case "SHA256": result.ChecksumSHA256 = checksum.Value; break;
            default: throw new S3Exception(new Error(ErrorCode.NotImplemented, "The checksum algorithm is not supported."));
        }
    }
}
