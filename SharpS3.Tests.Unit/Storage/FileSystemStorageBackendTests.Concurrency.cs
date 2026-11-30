namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage.FileStorage;

public partial class FileSystemStorageBackendTests
{
    [TestMethod]
    public async Task BucketMetadataServices_ShareStateAndObserveUpdatedOwner()
    {
        const string bucket = "metadata-services";
        await _backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        var other = new FileSystemStorageBackend(_tempDir, _uploadsDir);
        var aclService = _backend.GetBucketAclService!;
        aclService.Should().NotBeSameAs(_backend);
        _backend.GetBucketAclService.Should().BeSameAs(aclService);

        _backend.DefaultOwner = new Owner("updated-owner", "updated");
        (await aclService.GetBucketAclAsync(bucket)).Owner.ID.Should().Be("updated-owner");

        var tags = new Tagging(new TagSet(new List<Tag> { new("key", "value") }));
        var website = new WebsiteConfiguration { IndexDocument = new IndexDocument("index.html") };
        await Task.WhenAll(
            Task.Run(() => _backend.SetBucketTagsService!.SetBucketTagsAsync(bucket, tags)),
            Task.Run(() => other.SetBucketWebsiteService!.SetBucketWebsiteAsync(bucket, website)));

        (await other.GetBucketTagsService!.GetBucketTagsAsync(bucket)).Tags.Tags
            .Should().ContainSingle(tag => tag.Key == "key" && tag.Value == "value");
        (await _backend.GetBucketWebsiteService!.GetBucketWebsiteAsync(bucket))
            .IndexDocument.Suffix.Should().Be("index.html");
    }

    [TestMethod]
    [DataRow("object")]
    [DataRow("nested/object")]
    [DataRow("marker/")]
    public async Task SlowPutObject_DoesNotBlockBucketDeletion_AndCommitFailsCleanly(string key)
    {
        const string bucket = "concurrent-bucket";
        await _backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        var other = new FileSystemStorageBackend(_tempDir, _uploadsDir);
        using var stream = new PausedFileWriteStream();
        Task<string> write = _backend.PutObjectService!.PutObjectAsync(bucket, key, stream, 1, null);
        await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        try
        {
            // The upload is still streaming, so the bucket lock is free and the empty bucket can be deleted.
            await other.DeleteBucketService!.DeleteBucketAsync(bucket).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            stream.Release.TrySetResult(true);
        }

        (await FluentActions.Awaiting(() => write).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);
        Directory.Exists(Path.Combine(_tempDir, bucket)).Should().BeFalse();
        Directory.GetFiles(_uploadsDir, "*.tmp").Should().BeEmpty();
    }

    [TestMethod]
    public async Task CopyAndMultipartCompletion_AreNotBlockedBySlowWriterInSameBucket()
    {
        const string bucket = "writer-coordination";
        await _backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await _backend.PutObjectService!.PutObjectAsync(bucket, "source", new MemoryStream(new byte[] { 1 }), 1, null);
        var upload = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "assembled");
        string etag = await _backend.UploadPartService!.UploadPartAsync(bucket, "assembled", upload.UploadId, 1, new MemoryStream(new byte[] { 2 }), 1);
        var parts = new CompleteMultipartUpload { Parts = new List<Part> { new() { PartNumber = 1, ETag = etag } } };
        var other = new FileSystemStorageBackend(_tempDir, _uploadsDir);
        using var stream = new PausedFileWriteStream();
        Task<string> write = _backend.PutObjectService!.PutObjectAsync(bucket, "pending", stream, 1, null);
        await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        try
        {
            await other.CopyObjectService!.CopyObjectAsync(bucket, "source", bucket, "copy").WaitAsync(TimeSpan.FromSeconds(5));
            await other.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(bucket, "assembled", upload.UploadId, parts)
                .WaitAsync(TimeSpan.FromSeconds(5));
            write.IsCompleted.Should().BeFalse();
        }
        finally
        {
            stream.Release.TrySetResult(true);
        }

        await write.WaitAsync(TimeSpan.FromSeconds(5));
        (await other.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "copy")).Should().NotBeNull();
        (await other.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "assembled")).Should().NotBeNull();
        (await other.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "pending")).Should().NotBeNull();

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await FluentActions.Awaiting(() => other.CopyObjectService!.CopyObjectAsync(bucket, "source", bucket, "copy2", cancellationToken: cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    private sealed class PausedFileWriteStream : MemoryStream
    {
        public TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public PausedFileWriteStream() : base(new byte[] { 1 }) { }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Entered.TrySetResult(true);
            await Release.Task.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, offset, count, cancellationToken);
        }

        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            Entered.TrySetResult(true);
            await Release.Task.WaitAsync(cancellationToken);
            await base.CopyToAsync(destination, bufferSize, cancellationToken);
        }
    }
}
