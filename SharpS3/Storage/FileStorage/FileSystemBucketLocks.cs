namespace SharpS3.Storage.FileStorage;

using System;
using System.Linq;
using System.Threading;

internal static class FileSystemBucketLocks
{
    private static readonly SemaphoreSlim[] Locks = Enumerable.Range(0, 128)
        .Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public static SemaphoreSlim Get(string bucketPath)
    {
        uint hash = (uint)StringComparer.OrdinalIgnoreCase.GetHashCode(bucketPath);
        return Locks[hash % Locks.Length];
    }
}
