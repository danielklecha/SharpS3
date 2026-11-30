namespace SharpS3.Tests.Unit.Storage;

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Dispatch;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.MemoryStorage;

[TestClass]
public sealed class VersionedPartCopyHardeningTests
{
    [TestMethod]
    public async Task UploadPartCopy_UsesRequestedSourceVersion()
    {
        var (backend, first, _) = await CreateSourceVersionsAsync();
        const string bucket = "part-copy-bucket";
        const string key = "plain-target";
        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, key);

        CopyPartResult copied = await backend.UploadPartCopyService!.UploadPartCopyAsync(
            bucket, "source", bucket, key, upload.UploadId, 1, sourceVersionId: first.VersionId);

        (await CompleteAndReadAsync(backend, bucket, key, upload.UploadId, copied.ETag)).Should().Be("old-data");
    }

    [TestMethod]
    public async Task Dispatcher_ForwardsSourceVersionToChecksumPartCopy()
    {
        var (backend, first, _) = await CreateSourceVersionsAsync();
        const string bucket = "part-copy-bucket";
        const string key = "checksum-target";
        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, key);
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var request = new S3Request(
            "PUT",
            $"/{bucket}/{key}",
            new Dictionary<string, string> { ["partNumber"] = "1", ["uploadId"] = upload.UploadId },
            new Dictionary<string, string[]>
            {
                ["x-amz-copy-source"] = new[] { $"/{bucket}/source?versionId={first.VersionId}" }
            },
            Stream.Null,
            dispatcher.Settings);

        using S3ServerResponse response = await dispatcher.DispatchAsync(request);
        response.StatusCode.Should().Be(200);
        ListPartsResult parts = await backend.ListPartsService!.ListPartsAsync(bucket, key, upload.UploadId);
        string etag = parts.Parts.Single().ETag;
        (await CompleteAndReadAsync(backend, bucket, key, upload.UploadId, etag)).Should().Be("old-data");
    }

    private static async Task<(InMemoryStorageBackend Backend, (string ETag, string VersionId) First, (string ETag, string VersionId) Second)>
        CreateSourceVersionsAsync()
    {
        const string bucket = "part-copy-bucket";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(
            bucket, new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        var first = await PutAsync(backend, bucket, "old-data");
        var second = await PutAsync(backend, bucket, "new-data");
        return (backend, first, second);
    }

    private static Task<(string ETag, string VersionId)> PutAsync(
        InMemoryStorageBackend backend, string bucket, string content)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        return backend.ObjectLock.PutLockedObjectAsync(
            bucket, "source", new MemoryStream(bytes), bytes.Length, "text/plain", null, null, null);
    }

    private static async Task<string> CompleteAndReadAsync(
        InMemoryStorageBackend backend, string bucket, string key, string uploadId, string etag)
    {
        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            bucket, key, uploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = etag } }
            });
        using S3ObjectPayload result = await backend.GetObjectService!.GetObjectAsync(bucket, key);
        return await new StreamReader(result.Stream).ReadToEndAsync();
    }
}
