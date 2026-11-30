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
using SharpS3.Storage.MemoryStorage;
using SharpS3.Storage.FileStorage;

public partial class FileSystemStorageBackendTests
{
    

    [TestMethod]
    public async Task Can_Manage_Buckets_On_Disk()
    {
        (await _Backend.BucketExistsService!.BucketExistsAsync("disk-bucket")).Should().BeFalse();

        await _Backend.CreateBucketService!.CreateBucketAsync("disk-bucket", null);
        (await _Backend.BucketExistsService!.BucketExistsAsync("disk-bucket")).Should().BeTrue();
        Directory.Exists(Path.Combine(_TempDir, "disk-bucket")).Should().BeTrue();

        var list = await _Backend.ListBucketsService!.ListBucketsAsync(null!);
        list.Buckets.BucketList.Should().Contain(b => b.Name == "disk-bucket");

        await _Backend.DeleteBucketService!.DeleteBucketAsync("disk-bucket");
        (await _Backend.BucketExistsService!.BucketExistsAsync("disk-bucket")).Should().BeFalse();
    }

    [TestMethod]
    public async Task Can_Put_Get_And_Range_Read_File_On_Disk()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("files", null);

        byte[] original = Encoding.UTF8.GetBytes("ABCDEFGHIJ0123456789KLMNOPQRSTUVWXYZ");
        using var stream = new MemoryStream(original);

        string etag = await _Backend.PutObjectService!.PutObjectAsync("files", "data/test.bin", stream, original.Length, "application/octet-stream");
        etag.Should().NotBeNull();

        string expectedFilePath = Path.Combine(_TempDir, "files", "data", "test.bin");
        File.Exists(expectedFilePath).Should().BeTrue();
        new FileInfo(expectedFilePath).Length.Should().Be(original.Length);

        // HeadObject
        var md = await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync("files", "data/test.bin");
        md.Should().NotBeNull();
        md!.Size.Should().Be(original.Length);
        md.ContentType.Should().Be("application/octet-stream");

        // Full GetObject
        using (var fullObj = await _Backend.GetObjectService!.GetObjectAsync("files", "data/test.bin"))
        {
            fullObj.ContentLength.Should().Be(original.Length);
            using var ms = new MemoryStream();
            await fullObj.Stream.CopyToAsync(ms);
            ms.ToArray().Should().Equal(original);
        }

        // Range Read (bytes 10 to 19: "0123456789")
        using (var rangeObj = await _Backend.GetObjectService!.GetObjectAsync("files", "data/test.bin", 10, 19))
        {
            rangeObj.ContentLength.Should().Be(10);
            rangeObj.TotalSize.Should().Be(original.Length);
            using var ms = new MemoryStream();
            await rangeObj.Stream.CopyToAsync(ms);
            string rangeText = Encoding.UTF8.GetString(ms.ToArray());
            rangeText.Should().Be("0123456789");
        }

        // DeleteObject
        await _Backend.DeleteObjectService!.DeleteObjectAsync("files", "data/test.bin");
        File.Exists(expectedFilePath).Should().BeFalse();
    }

    [TestMethod]
    public async Task Can_Perform_Multipart_Upload_On_Disk()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("mp-disk", null);

        var init = await _Backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mp-disk", "archive.iso");
        init.UploadId.Should().NotBeNull();

        byte[] p1 = new byte[5 * 1024 * 1024];
        Array.Fill(p1, (byte)'A');
        using var s1 = new MemoryStream(p1);
        string etag1 = await _Backend.UploadPartService!.UploadPartAsync("mp-disk", "archive.iso", init.UploadId, 1, s1, p1.Length);

        byte[] p2 = Encoding.UTF8.GetBytes("CHUNK_TWO!");
        using var s2 = new MemoryStream(p2);
        string etag2 = await _Backend.UploadPartService!.UploadPartAsync("mp-disk", "archive.iso", init.UploadId, 2, s2, p2.Length);

        var complete = await _Backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "mp-disk",
            "archive.iso",
            init.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part>
                {
                    new() { PartNumber = 1, ETag = etag1 },
                    new() { PartNumber = 2, ETag = etag2 }
                }
            });
        complete.ETag.Should().NotBeNull();

        using var finalObj = await _Backend.GetObjectService!.GetObjectAsync("mp-disk", "archive.iso");
        finalObj.ContentLength.Should().Be(p1.Length + p2.Length);
        using var ms = new MemoryStream();
        await finalObj.Stream.CopyToAsync(ms);
        byte[] assembled = ms.ToArray();
        assembled.Length.Should().Be(p1.Length + p2.Length);
        assembled.Take(p1.Length).Should().OnlyContain(value => value == (byte)'A');
        assembled.Skip(p1.Length).Should().Equal(p2);
    }

    [TestMethod]
    public async Task Can_Store_And_Retrieve_User_Metadata_And_Tags()
    {
        const string bucket = "meta-bucket";
        const string key = "docs/sample.txt";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        var userMeta = new Dictionary<string, string>
        {
            { "Department", "Engineering" },
            { "Sensitivity", "Confidential" }
        };

        byte[] data = Encoding.UTF8.GetBytes("Confidential document body");
        using var stream = new MemoryStream(data);
        await _Backend.PutObjectService!.PutObjectAsync(bucket, key, stream, data.Length, "text/plain", userMeta);

        // Verify sidecar exists
        string metaPath = Path.Combine(_TempDir, bucket, "docs", "sample.txt.s3meta.xml");
        File.Exists(metaPath).Should().BeTrue();

        // HeadObject returns user metadata
        var md = await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, key);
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
        await _Backend.SetObjectTagsService!.SetObjectTagsAsync(bucket, key, tags);

        var retrievedTags = await _Backend.GetObjectTagsService!.GetObjectTagsAsync(bucket, key);
        retrievedTags.Tags.Should().NotBeNull();
        retrievedTags.Tags!.Tags.Count.Should().Be(2);
        retrievedTags.Tags.Tags.Should().Contain(t => t.Key == "env" && t.Value == "production");

    }

    [TestMethod]
    public async Task Can_List_Objects_With_Prefix_And_Delimiter()
    {
        const string bucket = "hierarchy-bucket";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        byte[] dummy = Encoding.UTF8.GetBytes("x");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "photos/2026/summer/pic1.jpg", new MemoryStream(dummy), dummy.Length, "image/jpeg");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "photos/2026/winter/pic2.jpg", new MemoryStream(dummy), dummy.Length, "image/jpeg");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "photos/2025/vacation.jpg", new MemoryStream(dummy), dummy.Length, "image/jpeg");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "documents/report.pdf", new MemoryStream(dummy), dummy.Length, "application/pdf");

        // List with delimiter "/" and prefix "photos/2026/"
        var query = new Dictionary<string, string>
        {
            { "list-type", "2" },
            { "prefix", "photos/2026/" },
            { "delimiter", "/" }
        };
        var req = new S3Request("GET", "/" + bucket, query, new Dictionary<string, string[]>(), Stream.Null);

        var listResult = await _Backend.ListObjectsService!.ListObjectsAsync(bucket, req);

        listResult.CommonPrefixes.Count.Should().Be(2);
        listResult.CommonPrefixes.Should().Contain(cp => cp.Prefix == "photos/2026/summer/");
        listResult.CommonPrefixes.Should().Contain(cp => cp.Prefix == "photos/2026/winter/");
        listResult.Contents.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Can_Copy_Object_On_Disk()
    {
        const string bucket = "copy-bucket";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        byte[] srcData = Encoding.UTF8.GetBytes("Source file content for copy test");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "source.txt", new MemoryStream(srcData), srcData.Length, "text/plain");

        var copyRes = await _Backend.CopyObjectService!.CopyObjectAsync(bucket, "source.txt", bucket, "backup/source_copy.txt");
        copyRes.ETag.Should().NotBeNull();

        // Verify copy content
        using var copyObj = await _Backend.GetObjectService!.GetObjectAsync(bucket, "backup/source_copy.txt");
        copyObj.ContentLength.Should().Be(srcData.Length);
        using var ms = new MemoryStream();
        await copyObj.Stream.CopyToAsync(ms);
        Encoding.UTF8.GetString(ms.ToArray()).Should().Be("Source file content for copy test");
    }

    [TestMethod]
    public async Task Path_Traversal_Protection_Rejects_Escape()
    {
        const string bucket = "traversal-bucket";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        // Attempting to read outside the bucket using "../../"
        var act = async () => await _Backend.GetObjectService!.GetObjectAsync(bucket, "../../windows/system32/cmd.exe");
        await act.Should().ThrowAsync<S3Exception>();
    }

    [TestMethod]
    public async Task Can_Create_And_Manage_Subfolder_On_Disk()
    {
        const string bucket = "subfolder-bucket";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        // Put folder marker "subfol/"
        string etag = await _Backend.PutObjectService!.PutObjectAsync(bucket, "subfol/", Stream.Null, 0, "application/x-directory");
        etag.Should().NotBeNull();
        Directory.Exists(Path.Combine(_TempDir, bucket, "subfol")).Should().BeTrue();

        // Metadata check
        var meta = await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "subfol/");
        meta.Should().NotBeNull();
        meta!.Size.Should().Be(0);
        meta.ContentType.Should().Be("application/x-directory");

        // Get object
        using var obj = await _Backend.GetObjectService!.GetObjectAsync(bucket, "subfol/");
        obj.ContentLength.Should().Be(0);

        // List objects with delimiter (listing root shows folder in CommonPrefixes)
        var listReq = new S3Request("GET", "/subfolder-bucket", new Dictionary<string, string> { { "delimiter", "/" } }, new Dictionary<string, string[]>(), Stream.Null, new SharpS3Settings());
        var listRes = await _Backend.ListObjectsService!.ListObjectsAsync(bucket, listReq);
        listRes.CommonPrefixes.Should().Contain(cp => cp.Prefix == "subfol/");

        // WinSCP existence check on empty folder: GET /?prefix=subfol/&delimiter=/&max-keys=1
        var existCheckReq = new S3Request("GET", "/subfolder-bucket", new Dictionary<string, string> { { "prefix", "subfol/" }, { "delimiter", "/" }, { "max-keys", "1" } }, new Dictionary<string, string[]>(), Stream.Null, new SharpS3Settings());
        var existCheckRes = await _Backend.ListObjectsService!.ListObjectsAsync(bucket, existCheckReq);
        existCheckRes.Contents.Should().ContainSingle();
        existCheckRes.Contents[0].Key.Should().Be("subfol/");

        // WinSCP browse empty folder: GET /?prefix=subfol/&delimiter=/
        var browseReq = new S3Request("GET", "/subfolder-bucket", new Dictionary<string, string> { { "prefix", "subfol/" }, { "delimiter", "/" } }, new Dictionary<string, string[]>(), Stream.Null, new SharpS3Settings());
        var browseRes = await _Backend.ListObjectsService!.ListObjectsAsync(bucket, browseReq);
        browseRes.Contents.Should().ContainSingle();
        browseRes.Contents[0].Key.Should().Be("subfol/");

        // Put a file inside the subfolder
        byte[] fileData = Encoding.UTF8.GetBytes("File inside subfol");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "subfol/test.txt", new MemoryStream(fileData), fileData.Length, "text/plain");

        File.Exists(Path.Combine(_TempDir, bucket, "subfol", "test.txt")).Should().BeTrue();

        // Delete file and folder
        await _Backend.DeleteObjectService!.DeleteObjectAsync(bucket, "subfol/test.txt");
        await _Backend.DeleteObjectService!.DeleteObjectAsync(bucket, "subfol/");
    }

    [TestMethod]
    public async Task Can_Store_And_Retrieve_Bucket_Metadata_Sidecar_On_Disk()
    {
        const string bucket = "meta-disk-bucket";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);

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
        await _Backend.SetBucketAclService!.SetBucketAclAsync(bucket, acl);
        var readAcl = await _Backend.GetBucketAclService!.GetBucketAclAsync(bucket);
        readAcl.Owner.ID.Should().Be("test-owner");

        // Put and get Tags
        var tags = new Tagging
        {
            Tags = new TagSet
            {
                Tags = new List<Tag> { new Tag("env", "prod") }
            }
        };
        await _Backend.SetBucketTagsService!.SetBucketTagsAsync(bucket, tags);
        var readTags = await _Backend.GetBucketTagsService!.GetBucketTagsAsync(bucket);
        readTags.Tags.Tags.Should().Contain(t => t.Key == "env" && t.Value == "prod");

        // Put and get Versioning
        var ver = new VersioningConfiguration { Status = VersioningStatusEnum.Suspended };
        await _Backend.SetBucketVersioningService!.SetBucketVersioningAsync(bucket, ver);
        var readVer = await _Backend.GetBucketVersioningService!.GetBucketVersioningAsync(bucket);
        readVer.Status.Should().Be(VersioningStatusEnum.Suspended);

        // Put and get Website
        var web = new WebsiteConfiguration
        {
            IndexDocument = new IndexDocument { Suffix = "index.htm" }
        };
        await _Backend.SetBucketWebsiteService!.SetBucketWebsiteAsync(bucket, web);
        var readWeb = await _Backend.GetBucketWebsiteService!.GetBucketWebsiteAsync(bucket);
        readWeb.IndexDocument.Suffix.Should().Be("index.htm");

        // Put and get Logging
        var log = new BucketLoggingStatus
        {
            Enabled = new LoggingEnabled { TargetBucket = "target", TargetPrefix = "pfx/" }
        };
        await _Backend.SetBucketLoggingService!.SetBucketLoggingAsync(bucket, log);
        var readLog = await _Backend.GetBucketLoggingService!.GetBucketLoggingAsync(bucket);
        readLog.Enabled.TargetBucket.Should().Be("target");

        // Verify sidecar file does NOT appear in object listing
        var listReq = new S3Request("GET", "/meta-disk-bucket", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null, new SharpS3Settings());
        var listRes = await _Backend.ListObjectsService!.ListObjectsAsync(bucket, listReq);
        listRes.Contents.Should().BeEmpty();

        // Delete Website & Tags
        await _Backend.DeleteBucketWebsiteService!.DeleteBucketWebsiteAsync(bucket);
        var actWeb = async () => await _Backend.GetBucketWebsiteService!.GetBucketWebsiteAsync(bucket);
        await actWeb.Should().ThrowAsync<S3Exception>();

        await _Backend.DeleteBucketTagsService!.DeleteBucketTagsAsync(bucket);
        var actTag = async () => await _Backend.GetBucketTagsService!.GetBucketTagsAsync(bucket);
        await actTag.Should().ThrowAsync<S3Exception>();
    }

    [TestMethod]
    public async Task Can_Perform_UploadPartCopy_On_Disk()
    {
        const string bucket = "partcopy-disk-bucket";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        // Put source object
        byte[] srcData = Encoding.UTF8.GetBytes("Part Copy On Disk Testing Payload");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "source.bin", new MemoryStream(srcData), srcData.Length, "application/octet-stream");

        // Initiate multipart upload
        var initResult = await _Backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "target.bin");
        string uploadId = initResult.UploadId;

        // UploadPartCopy
        var copyRes = await _Backend.UploadPartCopyService!.UploadPartCopyAsync(bucket, "source.bin", bucket, "target.bin", uploadId, 1);
        copyRes.ETag.Should().NotBeNullOrWhiteSpace();

        // Complete multipart upload
        var comp = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new Part { PartNumber = 1, ETag = copyRes.ETag }
            }
        };
        await _Backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(bucket, "target.bin", uploadId, comp);

        // Read destination object
        using var destObj = await _Backend.GetObjectService!.GetObjectAsync(bucket, "target.bin");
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
        var backend = new FileSystemStorageBackend(Path.Combine(tempDir, "storage"), Path.Combine(tempDir, "staging"));
        try
        {
            await backend.CreateBucketService!.CreateBucketAsync("fs-bucket", null);

            var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("fs-bucket", "fs-large.bin");
            byte[] part1Bytes = new byte[5 * 1024 * 1024];
            byte[] part2Bytes = Encoding.UTF8.GetBytes("part2-data-fs");

            using var p1 = new MemoryStream(part1Bytes);
            using var p2 = new MemoryStream(part2Bytes);
            string etag1 = await backend.UploadPartService!.UploadPartAsync("fs-bucket", "fs-large.bin", init.UploadId, 1, p1, part1Bytes.Length);
            string etag2 = await backend.UploadPartService!.UploadPartAsync("fs-bucket", "fs-large.bin", init.UploadId, 2, p2, part2Bytes.Length);

            var complete = new CompleteMultipartUpload
            {
                Parts = new List<Part>
                {
                    new Part { PartNumber = 1, ETag = etag1 },
                    new Part { PartNumber = 2, ETag = etag2 }
                }
            };

            var compRes = await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("fs-bucket", "fs-large.bin", init.UploadId, complete);
            compRes.ETag.Should().EndWith("-2\"");

            // Test DeleteBucket when bucket contains a directory marker or subfolder
            string subDir = Path.Combine(tempDir, "storage", "fs-bucket", "subfolder");
            Directory.CreateDirectory(subDir);
            File.WriteAllText(Path.Combine(subDir, "file.txt"), "data");

            Func<Task> deleteAction = async () => await backend.DeleteBucketService!.DeleteBucketAsync("fs-bucket");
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
        await _Backend.CreateBucketService!.CreateBucketAsync("fs-deep", null);

        // 1. Directory key operations with metadata
        using var dirMs = new MemoryStream();
        var dirCustomMeta = new Dictionary<string, string> { ["custom-tag"] = "test-val" };
        string dirEtag = await _Backend.PutObjectService!.PutObjectAsync("fs-deep", "virtual-dir/", dirMs, 0, "application/x-directory", dirCustomMeta);
        dirEtag.Should().NotBeNullOrEmpty();

        var dirMeta = await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync("fs-deep", "virtual-dir/");
        dirMeta.Should().NotBeNull();
        dirMeta!.Key.Should().Be("virtual-dir/");
        dirMeta.Metadata.Should().ContainKey("custom-tag");

        using (var dirObj = await _Backend.GetObjectService!.GetObjectAsync("fs-deep", "virtual-dir/"))
        {
            dirObj.ContentLength.Should().Be(0);
            dirObj.Headers.Should().ContainKey("x-amz-meta-custom-tag");
        }

        // Copy directory key
        await _Backend.CreateBucketService!.CreateBucketAsync("fs-deep-dest", null);
        var copyDirRes = await _Backend.CopyObjectService!.CopyObjectAsync("fs-deep", "virtual-dir/", "fs-deep-dest", "copied-dir/");
        copyDirRes.ETag.Should().NotBeNullOrEmpty();

        // 2. Listing with delimiter, prefix, and truncation (V1 and V2)
        using var f1 = new MemoryStream(new byte[] { 1 });
        await _Backend.PutObjectService!.PutObjectAsync("fs-deep", "sub/file1.txt", f1, 1, "text/plain");
        using var f2 = new MemoryStream(new byte[] { 2, 3 });
        await _Backend.PutObjectService!.PutObjectAsync("fs-deep", "sub/file2.txt", f2, 2, "text/plain");
        using var f3 = new MemoryStream(new byte[] { 4 });
        await _Backend.PutObjectService!.PutObjectAsync("fs-deep", "sub/other/file3.txt", f3, 1, "text/plain");

        // V2 listing truncated
        var qParamsV2 = new Dictionary<string, string> { ["list-type"] = "2", ["delimiter"] = "/", ["prefix"] = "sub/" };
        var reqDelimV2 = new S3Request("GET", "/fs-deep", qParamsV2, new Dictionary<string, string[]>(), Stream.Null);
        reqDelimV2.RequestType = S3RequestType.BucketRead;
        reqDelimV2.Bucket = "fs-deep";
        reqDelimV2.Delimiter = "/";
        reqDelimV2.Prefix = "sub/";
        reqDelimV2.MaxKeys = 1;

        var listResV2 = await _Backend.ListObjectsService!.ListObjectsAsync("fs-deep", reqDelimV2);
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

        var listResV1 = await _Backend.ListObjectsService!.ListObjectsAsync("fs-deep", reqDelimV1);
        listResV1.IsTruncated.Should().BeTrue();
        listResV1.NextMarker.Should().NotBeNullOrEmpty();

        // 3. Invalid range on GetObjectAsync throws InvalidRange
        Func<Task> actBadRange = async () => await _Backend.GetObjectService!.GetObjectAsync("fs-deep", "sub/file1.txt", rangeStart: 100, rangeEnd: 5);
        (await actBadRange.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRange);

        // 4. DeleteObjectAsync with remaining files in directory (hits break in parent pruning)
        await _Backend.DeleteObjectService!.DeleteObjectAsync("fs-deep", "sub/file1.txt");
        (await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync("fs-deep", "sub/file1.txt")).Should().BeNull();

        // 5. DeleteMultipleObjectsAsync with invalid key path (hits catch block)
        var delMult = new DeleteMultiple(false, new List<SharpS3.Models.Object> { new SharpS3.Models.Object("../invalid-traversal", "v1") });
        var delRes = await _Backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("fs-deep", delMult);
        delRes.DeletedObjects.Should().BeEmpty();

        // 6. Delete directory key
        await _Backend.DeleteObjectService!.DeleteObjectAsync("fs-deep", "virtual-dir/");
        (await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync("fs-deep", "virtual-dir/")).Should().BeNull();

        // 7. Non-empty bucket deletion throws BucketNotEmpty
        Func<Task> actDelNonEmpty = async () => await _Backend.DeleteBucketService!.DeleteBucketAsync("fs-deep");
        (await actDelNonEmpty.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.BucketNotEmpty);

        // 8. Corrupt XML metadata is surfaced.
        string bucketDir = Path.Combine(_TempDir, "fs-deep");
        string bucketMetaPath = Path.Combine(bucketDir, ".s3bucket.xml");
        File.WriteAllText(bucketMetaPath, "<invalid>XML corrupt <<<");

        var actAcl = async () => await _Backend.GetBucketAclService!.GetBucketAclAsync("fs-deep");
        (await actAcl.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InternalError);

        string objMetaPath = Path.Combine(bucketDir, "sub", "file2.txt.s3meta.xml");
        File.WriteAllText(objMetaPath, "<corrupted-xml>>>>");
        var actMeta = async () => await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync("fs-deep", "sub/file2.txt");
        (await actMeta.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InternalError);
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
            var backend = new FileSystemStorageBackend(Path.Combine(rootDir, "storage"), Path.Combine(rootDir, "staging"));
            await backend.CreateBucketService!.CreateBucketAsync("testbucket1", null);

            // Put an object and verify DeleteBucketAsync throws BucketNotEmpty
            await backend.PutObjectService!.PutObjectAsync("testbucket1", "obj1.txt", new MemoryStream(Encoding.UTF8.GetBytes("hello")), 5, "text/plain");
            var actDel = () => backend.DeleteBucketService!.DeleteBucketAsync("testbucket1");
            await actDel.Should().ThrowAsync<S3Exception>().Where(e => e.Error != null && e.Error.Code == ErrorCode.BucketNotEmpty);

            // Add a second object for truncation in ListObjectsAsync
            await backend.PutObjectService!.PutObjectAsync("testbucket1", "obj2.txt", new MemoryStream(Encoding.UTF8.GetBytes("world")), 5, "text/plain");

            // ListObjectsAsync V1 truncation
            var reqV1 = new S3Request("GET", "/testbucket1", new Dictionary<string, string> { { "max-keys", "1" } }, new Dictionary<string, string[]>(), Stream.Null);
            reqV1.MaxKeys = 1;
            var listV1 = await backend.ListObjectsService!.ListObjectsAsync("testbucket1", reqV1);
            listV1.IsTruncated.Should().BeTrue();
            listV1.NextMarker.Should().NotBeNullOrEmpty();

            // ListObjectsAsync V2 truncation
            var reqV2 = new S3Request("GET", "/testbucket1", new Dictionary<string, string> { { "list-type", "2" }, { "max-keys", "1" } }, new Dictionary<string, string[]>(), Stream.Null);
            reqV2.MaxKeys = 1;
            var listV2 = await backend.ListObjectsService!.ListObjectsAsync("testbucket1", reqV2);
            listV2.IsTruncated.Should().BeTrue();
            listV2.NextContinuationToken.Should().NotBeNullOrEmpty();

            // Directory key with metadata
            var dirMeta = new Dictionary<string, string>
            {
                { "custom", "val1" },
                { "x-amz-meta-custom2", "val2" }
            };
            await backend.PutObjectService!.PutObjectAsync("testbucket1", "folder/", new MemoryStream(new byte[] { 1 }), 1, "application/x-directory", dirMeta);

            // GetObjectMetadataAsync on directory key
            var dirObjMeta = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("testbucket1", "folder/");
            dirObjMeta.Should().NotBeNull();
            dirObjMeta!.Metadata.Should().ContainKey("custom");

            // GetObjectAsync on directory key
            using var dirPayload = await backend.GetObjectService!.GetObjectAsync("testbucket1", "folder/");
            dirPayload.Should().NotBeNull();
            dirPayload.Headers.Should().ContainKey("x-amz-meta-custom");
            dirPayload.Headers.Should().ContainKey("x-amz-meta-custom2");

            // GetObjectAsync InvalidRange
            var actRange = () => backend.GetObjectService!.GetObjectAsync("testbucket1", "obj1.txt", rangeStart: 100, rangeEnd: 200);
            await actRange.Should().ThrowAsync<S3Exception>().Where(e => e.Error != null && e.Error.Code == ErrorCode.InvalidRange);

            // PutObjectAsync with contentLength <= 0 for non-directory
            await backend.PutObjectService!.PutObjectAsync("testbucket1", "empty.bin", new MemoryStream(Encoding.UTF8.GetBytes("chunked-content")), 0, "binary/octet-stream");

            // UploadPartCopyAsync InvalidRange
            var mpu = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("testbucket1", "copied-mpu.bin");
            var actCopyPartRange = () => backend.UploadPartCopyService!.UploadPartCopyAsync("testbucket1", "obj1.txt", "testbucket1", "copied-mpu.bin", mpu.UploadId, 1, rangeStart: 100, rangeEnd: 200);
            await actCopyPartRange.Should().ThrowAsync<S3Exception>().Where(e => e.Error != null && e.Error.Code == ErrorCode.InvalidRange);

            // UploadPartAsync with contentLength <= 0
            await backend.UploadPartService!.UploadPartAsync("testbucket1", "copied-mpu.bin", mpu.UploadId, 1, new MemoryStream(Encoding.UTF8.GetBytes("part1")), 0);
            await backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("testbucket1", "copied-mpu.bin", mpu.UploadId);

            // DeleteMultipleObjectsAsync on non-existent bucket (hits catch block)
            var delMulti = new DeleteMultiple
            {
                Objects = new List<SharpS3.Models.Object> { new SharpS3.Models.Object("k1", "v1") }
            };
            var delRes = await backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("nonexistent-bucket", delMulti);
            delRes.DeletedObjects.Should().BeEmpty();

            // DeleteObjectAsync parent directory pruning break branch (sibling file exists)
            await backend.PutObjectService!.PutObjectAsync("testbucket1", "sub/nested/fileA.txt", new MemoryStream(new byte[] { 1 }), 1, "text/plain");
            await backend.PutObjectService!.PutObjectAsync("testbucket1", "sub/nested/fileB.txt", new MemoryStream(new byte[] { 2 }), 1, "text/plain");
            await backend.DeleteObjectService!.DeleteObjectAsync("testbucket1", "sub/nested/fileA.txt");
            Directory.Exists(Path.Combine(rootDir, "storage", "testbucket1", "sub", "nested")).Should().BeTrue();

            // Corrupt metadata is surfaced rather than interpreted as missing metadata.
            string bPath = Path.Combine(rootDir, "storage", "testbucket1");
            string metaFile = Path.Combine(bPath, "corrupt.txt.s3meta.xml");
            File.WriteAllText(metaFile, "<broken xml>>>");
            File.WriteAllText(Path.Combine(bPath, "corrupt.txt"), "data");
            var actCorruptMeta = async () => await backend.GetObjectMetadataService!.GetObjectMetadataAsync("testbucket1", "corrupt.txt");
            (await actCorruptMeta.Should().ThrowAsync<S3Exception>())
                .Which.Error!.Code.Should().Be(ErrorCode.InternalError);
            File.Delete(metaFile);
            File.Delete(Path.Combine(bPath, "corrupt.txt"));

            // Directory with only .s3meta.xml for IsEmptyDirectory returning true
            string emptySubDir = Path.Combine(bPath, "onlymeta");
            Directory.CreateDirectory(emptySubDir);
            File.WriteAllText(Path.Combine(emptySubDir, "test.s3meta.xml"), "<meta/>");
            var listWithEmptyDir = await backend.ListObjectsService!.ListObjectsAsync("testbucket1", new S3Request("GET", "/testbucket1", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null));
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
        await inMem.CreateBucketService!.CreateBucketAsync("src-bucket", null);
        await inMem.CreateBucketService!.CreateBucketAsync("dst-bucket", null);
        await inMem.PutObjectService!.PutObjectAsync("src-bucket", "empty.txt", new MemoryStream(Array.Empty<byte>()), 0, "text/plain");
        var mpuInMem = await inMem.CreateMultipartUploadService!.CreateMultipartUploadAsync("dst-bucket", "out.txt");

        // Valid 0-byte part copy without range
        var res1 = await inMem.UploadPartCopyService!.UploadPartCopyAsync("src-bucket", "empty.txt", "dst-bucket", "out.txt", mpuInMem.UploadId, 1);
        res1.Should().NotBeNull();
        res1.ETag.Should().NotBeNullOrEmpty();

        // Valid 0-byte part copy with rangeStart=0, rangeEnd=0
        var res2 = await inMem.UploadPartCopyService!.UploadPartCopyAsync("src-bucket", "empty.txt", "dst-bucket", "out.txt", mpuInMem.UploadId, 2, rangeStart: 0, rangeEnd: 0);
        res2.Should().NotBeNull();

        // Invalid range on 0-byte object (rangeStart > 0)
        var actInMem = async () => await inMem.UploadPartCopyService!.UploadPartCopyAsync("src-bucket", "empty.txt", "dst-bucket", "out.txt", mpuInMem.UploadId, 3, rangeStart: 1, rangeEnd: 1);
        await actInMem.Should().ThrowAsync<S3Exception>()
            .Where(e => e.Error.Code == ErrorCode.InvalidRange);

        // 2. FileSystemStorageBackend
        string tempDir = Path.Combine(Path.GetTempPath(), "sharps3-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var fs = new FileSystemStorageBackend(Path.Combine(tempDir, "storage"), Path.Combine(tempDir, "staging"));
            await fs.CreateBucketService!.CreateBucketAsync("src-bucket", null);
            await fs.CreateBucketService!.CreateBucketAsync("dst-bucket", null);
            await fs.PutObjectService!.PutObjectAsync("src-bucket", "empty.txt", new MemoryStream(Array.Empty<byte>()), 0, "text/plain");
            var mpuFs = await fs.CreateMultipartUploadService!.CreateMultipartUploadAsync("dst-bucket", "out.txt");

            // Valid 0-byte part copy without range
            var fsRes1 = await fs.UploadPartCopyService!.UploadPartCopyAsync("src-bucket", "empty.txt", "dst-bucket", "out.txt", mpuFs.UploadId, 1);
            fsRes1.Should().NotBeNull();
            fsRes1.ETag.Should().NotBeNullOrEmpty();

            // Valid 0-byte part copy with rangeStart=0, rangeEnd=0
            var fsRes2 = await fs.UploadPartCopyService!.UploadPartCopyAsync("src-bucket", "empty.txt", "dst-bucket", "out.txt", mpuFs.UploadId, 2, rangeStart: 0, rangeEnd: 0);
            fsRes2.Should().NotBeNull();

            // Invalid range on 0-byte object (rangeStart > 0)
            var actFs = async () => await fs.UploadPartCopyService!.UploadPartCopyAsync("src-bucket", "empty.txt", "dst-bucket", "out.txt", mpuFs.UploadId, 3, rangeStart: 1, rangeEnd: 1);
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

    [TestMethod]
    public async Task FileSystem_ListObjects_Streaming_Pagination_ManyObjects()
    {
        const string bucket = "stream-page-bucket";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        int totalObjects = 150;
        for (int i = 0; i < totalObjects; i++)
        {
            string key = $"objects/obj{i:D4}.txt";
            await _Backend.PutObjectService!.PutObjectAsync(bucket, key, new MemoryStream(new byte[] { 1 }), 1, "text/plain");
        }

        var req1 = new S3Request($"GET", $"/{bucket}?list-type=2&max-keys=10",
            new Dictionary<string, string> { { "list-type", "2" }, { "max-keys", "10" } },
            new Dictionary<string, string[]>(), Stream.Null);
        req1.MaxKeys = 10;

        var page1 = await _Backend.ListObjectsService!.ListObjectsAsync(bucket, req1);
        page1.IsTruncated.Should().BeTrue();
        page1.Contents.Count.Should().Be(10);
        page1.NextContinuationToken.Should().NotBeNullOrEmpty();

        var req2 = new S3Request($"GET", $"/{bucket}?list-type=2&continuation-token={Uri.EscapeDataString(page1.NextContinuationToken!)}&max-keys=10",
            new Dictionary<string, string>
            {
                { "list-type", "2" },
                { "continuation-token", page1.NextContinuationToken! },
                { "max-keys", "10" }
            },
            new Dictionary<string, string[]>(), Stream.Null);
        req2.MaxKeys = 10;
        req2.ContinuationToken = page1.NextContinuationToken;

        var page2 = await _Backend.ListObjectsService!.ListObjectsAsync(bucket, req2);
        page2.IsTruncated.Should().BeTrue();
        page2.Contents.Count.Should().Be(10);
        page2.Contents[0].Key.Should().Be("objects/obj0010.txt");
        page2.NextContinuationToken.Should().NotBeNullOrEmpty();

        var allKeys = new List<string>();
        allKeys.AddRange(page1.Contents.Select(c => c.Key));
        allKeys.AddRange(page2.Contents.Select(c => c.Key));

        string? token = page2.NextContinuationToken;
        int pages = 2;
        while (token != null && pages < 50)
        {
            var reqNext = new S3Request($"GET", $"/{bucket}?list-type=2&continuation-token={Uri.EscapeDataString(token)}&max-keys=20",
                new Dictionary<string, string>
                {
                    { "list-type", "2" },
                    { "continuation-token", token },
                    { "max-keys", "20" }
                },
                new Dictionary<string, string[]>(), Stream.Null);
            reqNext.MaxKeys = 20;
            reqNext.ContinuationToken = token;

            var pageNext = await _Backend.ListObjectsService!.ListObjectsAsync(bucket, reqNext);
            allKeys.AddRange(pageNext.Contents.Select(c => c.Key));
            token = pageNext.NextContinuationToken;
            pages++;

            if (!pageNext.IsTruncated) break;
        }

        allKeys.Count.Should().Be(totalObjects);
        allKeys.Should().BeInAscendingOrder();
    }

    [TestMethod]
    public async Task FileSystem_ListObjects_Streaming_WithDirectoryKeys()
    {
        const string bucket = "stream-dir-bucket";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        await _Backend.PutObjectService!.PutObjectAsync(bucket, "photos/", Stream.Null, 0, "application/x-directory");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "photos/2026/", Stream.Null, 0, "application/x-directory");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "photos/2026/jan.jpg", new MemoryStream(new byte[] { 1 }), 1, "image/jpeg");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "photos/2026/feb.jpg", new MemoryStream(new byte[] { 2 }), 1, "image/jpeg");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "photos/2025/", Stream.Null, 0, "application/x-directory");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "photos/2025/old.jpg", new MemoryStream(new byte[] { 3 }), 1, "image/jpeg");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "archive/2024/", Stream.Null, 0, "application/x-directory");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "archive/2024/legacy.zip", new MemoryStream(new byte[] { 4 }), 1, "application/zip");

        var req = new S3Request($"GET", $"/{bucket}?list-type=2&max-keys=3",
            new Dictionary<string, string> { { "list-type", "2" }, { "max-keys", "3" } },
            new Dictionary<string, string[]>(), Stream.Null);
        req.MaxKeys = 3;

        var page1 = await _Backend.ListObjectsService!.ListObjectsAsync(bucket, req);
        page1.IsTruncated.Should().BeTrue();
        page1.Contents.Count.Should().Be(3);
        page1.NextContinuationToken.Should().NotBeNullOrEmpty();

        var allKeys = new List<string>(page1.Contents.Select(c => c.Key));
        string? token = page1.NextContinuationToken;
        while (token != null)
        {
            var reqNext = new S3Request($"GET", $"/{bucket}?list-type=2&continuation-token={Uri.EscapeDataString(token)}&max-keys=3",
                new Dictionary<string, string>
                {
                    { "list-type", "2" },
                    { "continuation-token", token },
                    { "max-keys", "3" }
                },
                new Dictionary<string, string[]>(), Stream.Null);
            reqNext.MaxKeys = 3;
            reqNext.ContinuationToken = token;

            var pageNext = await _Backend.ListObjectsService!.ListObjectsAsync(bucket, reqNext);
            allKeys.AddRange(pageNext.Contents.Select(c => c.Key));
            token = pageNext.NextContinuationToken;
            if (!pageNext.IsTruncated) break;
        }

        allKeys.Should().Equal(
            "archive/2024/",
            "archive/2024/legacy.zip",
            "photos/",
            "photos/2025/",
            "photos/2025/old.jpg",
            "photos/2026/",
            "photos/2026/feb.jpg",
            "photos/2026/jan.jpg"
        );
    }

    [TestMethod]
    public async Task FileSystem_ListObjects_Streaming_Delimiter_And_Truncation()
    {
        const string bucket = "stream-delim-bucket";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        for (int i = 0; i < 50; i++)
        {
            await _Backend.PutObjectService!.PutObjectAsync(bucket, $"data/group{i % 5}/file{i:D3}.bin",
                new MemoryStream(new byte[] { 1 }), 1, "application/octet-stream");
        }

        var req = new S3Request($"GET", $"/{bucket}?list-type=2&prefix=data/&delimiter=/&max-keys=3",
            new Dictionary<string, string>
            {
                { "list-type", "2" },
                { "prefix", "data/" },
                { "delimiter", "/" },
                { "max-keys", "3" }
            },
            new Dictionary<string, string[]>(), Stream.Null);
        req.MaxKeys = 3;
        req.Prefix = "data/";
        req.Delimiter = "/";

        var page1 = await _Backend.ListObjectsService!.ListObjectsAsync(bucket, req);
        page1.IsTruncated.Should().BeTrue();
        page1.KeyCount.Should().Be(3);
        page1.NextContinuationToken.Should().NotBeNullOrEmpty();

        var allContents = new List<string>(page1.Contents.Select(c => c.Key));
        var allPrefixes = new List<string>(page1.CommonPrefixes.Select(cp => cp.Prefix));
        string? token = page1.NextContinuationToken;
        while (token != null)
        {
            var reqNext = new S3Request($"GET", $"/{bucket}?list-type=2&prefix=data/&delimiter=/&continuation-token={Uri.EscapeDataString(token)}&max-keys=3",
                new Dictionary<string, string>
                {
                    { "list-type", "2" },
                    { "prefix", "data/" },
                    { "delimiter", "/" },
                    { "continuation-token", token },
                    { "max-keys", "3" }
                },
                new Dictionary<string, string[]>(), Stream.Null);
            reqNext.MaxKeys = 3;
            reqNext.Prefix = "data/";
            reqNext.Delimiter = "/";
            reqNext.ContinuationToken = token;

            var pageNext = await _Backend.ListObjectsService!.ListObjectsAsync(bucket, reqNext);
            allContents.AddRange(pageNext.Contents.Select(c => c.Key));
            allPrefixes.AddRange(pageNext.CommonPrefixes.Select(cp => cp.Prefix));
            token = pageNext.NextContinuationToken;
            if (!pageNext.IsTruncated) break;
        }

        allPrefixes.Should().Equal("data/group0/", "data/group1/", "data/group2/", "data/group3/", "data/group4/");
        allContents.Should().BeEmpty();
    }

    [TestMethod]
    public async Task PutObjectAsync_ExtraDataBeyondContentLength_ThrowsEntityTooLarge()
    {
        // This test covers the extra data protocol violation check in WriteStreamToFileWithEtagAsync
        // Lines 1104-1107 in FileSystemStorageBackend.cs
        await _Backend.CreateBucketService!.CreateBucketAsync("extra-data-bucket", null);

        // Create a stream that returns more data than Content-Length indicates
        var extraDataStream = new ExtraDataStream(
            new byte[] { 1, 2, 3, 4, 5 }, // 5 bytes expected
            new byte[] { 6, 7, 8 } // 3 extra bytes
        );

        // PutObjectAsync with contentLength=5 but stream provides 8 bytes
        var act = async () => await _Backend.PutObjectService!.PutObjectAsync("extra-data-bucket", "test.bin", extraDataStream, 5, "application/octet-stream");

        await act.Should().ThrowAsync<S3Exception>()
            .Where(e => e.Error.Code == ErrorCode.EntityTooLarge)
            .WithMessage("*exceeds the maximum allowed object size*"); // Default EntityTooLarge message
    }

    // Custom stream that returns extra data after the expected content length
    private class ExtraDataStream : Stream
    {
        private readonly byte[] _expectedData;
        private readonly byte[] _extraData;
        private int _expectedPosition = 0;
        private int _extraPosition = 0;
        private bool _inExtraData = false;

        public ExtraDataStream(byte[] expectedData, byte[] extraData)
        {
            _expectedData = expectedData;
            _extraData = extraData;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _expectedData.Length + _extraData.Length;
        public override long Position { get => _expectedPosition + _extraPosition; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int totalRead = 0;

            // First read expected data
            if (!_inExtraData && _expectedPosition < _expectedData.Length)
            {
                int toRead = Math.Min(count, _expectedData.Length - _expectedPosition);
                Array.Copy(_expectedData, _expectedPosition, buffer, offset, toRead);
                _expectedPosition += toRead;
                totalRead += toRead;
                offset += toRead;
                count -= toRead;
            }

            // Then read extra data (protocol violation)
            if (!_inExtraData && _expectedPosition >= _expectedData.Length && count > 0)
            {
                _inExtraData = true;
            }

            if (_inExtraData && count > 0 && _extraPosition < _extraData.Length)
            {
                int toRead = Math.Min(count, _extraData.Length - _extraPosition);
                Array.Copy(_extraData, _extraPosition, buffer, offset, toRead);
                _extraPosition += toRead;
                totalRead += toRead;
            }

            return totalRead;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return Task.FromResult(Read(buffer, offset, count));
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}


