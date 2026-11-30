namespace SharpS3.Tests.Unit.Storage;

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Auth;
using SharpS3.Models;
using SharpS3.Storage;
using SharpS3.Storage.MemoryStorage;

[TestClass]
public sealed class MultipartSnapshotHardeningTests
{
    [TestMethod]
    public async Task MultipartCompletion_DoesNotRetainCallerOwnedAclOrTags()
    {
        const string bucket = "multipart-snapshot-bucket";
        const string key = "object";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        var options = new MultipartUploadOptions
        {
            Acl = new AccessControlPolicy(
                new Owner("owner", "owner"),
                new AccessControlList(new List<Grant>
                {
                    new(new CanonicalUser { ID = "owner" }, PermissionEnum.FullControl)
                })),
            Tagging = new Tagging(new TagSet(new List<Tag> { new("state", "original") }))
        };
        var upload = await backend.MultipartUploadOptions!.CreateMultipartUploadAsync(bucket, key, options);

        options.Acl.Acl.Grants.Add(new Grant(
            new Group { URI = S3AclAuthorizer.AllUsersUri }, PermissionEnum.FullControl));
        options.Tagging.Tags.Tags[0].Value = "tampered";

        string etag = await backend.UploadPartService!.UploadPartAsync(
            bucket, key, upload.UploadId, 1, new MemoryStream(new byte[] { 1 }), 1);
        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            bucket, key, upload.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = etag } }
            });

        AccessControlPolicy acl = await backend.GetObjectAclService!.GetObjectAclAsync(bucket, key);
        acl.Owner.ID.Should().Be("owner");
        acl.Acl.Grants.Should().ContainSingle().Which.Grantee.ID.Should().Be("owner");
        Tagging tags = await backend.GetObjectTagsService!.GetObjectTagsAsync(bucket, key);
        tags.Tags.Tags.Single().Value.Should().Be("original");
    }
}
