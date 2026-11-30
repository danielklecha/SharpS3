namespace SharpS3.Storage;

using SharpS3.Exceptions;
using SharpS3.Models;

/// <summary>
/// Shared byte-range validation for storage backends.
/// </summary>
internal static class S3RangeResolver
{
    internal static (long Start, long End, long Length) Resolve(
        long totalSize,
        long? rangeStart,
        long? rangeEnd)
    {
        long start = rangeStart ?? 0;
        long end = rangeEnd ?? (totalSize - 1);
        if (end >= totalSize)
            end = totalSize - 1;
        if (start < 0 || start > end || start >= totalSize)
            throw new S3Exception(new Error(ErrorCode.InvalidRange));

        return (start, end, end - start + 1);
    }
}
