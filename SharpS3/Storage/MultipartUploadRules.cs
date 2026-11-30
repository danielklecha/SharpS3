namespace SharpS3.Storage;

using System;
using SharpS3.Exceptions;
using SharpS3.Models;

/// <summary>
/// Shared S3 multipart upload validation rules.
/// </summary>
internal static class MultipartUploadRules
{
    internal const long MinimumNonFinalPartSize = 5L * 1024 * 1024;

    internal static void ValidatePartNumber(int partNumber)
    {
        if (partNumber < 1 || partNumber > 10000)
            throw new S3Exception(new Error(
                ErrorCode.InvalidArgument,
                "Part number must be an integer between 1 and 10000."));
    }

    internal static void ValidateAscendingPartNumber(int partNumber, int previousPartNumber)
    {
        ValidatePartNumber(partNumber);
        if (partNumber <= previousPartNumber)
            throw new S3Exception(new Error(ErrorCode.InvalidPartOrder, "Parts must be in ascending order."));
    }

    internal static void ValidatePartETag(bool enabled, string recordedETag, string? requestedETag)
    {
        if (!enabled)
            return;
        if (string.IsNullOrEmpty(requestedETag) ||
            !string.Equals(
                recordedETag.Trim('"'),
                requestedETag!.Trim('"'),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new S3Exception(new Error(ErrorCode.InvalidPart, "Part ETag does not match."));
        }
    }

    internal static void ValidateNonFinalPartSize(long size, int index, int count)
    {
        if (index < count - 1 && size < MinimumNonFinalPartSize)
            throw new S3Exception(new Error(
                ErrorCode.EntityTooSmall,
                "All parts except the final part must be at least 5 MiB."));
    }
}
