namespace SharpS3.Storage;

using SharpS3.Exceptions;
using SharpS3.Models;

internal static class ListingEnumerationLimit
{
    internal static void ThrowIfExceeded(long entryCount, long maxEntries)
    {
        if (maxEntries > 0 && entryCount > maxEntries)
            throw new S3Exception(new Error(ErrorCode.SlowDown, "The listing exceeded the configured enumeration limit."));
    }
}
