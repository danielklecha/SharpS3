namespace SharpS3.Tests.Unit.Storage;

using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Storage.FileStorage;

[TestClass]
public sealed class FileSystemVersionRejectionTests
{
    [TestMethod]
    public async Task VersionedMetadataAndPartCopy_FailInsteadOfUsingCurrentObject()
    {
        string root = Path.Combine(Path.GetTempPath(), "SharpS3-VersionReject-" + Guid.NewGuid().ToString("N"));
        try
        {
            var backend = new FileSystemStorageBackend(
                Path.Combine(root, "storage"), Path.Combine(root, "staging"));
            await backend.CreateBucketService!.CreateBucketAsync("bucket", null);
            await backend.PutObjectService!.PutObjectAsync(
                "bucket", "source", new MemoryStream(new byte[] { 1 }), 1, "text/plain");
            var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("bucket", "target");

            var tags = () => backend.GetObjectTagsService!.GetObjectTagsAsync("bucket", "source", "v1");
            (await tags.Should().ThrowAsync<S3Exception>()).Which.Error!.Code.Should().Be(ErrorCode.NoSuchVersion);
            var acl = () => backend.GetObjectAclService!.GetObjectAclAsync("bucket", "source", "v1");
            (await acl.Should().ThrowAsync<S3Exception>()).Which.Error!.Code.Should().Be(ErrorCode.NoSuchVersion);
            var partCopy = () => backend.UploadPartCopyService!.UploadPartCopyAsync(
                "bucket", "source", "bucket", "target", upload.UploadId, 1, sourceVersionId: "v1");
            (await partCopy.Should().ThrowAsync<S3Exception>()).Which.Error!.Code.Should().Be(ErrorCode.NoSuchVersion);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
