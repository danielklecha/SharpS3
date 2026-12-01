namespace SharpS3.Tests.Unit;

using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Models;
using SharpS3.Exceptions;
using SharpS3.Storage.MemoryStorage;

[TestClass]
public sealed class InMemoryStorageConcurrencyTests
{
    [TestMethod]
    public async Task CapturedServices_ObserveSharedStateAndUpdatedLimits()
    {
        var backend = new InMemoryStorageBackend();
        var put = backend.PutObjectService!;
        var get = backend.GetObjectService!;
        await backend.CreateBucketService!.CreateBucketAsync("shared-services", null);
        backend.MaxObjectSize = 1;
        var oversized = () => put.PutObjectAsync("shared-services", "key", new MemoryStream(new byte[] { 1, 2 }), 2, null);
        (await oversized.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);

        backend.MaxObjectSize = 2;
        await put.PutObjectAsync("shared-services", "key", new MemoryStream(new byte[] { 1, 2 }), 2, null);
        using var stored = await get.GetObjectAsync("shared-services", "key");
        stored.ContentLength.Should().Be(2);
        var other = new InMemoryStorageBackend();
        (await other.BucketExistsService!.BucketExistsAsync("shared-services")).Should().BeFalse();
    }

    [TestMethod]
    public async Task PutObject_DoesNotSucceedAgainstDeletedAndRecreatedBucket()
    {
        const string bucket = "write-delete-race";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        using var stream = new PausedReadStream();
        Task<string> write = backend.PutObjectService!.PutObjectAsync(bucket, "key", stream, 1, null);
        await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await backend.DeleteBucketService!.DeleteBucketAsync(bucket);
            await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        }
        finally
        {
            stream.Release.TrySetResult(true);
        }
        var finishWrite = () => write;
        (await finishWrite.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "key")).Should().BeNull();
    }

    [TestMethod]
    public async Task ConcurrentWritesToSameVersionedObject_PreserveEveryVersion()
    {
        const string bucket = "concurrent-writes";
        const int writeCount = 64;
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(
            bucket,
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });

        await Task.WhenAll(Enumerable.Range(0, writeCount).Select(async index =>
        {
            byte[] data = Encoding.UTF8.GetBytes(index.ToString());
            await backend.PutObjectService!.PutObjectAsync(
                bucket,
                "shared-key",
                new MemoryStream(data),
                data.Length,
                "text/plain");
        }));

        var versions = await backend.ListObjectVersionsService!.ListObjectVersionsAsync(bucket);
        versions.Versions.Should().HaveCount(writeCount);
        versions.Versions.Count(version => version.IsLatest == true).Should().Be(1);
    }

    [TestMethod]
    public async Task CapacityAccounting_SubtractsReplacedObjectAndPartBytes()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 8 };
        await backend.CreateBucketService!.CreateBucketAsync("replacement-capacity", null);
        byte[] data = new byte[8];
        await backend.PutObjectService!.PutObjectAsync(
            "replacement-capacity", "key", new MemoryStream(data), data.Length, null);
        await backend.PutObjectService.PutObjectAsync(
            "replacement-capacity", "key", new MemoryStream(data), data.Length, null);
        await backend.DeleteObjectService!.DeleteObjectAsync("replacement-capacity", "key");

        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(
            "replacement-capacity", "multipart");
        await backend.UploadPartService!.UploadPartAsync(
            "replacement-capacity", "multipart", upload.UploadId, 1, new MemoryStream(data), data.Length);
        await backend.UploadPartService.UploadPartAsync(
            "replacement-capacity", "multipart", upload.UploadId, 1, new MemoryStream(data), data.Length);
        (await backend.ListPartsService!.ListPartsAsync(
            "replacement-capacity", "multipart", upload.UploadId)).Parts.Should().ContainSingle();
    }

    [TestMethod]
    public async Task ConcurrentWrites_CannotExceedTotalCapacity()
    {
        const int writerCount = 8;
        const int capacity = 4;
        var backend = new InMemoryStorageBackend { MaxTotalBytes = capacity };
        await backend.CreateBucketService!.CreateBucketAsync("concurrent-capacity", null);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var streams = Enumerable.Range(0, writerCount)
            .Select(_ => new CoordinatedReadStream(release.Task))
            .ToArray();
        Task<bool>[] writes = streams.Select(async (stream, index) =>
        {
            try
            {
                await backend.PutObjectService!.PutObjectAsync(
                    "concurrent-capacity", "key-" + index, stream, 1, null);
                return true;
            }
            catch (S3Exception ex) when (ex.Error?.Code == ErrorCode.ServiceUnavailable)
            {
                return false;
            }
        }).ToArray();

        await Task.WhenAll(streams.Select(stream => stream.Entered.Task));
        release.SetResult(true);
        bool[] results = await Task.WhenAll(writes);

        results.Count(succeeded => succeeded).Should().Be(capacity);
        backend.Buckets.Values.SelectMany(bucket => bucket.Values)
            .SelectMany(stored => stored.Versions)
            .Sum(version => version.Data?.LongLength ?? 0)
            .Should().Be(capacity);
    }

    private sealed class CoordinatedReadStream : MemoryStream
    {
        private readonly Task _release;

        internal CoordinatedReadStream(Task release) : base(new byte[] { 1 }) => _release = release;

        internal TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Entered.TrySetResult(true);
            await _release.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, offset, count, cancellationToken);
        }
    }

    private sealed class PausedReadStream : MemoryStream
    {
        public TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public PausedReadStream() : base(new byte[] { 1 }) { }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Entered.TrySetResult(true);
            await Release.Task.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, offset, count, cancellationToken);
        }
    }

    private static long GetStoredBytes(InMemoryStorageBackend backend)
    {
        var context = backend.GetType().GetField("_Context", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(backend)!;
        return (long)context.GetType().GetField("_StoredBytes", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(context)!;
    }

    private static long EnumerateStoredBytes(InMemoryStorageBackend backend)
    {
        long total = 0;
        foreach (var bucket in backend.Buckets.Values)
        {
            foreach (var stored in bucket.Values)
            {
                lock (stored.SyncRoot)
                {
                    foreach (var version in stored.Versions)
                        total += version.Data?.LongLength ?? 0;
                }
            }
        }
        foreach (var upload in backend.Uploads.Values)
        {
            foreach (var part in upload.Parts.Values)
                total += part.Data.LongLength;
        }
        return total;
    }

    [TestMethod]
    public async Task CapacityAccounting_MatchesEnumeration_AfterPutAndReplace()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 100 };
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[10]), 10, null);
        GetStoredBytes(backend).Should().Be(10);
        EnumerateStoredBytes(backend).Should().Be(10);

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[20]), 20, null);
        GetStoredBytes(backend).Should().Be(20);
        EnumerateStoredBytes(backend).Should().Be(20);
    }

    [TestMethod]
    public async Task CapacityAccounting_ReleasesBytes_WhenPutAndCopyShrinkNullVersion()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 100 };
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[20]), 20, null);
        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[5]), 5, null);
        GetStoredBytes(backend).Should().Be(5);
        EnumerateStoredBytes(backend).Should().Be(5);

        await backend.PutObjectService!.PutObjectAsync("bkt", "large", new MemoryStream(new byte[20]), 20, null);
        await backend.CopyObjectService!.CopyObjectAsync("bkt", "k", "bkt", "large");
        GetStoredBytes(backend).Should().Be(10);
        EnumerateStoredBytes(backend).Should().Be(10);
    }

    [TestMethod]
    public async Task CapacityAccounting_MatchesEnumeration_VersionedBucket()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 100 };
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("bkt", new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[10]), 10, null);
        GetStoredBytes(backend).Should().Be(10);
        EnumerateStoredBytes(backend).Should().Be(10);

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[20]), 20, null);
        GetStoredBytes(backend).Should().Be(30);
        EnumerateStoredBytes(backend).Should().Be(30);

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[5]), 5, null);
        GetStoredBytes(backend).Should().Be(35);
        EnumerateStoredBytes(backend).Should().Be(35);
    }

    [TestMethod]
    public async Task CapacityAccounting_MatchesEnumeration_DeleteMarkerReplacesNullVersion()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 100 };
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("bkt", new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[10]), 10, null);
        GetStoredBytes(backend).Should().Be(10);
        EnumerateStoredBytes(backend).Should().Be(10);

        await backend.DeleteObjectService!.DeleteObjectAsync("bkt", "k");
        GetStoredBytes(backend).Should().Be(10);
        EnumerateStoredBytes(backend).Should().Be(10);

        await backend.DeleteObjectService!.DeleteObjectAsync("bkt", "k");
        GetStoredBytes(backend).Should().Be(10);
        EnumerateStoredBytes(backend).Should().Be(10);
    }

    [TestMethod]
    public async Task CapacityAccounting_MatchesEnumeration_ExplicitVersionDelete()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 100 };
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("bkt", new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[10]), 10, null);
        var v1 = (await backend.ListObjectVersionsService!.ListObjectVersionsAsync("bkt")).Versions.First().VersionId;

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[20]), 20, null);
        GetStoredBytes(backend).Should().Be(30);
        EnumerateStoredBytes(backend).Should().Be(30);

        await backend.DeleteObjectService!.DeleteObjectAsync("bkt", "k", v1);
        GetStoredBytes(backend).Should().Be(20);
        EnumerateStoredBytes(backend).Should().Be(20);
    }

    [TestMethod]
    public async Task CapacityAccounting_MatchesEnumeration_CopyObject()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 100 };
        await backend.CreateBucketService!.CreateBucketAsync("srcb", null);
        await backend.CreateBucketService!.CreateBucketAsync("dstb", null);

        await backend.PutObjectService!.PutObjectAsync("srcb", "k", new MemoryStream(new byte[15]), 15, null);
        GetStoredBytes(backend).Should().Be(15);
        EnumerateStoredBytes(backend).Should().Be(15);

        await backend.CopyObjectService!.CopyObjectAsync("srcb", "k", "dstb", "k");
        GetStoredBytes(backend).Should().Be(30);
        EnumerateStoredBytes(backend).Should().Be(30);
    }

    [TestMethod]
    public async Task CapacityAccounting_MatchesEnumeration_MultipartUploadAndCompletion()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 100_000_000 };
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);

        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("bkt", "k");
        int partSize = 6 * 1024 * 1024; // 6 MiB - exceeds 5 MiB minimum for non-final parts
        var part1Data = new byte[partSize];
        var part2Data = new byte[partSize];
        string etag1 = await backend.UploadPartService!.UploadPartAsync("bkt", "k", upload.UploadId, 1, new MemoryStream(part1Data), part1Data.Length);
        GetStoredBytes(backend).Should().Be(partSize);
        EnumerateStoredBytes(backend).Should().Be(partSize);

        string etag2 = await backend.UploadPartService!.UploadPartAsync("bkt", "k", upload.UploadId, 2, new MemoryStream(part2Data), part2Data.Length);
        GetStoredBytes(backend).Should().Be(partSize * 2);
        EnumerateStoredBytes(backend).Should().Be(partSize * 2);

        var part1ReplacedData = new byte[partSize]; // Must be >= 5 MiB since it's not the final part
        string etag1Replaced = await backend.UploadPartService!.UploadPartAsync("bkt", "k", upload.UploadId, 1, new MemoryStream(part1ReplacedData), part1ReplacedData.Length);
        GetStoredBytes(backend).Should().Be(partSize * 2);
        EnumerateStoredBytes(backend).Should().Be(partSize * 2);

        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("bkt", "k", upload.UploadId,
            new CompleteMultipartUpload { Parts = new List<Part> { new() { PartNumber = 1, ETag = etag1Replaced }, new() { PartNumber = 2, ETag = etag2 } } });
        GetStoredBytes(backend).Should().Be(partSize * 2);
        EnumerateStoredBytes(backend).Should().Be(partSize * 2);
    }

    [TestMethod]
    public async Task CapacityAccounting_MatchesEnumeration_MultipartAbort()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 100 };
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);

        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("bkt", "k");
        await backend.UploadPartService!.UploadPartAsync("bkt", "k", upload.UploadId, 1, new MemoryStream(new byte[10]), 10);
        await backend.UploadPartService!.UploadPartAsync("bkt", "k", upload.UploadId, 2, new MemoryStream(new byte[20]), 20);
        GetStoredBytes(backend).Should().Be(30);
        EnumerateStoredBytes(backend).Should().Be(30);

        await backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("bkt", "k", upload.UploadId);
        GetStoredBytes(backend).Should().Be(0);
        EnumerateStoredBytes(backend).Should().Be(0);
    }

    [TestMethod]
    public async Task CapacityAccounting_MatchesEnumeration_MultipartAbortWithUncompletedParts()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 100 };
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);

        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("bkt", "k");
        await backend.UploadPartService!.UploadPartAsync("bkt", "k", upload.UploadId, 1, new MemoryStream(new byte[10]), 10);
        await backend.UploadPartService!.UploadPartAsync("bkt", "k", upload.UploadId, 2, new MemoryStream(new byte[20]), 20);
        await backend.UploadPartService!.UploadPartAsync("bkt", "k", upload.UploadId, 3, new MemoryStream(new byte[30]), 30);
        GetStoredBytes(backend).Should().Be(60);
        EnumerateStoredBytes(backend).Should().Be(60);

        await backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("bkt", "k", upload.UploadId);
        GetStoredBytes(backend).Should().Be(0);
        EnumerateStoredBytes(backend).Should().Be(0);
    }

    [TestMethod]
    public async Task CapacityAccounting_MatchesEnumeration_CompletionWithUnusedParts()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 100_000_000 };
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);

        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("bkt", "k");
        int partSize = 6 * 1024 * 1024; // 6 MiB
        var part1Data = new byte[partSize];
        var part2Data = new byte[partSize];
        var part3Data = new byte[partSize];
        string etag1 = await backend.UploadPartService!.UploadPartAsync("bkt", "k", upload.UploadId, 1, new MemoryStream(part1Data), part1Data.Length);
        string etag2 = await backend.UploadPartService!.UploadPartAsync("bkt", "k", upload.UploadId, 2, new MemoryStream(part2Data), part2Data.Length);
        await backend.UploadPartService!.UploadPartAsync("bkt", "k", upload.UploadId, 3, new MemoryStream(part3Data), part3Data.Length);
        GetStoredBytes(backend).Should().Be(partSize * 3);
        EnumerateStoredBytes(backend).Should().Be(partSize * 3);

        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("bkt", "k", upload.UploadId,
            new CompleteMultipartUpload { Parts = new List<Part> { new() { PartNumber = 1, ETag = etag1 }, new() { PartNumber = 2, ETag = etag2 } } });
        GetStoredBytes(backend).Should().Be(partSize * 2);
        EnumerateStoredBytes(backend).Should().Be(partSize * 2);
    }

    [TestMethod]
    public async Task CapacityAccounting_MatchesEnumeration_SuspendedVersioning()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 100 };
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("bkt", new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("bkt", new VersioningConfiguration { Status = VersioningStatusEnum.Suspended });

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[10]), 10, null);
        GetStoredBytes(backend).Should().Be(10);
        EnumerateStoredBytes(backend).Should().Be(10);

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[20]), 20, null);
        GetStoredBytes(backend).Should().Be(20);
        EnumerateStoredBytes(backend).Should().Be(20);
    }

    [TestMethod]
    public async Task CapacityAccounting_RejectedWriteDoesNotChangeCounter()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 15 };
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[10]), 10, null);
        GetStoredBytes(backend).Should().Be(10);

        var act = () => backend.PutObjectService!.PutObjectAsync("bkt", "k2", new MemoryStream(new byte[10]), 10, null);
        await act.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.ServiceUnavailable);

        GetStoredBytes(backend).Should().Be(10);
        EnumerateStoredBytes(backend).Should().Be(10);
    }

    [TestMethod]
    public async Task CapacityAccounting_CounterPersistsWhenLimitEnabledAfterPopulation()
    {
        var backend = new InMemoryStorageBackend(); // No limit initially
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);

        await backend.PutObjectService!.PutObjectAsync("bkt", "k1", new MemoryStream(new byte[10]), 10, null);
        await backend.PutObjectService!.PutObjectAsync("bkt", "k2", new MemoryStream(new byte[20]), 20, null);
        GetStoredBytes(backend).Should().Be(30);
        EnumerateStoredBytes(backend).Should().Be(30);

        backend.MaxTotalBytes = 25;
        var act = () => backend.PutObjectService!.PutObjectAsync("bkt", "k3", new MemoryStream(new byte[10]), 10, null);
        await act.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.ServiceUnavailable);

        GetStoredBytes(backend).Should().Be(30);
        EnumerateStoredBytes(backend).Should().Be(30);
    }

    [TestMethod]
    public async Task CapacityAccounting_LowerLimitBelowCurrentUsageRejectsWrites()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 100 };
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);
        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[50]), 50, null);

        backend.MaxTotalBytes = 40;
        GetStoredBytes(backend).Should().Be(50);
        EnumerateStoredBytes(backend).Should().Be(50);

        var act = () => backend.PutObjectService!.PutObjectAsync("bkt", "k2", new MemoryStream(new byte[1]), 1, null);
        await act.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.ServiceUnavailable);

        GetStoredBytes(backend).Should().Be(50);
        EnumerateStoredBytes(backend).Should().Be(50);
    }

    [TestMethod]
    public async Task CapacityAccounting_ExactBoundaryWriteSucceeds()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 10 };
        await backend.CreateBucketService!.CreateBucketAsync("bkt", null);

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[10]), 10, null);
        GetStoredBytes(backend).Should().Be(10);
        EnumerateStoredBytes(backend).Should().Be(10);

        await backend.PutObjectService!.PutObjectAsync("bkt", "k", new MemoryStream(new byte[10]), 10, null);
        GetStoredBytes(backend).Should().Be(10);
        EnumerateStoredBytes(backend).Should().Be(10);
    }

    [TestMethod]
    public async Task CapacityAccounting_MatchesEnumeration_PartCopy()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 100 };
        await backend.CreateBucketService!.CreateBucketAsync("srcb", null);
        await backend.CreateBucketService!.CreateBucketAsync("dstb", null);

        await backend.PutObjectService!.PutObjectAsync("srcb", "data", new MemoryStream(new byte[20]), 20, null);
        GetStoredBytes(backend).Should().Be(20);
        EnumerateStoredBytes(backend).Should().Be(20);

        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("dstb", "part");
        await backend.UploadPartCopyService!.UploadPartCopyAsync("srcb", "data", "dstb", "part", upload.UploadId, 1, rangeStart: 0, rangeEnd: 9);
        GetStoredBytes(backend).Should().Be(30);
        EnumerateStoredBytes(backend).Should().Be(30);

        await backend.UploadPartCopyService!.UploadPartCopyAsync("srcb", "data", "dstb", "part", upload.UploadId, 1, rangeStart: 0, rangeEnd: 4);
        GetStoredBytes(backend).Should().Be(25);
        EnumerateStoredBytes(backend).Should().Be(25);
    }

    [TestMethod]
    public async Task CapacityAccounting_ConcurrentWritesMatchEnumeration()
    {
        const int writerCount = 16;
        const int capacity = 16;
        var backend = new InMemoryStorageBackend { MaxTotalBytes = capacity };
        await backend.CreateBucketService!.CreateBucketAsync("concurrent-capacity", null);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var streams = Enumerable.Range(0, writerCount)
            .Select(_ => new CoordinatedReadStream(release.Task))
            .ToArray();
        Task<bool>[] writes = streams.Select(async (stream, index) =>
        {
            try
            {
                await backend.PutObjectService!.PutObjectAsync(
                    "concurrent-capacity", "key-" + index, stream, 1, null);
                return true;
            }
            catch (S3Exception ex) when (ex.Error?.Code == ErrorCode.ServiceUnavailable)
            {
                return false;
            }
        }).ToArray();

        await Task.WhenAll(streams.Select(stream => stream.Entered.Task));
        release.SetResult(true);
        bool[] results = await Task.WhenAll(writes);

        results.Count(succeeded => succeeded).Should().Be(capacity);
        GetStoredBytes(backend).Should().Be(capacity);
        EnumerateStoredBytes(backend).Should().Be(capacity);
    }
}
