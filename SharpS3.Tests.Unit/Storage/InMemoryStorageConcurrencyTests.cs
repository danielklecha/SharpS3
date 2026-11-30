namespace SharpS3.Tests.Unit;

using System.IO;
using System.Linq;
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
}
