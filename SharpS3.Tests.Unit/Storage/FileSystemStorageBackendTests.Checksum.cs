namespace SharpS3.Tests.Unit;

using System.Text;
using SharpS3.Dispatch;
using SharpS3.Models;
using SharpS3.Storage;
using SharpS3.Storage.FileStorage;

public partial class FileSystemStorageBackendTests
{
    [TestMethod]
    public async Task PutChecksum_SurvivesRestartAndCopy()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        byte[] body = Encoding.ASCII.GetBytes("123456789");
        var dispatcher = new S3RequestDispatcher(_backend, TestSharpS3Settings.Unsigned());
        var request = new S3Request("PUT", "/checksum-bucket/object", new Dictionary<string, string>(), new Dictionary<string, string[]>
        {
            ["content-length"] = new[] { body.Length.ToString() },
            ["x-amz-checksum-crc32"] = new[] { "y/Q5Jg==" }
        }, new MemoryStream(body));
        using var put = await dispatcher.DispatchAsync(request);
        var restarted = new FileSystemStorageBackend(_tempDir, _uploadsDir);
        await restarted.CopyObjectService!.CopyObjectAsync("checksum-bucket", "object", "checksum-bucket", "copy");
        var restartedDispatcher = new S3RequestDispatcher(restarted, TestSharpS3Settings.Unsigned());
        foreach (string key in new[] { "object", "copy" })
        {
            foreach (string method in new[] { "HEAD", "GET" })
            {
                var readRequest = new S3Request(method, "/checksum-bucket/" + key, new Dictionary<string, string>(), new Dictionary<string, string[]>
                {
                    ["x-amz-checksum-mode"] = new[] { "ENABLED" }
                }, Stream.Null);
                using var response = await restartedDispatcher.DispatchAsync(readRequest);
                response.Headers["x-amz-checksum-crc32"].Should().Be("y/Q5Jg==");
            }
        }
    }

    [TestMethod]
    public async Task CopyRejectsUnsupportedSourceVersion()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("version-bucket", null);
        await _backend.PutObjectService!.PutObjectAsync("version-bucket", "source", Stream.Null, 0, null);
        Func<Task> copy = () => _backend.CopyObjectService!.CopyObjectAsync("version-bucket", "source", "version-bucket", "destination", sourceVersionId: "other");
        (await copy.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NoSuchVersion);
        (await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("version-bucket", "destination")).Should().BeNull();
    }

    [TestMethod]
    public async Task ChecksumMismatch_PreservesExistingDiskObject()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        byte[] original = Encoding.UTF8.GetBytes("original");
        await _backend.PutObjectService!.PutObjectAsync("checksum-bucket", "object", new MemoryStream(original), original.Length, null);
        var dispatcher = new S3RequestDispatcher(_backend, TestSharpS3Settings.Unsigned());
        byte[] replacement = Encoding.UTF8.GetBytes("replacement");
        var request = new S3Request("PUT", "/checksum-bucket/object",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["content-length"] = new[] { replacement.Length.ToString() },
                ["x-amz-checksum-sha256"] = new[] { Convert.ToBase64String(new byte[32]) }
            },
            new MemoryStream(replacement));
        var act = () => dispatcher.DispatchAsync(request);
        (await act.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.BadDigest);

        using var payload = await _backend.GetObjectService!.GetObjectAsync("checksum-bucket", "object");
        using var result = new MemoryStream();
        await payload.Stream.CopyToAsync(result);
        result.ToArray().Should().Equal(original);
    }

    [TestMethod]
    public async Task MultipartReplacementAndCompletion_AreCoordinatedAcrossInstances()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        byte[] oldData = Encoding.ASCII.GetBytes("old");
        byte[] newData = Encoding.ASCII.GetBytes("new");
        var upload = await _backend.MultipartChecksums.CreateChecksumMultipartUploadAsync("checksum-bucket", "object",
            new MultipartChecksumOptions("CRC32", "FULL_OBJECT"), null, null);
        Part original = await _backend.MultipartChecksums.UploadChecksumPartAsync("checksum-bucket", "object", upload.UploadId, 1,
            new MemoryStream(oldData), oldData.Length, null);
        var other = new FileSystemStorageBackend(_tempDir, _uploadsDir);
        using var blocked = new BlockedReadStream(newData);
        Task<Part> replacement = other.MultipartChecksums.UploadChecksumPartAsync("checksum-bucket", "object", upload.UploadId, 1,
            blocked, newData.Length, null);
        await blocked.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task<CompleteMultipartUploadResult> completion = _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("checksum-bucket", "object",
            upload.UploadId, new CompleteMultipartUpload(new() { original }));
        try { completion.IsCompleted.Should().BeFalse(); }
        finally { blocked.Release.TrySetResult(); }
        Part updated = await replacement;
        var completeOld = () => completion;
        (await completeOld.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.InvalidPart);
        (await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", "object")).Should().BeNull();
        await _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("checksum-bucket", "object", upload.UploadId,
            new CompleteMultipartUpload(new() { updated }));
        var metadata = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", "object");
        metadata!.Checksum!.Value.Should().Be(MultipartChecksumService.Calculate("CRC32", newData));
    }

    [TestMethod]
    public async Task MultipartCompletion_RejectsCorruptStoredPart()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        var upload = await _backend.MultipartChecksums.CreateChecksumMultipartUploadAsync("checksum-bucket", "object",
            new MultipartChecksumOptions("CRC32", "FULL_OBJECT"), null, null);
        var part = await _backend.MultipartChecksums.UploadChecksumPartAsync("checksum-bucket", "object", upload.UploadId, 1,
            new MemoryStream(new byte[] { 1 }), 1, null);
        string chunk = Directory.GetFiles(Path.Combine(_uploadsDir, upload.UploadId), "*.chunk").Single();
        File.WriteAllBytes(chunk, new byte[] { 2 });
        var complete = () => _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("checksum-bucket", "object", upload.UploadId,
            new CompleteMultipartUpload(new() { part }));
        (await complete.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.BadDigest);
        (await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", "object")).Should().BeNull();
    }

    private sealed class BlockedReadStream : MemoryStream
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal BlockedReadStream(byte[] data) : base(data) { }
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, offset, count, cancellationToken);
        }
    }
}
