namespace SharpS3.Tests.Unit.Storage;

using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Dispatch;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.MemoryStorage;

[TestClass]
public sealed class VersionedCopyHardeningTests
{
    [TestMethod]
    public async Task CopyObject_UsesDataAndTagsFromRequestedSourceVersion()
    {
        const string bucket = "version-copy-bucket";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(
            bucket, new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        var first = await PutAsync(backend, bucket, "source", "old-data");
        await backend.SetObjectTagsService!.SetObjectTagsAsync(
            bucket, "source", CreateTags("old-tag"), first.VersionId);
        var second = await PutAsync(backend, bucket, "source", "new-data");
        await backend.SetObjectTagsService.SetObjectTagsAsync(
            bucket, "source", CreateTags("new-tag"), second.VersionId);

        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var request = new S3Request(
            "PUT",
            $"/{bucket}/destination",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-copy-source"] = new[] { $"/{bucket}/source?versionId={first.VersionId}" }
            },
            Stream.Null,
            dispatcher.Settings);
        using S3ServerResponse response = await dispatcher.DispatchAsync(request);
        response.StatusCode.Should().Be(200);

        using S3ObjectPayload copied = await backend.GetObjectService!.GetObjectAsync(bucket, "destination");
        (await new StreamReader(copied.Stream).ReadToEndAsync()).Should().Be("old-data");
        Tagging tags = await backend.GetObjectTagsService!.GetObjectTagsAsync(bucket, "destination");
        tags.Tags.Tags.Should().ContainSingle().Which.Value.Should().Be("old-tag");
    }

    [TestMethod]
    public async Task Client_CopyObjectAsync_WithSourceVersionId_CopiesSpecificVersion()
    {
        const string bucket = "client-copy-version-bucket";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(
            bucket, new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });

        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var settings = new SharpS3ClientOptions
        {
            Endpoint = new Uri("http://localhost:8000"),
            ForcePathStyle = true,
            AccessKey = "test",
            SecretKey = "test"
        };
        var httpClient = new HttpClient(new SharpS3TestHttpHandler(new SharpS3Server(TestSharpS3Settings.Unsigned()), dispatcher));
        using var client = new SharpS3Client(settings, httpClient);

        // Create first version
        await client.PutObjectAsync(bucket, "source", "old-data");
        var versions1 = await client.ListObjectVersionsAsync(bucket, prefix: "source");
        string firstVersionId = versions1.Versions[0].VersionId;

        // Create second version (latest)
        await client.PutObjectAsync(bucket, "source", "new-data");
        var versions2 = await client.ListObjectVersionsAsync(bucket, prefix: "source");
        versions2.Versions.Should().HaveCount(2);
        versions2.Versions[0].VersionId.Should().NotBe(firstVersionId);

        // Copy specific version (first/old)
        var copyResult = await client.CopyObjectAsync(bucket, "source", bucket, "destination", firstVersionId);
        copyResult.ETag.Should().NotBeNull();

        // Verify destination has old data
        using var copied = await client.GetObjectAsync(bucket, "destination");
        (await copied.ReadAsStringAsync()).Should().Be("old-data");
    }

    private static Task<(string ETag, string VersionId)> PutAsync(
        InMemoryStorageBackend backend, string bucket, string key, string content)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        return backend.ObjectLock.PutLockedObjectAsync(
            bucket, key, new MemoryStream(bytes), bytes.Length, "text/plain", null, null, null);
    }

    private static Tagging CreateTags(string value) =>
        new(new TagSet(new List<Tag> { new("version", value) }));
}
