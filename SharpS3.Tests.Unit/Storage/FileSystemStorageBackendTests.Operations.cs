namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;

public partial class FileSystemStorageBackendTests
{
    

    [TestMethod]
    public async Task Can_Manage_Buckets_On_Disk()
    {
        (await _Backend.BucketExistsAsync("disk-bucket")).Should().BeFalse();

        await _Backend.CreateBucketAsync("disk-bucket", null);
        (await _Backend.BucketExistsAsync("disk-bucket")).Should().BeTrue();
        Directory.Exists(Path.Combine(_TempDir, "disk-bucket")).Should().BeTrue();

        var list = await _Backend.ListBucketsAsync(null!);
        list.Buckets.BucketList.Should().Contain(b => b.Name == "disk-bucket");

        await _Backend.DeleteBucketAsync("disk-bucket");
        (await _Backend.BucketExistsAsync("disk-bucket")).Should().BeFalse();
    }

    [TestMethod]
    public async Task Can_Put_Get_And_Range_Read_File_On_Disk()
    {
        await _Backend.CreateBucketAsync("files", null);

        byte[] original = Encoding.UTF8.GetBytes("ABCDEFGHIJ0123456789KLMNOPQRSTUVWXYZ");
        using var stream = new MemoryStream(original);

        string etag = await _Backend.PutObjectAsync("files", "data/test.bin", stream, original.Length, "application/octet-stream");
        etag.Should().NotBeNull();

        string expectedFilePath = Path.Combine(_TempDir, "files", "data", "test.bin");
        File.Exists(expectedFilePath).Should().BeTrue();
        new FileInfo(expectedFilePath).Length.Should().Be(original.Length);

        // HeadObject
        var md = await _Backend.GetObjectMetadataAsync("files", "data/test.bin");
        md.Should().NotBeNull();
        md!.Size.Should().Be(original.Length);
        md.ContentType.Should().Be("application/octet-stream");

        // Full GetObject
        using (var fullObj = await _Backend.GetObjectAsync("files", "data/test.bin"))
        {
            fullObj.ContentLength.Should().Be(original.Length);
            using var ms = new MemoryStream();
            await fullObj.Stream.CopyToAsync(ms);
            ms.ToArray().Should().Equal(original);
        }

        // Range Read (bytes 10 to 19: "0123456789")
        using (var rangeObj = await _Backend.GetObjectAsync("files", "data/test.bin", 10, 19))
        {
            rangeObj.ContentLength.Should().Be(10);
            rangeObj.TotalSize.Should().Be(original.Length);
            using var ms = new MemoryStream();
            await rangeObj.Stream.CopyToAsync(ms);
            string rangeText = Encoding.UTF8.GetString(ms.ToArray());
            rangeText.Should().Be("0123456789");
        }

        // DeleteObject
        await _Backend.DeleteObjectAsync("files", "data/test.bin");
        File.Exists(expectedFilePath).Should().BeFalse();
    }

    [TestMethod]
    public async Task Can_Perform_Multipart_Upload_On_Disk()
    {
        await _Backend.CreateBucketAsync("mp-disk", null);

        var init = await _Backend.CreateMultipartUploadAsync("mp-disk", "archive.iso");
        init.UploadId.Should().NotBeNull();

        byte[] p1 = Encoding.UTF8.GetBytes("CHUNK_ONE_");
        using var s1 = new MemoryStream(p1);
        string etag1 = await _Backend.UploadPartAsync("mp-disk", "archive.iso", init.UploadId, 1, s1, p1.Length);

        byte[] p2 = Encoding.UTF8.GetBytes("CHUNK_TWO!");
        using var s2 = new MemoryStream(p2);
        string etag2 = await _Backend.UploadPartAsync("mp-disk", "archive.iso", init.UploadId, 2, s2, p2.Length);

        var complete = await _Backend.CompleteMultipartUploadAsync("mp-disk", "archive.iso", init.UploadId, new CompleteMultipartUpload());
        complete.ETag.Should().NotBeNull();

        using var finalObj = await _Backend.GetObjectAsync("mp-disk", "archive.iso");
        finalObj.ContentLength.Should().Be(p1.Length + p2.Length);
        using var ms = new MemoryStream();
        await finalObj.Stream.CopyToAsync(ms);
        Encoding.UTF8.GetString(ms.ToArray()).Should().Be("CHUNK_ONE_CHUNK_TWO!");
    }

    [TestMethod]
    public async Task Can_Store_And_Retrieve_User_Metadata_And_Tags()
    {
        const string bucket = "meta-bucket";
        const string key = "docs/sample.txt";
        await _Backend.CreateBucketAsync(bucket, null);

        var userMeta = new Dictionary<string, string>
        {
            { "Department", "Engineering" },
            { "Sensitivity", "Confidential" }
        };

        byte[] data = Encoding.UTF8.GetBytes("Confidential document body");
        using var stream = new MemoryStream(data);
        await _Backend.PutObjectAsync(bucket, key, stream, data.Length, "text/plain", userMeta);

        // Verify sidecar exists
        string metaPath = Path.Combine(_TempDir, bucket, "docs", "sample.txt.s3meta.xml");
        File.Exists(metaPath).Should().BeTrue();

        // HeadObject returns user metadata
        var md = await _Backend.GetObjectMetadataAsync(bucket, key);
        md.Should().NotBeNull();
        md!.Size.Should().Be(data.Length);
        md.ContentType.Should().Be("text/plain");
        md.Metadata.ContainsKey("Department").Should().BeTrue();
        md.Metadata["Department"].Should().Be("Engineering");

        // Object Tags
        var tags = new Tagging(new TagSet(new List<Tag>
        {
            new Tag("env", "production"),
            new Tag("cost-center", "1234")
        }));
        await _Backend.SetObjectTagsAsync(bucket, key, tags);

        var retrievedTags = await _Backend.GetObjectTagsAsync(bucket, key);
        retrievedTags.Tags.Should().NotBeNull();
        retrievedTags.Tags!.Tags.Count.Should().Be(2);
        retrievedTags.Tags.Tags.Should().Contain(t => t.Key == "env" && t.Value == "production");

        // Legal Hold
        await _Backend.SetLegalHoldAsync(bucket, key, new LegalHold("ON"));
        var hold = await _Backend.GetLegalHoldAsync(bucket, key);
        hold.Status.Should().Be("ON");
    }

    [TestMethod]
    public async Task Can_List_Objects_With_Prefix_And_Delimiter()
    {
        const string bucket = "hierarchy-bucket";
        await _Backend.CreateBucketAsync(bucket, null);

        byte[] dummy = Encoding.UTF8.GetBytes("x");
        await _Backend.PutObjectAsync(bucket, "photos/2026/summer/pic1.jpg", new MemoryStream(dummy), dummy.Length, "image/jpeg");
        await _Backend.PutObjectAsync(bucket, "photos/2026/winter/pic2.jpg", new MemoryStream(dummy), dummy.Length, "image/jpeg");
        await _Backend.PutObjectAsync(bucket, "photos/2025/vacation.jpg", new MemoryStream(dummy), dummy.Length, "image/jpeg");
        await _Backend.PutObjectAsync(bucket, "documents/report.pdf", new MemoryStream(dummy), dummy.Length, "application/pdf");

        // List with delimiter "/" and prefix "photos/2026/"
        var query = new Dictionary<string, string>
        {
            { "list-type", "2" },
            { "prefix", "photos/2026/" },
            { "delimiter", "/" }
        };
        var req = new S3Request("GET", "/" + bucket, query, new Dictionary<string, string[]>(), Stream.Null);

        var listResult = await _Backend.ListObjectsAsync(bucket, req);

        listResult.CommonPrefixes.Count.Should().Be(2);
        listResult.CommonPrefixes.Should().Contain(cp => cp.Prefix == "photos/2026/summer/");
        listResult.CommonPrefixes.Should().Contain(cp => cp.Prefix == "photos/2026/winter/");
        listResult.Contents.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Can_Copy_Object_On_Disk()
    {
        const string bucket = "copy-bucket";
        await _Backend.CreateBucketAsync(bucket, null);

        byte[] srcData = Encoding.UTF8.GetBytes("Source file content for copy test");
        await _Backend.PutObjectAsync(bucket, "source.txt", new MemoryStream(srcData), srcData.Length, "text/plain");

        var copyRes = await _Backend.CopyObjectAsync(bucket, "source.txt", bucket, "backup/source_copy.txt");
        copyRes.ETag.Should().NotBeNull();

        // Verify copy content
        using var copyObj = await _Backend.GetObjectAsync(bucket, "backup/source_copy.txt");
        copyObj.ContentLength.Should().Be(srcData.Length);
        using var ms = new MemoryStream();
        await copyObj.Stream.CopyToAsync(ms);
        Encoding.UTF8.GetString(ms.ToArray()).Should().Be("Source file content for copy test");
    }

    [TestMethod]
    public async Task Path_Traversal_Protection_Rejects_Escape()
    {
        const string bucket = "traversal-bucket";
        await _Backend.CreateBucketAsync(bucket, null);

        // Attempting to read outside the bucket using "../../"
        var act = async () => await _Backend.GetObjectAsync(bucket, "../../windows/system32/cmd.exe");
        await act.Should().ThrowAsync<S3Exception>();
    }

    [TestMethod]
    public async Task Can_Create_And_Manage_Subfolder_On_Disk()
    {
        const string bucket = "subfolder-bucket";
        await _Backend.CreateBucketAsync(bucket, null);

        // Put folder marker "subfol/"
        string etag = await _Backend.PutObjectAsync(bucket, "subfol/", Stream.Null, 0, "application/x-directory");
        etag.Should().NotBeNull();
        Directory.Exists(Path.Combine(_TempDir, bucket, "subfol")).Should().BeTrue();

        // Metadata check
        var meta = await _Backend.GetObjectMetadataAsync(bucket, "subfol/");
        meta.Should().NotBeNull();
        meta!.Size.Should().Be(0);
        meta.ContentType.Should().Be("application/x-directory");

        // Get object
        using var obj = await _Backend.GetObjectAsync(bucket, "subfol/");
        obj.ContentLength.Should().Be(0);

        // List objects with delimiter (listing root shows folder in CommonPrefixes)
        var listReq = new S3Request("GET", "/subfolder-bucket", new Dictionary<string, string> { { "delimiter", "/" } }, new Dictionary<string, string[]>(), Stream.Null, new SharpS3Settings());
        var listRes = await _Backend.ListObjectsAsync(bucket, listReq);
        listRes.CommonPrefixes.Should().Contain(cp => cp.Prefix == "subfol/");

        // WinSCP existence check on empty folder: GET /?prefix=subfol/&delimiter=/&max-keys=1
        var existCheckReq = new S3Request("GET", "/subfolder-bucket", new Dictionary<string, string> { { "prefix", "subfol/" }, { "delimiter", "/" }, { "max-keys", "1" } }, new Dictionary<string, string[]>(), Stream.Null, new SharpS3Settings());
        var existCheckRes = await _Backend.ListObjectsAsync(bucket, existCheckReq);
        existCheckRes.Contents.Should().ContainSingle();
        existCheckRes.Contents[0].Key.Should().Be("subfol/");

        // WinSCP browse empty folder: GET /?prefix=subfol/&delimiter=/
        var browseReq = new S3Request("GET", "/subfolder-bucket", new Dictionary<string, string> { { "prefix", "subfol/" }, { "delimiter", "/" } }, new Dictionary<string, string[]>(), Stream.Null, new SharpS3Settings());
        var browseRes = await _Backend.ListObjectsAsync(bucket, browseReq);
        browseRes.Contents.Should().ContainSingle();
        browseRes.Contents[0].Key.Should().Be("subfol/");

        // Put a file inside the subfolder
        byte[] fileData = Encoding.UTF8.GetBytes("File inside subfol");
        await _Backend.PutObjectAsync(bucket, "subfol/test.txt", new MemoryStream(fileData), fileData.Length, "text/plain");

        File.Exists(Path.Combine(_TempDir, bucket, "subfol", "test.txt")).Should().BeTrue();

        // Delete file and folder
        await _Backend.DeleteObjectAsync(bucket, "subfol/test.txt");
        await _Backend.DeleteObjectAsync(bucket, "subfol/");
    }

    [TestMethod]
    public async Task Can_Store_And_Retrieve_Bucket_Metadata_Sidecar_On_Disk()
    {
        const string bucket = "meta-disk-bucket";
        await _Backend.CreateBucketAsync(bucket, null);

        // Put and get ACL
        var acl = new AccessControlPolicy
        {
            Owner = new Owner { ID = "test-owner", DisplayName = "Test Owner" },
            Acl = new AccessControlList
            {
                Grants = new List<Grant>
                {
                    new Grant { Permission = PermissionEnum.Read, Grantee = new Grantee { ID = "test-user" } }
                }
            }
        };
        await _Backend.SetBucketAclAsync(bucket, acl);
        var readAcl = await _Backend.GetBucketAclAsync(bucket);
        readAcl.Owner.ID.Should().Be("test-owner");

        // Put and get Tags
        var tags = new Tagging
        {
            Tags = new TagSet
            {
                Tags = new List<Tag> { new Tag("env", "prod") }
            }
        };
        await _Backend.SetBucketTagsAsync(bucket, tags);
        var readTags = await _Backend.GetBucketTagsAsync(bucket);
        readTags.Tags.Tags.Should().Contain(t => t.Key == "env" && t.Value == "prod");

        // Put and get Versioning
        var ver = new VersioningConfiguration { Status = VersioningStatusEnum.Suspended };
        await _Backend.SetBucketVersioningAsync(bucket, ver);
        var readVer = await _Backend.GetBucketVersioningAsync(bucket);
        readVer.Status.Should().Be(VersioningStatusEnum.Suspended);

        // Put and get Website
        var web = new WebsiteConfiguration
        {
            IndexDocument = new IndexDocument { Suffix = "index.htm" }
        };
        await _Backend.SetBucketWebsiteAsync(bucket, web);
        var readWeb = await _Backend.GetBucketWebsiteAsync(bucket);
        readWeb.IndexDocument.Suffix.Should().Be("index.htm");

        // Put and get Logging
        var log = new BucketLoggingStatus
        {
            Enabled = new LoggingEnabled { TargetBucket = "target", TargetPrefix = "pfx/" }
        };
        await _Backend.SetBucketLoggingAsync(bucket, log);
        var readLog = await _Backend.GetBucketLoggingAsync(bucket);
        readLog.Enabled.TargetBucket.Should().Be("target");

        // Verify sidecar file does NOT appear in object listing
        var listReq = new S3Request("GET", "/meta-disk-bucket", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null, new SharpS3Settings());
        var listRes = await _Backend.ListObjectsAsync(bucket, listReq);
        listRes.Contents.Should().BeEmpty();

        // Delete Website & Tags
        await _Backend.DeleteBucketWebsiteAsync(bucket);
        var actWeb = async () => await _Backend.GetBucketWebsiteAsync(bucket);
        await actWeb.Should().ThrowAsync<S3Exception>();

        await _Backend.DeleteBucketTagsAsync(bucket);
        var actTag = async () => await _Backend.GetBucketTagsAsync(bucket);
        await actTag.Should().ThrowAsync<S3Exception>();
    }

    [TestMethod]
    public async Task Can_Perform_UploadPartCopy_On_Disk()
    {
        const string bucket = "partcopy-disk-bucket";
        await _Backend.CreateBucketAsync(bucket, null);

        // Put source object
        byte[] srcData = Encoding.UTF8.GetBytes("Part Copy On Disk Testing Payload");
        await _Backend.PutObjectAsync(bucket, "source.bin", new MemoryStream(srcData), srcData.Length, "application/octet-stream");

        // Initiate multipart upload
        var initResult = await _Backend.CreateMultipartUploadAsync(bucket, "target.bin");
        string uploadId = initResult.UploadId;

        // UploadPartCopy
        var copyRes = await _Backend.UploadPartCopyAsync(bucket, "source.bin", bucket, "target.bin", uploadId, 1);
        copyRes.ETag.Should().NotBeNullOrWhiteSpace();

        // Complete multipart upload
        var comp = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new Part { PartNumber = 1, ETag = copyRes.ETag }
            }
        };
        await _Backend.CompleteMultipartUploadAsync(bucket, "target.bin", uploadId, comp);

        // Read destination object
        using var destObj = await _Backend.GetObjectAsync(bucket, "target.bin");
        destObj.ContentLength.Should().Be(srcData.Length);
        using var ms = new MemoryStream();
        await destObj.Stream.CopyToAsync(ms);
        ms.ToArray().Should().Equal(srcData);
    }


    #region Relocated-FileSystem-Test

    [TestMethod]
    public async Task FileSystemStorageBackend_CompleteMultipartUpload_CompositeETag_And_BucketNotEmpty()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SharpS3_Readiness_" + Guid.NewGuid().ToString("N"));
        var backend = new FileSystemStorageBackend(tempDir);
        try
        {
            await backend.CreateBucketAsync("fs-bucket", null);

            var init = await backend.CreateMultipartUploadAsync("fs-bucket", "fs-large.bin");
            byte[] part1Bytes = Encoding.UTF8.GetBytes("part1-data-fs");
            byte[] part2Bytes = Encoding.UTF8.GetBytes("part2-data-fs");

            using var p1 = new MemoryStream(part1Bytes);
            using var p2 = new MemoryStream(part2Bytes);
            string etag1 = await backend.UploadPartAsync("fs-bucket", "fs-large.bin", init.UploadId, 1, p1, part1Bytes.Length);
            string etag2 = await backend.UploadPartAsync("fs-bucket", "fs-large.bin", init.UploadId, 2, p2, part2Bytes.Length);

            var complete = new CompleteMultipartUpload
            {
                Parts = new List<Part>
                {
                    new Part { PartNumber = 1, ETag = etag1 },
                    new Part { PartNumber = 2, ETag = etag2 }
                }
            };

            var compRes = await backend.CompleteMultipartUploadAsync("fs-bucket", "fs-large.bin", init.UploadId, complete);
            compRes.ETag.Should().EndWith("-2\"");

            // Test DeleteBucket when bucket contains a directory marker or subfolder
            string subDir = Path.Combine(tempDir, "fs-bucket", "subfolder");
            Directory.CreateDirectory(subDir);
            File.WriteAllText(Path.Combine(subDir, "file.txt"), "data");

            Func<Task> deleteAction = async () => await backend.DeleteBucketAsync("fs-bucket");
            await deleteAction.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.BucketNotEmpty);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    #endregion


    #region Relocated-Deep-FileSystem-Test

    [TestMethod]
    public async Task FileSystem_DirectoryKeys_Listing_And_Corrupt_Meta_Handling()
    {
        await _Backend.CreateBucketAsync("fs-deep", null);

        // 1. Directory key operations with metadata
        using var dirMs = new MemoryStream();
        var dirCustomMeta = new Dictionary<string, string> { ["custom-tag"] = "test-val" };
        string dirEtag = await _Backend.PutObjectAsync("fs-deep", "virtual-dir/", dirMs, 0, "application/x-directory", dirCustomMeta);
        dirEtag.Should().NotBeNullOrEmpty();

        var dirMeta = await _Backend.GetObjectMetadataAsync("fs-deep", "virtual-dir/");
        dirMeta.Should().NotBeNull();
        dirMeta!.Key.Should().Be("virtual-dir/");
        dirMeta.Metadata.Should().ContainKey("custom-tag");

        using (var dirObj = await _Backend.GetObjectAsync("fs-deep", "virtual-dir/"))
        {
            dirObj.ContentLength.Should().Be(0);
            dirObj.Headers.Should().ContainKey("x-amz-meta-custom-tag");
        }

        // Copy directory key
        await _Backend.CreateBucketAsync("fs-deep-dest", null);
        var copyDirRes = await _Backend.CopyObjectAsync("fs-deep", "virtual-dir/", "fs-deep-dest", "copied-dir/");
        copyDirRes.ETag.Should().NotBeNullOrEmpty();

        // 2. Listing with delimiter, prefix, and truncation (V1 and V2)
        using var f1 = new MemoryStream(new byte[] { 1 });
        await _Backend.PutObjectAsync("fs-deep", "sub/file1.txt", f1, 1, "text/plain");
        using var f2 = new MemoryStream(new byte[] { 2, 3 });
        await _Backend.PutObjectAsync("fs-deep", "sub/file2.txt", f2, 2, "text/plain");
        using var f3 = new MemoryStream(new byte[] { 4 });
        await _Backend.PutObjectAsync("fs-deep", "sub/other/file3.txt", f3, 1, "text/plain");

        // V2 listing truncated
        var qParamsV2 = new Dictionary<string, string> { ["list-type"] = "2", ["delimiter"] = "/", ["prefix"] = "sub/" };
        var reqDelimV2 = new S3Request("GET", "/fs-deep", qParamsV2, new Dictionary<string, string[]>(), Stream.Null);
        reqDelimV2.RequestType = S3RequestType.BucketRead;
        reqDelimV2.Bucket = "fs-deep";
        reqDelimV2.Delimiter = "/";
        reqDelimV2.Prefix = "sub/";
        reqDelimV2.MaxKeys = 1;

        var listResV2 = await _Backend.ListObjectsAsync("fs-deep", reqDelimV2);
        listResV2.IsTruncated.Should().BeTrue();
        listResV2.NextContinuationToken.Should().NotBeNullOrEmpty();

        // V1 listing truncated
        var qParamsV1 = new Dictionary<string, string> { ["delimiter"] = "/", ["prefix"] = "sub/" };
        var reqDelimV1 = new S3Request("GET", "/fs-deep", qParamsV1, new Dictionary<string, string[]>(), Stream.Null);
        reqDelimV1.RequestType = S3RequestType.BucketRead;
        reqDelimV1.Bucket = "fs-deep";
        reqDelimV1.Delimiter = "/";
        reqDelimV1.Prefix = "sub/";
        reqDelimV1.MaxKeys = 1;

        var listResV1 = await _Backend.ListObjectsAsync("fs-deep", reqDelimV1);
        listResV1.IsTruncated.Should().BeTrue();
        listResV1.NextMarker.Should().NotBeNullOrEmpty();

        // 3. Invalid range on GetObjectAsync throws InvalidRange
        Func<Task> actBadRange = async () => await _Backend.GetObjectAsync("fs-deep", "sub/file1.txt", rangeStart: 100, rangeEnd: 5);
        (await actBadRange.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRange);

        // 4. DeleteObjectAsync with remaining files in directory (hits break in parent pruning)
        await _Backend.DeleteObjectAsync("fs-deep", "sub/file1.txt");
        (await _Backend.GetObjectMetadataAsync("fs-deep", "sub/file1.txt")).Should().BeNull();

        // 5. DeleteMultipleObjectsAsync with invalid key path (hits catch block)
        var delMult = new DeleteMultiple(false, new List<SharpS3.Models.Object> { new SharpS3.Models.Object("../invalid-traversal", "v1") });
        var delRes = await _Backend.DeleteMultipleObjectsAsync("fs-deep", delMult);
        delRes.DeletedObjects.Should().BeEmpty();

        // 6. Delete directory key
        await _Backend.DeleteObjectAsync("fs-deep", "virtual-dir/");
        (await _Backend.GetObjectMetadataAsync("fs-deep", "virtual-dir/")).Should().BeNull();

        // 7. Non-empty bucket deletion throws BucketNotEmpty
        Func<Task> actDelNonEmpty = async () => await _Backend.DeleteBucketAsync("fs-deep");
        (await actDelNonEmpty.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.BucketNotEmpty);

        // 8. Corrupt XML metadata handling (ReadBucketMeta and ReadMeta fallback)
        string bucketDir = Path.Combine(_TempDir, "fs-deep");
        string bucketMetaPath = Path.Combine(bucketDir, ".s3bucket.xml");
        File.WriteAllText(bucketMetaPath, "<invalid>XML corrupt <<<");

        var acl = await _Backend.GetBucketAclAsync("fs-deep");
        acl.Should().NotBeNull();

        string objMetaPath = Path.Combine(bucketDir, "sub", "file2.txt.s3meta.xml");
        File.WriteAllText(objMetaPath, "<corrupted-xml>>>>");
        var objMeta = await _Backend.GetObjectMetadataAsync("fs-deep", "sub/file2.txt");
        objMeta.Should().NotBeNull();
    }

    #endregion

    #region Relocated-CoverageCompletion-FileSystem-Tests

    [TestMethod]
    public async Task FileSystemStorageBackend_EdgeBranches()
    {
        string rootDir = Path.Combine(Path.GetTempPath(), "SharpS3_FinalTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootDir);

        try
        {
            var backend = new FileSystemStorageBackend(rootDir);
            await backend.CreateBucketAsync("b1", null);

            // Put an object and verify DeleteBucketAsync throws BucketNotEmpty
            await backend.PutObjectAsync("b1", "obj1.txt", new MemoryStream(Encoding.UTF8.GetBytes("hello")), 5, "text/plain");
            var actDel = () => backend.DeleteBucketAsync("b1");
            await actDel.Should().ThrowAsync<S3Exception>().Where(e => e.Error != null && e.Error.Code == ErrorCode.BucketNotEmpty);

            // Add a second object for truncation in ListObjectsAsync
            await backend.PutObjectAsync("b1", "obj2.txt", new MemoryStream(Encoding.UTF8.GetBytes("world")), 5, "text/plain");

            // ListObjectsAsync V1 truncation
            var reqV1 = new S3Request("GET", "/b1?max-keys=1", new Dictionary<string, string> { { "max-keys", "1" } }, new Dictionary<string, string[]>(), Stream.Null);
            reqV1.MaxKeys = 1;
            var listV1 = await backend.ListObjectsAsync("b1", reqV1);
            listV1.IsTruncated.Should().BeTrue();
            listV1.NextMarker.Should().NotBeNullOrEmpty();

            // ListObjectsAsync V2 truncation
            var reqV2 = new S3Request("GET", "/b1?list-type=2&max-keys=1", new Dictionary<string, string> { { "list-type", "2" }, { "max-keys", "1" } }, new Dictionary<string, string[]>(), Stream.Null);
            reqV2.MaxKeys = 1;
            var listV2 = await backend.ListObjectsAsync("b1", reqV2);
            listV2.IsTruncated.Should().BeTrue();
            listV2.NextContinuationToken.Should().NotBeNullOrEmpty();

            // Directory key with metadata
            var dirMeta = new Dictionary<string, string>
            {
                { "custom", "val1" },
                { "x-amz-meta-custom2", "val2" }
            };
            await backend.PutObjectAsync("b1", "folder/", new MemoryStream(new byte[] { 1 }), 1, "application/x-directory", dirMeta);

            // GetObjectMetadataAsync on directory key
            var dirObjMeta = await backend.GetObjectMetadataAsync("b1", "folder/");
            dirObjMeta.Should().NotBeNull();
            dirObjMeta!.Metadata.Should().ContainKey("custom");

            // GetObjectAsync on directory key
            using var dirPayload = await backend.GetObjectAsync("b1", "folder/");
            dirPayload.Should().NotBeNull();
            dirPayload.Headers.Should().ContainKey("x-amz-meta-custom");
            dirPayload.Headers.Should().ContainKey("x-amz-meta-custom2");

            // GetObjectAsync InvalidRange
            var actRange = () => backend.GetObjectAsync("b1", "obj1.txt", rangeStart: 100, rangeEnd: 200);
            await actRange.Should().ThrowAsync<S3Exception>().Where(e => e.Error != null && e.Error.Code == ErrorCode.InvalidRange);

            // PutObjectAsync with contentLength <= 0 for non-directory
            await backend.PutObjectAsync("b1", "empty.bin", new MemoryStream(Encoding.UTF8.GetBytes("chunked-content")), 0, "binary/octet-stream");

            // UploadPartCopyAsync InvalidRange
            var mpu = await backend.CreateMultipartUploadAsync("b1", "copied-mpu.bin");
            var actCopyPartRange = () => backend.UploadPartCopyAsync("b1", "obj1.txt", "b1", "copied-mpu.bin", mpu.UploadId, 1, rangeStart: 100, rangeEnd: 200);
            await actCopyPartRange.Should().ThrowAsync<S3Exception>().Where(e => e.Error != null && e.Error.Code == ErrorCode.InvalidRange);

            // UploadPartAsync with contentLength <= 0
            await backend.UploadPartAsync("b1", "copied-mpu.bin", mpu.UploadId, 1, new MemoryStream(Encoding.UTF8.GetBytes("part1")), 0);
            await backend.AbortMultipartUploadAsync("b1", "copied-mpu.bin", mpu.UploadId);

            // DeleteMultipleObjectsAsync on non-existent bucket (hits catch block)
            var delMulti = new DeleteMultiple
            {
                Objects = new List<SharpS3.Models.Object> { new SharpS3.Models.Object("k1", "v1") }
            };
            var delRes = await backend.DeleteMultipleObjectsAsync("nonexistent-bucket", delMulti);
            delRes.DeletedObjects.Should().BeEmpty();

            // DeleteObjectAsync parent directory pruning break branch (sibling file exists)
            await backend.PutObjectAsync("b1", "sub/nested/fileA.txt", new MemoryStream(new byte[] { 1 }), 1, "text/plain");
            await backend.PutObjectAsync("b1", "sub/nested/fileB.txt", new MemoryStream(new byte[] { 2 }), 1, "text/plain");
            await backend.DeleteObjectAsync("b1", "sub/nested/fileA.txt");
            Directory.Exists(Path.Combine(rootDir, "b1", "sub", "nested")).Should().BeTrue();

            // Corrupt metadata for ReadMeta returning null
            string bPath = Path.Combine(rootDir, "b1");
            string metaFile = Path.Combine(bPath, "corrupt.txt.s3meta.xml");
            File.WriteAllText(metaFile, "<broken xml>>>");
            File.WriteAllText(Path.Combine(bPath, "corrupt.txt"), "data");
            var corruptMeta = await backend.GetObjectMetadataAsync("b1", "corrupt.txt");
            corruptMeta.Should().NotBeNull();

            // Directory with only .s3meta.xml for IsEmptyDirectory returning true
            string emptySubDir = Path.Combine(bPath, "onlymeta");
            Directory.CreateDirectory(emptySubDir);
            File.WriteAllText(Path.Combine(emptySubDir, "test.s3meta.xml"), "<meta/>");
            var listWithEmptyDir = await backend.ListObjectsAsync("b1", new S3Request("GET", "/b1", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null));
            listWithEmptyDir.Contents.Should().Contain(c => c.Key == "onlymeta/");
        }
        finally
        {
            try { Directory.Delete(rootDir, true); } catch { }
        }
    }

    [TestMethod]
    public async Task StorageBackend_UploadPartCopy_ZeroByteSource_EdgeCases()
    {
        // 1. InMemoryStorageBackend
        var inMem = new InMemoryStorageBackend();
        await inMem.CreateBucketAsync("src-bucket", null);
        await inMem.CreateBucketAsync("dst-bucket", null);
        await inMem.PutObjectAsync("src-bucket", "empty.txt", new MemoryStream(Array.Empty<byte>()), 0, "text/plain");
        var mpuInMem = await inMem.CreateMultipartUploadAsync("dst-bucket", "out.txt");

        // Valid 0-byte part copy without range
        var res1 = await inMem.UploadPartCopyAsync("src-bucket", "empty.txt", "dst-bucket", "out.txt", mpuInMem.UploadId, 1);
        res1.Should().NotBeNull();
        res1.ETag.Should().NotBeNullOrEmpty();

        // Valid 0-byte part copy with rangeStart=0, rangeEnd=0
        var res2 = await inMem.UploadPartCopyAsync("src-bucket", "empty.txt", "dst-bucket", "out.txt", mpuInMem.UploadId, 2, rangeStart: 0, rangeEnd: 0);
        res2.Should().NotBeNull();

        // Invalid range on 0-byte object (rangeStart > 0)
        var actInMem = async () => await inMem.UploadPartCopyAsync("src-bucket", "empty.txt", "dst-bucket", "out.txt", mpuInMem.UploadId, 3, rangeStart: 1, rangeEnd: 1);
        await actInMem.Should().ThrowAsync<S3Exception>()
            .Where(e => e.Error.Code == ErrorCode.InvalidRange);

        // 2. FileSystemStorageBackend
        string tempDir = Path.Combine(Path.GetTempPath(), "sharps3-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var fs = new FileSystemStorageBackend(tempDir);
            await fs.CreateBucketAsync("src-bucket", null);
            await fs.CreateBucketAsync("dst-bucket", null);
            await fs.PutObjectAsync("src-bucket", "empty.txt", new MemoryStream(Array.Empty<byte>()), 0, "text/plain");
            var mpuFs = await fs.CreateMultipartUploadAsync("dst-bucket", "out.txt");

            // Valid 0-byte part copy without range
            var fsRes1 = await fs.UploadPartCopyAsync("src-bucket", "empty.txt", "dst-bucket", "out.txt", mpuFs.UploadId, 1);
            fsRes1.Should().NotBeNull();
            fsRes1.ETag.Should().NotBeNullOrEmpty();

            // Valid 0-byte part copy with rangeStart=0, rangeEnd=0
            var fsRes2 = await fs.UploadPartCopyAsync("src-bucket", "empty.txt", "dst-bucket", "out.txt", mpuFs.UploadId, 2, rangeStart: 0, rangeEnd: 0);
            fsRes2.Should().NotBeNull();

            // Invalid range on 0-byte object (rangeStart > 0)
            var actFs = async () => await fs.UploadPartCopyAsync("src-bucket", "empty.txt", "dst-bucket", "out.txt", mpuFs.UploadId, 3, rangeStart: 1, rangeEnd: 1);
            await actFs.Should().ThrowAsync<S3Exception>()
                .Where(e => e.Error.Code == ErrorCode.InvalidRange);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }

    #endregion
}
