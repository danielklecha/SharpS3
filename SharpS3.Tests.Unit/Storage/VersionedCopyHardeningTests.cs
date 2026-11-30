namespace SharpS3.Tests.Unit.Storage;

using System.Collections.Generic;
using System.IO;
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
