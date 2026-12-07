namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Dispatch;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Serialization;
using SharpS3.Storage;
using SharpS3.Storage.FileStorage;

[TestClass]
public partial class FileSystemStorageBackendTests
{
    private string _tempDir = null!;
    private string _uploadsDir = null!;
    private string _testDir = null!;
    private FileSystemStorageBackend _backend = null!;
    private string _TempDir => _tempDir;
    private FileSystemStorageBackend _Backend => _backend;

    [TestInitialize]
    public void Setup()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "SharpS3_FSTests_" + Guid.NewGuid().ToString("N"));
        _tempDir = Path.Combine(_testDir, "storage");
        _uploadsDir = Path.Combine(_testDir, "staging");
        Directory.CreateDirectory(_tempDir);
        _backend = new FileSystemStorageBackend(_tempDir, _uploadsDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            if (Directory.Exists(_testDir))
            {
                Directory.Delete(_testDir, true);
            }
        }
        catch
        {
            // Ignore cleanup failures on temp dirs
        }
    }

    [TestMethod]
    public void ConfigurationProperties_ReturnAssignedValues()
    {
        var owner = new Owner("custom-owner", "custom");
        Action<string> directoryDeleter = _ => { };
        Action<string, bool> recursiveDirectoryDeleter = (_, _) => { };
        Action<string> fileDeleter = _ => { };
        Action rollbackFailure = () => { };

        _backend.DefaultOwner = owner;
        _backend.ValidatePartETags = false;
        _backend.DirectoryDeleter = directoryDeleter;
        _backend.RecursiveDirectoryDeleter = recursiveDirectoryDeleter;
        _backend.FileDeleter = fileDeleter;
        _backend.RollbackFailure = rollbackFailure;

        _backend.DefaultOwner.Should().BeSameAs(owner);
        _backend.ValidatePartETags.Should().BeFalse();
        _backend.DirectoryDeleter.Should().BeSameAs(directoryDeleter);
        _backend.RecursiveDirectoryDeleter.Should().BeSameAs(recursiveDirectoryDeleter);
        _backend.FileDeleter.Should().BeSameAs(fileDeleter);
        _backend.RollbackFailure.Should().BeSameAs(rollbackFailure);
    }

    [TestMethod]
    public void Constructor_NullDirectory_ThrowsArgumentNullException()
    {
        Action act1 = () => new FileSystemStorageBackend(null!, _uploadsDir);
        act1.Should().Throw<ArgumentNullException>();

        Action act2 = () => new FileSystemStorageBackend("   ", _uploadsDir);
        act2.Should().Throw<ArgumentNullException>();
    }

    [TestMethod]
    public void Constructor_RejectsInvalidOrOverlappingStagingPaths()
    {
        Action nullUploads = () => new FileSystemStorageBackend(_tempDir, null!);
        Action blankUploads = () => new FileSystemStorageBackend(_tempDir, " ");
        nullUploads.Should().Throw<ArgumentNullException>();
        blankUploads.Should().Throw<ArgumentNullException>();

        Action same = () => new FileSystemStorageBackend(_tempDir, _tempDir + Path.DirectorySeparatorChar);
        Action child = () => new FileSystemStorageBackend(_tempDir, Path.Combine(_tempDir, "staging"));
        Action parent = () => new FileSystemStorageBackend(_tempDir, _testDir);
        same.Should().Throw<ArgumentException>();
        child.Should().Throw<ArgumentException>();
        parent.Should().Throw<ArgumentException>();
    }

    [TestMethod]
    public async Task ListObjects_RejectsNegativeMaximum()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("limited-bucket", null);
        var request = new S3Request("GET", "/limited-bucket", null!, null!, Stream.Null) { MaxKeys = -1 };
        Func<Task> list = () => _backend.ListObjectsService!.ListObjectsAsync("limited-bucket", request);
        (await list.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
    }

    [TestMethod]
    public async Task BucketDeletion_FailsClosedWhenPersistedUploadMetadataIsUnreadableOrCorrupt()
    {
        const string bucket = "corrupt-upload-state";
        await _backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        var upload = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "file");
        string infoPath = Path.Combine(_uploadsDir, upload.UploadId, ".uploadinfo");
        var restarted = new FileSystemStorageBackend(_tempDir, _uploadsDir);

        using (var locked = new FileStream(infoPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var deleteLocked = () => restarted.DeleteBucketService!.DeleteBucketAsync(bucket);
            await deleteLocked.Should().ThrowAsync<IOException>();
        }
        File.WriteAllText(infoPath, "invalid");
        var deleteCorrupt = () => restarted.DeleteBucketService!.DeleteBucketAsync(bucket);
        await deleteCorrupt.Should().ThrowAsync<InvalidDataException>();
        (await restarted.BucketExistsService!.BucketExistsAsync(bucket)).Should().BeTrue();
    }

    [TestMethod]
    public async Task SeparateStagingDirectory_SupportsRecoveryAndUploadLifecycle()
    {
        const string bucket = "staging-bucket";
        await _backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        var upload = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "multipart.txt");
        byte[] content = Encoding.UTF8.GetBytes("multipart data");
        string etag = await _backend.UploadPartService!.UploadPartAsync(bucket, "multipart.txt", upload.UploadId, 1, new MemoryStream(content), content.Length);

        Directory.Exists(Path.Combine(_uploadsDir, upload.UploadId)).Should().BeTrue();
        Directory.Exists(Path.Combine(_tempDir, ".uploads")).Should().BeFalse();
        var restarted = new FileSystemStorageBackend(_tempDir + Path.DirectorySeparatorChar, _uploadsDir + Path.DirectorySeparatorChar);
        (await restarted.ListMultipartUploadsService!.ListMultipartUploadsAsync(bucket)).Uploads.Should().ContainSingle(x => x.UploadId == upload.UploadId);
        (await restarted.ListPartsService!.ListPartsAsync(bucket, "multipart.txt", upload.UploadId)).Parts.Should().ContainSingle();
        await restarted.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(bucket, "multipart.txt", upload.UploadId,
            new CompleteMultipartUpload { Parts = new List<Part> { new() { PartNumber = 1, ETag = etag } } });

        var deletedFiles = new List<string>();
        restarted.FileDeleter = path =>
        {
            deletedFiles.Add(path);
            File.Delete(path);
        };
        await restarted.PutObjectService!.PutObjectAsync(bucket, "multipart.txt", new MemoryStream(content), content.Length, "text/plain");
        await restarted.CopyObjectService!.CopyObjectAsync(bucket, "multipart.txt", bucket, "copy.txt");
        deletedFiles.Should().Contain(path => path.StartsWith(_uploadsDir) && path.EndsWith(".object.tmp"));
        deletedFiles.Should().Contain(path => path.StartsWith(_uploadsDir) && path.EndsWith(".copy.tmp"));
        using var copied = await restarted.GetObjectService!.GetObjectAsync(bucket, "copy.txt");
        using var copyData = new MemoryStream();
        await copied.Stream.CopyToAsync(copyData);
        copyData.ToArray().Should().Equal(content);

        var aborted = await restarted.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "aborted.txt");
        await restarted.AbortMultipartUploadService!.AbortMultipartUploadAsync(bucket, "aborted.txt", aborted.UploadId);
        Directory.GetFileSystemEntries(_uploadsDir).Should().BeEmpty();
        Directory.Exists(Path.Combine(_tempDir, ".uploads")).Should().BeFalse();
    }

    [TestMethod]
    public void Constructor_RejectsStagingPathThroughSymbolicLink()
    {
        string link = Path.Combine(_testDir, "staging-link");
        Directory.CreateSymbolicLink(link, _uploadsDir);

        Action construct = () => new FileSystemStorageBackend(_tempDir, Path.Combine(link, "nested"));
        construct.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);
    }

    [TestMethod]
    public void Constructor_RejectsStagingOnAnotherFilesystem()
    {
        string? alternateVolume = Environment.GetEnvironmentVariable("SHARPS3_TEST_ALTERNATE_VOLUME");
        if (string.IsNullOrWhiteSpace(alternateVolume))
        {
            Assert.Inconclusive("Set SHARPS3_TEST_ALTERNATE_VOLUME to a writable directory on a different filesystem.");
            return;
        }

        string staging = Path.Combine(alternateVolume, "SharpS3CrossVolume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            Action construct = () => new FileSystemStorageBackend(_tempDir, staging);
            construct.Should().Throw<IOException>().WithMessage("*same filesystem*");
            Directory.GetFileSystemEntries(staging).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(staging);
        }
    }

    [TestMethod]
    public async Task Bucket_Operations_Full_Lifecycle()
    {
        // 1. BucketExists initially false
        (await _backend.BucketExistsService!.BucketExistsAsync("my-bucket")).Should().BeFalse();

        // 2. CreateBucketAsync
        await _backend.CreateBucketService!.CreateBucketAsync("my-bucket", new CreateBucketConfiguration("us-west-2"));
        (await _backend.BucketExistsService!.BucketExistsAsync("my-bucket")).Should().BeTrue();

        // 3. ListBucketsAsync
        var dummyReq = new S3Request("GET", "/", null!, null!, Stream.Null);
        var buckets = await _backend.ListBucketsService!.ListBucketsAsync(dummyReq);
        buckets.Buckets.BucketList.Should().Contain(b => b.Name == "my-bucket");

        // 4. GetBucketLocationAsync
        var loc = await _backend.GetBucketLocationService!.GetBucketLocationAsync("my-bucket");
        loc.Should().NotBeNull();

        // 5. Bucket ACL
        var acl = await _backend.GetBucketAclService!.GetBucketAclAsync("my-bucket");
        acl.Should().NotBeNull();
        await _backend.SetBucketAclService!.SetBucketAclAsync("my-bucket", new AccessControlPolicy());
        await _backend.DeleteBucketAclService!.DeleteBucketAclAsync("my-bucket");

        // 6. Bucket Tags
        var actNoTags = async () => await _backend.GetBucketTagsService!.GetBucketTagsAsync("my-bucket");
        (await actNoTags.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchTagSet);

        var newTags = new Tagging(new TagSet(new List<Tag> { new Tag("k1", "v1") }));
        await _backend.SetBucketTagsService!.SetBucketTagsAsync("my-bucket", newTags);
        var retrievedTags = await _backend.GetBucketTagsService!.GetBucketTagsAsync("my-bucket");
        retrievedTags.Tags.Tags.Should().Contain(t => t.Key == "k1" && t.Value == "v1");
        await _backend.DeleteBucketTagsService!.DeleteBucketTagsAsync("my-bucket");

        // 7. Bucket Versioning
        var ver = await _backend.GetBucketVersioningService!.GetBucketVersioningAsync("my-bucket");
        ver.Should().NotBeNull();
        var actVersioning = async () => await _backend.SetBucketVersioningService!.SetBucketVersioningAsync(
            "my-bucket",
            new VersioningConfiguration(VersioningStatusEnum.Enabled, MfaDeleteStatusEnum.Disabled));
        (await actVersioning.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NotImplemented);

        // 8. Bucket Website
        var actNoWeb = async () => await _backend.GetBucketWebsiteService!.GetBucketWebsiteAsync("my-bucket");
        (await actNoWeb.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchWebsiteConfiguration);

        var webConfig = new WebsiteConfiguration(new RedirectAllRequestsTo("example.com", ProtocolEnum.Https), new IndexDocument("index.html"), new ErrorDocument("error.html"), new RoutingRules());
        await _backend.SetBucketWebsiteService!.SetBucketWebsiteAsync("my-bucket", webConfig);
        var retrievedWeb = await _backend.GetBucketWebsiteService!.GetBucketWebsiteAsync("my-bucket");
        retrievedWeb.IndexDocument.Suffix.Should().Be("index.html");
        await _backend.DeleteBucketWebsiteService!.DeleteBucketWebsiteAsync("my-bucket");

        // 9. Bucket Logging
        var logging = await _backend.GetBucketLoggingService!.GetBucketLoggingAsync("my-bucket");
        logging.Should().NotBeNull();
        await _backend.SetBucketLoggingService!.SetBucketLoggingAsync("my-bucket", new BucketLoggingStatus(new LoggingEnabled("logs", "access/", new TargetGrants())));

        // 10. DeleteBucketAsync non-existent bucket throws NoSuchBucket
        var actDelMissing = async () => await _backend.DeleteBucketService!.DeleteBucketAsync("ghost-bucket");
        (await actDelMissing.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        // 11. DeleteBucketAsync on empty bucket succeeds
        await _backend.DeleteBucketService!.DeleteBucketAsync("my-bucket");
        (await _backend.BucketExistsService!.BucketExistsAsync("my-bucket")).Should().BeFalse();
    }

    [TestMethod]
    public async Task Object_CRUD_Range_And_Copy_Operations()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("files", null);

        // GetObject on non-existent object throws NoSuchKey
        var actMissing = async () => await _backend.GetObjectService!.GetObjectAsync("files", "ghost.txt");
        (await actMissing.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        (await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("files", "ghost.txt")).Should().BeNull();

        // PutObjectAsync with metadata
        byte[] data = Encoding.UTF8.GetBytes("0123456789abcdefghij");
        using var putStream = new MemoryStream(data);
        var metadata = new Dictionary<string, string> { ["author"] = "tester" };
        string etag = await _backend.PutObjectService!.PutObjectAsync("files", "sample.txt", putStream, data.Length, "text/plain", metadata);
        etag.Should().NotBeNullOrEmpty();

        // GetObjectMetadataAsync
        var meta = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("files", "sample.txt");
        meta.Should().NotBeNull();
        meta!.Size.Should().Be(data.Length);
        meta.ContentType.Should().Be("text/plain");

        // GetObjectAsync full
        using (var obj = await _backend.GetObjectService!.GetObjectAsync("files", "sample.txt"))
        {
            obj.ContentLength.Should().Be(data.Length);
            using var ms = new MemoryStream();
            await obj.Stream.CopyToAsync(ms);
            ms.ToArray().Should().BeEquivalentTo(data);
        }

        // GetObjectAsync range
        using (var rangeObj = await _backend.GetObjectService!.GetObjectAsync("files", "sample.txt", rangeStart: 2, rangeEnd: 5))
        {
            rangeObj.ContentLength.Should().Be(4);
            using var rangeMs = new MemoryStream();
            await rangeObj.Stream.CopyToAsync(rangeMs);
            Encoding.UTF8.GetString(rangeMs.ToArray()).Should().Be("2345");
        }

        // CopyObjectAsync
        await _backend.CreateBucketService!.CreateBucketAsync("dest-files", null);
        var copyResult = await _backend.CopyObjectService!.CopyObjectAsync("files", "sample.txt", "dest-files", "copied.txt");
        copyResult.ETag.Should().NotBeNullOrEmpty();

        var copiedMeta = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("dest-files", "copied.txt");
        copiedMeta.Should().NotBeNull();
        copiedMeta!.Size.Should().Be(data.Length);

        // DeleteMultipleObjectsAsync
        var deleteMultiple = new DeleteMultiple(
            false,
            new List<SharpS3.Models.Object> { new SharpS3.Models.Object("sample.txt") });
        var deleteResult = await _backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("files", deleteMultiple);
        deleteResult.DeletedObjects.Count.Should().Be(1);

        // DeleteObjectAsync
        await _backend.DeleteObjectService!.DeleteObjectAsync("dest-files", "copied.txt");
        (await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("dest-files", "copied.txt")).Should().BeNull();
    }

    [TestMethod]
    public async Task Object_Tags_Acl_LegalHold_Retention_Restore()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("obj-props", null);
        using var ms = new MemoryStream(new byte[] { 1, 2, 3 });
        await _backend.PutObjectService!.PutObjectAsync("obj-props", "item.bin", ms, 3, "application/octet-stream");

        // Tags
        var tags = await _backend.GetObjectTagsService!.GetObjectTagsAsync("obj-props", "item.bin");
        tags.Should().NotBeNull();
        var newTags = new Tagging(new TagSet(new List<Tag> { new Tag("env", "staging") }));
        await _backend.SetObjectTagsService!.SetObjectTagsAsync("obj-props", "item.bin", newTags);
        (await _backend.GetObjectTagsService!.GetObjectTagsAsync("obj-props", "item.bin")).Tags.Tags.Should().Contain(t => t.Key == "env");
        await _backend.DeleteObjectTagsService!.DeleteObjectTagsAsync("obj-props", "item.bin");

        // ACL
        var acl = await _backend.GetObjectAclService!.GetObjectAclAsync("obj-props", "item.bin");
        acl.Should().NotBeNull();
        await _backend.SetObjectAclService!.SetObjectAclAsync("obj-props", "item.bin", new AccessControlPolicy());
        await _backend.DeleteObjectAclService!.DeleteObjectAclAsync("obj-props", "item.bin");

        _backend.GetLegalHoldService.Should().BeNull();
        _backend.SetLegalHoldService.Should().BeNull();
        _backend.GetRetentionService.Should().BeNull();
        _backend.SetRetentionService.Should().BeNull();
        _backend.ObjectRestore.Should().BeNull();
    }

    [TestMethod]
    public async Task Multipart_Upload_Workflow()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("multipart-bucket", null);

        // 1. Create upload
        var init = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("multipart-bucket", "large.bin");
        init.UploadId.Should().NotBeNullOrEmpty();

        // 2. UploadPartAsync
        byte[] p1Bytes = new byte[5 * 1024 * 1024];
        using var p1Stream = new MemoryStream(p1Bytes);
        string part1Etag = await _backend.UploadPartService!.UploadPartAsync("multipart-bucket", "large.bin", init.UploadId, 1, p1Stream, p1Bytes.Length);
        part1Etag.Should().NotBeNullOrEmpty();

        // 3. UploadPartCopyAsync from another existing object
        using var srcStream = new MemoryStream(Encoding.UTF8.GetBytes("Part 2 copied from src"));
        await _backend.PutObjectService!.PutObjectAsync("multipart-bucket", "source.bin", srcStream, 22, "text/plain");

        var copyPartResult = await _backend.UploadPartCopyService!.UploadPartCopyAsync(
            "multipart-bucket", "source.bin",
            "multipart-bucket", "large.bin",
            init.UploadId, 2, rangeStart: 0, rangeEnd: 10);
        copyPartResult.ETag.Should().NotBeNullOrEmpty();

        // 4. ListPartsAsync
        var parts = await _backend.ListPartsService!.ListPartsAsync("multipart-bucket", "large.bin", init.UploadId);
        parts.Parts.Count.Should().Be(2);

        // 5. ListMultipartUploadsAsync
        var uploads = await _backend.ListMultipartUploadsService!.ListMultipartUploadsAsync("multipart-bucket");
        uploads.Uploads.Should().Contain(u => u.UploadId == init.UploadId);

        // 6. CompleteMultipartUploadAsync
        var complete = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new Part { PartNumber = 1, ETag = part1Etag },
                new Part { PartNumber = 2, ETag = copyPartResult.ETag }
            }
        };
        var completeResult = await _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("multipart-bucket", "large.bin", init.UploadId, complete);
        completeResult.ETag.Should().NotBeNullOrEmpty();

        // Verify the completed object exists
        var meta = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("multipart-bucket", "large.bin");
        meta.Should().NotBeNull();

        // 7. Abort upload on new upload
        var init2 = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("multipart-bucket", "abandon.bin");
        await _backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("multipart-bucket", "abandon.bin", init2.UploadId);
    }

    [TestMethod]
    public async Task ListObjects_Pagination_Prefix_And_Versions()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("list-bucket", null);
        for (int i = 0; i < 5; i++)
        {
            using var data = new MemoryStream(new byte[] { (byte)i });
            await _backend.PutObjectService!.PutObjectAsync("list-bucket", $"prefix/file{i}.txt", data, 1, "text/plain");
        }
        using var rootData = new MemoryStream(new byte[] { 99 });
        await _backend.PutObjectService!.PutObjectAsync("list-bucket", "rootfile.txt", rootData, 1, "text/plain");

        // ListObjects with prefix and delimiter
        var qParams = new Dictionary<string, string> { ["prefix"] = "prefix/", ["delimiter"] = "/" };
        var req = new S3Request("GET", "/list-bucket", qParams, new Dictionary<string, string[]>(), Stream.Null);
        var listResult = await _backend.ListObjectsService!.ListObjectsAsync("list-bucket", req);
        listResult.Contents.Count.Should().Be(5);

        // ListObjectVersionsAsync
        var versions = await _backend.ListObjectVersionsService!.ListObjectVersionsAsync("list-bucket");
        versions.Versions.Count.Should().BeGreaterThanOrEqualTo(6);
    }

    [TestMethod]
    public void IsEmptyDirectory_ChecksCorrectly_AndHandlesExceptions()
    {
        // 1. Non-existent directory returns false (caught exception)
        string nonExistent = Path.Combine(_tempDir, "does-not-exist-" + Guid.NewGuid().ToString("N"));
        FileSystemStorageBackend.IsEmptyDirectory(nonExistent).Should().BeFalse();

        // 2. Empty directory returns true
        string emptyDir = Path.Combine(_tempDir, "empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyDir);
        FileSystemStorageBackend.IsEmptyDirectory(emptyDir).Should().BeTrue();

        // 3. Directory with only .s3meta.xml returns true
        string metaOnlyDir = Path.Combine(_tempDir, "meta-only-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(metaOnlyDir);
        File.WriteAllText(Path.Combine(metaOnlyDir, "test.s3meta.xml"), "<meta/>");
        FileSystemStorageBackend.IsEmptyDirectory(metaOnlyDir).Should().BeTrue();

        // 4. Directory with only .s3bucket.xml returns true
        string bucketMetaOnlyDir = Path.Combine(_tempDir, "bucket-meta-only-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(bucketMetaOnlyDir);
        File.WriteAllText(Path.Combine(bucketMetaOnlyDir, ".s3bucket.xml"), "<meta/>");
        FileSystemStorageBackend.IsEmptyDirectory(bucketMetaOnlyDir).Should().BeTrue();

        // 5. Directory with standard file returns false
        string nonEmptydir = Path.Combine(_tempDir, "nonempty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(nonEmptydir);
        File.WriteAllText(Path.Combine(nonEmptydir, "file.txt"), "content");
        FileSystemStorageBackend.IsEmptyDirectory(nonEmptydir).Should().BeFalse();
    }

    [TestMethod]
    public async Task WriteBucketMeta_WritesCorrectly_AndHandlesExceptionsGracefully()
    {
        string bucketDir = Path.Combine(_tempDir, "test-write-bmeta");
        Directory.CreateDirectory(bucketDir);

        // 1. Successful write and read
        var meta = new BucketMetadata
        {
            Tags = new Tagging(new TagSet(new List<Tag> { new Tag("k", "v") }))
        };
        _backend.WriteBucketMeta(bucketDir, meta);
        var read = _backend.ReadBucketMeta(bucketDir);
        read.Tags.Should().NotBeNull();
        read.Tags!.Tags.Tags.Should().Contain(t => t.Key == "k" && t.Value == "v");

        // 2. Exception handling when .s3bucket.xml is a directory
        string conflictBucket = Path.Combine(_tempDir, "conflict-bmeta");
        Directory.CreateDirectory(conflictBucket);
        Directory.CreateDirectory(Path.Combine(conflictBucket, ".s3bucket.xml"));

        Action actDirect = () => _backend.WriteBucketMeta(conflictBucket, meta);
        actDirect.Should().Throw<IOException>();

        // 3. Public API SetBucketAclAsync triggers WriteBucketMeta with exception handling
        await _backend.CreateBucketService!.CreateBucketAsync("acl-err-bucket", null);
        string bPath = Path.Combine(_tempDir, "acl-err-bucket");
        File.Delete(Path.Combine(bPath, ".s3bucket.xml"));
        Directory.CreateDirectory(Path.Combine(bPath, ".s3bucket.xml"));

        var actApi = async () => await _backend.SetBucketAclService!.SetBucketAclAsync("acl-err-bucket", new AccessControlPolicy());
        await actApi.Should().ThrowAsync<IOException>();
    }

    [TestMethod]
    public async Task WriteMeta_WritesCorrectly_AndHandlesExceptionsGracefully()
    {
        string objPath = Path.Combine(_tempDir, "test-write-ometa");

        // 1. Successful write and read
        var meta = new FileMetadata
        {
            ContentType = "text/plain",
            ETag = "\"12345\""
        };
        _backend.WriteMeta(objPath, meta);
        var read = _backend.ReadMeta(objPath);
        read.Should().NotBeNull();
        read!.ContentType.Should().Be("text/plain");
        read.ETag.Should().Be("\"12345\"");

        // 2. Exception handling when metaPath (.s3meta.xml) is a directory
        string conflictObj = Path.Combine(_tempDir, "conflict-ometa");
        Directory.CreateDirectory(conflictObj + ".s3meta.xml");

        Action actDirect = () => _backend.WriteMeta(conflictObj, meta);
        actDirect.Should().Throw<IOException>();

        // 3. Public API SetObjectTagsAsync triggers WriteMeta with exception handling
        await _backend.CreateBucketService!.CreateBucketAsync("obj-err-bucket", null);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("hello"));
        await _backend.PutObjectService!.PutObjectAsync("obj-err-bucket", "item.txt", stream, 5, "text/plain");

        string metaFilePath = Path.Combine(_tempDir, "obj-err-bucket", "item.txt.s3meta.xml");
        File.Delete(metaFilePath);
        Directory.CreateDirectory(metaFilePath);

        var actApi = async () => await _backend.SetObjectTagsService!.SetObjectTagsAsync(
            "obj-err-bucket",
            "item.txt",
            new Tagging(new TagSet(new List<Tag> { new Tag("env", "test") })));
        await actApi.Should().ThrowAsync<IOException>();
    }

    [TestMethod]
    public async Task DeleteObjectAsync_PruneEmptyParentDirectories_WhenDirectoryDeleteThrowsAndDirectoryStillExists_HandlesExceptionAndBreaks()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("prune-err-bucket", null);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("content"));
        await _backend.PutObjectService!.PutObjectAsync("prune-err-bucket", "dir1/dir2/file.txt", stream, 7, "text/plain");

        string dir2Path = Path.Combine(_tempDir, "prune-err-bucket", "dir1", "dir2");
        string filePath = Path.Combine(dir2Path, "file.txt");
        File.Exists(filePath).Should().BeTrue();

        _backend.DirectoryDeleter = dir => throw new IOException("Locked directory or access denied");
        try
        {
            var act = async () => await _backend.DeleteObjectService!.DeleteObjectAsync("prune-err-bucket", "dir1/dir2/file.txt");
            await act.Should().NotThrowAsync();

            File.Exists(filePath).Should().BeFalse();
            Directory.Exists(dir2Path).Should().BeTrue();
            Directory.Exists(Path.Combine(_tempDir, "prune-err-bucket", "dir1")).Should().BeTrue();
        }
        finally
        {
            _backend.DirectoryDeleter = null;
        }
    }

    [TestMethod]
    public async Task DeleteObjectAsync_PruneEmptyParentDirectories_WhenDirectoryDeleteThrowsAndDirectoryNoLongerExists_ContinuesPruningParent()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("prune-deleted-bucket", null);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("content"));
        await _backend.PutObjectService!.PutObjectAsync("prune-deleted-bucket", "p1/p2/file.txt", stream, 7, "text/plain");

        string p2Path = Path.Combine(_tempDir, "prune-deleted-bucket", "p1", "p2");
        string p1Path = Path.Combine(_tempDir, "prune-deleted-bucket", "p1");

        // Simulate concurrent deletion where p2 was deleted but delegate throws DirectoryNotFoundException
        bool delegateCalled = false;
        _backend.DirectoryDeleter = dir =>
        {
            if (dir == p2Path && !delegateCalled)
            {
                delegateCalled = true;
                Directory.Delete(dir);
                throw new DirectoryNotFoundException("Simulated race condition");
            }
            Directory.Delete(dir);
        };

        try
        {
            var act = async () => await _backend.DeleteObjectService!.DeleteObjectAsync("prune-deleted-bucket", "p1/p2/file.txt");
            await act.Should().NotThrowAsync();

            Directory.Exists(p2Path).Should().BeFalse();
            Directory.Exists(p1Path).Should().BeFalse();
        }
        finally
        {
            _backend.DirectoryDeleter = null;
        }
    }

    [TestMethod]
    public async Task DeleteObjectAsync_PruneEmptyParentDirectories_OnReadOnlyDirectory_HandlesExceptionGracefully()
    {
        if (!OperatingSystem.IsWindows()) return;

        await _backend.CreateBucketService!.CreateBucketAsync("ro-bucket", null);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("content"));
        await _backend.PutObjectService!.PutObjectAsync("ro-bucket", "ro-parent/ro-child/file.txt", stream, 7, "text/plain");

        string childDir = Path.Combine(_tempDir, "ro-bucket", "ro-parent", "ro-child");
        File.SetAttributes(childDir, FileAttributes.ReadOnly);
        try
        {
            var act = async () => await _backend.DeleteObjectService!.DeleteObjectAsync("ro-bucket", "ro-parent/ro-child/file.txt");
            await act.Should().NotThrowAsync();

            Directory.Exists(childDir).Should().BeTrue();
        }
        finally
        {
            File.SetAttributes(childDir, FileAttributes.Normal);
        }
    }

    [TestMethod]
    public async Task PruneEmptyParentDirectories_DirectCall_PrunesEmptyHierarchySuccessfully()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("direct-bucket", null);
        string nestedDir = Path.Combine(_tempDir, "direct-bucket", "a", "b", "c");
        Directory.CreateDirectory(nestedDir);

        string objPath = Path.Combine(nestedDir, "obj.txt");
        _backend.PruneEmptyParentDirectories("direct-bucket", objPath, "a/b/c/obj.txt");

        Directory.Exists(Path.Combine(_tempDir, "direct-bucket", "a")).Should().BeFalse();
        Directory.Exists(Path.Combine(_tempDir, "direct-bucket")).Should().BeTrue();
    }

    [TestMethod]
    public async Task DeleteObjectAsync_DirectoryKey_WhenDirectoryDeleteThrows_HandlesExceptionGracefully()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("dirkey-err-bucket", null);
        string folderPath = Path.Combine(_tempDir, "dirkey-err-bucket", "folder");
        Directory.CreateDirectory(folderPath);

        using var stream = new MemoryStream(Array.Empty<byte>());
        await _backend.PutObjectService!.PutObjectAsync("dirkey-err-bucket", "folder/", stream, 0, "application/x-directory");

        _backend.DirectoryDeleter = dir => throw new IOException("Locked directory or access denied");
        try
        {
            var act = async () => await _backend.DeleteObjectService!.DeleteObjectAsync("dirkey-err-bucket", "folder/");
            await act.Should().ThrowAsync<IOException>();

            Directory.Exists(folderPath).Should().BeTrue();
        }
        finally
        {
            _backend.DirectoryDeleter = null;
        }
    }

    [TestMethod]
    public async Task DeleteObjectAsync_DirectoryKey_OnReadOnlyDirectory_HandlesExceptionGracefully()
    {
        if (!OperatingSystem.IsWindows()) return;

        await _backend.CreateBucketService!.CreateBucketAsync("dirkey-ro-bucket", null);
        string folderPath = Path.Combine(_tempDir, "dirkey-ro-bucket", "ro-folder");
        Directory.CreateDirectory(folderPath);

        using var stream = new MemoryStream(Array.Empty<byte>());
        await _backend.PutObjectService!.PutObjectAsync("dirkey-ro-bucket", "ro-folder/", stream, 0, "application/x-directory");

        File.SetAttributes(folderPath, FileAttributes.ReadOnly);
        try
        {
            var act = async () => await _backend.DeleteObjectService!.DeleteObjectAsync("dirkey-ro-bucket", "ro-folder/");
            await act.Should().ThrowAsync<IOException>();

            Directory.Exists(folderPath).Should().BeTrue();
        }
        finally
        {
            File.SetAttributes(folderPath, FileAttributes.Normal);
        }
    }

    [TestMethod]
    public async Task Bucket_NonExistent_ThrowsNoSuchBucket_AllOperations()
    {
        string nonBucket = "non-existent-bucket-" + Guid.NewGuid().ToString("N");
        var req = new S3Request("GET", "/", null!, null!, Stream.Null);

        (await new Func<Task>(() => _backend.DeleteBucketService!.DeleteBucketAsync(nonBucket)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.GetBucketLocationService!.GetBucketLocationAsync(nonBucket)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.ListObjectsService!.ListObjectsAsync(nonBucket, req)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.ListObjectVersionsService!.ListObjectVersionsAsync(nonBucket)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.GetBucketAclService!.GetBucketAclAsync(nonBucket)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.SetBucketAclService!.SetBucketAclAsync(nonBucket, new AccessControlPolicy())).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.DeleteBucketAclService!.DeleteBucketAclAsync(nonBucket)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.GetBucketTagsService!.GetBucketTagsAsync(nonBucket)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.SetBucketTagsService!.SetBucketTagsAsync(nonBucket, new Tagging())).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.DeleteBucketTagsService!.DeleteBucketTagsAsync(nonBucket)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.GetBucketVersioningService!.GetBucketVersioningAsync(nonBucket)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.SetBucketVersioningService!.SetBucketVersioningAsync(nonBucket, new VersioningConfiguration())).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.GetBucketWebsiteService!.GetBucketWebsiteAsync(nonBucket)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.SetBucketWebsiteService!.SetBucketWebsiteAsync(nonBucket, new WebsiteConfiguration())).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.DeleteBucketWebsiteService!.DeleteBucketWebsiteAsync(nonBucket)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.GetBucketLoggingService!.GetBucketLoggingAsync(nonBucket)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        (await new Func<Task>(() => _backend.SetBucketLoggingService!.SetBucketLoggingAsync(nonBucket, new BucketLoggingStatus())).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);
    }

    [TestMethod]
    public async Task Object_NonExistent_ThrowsNoSuchKey_AllOperations()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("err-bucket", null);
        string missingKey = "missing-key.txt";

        (await new Func<Task>(() => _backend.GetObjectService!.GetObjectAsync("err-bucket", "missing-dir/")).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        (await new Func<Task>(() => _backend.CopyObjectService!.CopyObjectAsync("err-bucket", missingKey, "err-bucket", "dest.txt")).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        (await new Func<Task>(() => _backend.GetObjectTagsService!.GetObjectTagsAsync("err-bucket", missingKey)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        (await new Func<Task>(() => _backend.SetObjectTagsService!.SetObjectTagsAsync("err-bucket", missingKey, new Tagging())).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        (await new Func<Task>(() => _backend.DeleteObjectTagsService!.DeleteObjectTagsAsync("err-bucket", missingKey)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        (await new Func<Task>(() => _backend.GetObjectAclService!.GetObjectAclAsync("err-bucket", missingKey)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        (await new Func<Task>(() => _backend.SetObjectAclService!.SetObjectAclAsync("err-bucket", missingKey, new AccessControlPolicy())).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        (await new Func<Task>(() => _backend.DeleteObjectAclService!.DeleteObjectAclAsync("err-bucket", missingKey)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        (await new Func<Task>(() => _backend.UploadPartCopyService!.UploadPartCopyAsync("err-bucket", missingKey, "err-bucket", "dest.txt", "dummyUploadId", 1)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);
    }

    [TestMethod]
    public async Task Range_And_Copy_EdgeCases()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("range-bucket", null);
        byte[] bytes = Encoding.UTF8.GetBytes("0123456789ABCDEF");
        using var ms = new MemoryStream(bytes);
        await _backend.PutObjectService!.PutObjectAsync("range-bucket", "test.bin", ms, bytes.Length, "application/octet-stream");

        // 1. GetObjectAsync with only rangeStart (rangeEnd = null)
        var p1 = await _backend.GetObjectService!.GetObjectAsync("range-bucket", "test.bin", rangeStart: 10, rangeEnd: null);
        using (p1.Stream)
        {
            p1.ContentLength.Should().Be(6); // 16 - 10 = 6 bytes
            p1.RangeStart.Should().Be(10);
            p1.RangeEnd.Should().Be(15);
        }

        // 2. GetObjectAsync with only rangeEnd (rangeStart = null)
        var p2 = await _backend.GetObjectService!.GetObjectAsync("range-bucket", "test.bin", rangeStart: null, rangeEnd: 5);
        using (p2.Stream)
        {
            p2.ContentLength.Should().Be(6); // 0 to 5 = 6 bytes
            p2.RangeStart.Should().Be(0);
            p2.RangeEnd.Should().Be(5);
        }

        // 3. UploadPartCopyAsync range validations
        var up = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("range-bucket", "mp-dest.bin");

        // start < 0
        (await new Func<Task>(() => _backend.UploadPartCopyService!.UploadPartCopyAsync("range-bucket", "test.bin", "range-bucket", "mp-dest.bin", up.UploadId, 1, rangeStart: -1, rangeEnd: 5))
            .Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.InvalidRange);

        // start > end
        (await new Func<Task>(() => _backend.UploadPartCopyService!.UploadPartCopyAsync("range-bucket", "test.bin", "range-bucket", "mp-dest.bin", up.UploadId, 1, rangeStart: 8, rangeEnd: 4))
            .Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.InvalidRange);

        // start >= srcLength
        (await new Func<Task>(() => _backend.UploadPartCopyService!.UploadPartCopyAsync("range-bucket", "test.bin", "range-bucket", "mp-dest.bin", up.UploadId, 1, rangeStart: 100, rangeEnd: 200))
            .Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.InvalidRange);

        // end >= srcLength (clamped)
        var copyPartRes = await _backend.UploadPartCopyService!.UploadPartCopyAsync("range-bucket", "test.bin", "range-bucket", "mp-dest.bin", up.UploadId, 1, rangeStart: 10, rangeEnd: 999);
        copyPartRes.ETag.Should().NotBeNullOrEmpty();
    }

    [TestMethod]
    public async Task Metadata_Serialization_And_Prefix_Tests()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("meta-bucket", null);

        // Object with user metadata keys that already start with x-amz-meta- and some that do not
        var userMeta = new Dictionary<string, string>
        {
            ["x-amz-meta-custom"] = "val1",
            ["another"] = "val2"
        };
        byte[] bytes = Encoding.UTF8.GetBytes("meta-content");
        using var ms = new MemoryStream(bytes);
        await _backend.PutObjectService!.PutObjectAsync("meta-bucket", "obj.txt", ms, bytes.Length, "text/plain", userMeta);

        // Verify headers in both full and range GetObject
        var fullPayload = await _backend.GetObjectService!.GetObjectAsync("meta-bucket", "obj.txt");
        using (fullPayload.Stream)
        {
            fullPayload.Headers["x-amz-meta-custom"].Should().Be("val1");
            fullPayload.Headers["x-amz-meta-another"].Should().Be("val2");
        }

        var rangePayload = await _backend.GetObjectService!.GetObjectAsync("meta-bucket", "obj.txt", 0, 4);
        using (rangePayload.Stream)
        {
            rangePayload.Headers["x-amz-meta-custom"].Should().Be("val1");
            rangePayload.Headers["x-amz-meta-another"].Should().Be("val2");
        }

        // Directory object with metadata
        using var dirStream = new MemoryStream(Array.Empty<byte>());
        await _backend.PutObjectService!.PutObjectAsync("meta-bucket", "sub/", dirStream, 0, "application/x-directory", userMeta);
        var dirPayload = await _backend.GetObjectService!.GetObjectAsync("meta-bucket", "sub/");
        dirPayload.Headers["x-amz-meta-custom"].Should().Be("val1");
        dirPayload.Headers["x-amz-meta-another"].Should().Be("val2");

        // Object with metadata file on disk, but with null Tags, LegalHold, Retention, Acl
        var retrievedTags = await _backend.GetObjectTagsService!.GetObjectTagsAsync("meta-bucket", "obj.txt");
        retrievedTags.Should().NotBeNull();
        retrievedTags.Tags.Tags.Should().BeEmpty();
        (await _backend.GetObjectAclService!.GetObjectAclAsync("meta-bucket", "obj.txt")).Acl.Should().NotBeNull();

        // DeleteObjectTagsAsync and DeleteObjectAclAsync when meta exists
        await _backend.DeleteObjectTagsService!.DeleteObjectTagsAsync("meta-bucket", "obj.txt");
        await _backend.DeleteObjectAclService!.DeleteObjectAclAsync("meta-bucket", "obj.txt");

        // FileMetadata class direct unit test for UserMetadata null branches
        var fileMeta = new FileMetadata();
        fileMeta.UserMetadata = null!;
        fileMeta.UserMetadataEntries.Should().BeEmpty();

        fileMeta.UserMetadataEntries = new[]
        {
            new MetadataEntry { Key = "k1", Value = null! },
            new MetadataEntry { Key = null!, Value = "ignored" }
        };
        fileMeta.UserMetadata.Should().ContainKey("k1");
        fileMeta.UserMetadata["k1"].Should().Be(string.Empty);
    }

    [TestMethod]
    public async Task Multipart_And_Directory_EdgeCases()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("edge-bucket", null);

        // UploadPartAsync & ListPartsAsync on missing uploadId
        string badUploadId = "non-existent-upload-id";
        using var dummyStream = new MemoryStream(new byte[] { 1, 2, 3 });
        (await new Func<Task>(() => _backend.UploadPartService!.UploadPartAsync("edge-bucket", "k", badUploadId, 1, dummyStream, 3)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        (await new Func<Task>(() => _backend.ListPartsService!.ListPartsAsync("edge-bucket", "k", badUploadId)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        // ListPartsAsync where .part exists without .etag file
        var upload = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("edge-bucket", "k");
        using var partMs = new MemoryStream(new byte[] { 1, 2, 3 });
        await _backend.UploadPartService!.UploadPartAsync("edge-bucket", "k", upload.UploadId, 1, partMs, 3);

        // Manually delete the .etag file
        string partPath = Path.Combine(_uploadsDir, upload.UploadId, "1.part");
        string etagPath = partPath + ".etag";
        if (File.Exists(etagPath)) File.Delete(etagPath);

        var listParts = await _backend.ListPartsService!.ListPartsAsync("edge-bucket", "k", upload.UploadId);
        listParts.Parts.Should().ContainSingle(p => p.PartNumber == 1 && p.ETag == "\"\"");

        // CopyObjectAsync directory to directory
        using var emptyMs = new MemoryStream(Array.Empty<byte>());
        await _backend.PutObjectService!.PutObjectAsync("edge-bucket", "srcdir/", emptyMs, 0, "application/x-directory");
        var copyRes = await _backend.CopyObjectService!.CopyObjectAsync("edge-bucket", "srcdir/", "edge-bucket", "destdir/");
        copyRes.ETag.Should().Be("\"d41d8cd98f00b204e9800998ecf8427e\"");

        // CopyObjectAsync directory with custom metadata
        var dirCustomMeta = new Dictionary<string, string> { ["dir-key"] = "dir-val" };
        var copyDirRes = await _backend.CopyObjectWithMetadataService!.CopyObjectAsync("edge-bucket", "srcdir/", "edge-bucket", "destdir-meta/", dirCustomMeta);
        copyDirRes.Should().NotBeNull();
        var destDirMeta = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("edge-bucket", "destdir-meta/");
        destDirMeta!.Metadata.Should().ContainKey("dir-key");

        // CopyObjectAsync file with custom metadata
        using var fileMs = new MemoryStream(new byte[] { 1, 2, 3 });
        await _backend.PutObjectService!.PutObjectAsync("edge-bucket", "source-file.txt", fileMs, 3, "text/plain");
        var fileCustomMeta = new Dictionary<string, string> { ["file-key"] = "file-val" };
        var copyFileRes = await _backend.CopyObjectWithMetadataService!.CopyObjectAsync("edge-bucket", "source-file.txt", "edge-bucket", "dest-file-meta.txt", fileCustomMeta);
        copyFileRes.Should().NotBeNull();
        var destFileMeta = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("edge-bucket", "dest-file-meta.txt");
        destFileMeta!.Metadata.Should().ContainKey("file-key");

        // GetObjectMetadataAsync for non-existent directory
        var nonExistentDirMeta = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("edge-bucket", "no-such-dir/");
        nonExistentDirMeta.Should().BeNull();

        // DeleteMultipleObjectsAsync with null request or empty objects
        var delNullRes = await _backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("edge-bucket", null!);
        delNullRes.DeletedObjects.Should().BeEmpty();

        var delNullObjectsRes = await _backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("edge-bucket", new DeleteMultiple());
        delNullObjectsRes.DeletedObjects.Should().BeEmpty();
    }

    [TestMethod]
    public async Task More_EdgeCases_For_BranchCoverage()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("edge2-bucket", null);

        // 1. Set & Get Tags, LegalHold, Retention, Acl (exercising meta != null && property != null)
        byte[] b = Encoding.UTF8.GetBytes("edge2");
        using var ms = new MemoryStream(b);
        await _backend.PutObjectService!.PutObjectAsync("edge2-bucket", "obj2.txt", ms, b.Length, "text/plain");

        // Object with NO meta file on disk: test Set on fresh object (ReadMeta returns null branch)
        string freshKey = "fresh.txt";
        using var msFresh = new MemoryStream(b);
        await _backend.PutObjectService!.PutObjectAsync("edge2-bucket", freshKey, msFresh, b.Length, "text/plain");
        string aclKey = "fresh-acl.txt";
        using (var msAcl = new MemoryStream(b)) await _backend.PutObjectService!.PutObjectAsync("edge2-bucket", aclKey, msAcl, b.Length, "text/plain");
        string aclMeta = Path.Combine(_tempDir, "edge2-bucket", aclKey + ".s3meta.xml");
        if (File.Exists(aclMeta)) File.Delete(aclMeta);
        await _backend.SetObjectAclService!.SetObjectAclAsync("edge2-bucket", aclKey, new AccessControlPolicy(new Owner("id", "name"), new AccessControlList()));
        (await _backend.GetObjectAclService!.GetObjectAclAsync("edge2-bucket", aclKey)).Owner.ID.Should().Be("id");

        var tags = new Tagging(new TagSet(new List<Tag> { new Tag("k", "v") }));
        await _backend.SetObjectTagsService!.SetObjectTagsAsync("edge2-bucket", aclKey, tags);
        (await _backend.GetObjectTagsService!.GetObjectTagsAsync("edge2-bucket", aclKey)).Tags.Tags.Should().ContainSingle();

        // 2. GetObjectAsync and ListObjectVersionsAsync on file without .s3meta.xml
        string noMetaKey = "no-meta.txt";
        using var msNoMeta = new MemoryStream(b);
        await _backend.PutObjectService!.PutObjectAsync("edge2-bucket", noMetaKey, msNoMeta, b.Length, null);
        string noMetaFilePath = Path.Combine(_tempDir, "edge2-bucket", noMetaKey + ".s3meta.xml");
        if (File.Exists(noMetaFilePath)) File.Delete(noMetaFilePath);

        var pNoMeta = await _backend.GetObjectService!.GetObjectAsync("edge2-bucket", noMetaKey);
        using (pNoMeta.Stream) { pNoMeta.ContentType.Should().Be(Constants.ContentTypeOctetStream); }

        var pRangeNoMeta = await _backend.GetObjectService!.GetObjectAsync("edge2-bucket", noMetaKey, 0, 2);
        using (pRangeNoMeta.Stream) { pRangeNoMeta.ContentType.Should().Be(Constants.ContentTypeOctetStream); }

        var versions = await _backend.ListObjectVersionsService!.ListObjectVersionsAsync("edge2-bucket");
        versions.Versions.Should().Contain(v => v.Key == noMetaKey);

        // CopyObjectAsync from source with no meta
        await _backend.CopyObjectService!.CopyObjectAsync("edge2-bucket", noMetaKey, "edge2-bucket", "copied-no-meta.txt");

        // 3. PutObjectAsync directory without metadata
        using var emptyDirStream = new MemoryStream(Array.Empty<byte>());
        await _backend.PutObjectService!.PutObjectAsync("edge2-bucket", "nullmeta-dir/", emptyDirStream, 0, null, null);
        var dirMeta = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("edge2-bucket", "nullmeta-dir/");
        dirMeta.Should().NotBeNull();

        // Directory without .s3meta.xml: delete meta and call GetObject & ListObjects
        string dirMetaPath = Path.Combine(_tempDir, "edge2-bucket", "nullmeta-dir.s3meta.xml");
        if (File.Exists(dirMetaPath)) File.Delete(dirMetaPath);

        var dirPayload = await _backend.GetObjectService!.GetObjectAsync("edge2-bucket", "nullmeta-dir/");
        dirPayload.ContentType.Should().Be("application/x-directory");

        // CopyObjectAsync directory to directory when source directory has no metadata
        await _backend.CopyObjectService!.CopyObjectAsync("edge2-bucket", "nullmeta-dir/", "edge2-bucket", "dest-nullmeta-dir/");

        // 4. Corrupted XML files handling
        string bucketMetaFile = Path.Combine(_tempDir, "edge2-bucket", ".s3bucket.xml");
        File.WriteAllText(bucketMetaFile, "<INVALID XML");
        Action readBucketMeta = () => _backend.ReadBucketMeta(Path.Combine(_tempDir, "edge2-bucket"));
        readBucketMeta.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.InternalError);

        string corruptObjMeta = Path.Combine(_tempDir, "edge2-bucket", "corrupt.txt.s3meta.xml");
        File.WriteAllText(corruptObjMeta, "<INVALID XML");
        Action readObjectMeta = () => _backend.ReadMeta(Path.Combine(_tempDir, "edge2-bucket", "corrupt.txt"));
        readObjectMeta.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.InternalError);
    }

    [TestMethod]
    public async Task Invalid_Bucket_Names_And_Path_Traversal_Defense()
    {
        // 1. Invalid bucket names throw InvalidBucketName
        string[] invalidBucketNames = new[]
        {
            "",
            "   ",
            ".",
            "..",
            "a/b",
            "a\\b",
            "inv?name",
            "inv*name",
            "../escape",
            "..\\escape"
        };

        foreach (var badBucket in invalidBucketNames)
        {
            (await new Func<Task>(() => _backend.BucketExistsService!.BucketExistsAsync(badBucket)).Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);

            (await new Func<Task>(() => _backend.CreateBucketService!.CreateBucketAsync(badBucket, null)).Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);

            (await new Func<Task>(() => _backend.ListMultipartUploadsService!.ListMultipartUploadsAsync(badBucket)).Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);

            (await new Func<Task>(() => _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(badBucket, "key")).Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);
        }

        // 2. Dot-dot segments are encoded as literal S3 key segments.
        await _backend.CreateBucketService!.CreateBucketAsync("trav-bucket", null);
        string[] traversalKeys = new[]
        {
            "../outside.txt",
            "../../etc/passwd",
            "dir/../../outside.txt",
            "../trav-bucket-sibling/file.txt"
        };

        foreach (var badKey in traversalKeys)
        {
            (await new Func<Task>(() => _backend.GetObjectService!.GetObjectAsync("trav-bucket", badKey)).Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

            using var s = new MemoryStream(new byte[] { 1 });
            await _backend.PutObjectService!.PutObjectAsync("trav-bucket", badKey, s, 1, "text/plain");
            (await _backend.GetObjectService!.GetObjectAsync("trav-bucket", badKey)).Dispose();
            await _backend.DeleteObjectService!.DeleteObjectAsync("trav-bucket", badKey);
        }

        // Key = "" resolves to bucket path and triggers fullPath.Equals(bPath) branch
        var emptyKeyMeta = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("trav-bucket", "");
        emptyKeyMeta.Should().NotBeNull();
        emptyKeyMeta!.ContentType.Should().Be("application/x-directory");
    }

    [TestMethod]
    public async Task ListObjects_With_Delimiter_CommonPrefixes_And_Pagination()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("delim-bucket", null);

        // Put objects across different virtual folders to test delimiter prefix rollup and deduplication
        byte[] b = new byte[] { 1, 2, 3 };
        using (var s1 = new MemoryStream(b)) await _backend.PutObjectService!.PutObjectAsync("delim-bucket", "photos/2026/01.jpg", s1, b.Length, "image/jpeg");
        using (var s2 = new MemoryStream(b)) await _backend.PutObjectService!.PutObjectAsync("delim-bucket", "photos/2026/02.jpg", s2, b.Length, "image/jpeg");
        using (var s3 = new MemoryStream(b)) await _backend.PutObjectService!.PutObjectAsync("delim-bucket", "photos/2025/12.jpg", s3, b.Length, "image/jpeg");
        using (var s4 = new MemoryStream(b)) await _backend.PutObjectService!.PutObjectAsync("delim-bucket", "photos/root.jpg", s4, b.Length, "image/jpeg");

        // 1. Delimiter test: common prefixes rollup and seenPrefixes deduplication
        var qParams = new Dictionary<string, string> { ["prefix"] = "photos/", ["delimiter"] = "/" };
        var req = new S3Request("GET", "/delim-bucket", qParams, new Dictionary<string, string[]>(), Stream.Null);
        var result = await _backend.ListObjectsService!.ListObjectsAsync("delim-bucket", req);

        result.CommonPrefixes.Should().HaveCount(2);
        result.CommonPrefixes.Select(cp => cp.Prefix).Should().Contain(new[] { "photos/2025/", "photos/2026/" });
        result.Contents.Should().ContainSingle(c => c.Key == "photos/root.jpg");

        // 2. Marker pagination (V1) where some items <= marker and some > marker
        var markerParams = new Dictionary<string, string>
        {
            ["prefix"] = "photos/",
            ["delimiter"] = "/",
            ["marker"] = "photos/2025/"
        };
        var markerReq = new S3Request("GET", "/delim-bucket", markerParams, new Dictionary<string, string[]>(), Stream.Null);
        var markerResult = await _backend.ListObjectsService!.ListObjectsAsync("delim-bucket", markerReq);

        markerResult.CommonPrefixes.Should().ContainSingle(cp => cp.Prefix == "photos/2026/");
        markerResult.Contents.Should().ContainSingle(c => c.Key == "photos/root.jpg");

        // 3. V2 pagination with start-after
        var v2Params = new Dictionary<string, string>
        {
            ["list-type"] = "2",
            ["prefix"] = "photos/",
            ["delimiter"] = "/",
            ["start-after"] = "photos/2025/"
        };
        var v2Req = new S3Request("GET", "/delim-bucket", v2Params, new Dictionary<string, string[]>(), Stream.Null);
        var v2Result = await _backend.ListObjectsService!.ListObjectsAsync("delim-bucket", v2Req);

        v2Result.CommonPrefixes.Should().ContainSingle(cp => cp.Prefix == "photos/2026/");
        v2Result.KeyCount.Should().Be(2); // 1 common prefix + 1 content
    }

    [TestMethod]
    public async Task ListObjects_NonEmptyDirectory_With_MetaFile_And_Pagination()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("nonempty-dir-bucket", null);

        // Create explicit directory object
        using var emptyDirStream = new MemoryStream(Array.Empty<byte>());
        await _backend.PutObjectService!.PutObjectAsync("nonempty-dir-bucket", "explicit-dir/", emptyDirStream, 0, "application/x-directory");

        // Put a file inside it, so explicit-dir is not empty, but explicit-dir.s3meta.xml exists
        using var fileStream = new MemoryStream(new byte[] { 42 });
        await _backend.PutObjectService!.PutObjectAsync("nonempty-dir-bucket", "explicit-dir/item.txt", fileStream, 1, "text/plain");

        // Put a file inside implicit-dir directly so implicit-dir is not empty and has NO .s3meta.xml
        using var implicitStream = new MemoryStream(new byte[] { 99 });
        await _backend.PutObjectService!.PutObjectAsync("nonempty-dir-bucket", "implicit-dir/item.txt", implicitStream, 1, "text/plain");

        var req = new S3Request("GET", "/nonempty-dir-bucket", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        var listRes = await _backend.ListObjectsService!.ListObjectsAsync("nonempty-dir-bucket", req);

        listRes.Contents.Should().Contain(c => c.Key == "explicit-dir/");
        listRes.Contents.Should().Contain(c => c.Key == "explicit-dir/item.txt");
        listRes.Contents.Should().Contain(c => c.Key == "implicit-dir/item.txt");
        listRes.Contents.Should().NotContain(c => c.Key == "implicit-dir/");
    }

    [TestMethod]
    public async Task DeleteObjectAsync_DirectoryKey_CleanDelete_And_NonEmptySkip()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("del-dir-bucket", null);

        // 1. Empty directory deleted cleanly
        using var dirStream = new MemoryStream(Array.Empty<byte>());
        await _backend.PutObjectService!.PutObjectAsync("del-dir-bucket", "clean-folder/", dirStream, 0, "application/x-directory");

        string folderPath = Path.Combine(_tempDir, "del-dir-bucket", "clean-folder");
        Directory.Exists(folderPath).Should().BeTrue();

        await _backend.DeleteObjectService!.DeleteObjectAsync("del-dir-bucket", "clean-folder/");
        Directory.Exists(folderPath).Should().BeFalse();

        // 2. Non-empty directory: DeleteObjectAsync deletes directory meta but does not delete directory itself
        await _backend.PutObjectService!.PutObjectAsync("del-dir-bucket", "has-files/", dirStream, 0, "application/x-directory");
        using var itemStream = new MemoryStream(new byte[] { 1 });
        await _backend.PutObjectService!.PutObjectAsync("del-dir-bucket", "has-files/doc.txt", itemStream, 1, "text/plain");

        string hasFilesPath = Path.Combine(_tempDir, "del-dir-bucket", "has-files");
        Directory.Exists(hasFilesPath).Should().BeTrue();

        await _backend.DeleteObjectService!.DeleteObjectAsync("del-dir-bucket", "has-files/");
        Directory.Exists(hasFilesPath).Should().BeTrue();
        File.Exists(Path.Combine(hasFilesPath, "doc.txt")).Should().BeTrue();
        File.Exists(Path.Combine(_tempDir, "del-dir-bucket", "has-files.s3meta.xml")).Should().BeFalse();
    }

    [TestMethod]
    public async Task Metadata_NullMeta_And_Fallback_Handling()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("null-meta-bucket", null);

        // 1. Create an object and remove its .s3meta.xml to test meta == null branches in getters and deleters
        byte[] data = new byte[] { 10, 20, 30 };
        using var s = new MemoryStream(data);
        await _backend.PutObjectService!.PutObjectAsync("null-meta-bucket", "plain.bin", s, data.Length, "application/octet-stream");

        string metaPath = Path.Combine(_tempDir, "null-meta-bucket", "plain.bin.s3meta.xml");
        File.Delete(metaPath);
        File.Exists(metaPath).Should().BeFalse();

        var tags = await _backend.GetObjectTagsService!.GetObjectTagsAsync("null-meta-bucket", "plain.bin");
        tags.Should().NotBeNull();

        var acl = await _backend.GetObjectAclService!.GetObjectAclAsync("null-meta-bucket", "plain.bin");
        acl.Owner.ID.Should().Be("filesystem-owner-id");

        // Delete tags and ACL when meta == null does not throw
        await _backend.DeleteObjectTagsService!.DeleteObjectTagsAsync("null-meta-bucket", "plain.bin");
        await _backend.DeleteObjectAclService!.DeleteObjectAclAsync("null-meta-bucket", "plain.bin");

        // 2. Empty / xsi:nil .s3bucket.xml deserialization fallback
        string bPath = Path.Combine(_tempDir, "null-meta-bucket");
        string bMetaPath = Path.Combine(bPath, ".s3bucket.xml");
        File.WriteAllText(bMetaPath, "<BucketMetadata xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" />");

        var bMeta = _backend.ReadBucketMeta(bPath);
        bMeta.Should().NotBeNull();
        bMeta.Acl.Should().BeNull();

        // 3. Directory without meta file in GetObjectMetadataAsync
        string bareDir = Path.Combine(bPath, "bare-dir");
        Directory.CreateDirectory(bareDir);
        var dirMeta = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("null-meta-bucket", "bare-dir/");
        dirMeta.Should().NotBeNull();
        dirMeta!.ContentType.Should().Be("application/x-directory");
        dirMeta.ETag.Should().Be("\"d41d8cd98f00b204e9800998ecf8427e\"");

        // Directory with meta but null UserMetadata
        var customMeta = new FileMetadata
        {
            ContentType = "application/x-directory",
            UserMetadata = null!
        };
        _backend.WriteMeta(bareDir, customMeta);
        var dirMetaWithNullUserMeta = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("null-meta-bucket", "bare-dir/");
        dirMetaWithNullUserMeta.Should().NotBeNull();
        dirMetaWithNullUserMeta!.Metadata.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Multipart_Complete_NoSuchUpload_And_UploadPartCopy_NullRangeEnd()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("mp-edge-bucket", null);

        // 1. CompleteMultipartUpload on non-existent staging dir throws NoSuchUpload
        var actMissing = async () => await _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("mp-edge-bucket", "file.bin", "ghost-upload-999", new CompleteMultipartUpload());
        (await actMissing.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        // 2. UploadPartCopyAsync with rangeStart set and rangeEnd = null
        byte[] srcData = Encoding.UTF8.GetBytes("0123456789ABCDEF");
        using var srcStream = new MemoryStream(srcData);
        await _backend.PutObjectService!.PutObjectAsync("mp-edge-bucket", "source.bin", srcStream, srcData.Length, "application/octet-stream");

        var upload = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mp-edge-bucket", "dest.bin");
        var copyRes = await _backend.UploadPartCopyService!.UploadPartCopyAsync("mp-edge-bucket", "source.bin", "mp-edge-bucket", "dest.bin", upload.UploadId, 1, rangeStart: 10, rangeEnd: null);
        copyRes.ETag.Should().NotBeNullOrEmpty();

        var parts = await _backend.ListPartsService!.ListPartsAsync("mp-edge-bucket", "dest.bin", upload.UploadId);
        parts.Parts.Should().ContainSingle(p => p.PartNumber == 1 && p.Size == 6); // 16 - 10 = 6 bytes
    }

    [TestMethod]
    public async Task DeleteBucketAsync_BucketNotEmpty_ThrowsBucketNotEmpty()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("notempty-bucket", null);
        using var s = new MemoryStream(new byte[] { 1 });
        await _backend.PutObjectService!.PutObjectAsync("notempty-bucket", "file.txt", s, 1, "text/plain");

        (await new Func<Task>(() => _backend.DeleteBucketService!.DeleteBucketAsync("notempty-bucket")).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.BucketNotEmpty);
    }

    [TestMethod]
    public async Task DeleteBucket_RejectsPersistedInProgressMultipartUploads()
    {
        const string bucket = "multipart-delete-bucket";
        const string key = "pending-object";
        await _backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        var upload = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, key);

        var restartedBackend = new FileSystemStorageBackend(_tempDir, _uploadsDir);
        (await new Func<Task>(() => restartedBackend.DeleteBucketService!.DeleteBucketAsync(bucket)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.BucketNotEmpty);
        (await restartedBackend.BucketExistsService!.BucketExistsAsync(bucket)).Should().BeTrue();

        await restartedBackend.AbortMultipartUploadService!.AbortMultipartUploadAsync(bucket, key, upload.UploadId);
        await restartedBackend.DeleteBucketService!.DeleteBucketAsync(bucket);
        (await restartedBackend.BucketExistsService!.BucketExistsAsync(bucket)).Should().BeFalse();
    }

    [TestMethod]
    public async Task ReadBucketMeta_Valid_Corrupt_And_Missing()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("meta-test-bucket", null);
        string bPath = Path.Combine(_tempDir, "meta-test-bucket");
        string metaPath = Path.Combine(bPath, ".s3bucket.xml");

        // 1. Missing meta file
        File.Delete(metaPath);
        var metaMissing = _backend.ReadBucketMeta(bPath);
        metaMissing.Should().NotBeNull();
        metaMissing.Versioning.Should().BeNull();

        // 2. Valid meta file
        var metaToWrite = new BucketMetadata
        {
            Versioning = new VersioningConfiguration { Status = VersioningStatusEnum.Enabled }
        };
        _backend.WriteBucketMeta(bPath, metaToWrite);
        var metaRead = _backend.ReadBucketMeta(bPath);
        metaRead.Should().NotBeNull();
        metaRead.Versioning.Should().NotBeNull();
        metaRead.Versioning!.Status.Should().Be(VersioningStatusEnum.Enabled);

        // 3. Corrupt XML
        File.WriteAllText(metaPath, "<<<not-valid-xml>>>");
        Action readCorrupt = () => _backend.ReadBucketMeta(bPath);
        readCorrupt.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.InternalError);
    }

    [TestMethod]
    public async Task IsIncludedDirectory_And_ListObjectsAsync_DirectoryBranches()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("list-dirs-bucket", null);
        string bPath = Path.Combine(_tempDir, "list-dirs-bucket");

        // 1. Directory starting with "."
        string dotDir = Path.Combine(bPath, ".hidden");
        Directory.CreateDirectory(dotDir);
        _backend.IsIncludedDirectory(dotDir).Should().BeFalse();

        // 2. Empty directory
        string emptyDir = Path.Combine(bPath, "empty-dir");
        Directory.CreateDirectory(emptyDir);
        _backend.IsIncludedDirectory(emptyDir).Should().BeTrue();

        // 3. Non-empty directory with metadata file
        string metaDir = Path.Combine(bPath, "meta-dir");
        Directory.CreateDirectory(metaDir);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("sample"));
        await _backend.PutObjectService!.PutObjectAsync("list-dirs-bucket", "meta-dir/child.txt", stream, 6, "text/plain");
        File.WriteAllText(metaDir + ".s3meta.xml", "<FileMetadata><ContentType>application/x-directory</ContentType></FileMetadata>");
        _backend.IsIncludedDirectory(metaDir).Should().BeTrue();

        // 4. Non-empty directory without metadata file
        string plainDir = Path.Combine(bPath, "plain-dir");
        Directory.CreateDirectory(plainDir);
        using var stream2 = new MemoryStream(Encoding.UTF8.GetBytes("sample2"));
        await _backend.PutObjectService!.PutObjectAsync("list-dirs-bucket", "plain-dir/child.txt", stream2, 7, "text/plain");
        _backend.IsIncludedDirectory(plainDir).Should().BeFalse();

        // Run ListObjectsAsync to verify integration
        var req = new S3Request("GET", "/list-dirs-bucket", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        var result = await _backend.ListObjectsService!.ListObjectsAsync("list-dirs-bucket", req);
        result.Contents.Should().Contain(c => c.Key == "empty-dir/");
        result.Contents.Should().Contain(c => c.Key == "meta-dir/");
        result.Contents.Should().NotContain(c => c.Key == ".hidden/");
        result.Contents.Should().NotContain(c => c.Key == "plain-dir/");
    }

    [TestMethod]
    public async Task PutObjectAsync_And_UploadPartAsync_WhenStreamShorterThanContentLength_BreaksLoop()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("short-stream-bucket", null);

        // PutObjectAsync with contentLength (100) > actual stream bytes (10)
        byte[] putData = Encoding.UTF8.GetBytes("0123456789");
        using var putStream = new MemoryStream(putData);
        var putAct = async () => await _backend.PutObjectService!.PutObjectAsync(
            "short-stream-bucket", "short-put.bin", putStream, 100, "application/octet-stream");
        (await putAct.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.IncompleteBody);

        // UploadPartAsync with contentLength (100) > actual stream bytes (10)
        var mpu = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("short-stream-bucket", "short-mpu.bin");
        byte[] partData = Encoding.UTF8.GetBytes("9876543210");
        using var partStream = new MemoryStream(partData);
        var partAct = async () => await _backend.UploadPartService!.UploadPartAsync(
            "short-stream-bucket", "short-mpu.bin", mpu.UploadId, 1, partStream, 100);
        (await partAct.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.IncompleteBody);

        await _backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("short-stream-bucket", "short-mpu.bin", mpu.UploadId);
    }

    [TestMethod]
    public async Task DeleteObjectAsync_DirectoryKey_CustomDeleter_Success_And_Exception()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("del-dirkey-bucket", null);

        // 1. Custom DirectoryDeleter called and succeeds
        string calledDir = null!;
        _backend.DirectoryDeleter = dir =>
        {
            calledDir = dir;
            Directory.Delete(dir);
        };

        try
        {
            using var s1 = new MemoryStream(Array.Empty<byte>());
            await _backend.PutObjectService!.PutObjectAsync("del-dirkey-bucket", "custom-del/", s1, 0, "application/x-directory");
            await _backend.DeleteObjectService!.DeleteObjectAsync("del-dirkey-bucket", "custom-del/");

            calledDir.Should().NotBeNull();
            calledDir.Should().EndWith("custom-del");
            Directory.Exists(calledDir).Should().BeFalse();
        }
        finally
        {
            _backend.DirectoryDeleter = null;
        }

        // 2. Custom DirectoryDeleter failure is propagated.
        _backend.DirectoryDeleter = dir => throw new IOException("Access denied");
        try
        {
            using var s2 = new MemoryStream(Array.Empty<byte>());
            await _backend.PutObjectService!.PutObjectAsync("del-dirkey-bucket", "err-del/", s2, 0, "application/x-directory");

            var act = async () => await _backend.DeleteObjectService!.DeleteObjectAsync("del-dirkey-bucket", "err-del/");
            await act.Should().ThrowAsync<IOException>();
        }
        finally
        {
            _backend.DirectoryDeleter = null;
        }
    }

    [TestMethod]
    public async Task CompleteMultipartUploadAsync_And_AbortMultipartUploadAsync_RecursiveDeleter_Branches()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("mpu-del-bucket", null);

        // --- CompleteMultipartUploadAsync with custom RecursiveDirectoryDeleter that succeeds ---
        var mpu1 = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mpu-del-bucket", "file1.bin");
        string etag1;
        using (var p1 = new MemoryStream(Encoding.UTF8.GetBytes("part1")))
        {
            etag1 = await _backend.UploadPartService!.UploadPartAsync("mpu-del-bucket", "file1.bin", mpu1.UploadId, 1, p1, 5);
        }

        string? deletedStagingDir1 = null;
        _backend.RecursiveDirectoryDeleter = (dir, recursive) =>
        {
            deletedStagingDir1 = dir;
            Directory.Delete(dir, recursive);
        };

        try
        {
            var parts1 = new CompleteMultipartUpload
            {
                Parts = new List<Part> { new Part { PartNumber = 1, ETag = etag1 } }
            };
            var res1 = await _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("mpu-del-bucket", "file1.bin", mpu1.UploadId, parts1);
            res1.Should().NotBeNull();
            deletedStagingDir1.Should().NotBeNull();
        }
        finally
        {
            _backend.RecursiveDirectoryDeleter = null;
        }

        // --- CompleteMultipartUploadAsync when RecursiveDirectoryDeleter throws ---
        var mpu2 = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mpu-del-bucket", "file2.bin");
        string etag2;
        using (var p2 = new MemoryStream(Encoding.UTF8.GetBytes("part2")))
        {
            etag2 = await _backend.UploadPartService!.UploadPartAsync("mpu-del-bucket", "file2.bin", mpu2.UploadId, 1, p2, 5);
        }

        _backend.RecursiveDirectoryDeleter = (dir, recursive) => throw new IOException("Cannot delete staging dir");
        try
        {
            var parts2 = new CompleteMultipartUpload
            {
                Parts = new List<Part> { new Part { PartNumber = 1, ETag = etag2 } }
            };
            Func<Task> complete = () => _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("mpu-del-bucket", "file2.bin", mpu2.UploadId, parts2);
            await complete.Should().ThrowAsync<IOException>();
        }
        finally
        {
            _backend.RecursiveDirectoryDeleter = null;
        }

        // --- AbortMultipartUploadAsync with custom RecursiveDirectoryDeleter that succeeds ---
        var mpu3 = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mpu-del-bucket", "file3.bin");
        string? deletedStagingDir3 = null;
        _backend.RecursiveDirectoryDeleter = (dir, recursive) =>
        {
            deletedStagingDir3 = dir;
            Directory.Delete(dir, recursive);
        };

        try
        {
            await _backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("mpu-del-bucket", "file3.bin", mpu3.UploadId);
            deletedStagingDir3.Should().NotBeNull();
        }
        finally
        {
            _backend.RecursiveDirectoryDeleter = null;
        }

        // --- AbortMultipartUploadAsync when RecursiveDirectoryDeleter throws ---
        var mpu4 = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mpu-del-bucket", "file4.bin");
        _backend.RecursiveDirectoryDeleter = (dir, recursive) => throw new IOException("Cannot delete staging dir");
        try
        {
            var actAbort = async () => await _backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("mpu-del-bucket", "file4.bin", mpu4.UploadId);
            await actAbort.Should().ThrowAsync<IOException>();
        }
        finally
        {
            _backend.RecursiveDirectoryDeleter = null;
        }
    }

    [TestMethod]
    public async Task GetStagingDirectory_And_ValidateUploadId_Tests()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("staging-test-bucket", null);

        // 1. Direct ValidateUploadId checks
        Action actNull = () => FileSystemStorageBackend.ValidateUploadId(null!);
        actNull.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        Action actEmpty = () => FileSystemStorageBackend.ValidateUploadId("");
        actEmpty.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        Action actWhitespace = () => FileSystemStorageBackend.ValidateUploadId("   ");
        actWhitespace.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        Action actLong = () => FileSystemStorageBackend.ValidateUploadId(new string('a', 129));
        actLong.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        Action actSlash = () => FileSystemStorageBackend.ValidateUploadId("sub/dir");
        actSlash.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        Action actBackslash = () => FileSystemStorageBackend.ValidateUploadId("sub\\dir");
        actBackslash.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        Action actDotDot = () => FileSystemStorageBackend.ValidateUploadId("abc..def");
        actDotDot.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        Action actInvalidChar = () => FileSystemStorageBackend.ValidateUploadId("upload\0id");
        actInvalidChar.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        Action actValid = () => FileSystemStorageBackend.ValidateUploadId("valid-upload-id_123");
        actValid.Should().NotThrow();

        // 2. Direct GetStagingDirectory checks (line 205 coverage)
        Action actDot = () => _backend.GetStagingDirectory(".");
        actDot.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        Action actDotSpace = () => _backend.GetStagingDirectory(". ");
        actDotSpace.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        string validStagingDir = _backend.GetStagingDirectory("valid-upload-id");
        validStagingDir.Should().StartWith(_uploadsDir);

        // 3. Public API checks using dot uploadId (reaches GetStagingDirectory line 205)
        using var dummyStream = new MemoryStream(new byte[] { 1, 2, 3 });
        (await new Func<Task>(() => _backend.UploadPartService!.UploadPartAsync("staging-test-bucket", "k", ".", 1, dummyStream, 3)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        (await new Func<Task>(() => _backend.ListPartsService!.ListPartsAsync("staging-test-bucket", "k", ".")).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        (await new Func<Task>(() => _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("staging-test-bucket", "k", ".", new CompleteMultipartUpload())).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        (await new Func<Task>(() => _backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("staging-test-bucket", "k", ".")).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        using var srcStream = new MemoryStream(new byte[] { 1, 2, 3 });
        await _backend.PutObjectService!.PutObjectAsync("staging-test-bucket", "src", srcStream, 3, "text/plain");

        (await new Func<Task>(() => _backend.UploadPartCopyService!.UploadPartCopyAsync("staging-test-bucket", "src", "staging-test-bucket", "k", ".", 1)).Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task WriteStreamToFileWithEtagAsync_Cleanup_And_ExceptionHandling()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("stream-fail-bucket", null);

        // 1. PutObjectAsync with bounded contentLength when stream throws during read
        // Verifies the catch block deletes the partially written file and rethrows the original exception.
        string targetPath1 = Path.Combine(_tempDir, "stream-fail-bucket", "partial1.bin");
        using (var failingStream1 = new ThrowingStream(128, 1024))
        {
            var act = async () => await _backend.PutObjectService!.PutObjectAsync("stream-fail-bucket", "partial1.bin", failingStream1, 1024, "application/octet-stream");
            await act.Should().ThrowAsync<IOException>().WithMessage("*Simulated read failure*");
        }
        File.Exists(targetPath1).Should().BeFalse("partially written file must be cleaned up on failure");

        // 2. PutObjectAsync with unknown / zero contentLength (CopyToAsync branch) when stream throws
        string targetPath2 = Path.Combine(_tempDir, "stream-fail-bucket", "partial2.bin");
        using (var failingStream2 = new ThrowingStream(64, 512))
        {
            var act = async () => await _backend.PutObjectService!.PutObjectAsync("stream-fail-bucket", "partial2.bin", failingStream2, 0, "application/octet-stream");
            await act.Should().ThrowAsync<IOException>().WithMessage("*Simulated read failure*");
        }
        File.Exists(targetPath2).Should().BeFalse("partially written file must be cleaned up on failure when copying");

        // 3. UploadPartAsync when stream throws
        var mpu = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("stream-fail-bucket", "part-fail.bin");
        string partFile = Path.Combine(_uploadsDir, mpu.UploadId, "1.part");
        using (var failingStream3 = new ThrowingStream(128, 1024))
        {
            var act = async () => await _backend.UploadPartService!.UploadPartAsync("stream-fail-bucket", "part-fail.bin", mpu.UploadId, 1, failingStream3, 1024);
            await act.Should().ThrowAsync<IOException>().WithMessage("*Simulated read failure*");
        }
        File.Exists(partFile).Should().BeFalse("partially written part file must be cleaned up on failure");

        // 4. Custom FileDeleter invoked on write failure
        string? recordedDeletedFile = null;
        _backend.FileDeleter = path =>
        {
            recordedDeletedFile = path;
            if (File.Exists(path)) File.Delete(path);
        };
        try
        {
            using var failingStream4 = new ThrowingStream(128, 1024);
            var act = async () => await _backend.PutObjectService!.PutObjectAsync("stream-fail-bucket", "custom-deleter.bin", failingStream4, 1024, "application/octet-stream");
            await act.Should().ThrowAsync<IOException>();
            recordedDeletedFile.Should().NotBeNull();
            recordedDeletedFile.Should().Contain("staging");
            recordedDeletedFile.Should().EndWith(".object.tmp");
        }
        finally
        {
            _backend.FileDeleter = null;
        }

        // 5. Custom FileDeleter throws during cleanup -> caught gracefully and original stream exception is still rethrown
        _backend.FileDeleter = path => throw new UnauthorizedAccessException("Simulated file deletion failure");
        try
        {
            using var failingStream5 = new ThrowingStream(128, 1024);
            var act = async () => await _backend.PutObjectService!.PutObjectAsync("stream-fail-bucket", "failing-deleter.bin", failingStream5, 1024, "application/octet-stream");
            await act.Should().ThrowAsync<IOException>().WithMessage("*Simulated read failure*");
        }
        finally
        {
            _backend.FileDeleter = null;
        }

        // 6. Direct call to WriteStreamToFileWithEtagAsync with non-existent directory -> FileStream constructor throws
        // In catch block, File.Exists is false, rethrows cleanly.
        string nonExistentPath = Path.Combine(_tempDir, "missing-folder", "file.bin");
        using var dummyStream = new MemoryStream(new byte[] { 1, 2, 3 });
        var actDirect = async () => await _backend.WriteStreamToFileWithEtagAsync(nonExistentPath, dummyStream, 3, CancellationToken.None);
        await actDirect.Should().ThrowAsync<DirectoryNotFoundException>();

        // 7. DeleteObjectAsync tests with custom FileDeleter
        byte[] content = Encoding.UTF8.GetBytes("delete-test-data");
        using (var ms = new MemoryStream(content))
        {
            await _backend.PutObjectService!.PutObjectAsync("stream-fail-bucket", "to-delete.txt", ms, content.Length, "text/plain");
        }

        string? deletedInDeleteObject = null;
        _backend.FileDeleter = path =>
        {
            deletedInDeleteObject = path;
            if (File.Exists(path)) File.Delete(path);
        };
        try
        {
            await _backend.DeleteObjectService!.DeleteObjectAsync("stream-fail-bucket", "to-delete.txt");
            deletedInDeleteObject.Should().NotBeNull();
        }
        finally
        {
            _backend.FileDeleter = null;
        }

        // DeleteObjectAsync propagates file deletion failures.
        using (var ms = new MemoryStream(content))
        {
            await _backend.PutObjectService!.PutObjectAsync("stream-fail-bucket", "to-delete-fail.txt", ms, content.Length, "text/plain");
        }
        _backend.FileDeleter = path => throw new IOException("Locked during DeleteObjectAsync");
        try
        {
            var actDel = async () => await _backend.DeleteObjectService!.DeleteObjectAsync("stream-fail-bucket", "to-delete-fail.txt");
            await actDel.Should().ThrowAsync<IOException>();
        }
        finally
        {
            _backend.FileDeleter = null;
        }
        _backend.ActiveWrites.Should().NotBeNull();
        _backend.ActiveWrites.IsEmpty.Should().BeTrue();

        // 8. CompleteMultipartUpload failure when moving temp file deletes tempDestPath
        var failMpu = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("stream-fail-bucket", "fail-complete.bin");
        using var partData = new MemoryStream(new byte[] { 1, 2, 3 });
        string failPartEtag = await _backend.UploadPartService!.UploadPartAsync(
            "stream-fail-bucket", "fail-complete.bin", failMpu.UploadId, 1, partData, 3);
        // Make destPath a directory so AtomicReplaceFile throws
        string destDirPath = Path.Combine(_tempDir, "stream-fail-bucket", "fail-complete.bin");
        Directory.CreateDirectory(destDirPath);
        var actFailComplete = async () => await _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "stream-fail-bucket",
            "fail-complete.bin",
            failMpu.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = failPartEtag } }
            });
        await actFailComplete.Should().ThrowAsync<Exception>();

        FileSystemStorageBackend.IsTransientFileLockException(new IOException()).Should().BeTrue();
        FileSystemStorageBackend.IsTransientFileLockException(new UnauthorizedAccessException()).Should().BeTrue();
        FileSystemStorageBackend.IsTransientFileLockException(new InvalidOperationException()).Should().BeFalse();
        FileSystemStorageBackend.IsTransientFileLockException(null!).Should().BeFalse();

        Action actNullSource = () => FileSystemStorageBackend.AtomicReplaceFile(null!, "nonexistent-dest");
        actNullSource.Should().Throw<ArgumentNullException>();

        // 9. AtomicReplaceFile retry loop coverage on transient IOException
        string tempSource = Path.Combine(_tempDir, "stream-fail-bucket", "retry-source.tmp");
        string tempDest = Path.Combine(_tempDir, "stream-fail-bucket", "retry-dest.bin");
        File.WriteAllText(tempSource, "source data");
        // Open tempDest exclusively so first attempts fail
        using (var lockFs = new FileStream(tempDest, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            var task = Task.Run(() =>
            {
                Thread.Sleep(25);
                lockFs.Dispose();
            });
            FileSystemStorageBackend.AtomicReplaceFile(tempSource, tempDest);
            await task;
        }
        File.Exists(tempDest).Should().BeTrue();

        // DeleteMultipleObjectsAsync with versionId
        var delMultiReq = new DeleteMultiple
        {
            Objects = new List<SharpS3.Models.Object>
            {
                new SharpS3.Models.Object("ver-key.txt", "null")
            }
        };
        var delMultiResult = await _backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("stream-fail-bucket", delMultiReq);
        delMultiResult.DeletedObjects.Should().HaveCount(1);
    }

    [TestMethod]
    public async Task GetObjectPath_And_GetStagingDirectory_CoverageAndValidationTests()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("test-objpath-bucket", null);

        // 1. GetStagingDirectory valid uploadId and uploadsWithSep check
        string staging = _backend.GetStagingDirectory("valid-upload-123");
        staging.Should().Be(Path.Combine(_uploadsDir, "valid-upload-123"));

        // 2. GetObjectPath with null key
        string pathNull = _backend.GetObjectPath("test-objpath-bucket", null);
        pathNull.Should().Be(Path.Combine(_tempDir, "test-objpath-bucket"));

        // Public API with null key
        var metaNull = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("test-objpath-bucket", null!);
        metaNull.Should().NotBeNull();
        metaNull!.ContentType.Should().Be("application/x-directory");

        // 3. GetObjectPath with empty key
        string pathEmpty = _backend.GetObjectPath("test-objpath-bucket", "");
        pathEmpty.Should().Be(Path.Combine(_tempDir, "test-objpath-bucket"));

        // 4. Dot segments are encoded rather than normalized by the filesystem.
        _backend.GetObjectPath("test-objpath-bucket", ".").Should().EndWith("%2E");
        _backend.GetObjectPath("test-objpath-bucket", "..").Should().EndWith("%2E%2E");

        // 5. Direct access to internal metadata files
        _backend.GetObjectPath("test-objpath-bucket", ".s3bucket.xml")
            .Should().NotBe(Path.Combine(_tempDir, "test-objpath-bucket", ".s3bucket.xml"));
        _backend.GetObjectPath("test-objpath-bucket", "/.s3bucket.xml")
            .Should().NotBe(Path.Combine(_tempDir, "test-objpath-bucket", ".s3bucket.xml"));
        _backend.GetObjectPath("test-objpath-bucket", "\\.s3bucket.xml")
            .Should().NotBe(Path.Combine(_tempDir, "test-objpath-bucket", ".s3bucket.xml"));
        _backend.GetObjectPath("test-objpath-bucket", "item.txt.s3meta.xml")
            .Should().NotEndWith("item.txt.s3meta.xml");
        _backend.GetObjectPath("test-objpath-bucket", "nested/folder/file.bin.s3meta.xml")
            .Should().NotEndWith("file.bin.s3meta.xml");

        // 6. Colons in keys (NTFS Alternate Data Streams)
        _backend.GetObjectPath("test-objpath-bucket", "stream:ads").Should().Contain("%3A");
        _backend.GetObjectPath("test-objpath-bucket", "dir/file.txt:$DATA").Should().Contain("%3A");

        // 7. Normal key with and without leading slash
        string normalPath = _backend.GetObjectPath("test-objpath-bucket", "dir/file.txt");
        normalPath.Should().Be(Path.GetFullPath(Path.Combine(_tempDir, "test-objpath-bucket", "dir", "file.txt")));

        string leadingSlashPath = _backend.GetObjectPath("test-objpath-bucket", "/dir/file.txt");
        leadingSlashPath.Should().Be(Path.GetFullPath(Path.Combine(
            _tempDir, "test-objpath-bucket", "~s3empty~", "dir", "file.txt")));

        // 8. Non-existent bucket and invalid bucket name
        Action actNoBucket = () => _backend.GetObjectPath("nonexistent-bucket-xyz", "key.txt");
        actNoBucket.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.NoSuchBucket);

        Action actBadBucket = () => _backend.GetObjectPath("bad/bucket", "key.txt");
        actBadBucket.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.InvalidBucketName);

        // Windows reserved names with and without extensions (line 207 coverage)
        Action actReservedWithExt = () => _backend.GetBucketPath("nul.txt");
        actReservedWithExt.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.InvalidBucketName);

        Action actReservedWithExt2 = () => _backend.GetBucketPath("com1.data");
        actReservedWithExt2.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.InvalidBucketName);

        Action actReservedWithoutExt = () => _backend.GetBucketPath("aux");
        actReservedWithoutExt.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.InvalidBucketName);

        // Valid bucket name with dot in the middle (line 207 non-reserved branch coverage)
        string validBucketWithDot = _backend.GetBucketPath("my.sample.bucket");
        validBucketWithDot.Should().Be(Path.Combine(_tempDir, "my.sample.bucket"));

        // 9. Path traversal outside bucket
        _backend.GetObjectPath("test-objpath-bucket", "../escape.txt").Should().Contain("%2E%2E");

        // 10. Key longer than 1024 UTF-8 bytes throws KeyTooLongError
        string longKey = new string('x', 1025);
        Action actLongKey = () => _backend.GetObjectPath("test-objpath-bucket", longKey);
        actLongKey.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.KeyTooLongError);

        // 11. UploadPartCopyAsync to non-existent destination bucket throws NoSuchBucket
        using var testSrcStream = new MemoryStream(new byte[] { 1, 2, 3 });
        await _backend.PutObjectService!.PutObjectAsync("test-objpath-bucket", "copy-source.bin", testSrcStream, 3, "text/plain");
        var up = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("test-objpath-bucket", "copy-dest.bin");
        var actMissingDestBucket = async () => await _backend.UploadPartCopyService!.UploadPartCopyAsync("test-objpath-bucket", "copy-source.bin", "nonexistent-dest-bucket", "copy-dest.bin", up.UploadId, 1);
        (await actMissingDestBucket.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);
    }

    private class ThrowingStream : Stream
    {
        private readonly int _throwAfterBytes;
        private int _bytesRead;
        private readonly byte[] _content;

        public ThrowingStream(int throwAfterBytes, int totalBytes = 1024)
        {
            _throwAfterBytes = throwAfterBytes;
            _content = new byte[totalBytes];
            Array.Fill<byte>(_content, 0x42);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _content.Length;
        public override long Position { get => _bytesRead; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_bytesRead >= _throwAfterBytes)
                throw new IOException("Simulated read failure in ThrowingStream");

            int toCopy = Math.Min(count, _throwAfterBytes - _bytesRead);
            if (toCopy <= 0)
                throw new IOException("Simulated read failure at boundary in ThrowingStream");

            Array.Copy(_content, _bytesRead, buffer, offset, toCopy);
            _bytesRead += toCopy;
            return toCopy;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return Task.FromResult(Read(buffer, offset, count));
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            byte[] arr = new byte[buffer.Length];
            int n = Read(arr, 0, arr.Length);
            arr.AsMemory(0, n).CopyTo(buffer);
            return ValueTask.FromResult(n);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    #region Remediations

    [TestMethod]
    public async Task CorsPreflight_OptionsRequest_WhenSignaturesEnabled_DoesNotRequireSignature()
    {
        var settings = new SharpS3Settings
        {
            EnableSignatures = true,
            EmitCorsHeaders = true
        };
        settings.Credentials["TESTKEY"] = "SECRETKEY";
        var server = new SharpS3Server(settings);

        var headers = new Dictionary<string, string[]>
        {
            { "Origin", new[] { "https://example.com" } },
            { "Access-Control-Request-Method", new[] { "GET" } }
        };

        // 1. Server receives unauthenticated OPTIONS request
        var req = await server.ReceiveRequestAsync("OPTIONS", "/test-bucket/test-key", headers: headers);
        req.Should().NotBeNull();
        req.RequestType.Should().Be(S3RequestType.Options);

        // 2. Dispatcher processes it successfully and applies CORS headers
        var dispatcher = new S3RequestDispatcher(_backend, settings);
        var resp = await dispatcher.DispatchAsync(req);
        resp.StatusCode.Should().Be(200);
        resp.Headers.Should().ContainKey("Access-Control-Allow-Origin");
        resp.Headers["Access-Control-Allow-Origin"].Should().Be("*");
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_EmptyOrRootKey_PutObject_ThrowsInvalidRequest()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("root-key-bkt", null);

        using var ms1 = new MemoryStream(new byte[] { 1 });
        Func<Task> actSlash = async () => await _backend.PutObjectService!.PutObjectAsync("root-key-bkt", "/", ms1, 1, "text/plain");
        (await actSlash.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidRequest);

        using var ms2 = new MemoryStream(new byte[] { 1 });
        Func<Task> actEmpty = async () => await _backend.PutObjectService!.PutObjectAsync("root-key-bkt", "", ms2, 1, "text/plain");
        (await actEmpty.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidRequest);

        using var ms3 = new MemoryStream(new byte[] { 1 });
        Func<Task> actWhitespace = async () => await _backend.PutObjectService!.PutObjectAsync("root-key-bkt", "   ", ms3, 1, "text/plain");
        (await actWhitespace.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidRequest);
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_EmptyOrRootKey_DeleteObject_ThrowsNoSuchKey()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("del-root-bkt", null);

        Func<Task> actSlash = async () => await _backend.DeleteObjectService!.DeleteObjectAsync("del-root-bkt", "/");
        (await actSlash.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchKey);

        Func<Task> actEmpty = async () => await _backend.DeleteObjectService!.DeleteObjectAsync("del-root-bkt", "");
        (await actEmpty.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchKey);

        Func<Task> actWhitespace = async () => await _backend.DeleteObjectService!.DeleteObjectAsync("del-root-bkt", "   ");
        (await actWhitespace.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchKey);
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_EmptyOrRootKey_CopyObject_ThrowsInvalidRequest()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("copy-root-bkt", null);
        using var ms = new MemoryStream(new byte[] { 1 });
        await _backend.PutObjectService!.PutObjectAsync("copy-root-bkt", "source.txt", ms, 1, "text/plain");

        Func<Task> actDestSlash = async () => await _backend.CopyObjectService!.CopyObjectAsync("copy-root-bkt", "source.txt", "copy-root-bkt", "/");
        (await actDestSlash.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidRequest);

        Func<Task> actDestEmpty = async () => await _backend.CopyObjectService!.CopyObjectAsync("copy-root-bkt", "source.txt", "copy-root-bkt", "");
        (await actDestEmpty.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidRequest);
    }

    [TestMethod]
    public async Task SharpS3Client_InitiateMultipartUploadAsync_SendsContentTypeHeader()
    {
        var handler = new MockHttpMessageHandler(req =>
        {
            var initResult = new InitiateMultipartUploadResult("bkt", "key", "upload-123");
            string xml = SerializationHelper.SerializeXml(initResult);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(xml, Encoding.UTF8, "application/xml")
            };
        });

        var options = new SharpS3ClientOptions
        {
            Endpoint = new Uri("http://localhost:8000"),
            AccessKey = "AKIAIOSFODNN7EXAMPLE",
            SecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY"
        };
        var client = new SharpS3Client(options, new HttpClient(handler));

        var result = await client.InitiateMultipartUploadAsync("bkt", "key", "application/custom-json");
        result.Should().NotBeNull();
        result.UploadId.Should().Be("upload-123");

        handler.LastRequest.Should().NotBeNull();
        handler.LastRequest!.Content.Should().NotBeNull();
        handler.LastRequest.Content!.Headers.ContentType.Should().NotBeNull();
        handler.LastRequest.Content.Headers.ContentType!.MediaType.Should().Be("application/custom-json");
    }

    [TestMethod]
    public void ConditionalHeaderEvaluator_Matches_IfMatch_And_IfNoneMatch()
    {
        var req = new S3Request("GET", "/bkt/obj",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                { "if-match", new[] { "\"etag1\"", "\"etag2\"" } },
                { "if-none-match", new[] { "\"etag3\"" } }
            },
            Stream.Null);

        // 1. Matches if-match
        ConditionalHeaderEvaluator.EvaluateConditionalHeaders(req, "\"etag1\"", DateTime.UtcNow, out bool notModified);
        notModified.Should().BeFalse();

        // 2. Fails if-match
        Action actFailMatch = () => ConditionalHeaderEvaluator.EvaluateConditionalHeaders(req, "\"unknown\"", DateTime.UtcNow, out _);
        actFailMatch.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.PreconditionFailed);

        // 3. Matches if-none-match on GET -> notModified = true
        var reqNoneMatch = new S3Request("GET", "/bkt/obj",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]> { { "if-none-match", new[] { "\"etag1\"" } } },
            Stream.Null);

        ConditionalHeaderEvaluator.EvaluateConditionalHeaders(reqNoneMatch, "\"etag1\"", DateTime.UtcNow, out bool notModified2);
        notModified2.Should().BeTrue();
    }

    [TestMethod]
    public void ConditionalHeaderEvaluator_CopySource_Preconditions()
    {
        var req = new S3Request("PUT", "/bkt/dest",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                { "x-amz-copy-source", new[] { "/src-bkt/src-key" } },
                { "x-amz-copy-source-if-match", new[] { "\"correct-etag\"" } }
            },
            Stream.Null);

        // Pass
        ConditionalHeaderEvaluator.EvaluateCopySourceConditionalHeaders(req, "\"correct-etag\"", DateTime.UtcNow);

        // Fail
        Action actFail = () => ConditionalHeaderEvaluator.EvaluateCopySourceConditionalHeaders(req, "\"wrong-etag\"", DateTime.UtcNow);
        actFail.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.PreconditionFailed);
    }

    [TestMethod]
    public void S3RequestClassifier_ClassifiesCorrectly()
    {
        var t1 = S3RequestClassifier.Classify("HEAD", null, null, _ => false, _ => false, _ => null, _ => false, false, false);
        t1.Should().Be(S3RequestType.ServiceExists);

        var t2 = S3RequestClassifier.Classify("HEAD", "bkt", null, _ => false, _ => false, _ => null, _ => false, false, false);
        t2.Should().Be(S3RequestType.BucketExists);

        var t3 = S3RequestClassifier.Classify("HEAD", "bkt", "key", _ => false, _ => false, _ => null, _ => false, false, false);
        t3.Should().Be(S3RequestType.ObjectExists);

        var t4 = S3RequestClassifier.Classify("GET", null, null, _ => false, _ => false, _ => null, _ => false, false, false);
        t4.Should().Be(S3RequestType.ListBuckets);

        var t5 = S3RequestClassifier.Classify("GET", "bkt", null, q => q == "location", _ => false, _ => null, _ => false, false, false);
        t5.Should().Be(S3RequestType.BucketReadLocation);

        var t6 = S3RequestClassifier.Classify("GET", "bkt", "key", _ => false, _ => false, _ => null, _ => false, true, false);
        t6.Should().Be(S3RequestType.ObjectReadRange);

        var t7 = S3RequestClassifier.Classify("PUT", "bkt", "key", _ => false, _ => false, _ => null, _ => false, false, true);
        t7.Should().Be(S3RequestType.ObjectCopy);

        var t8 = S3RequestClassifier.Classify("OPTIONS", "bkt", "key", _ => false, _ => false, _ => null, _ => false, false, false);
        t8.Should().Be(S3RequestType.Options);

        var tNull = S3RequestClassifier.Classify(null!, null, null, _ => false, _ => false, _ => null, _ => false, false, false);
        tNull.Should().Be(S3RequestType.Unknown);
    }

    [TestMethod]
    public void FileSystemPathResolver_ValidatesPathsAndUploadIds()
    {
        FileSystemPathResolver.IsWindowsReservedName("CON").Should().BeTrue();
        FileSystemPathResolver.IsWindowsReservedName("NUL.txt").Should().BeTrue();
        FileSystemPathResolver.IsWindowsReservedName("normal_file.txt").Should().BeFalse();
        FileSystemPathResolver.IsWindowsReservedName(null!).Should().BeFalse();
        FileSystemPathResolver.IsWindowsReservedName("").Should().BeFalse();

        FileSystemStorageBackend.IsWindowsReservedName("CON").Should().BeTrue();
        FileSystemStorageBackend.IsWindowsReservedName("normal_file.txt").Should().BeFalse();
        FileSystemStorageBackend.IsWindowsReservedName(null!).Should().BeFalse();
        FileSystemStorageBackend.IsWindowsReservedName("").Should().BeFalse();

        FileSystemPathResolver.InvalidFileNameChars.Should().NotBeEmpty();
        FileSystemPathResolver.GetBucketMetaPath("C:\\test").Should().Be(Path.Combine("C:\\test", ".s3bucket.xml"));

        FileSystemPathResolver.IsInternalMetadataFile(".s3bucket.xml").Should().BeTrue();
        FileSystemPathResolver.IsInternalMetadataFile("item.txt.s3meta.xml").Should().BeTrue();
        FileSystemPathResolver.IsInternalMetadataFile("regular.txt").Should().BeFalse();

        Action actInvalidUpload = () => FileSystemPathResolver.ValidateUploadId("invalid/id");
        actInvalidUpload.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.NoSuchUpload);

        FileSystemPathResolver.IsDirectoryKey("folder/").Should().BeTrue();
        FileSystemPathResolver.IsDirectoryKey("file.txt").Should().BeFalse();

        FileSystemPathResolver.GetTargetPath("C:\\path\\folder\\", "folder/").Should().Be("C:\\path\\folder");

        // Test PruneEmptyParentDirectories with null deleter (exercises Directory.Delete)
        string testRoot = Path.Combine(_tempDir, "prune_test");
        string testBucket = "bkt";
        string bktPath = Path.Combine(testRoot, testBucket);
        string deepDir = Path.Combine(bktPath, "a", "b", "c");
        Directory.CreateDirectory(deepDir);
        string deepFilePath = Path.Combine(deepDir, "file.txt");
        FileSystemPathResolver.PruneEmptyParentDirectories(testRoot, testBucket, deepFilePath, "a/b/c/file.txt", null);
        Directory.Exists(deepDir).Should().BeFalse();
        Directory.Exists(bktPath).Should().BeTrue();
    }

    [TestMethod]
    public async Task CoverageEdges_RollbackMultipartAndMultipartRules()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("coverage-fs", null);

        var init = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("coverage-fs", "multipart.txt");
        await _backend.UploadPartService!.UploadPartAsync("coverage-fs", "multipart.txt", init.UploadId, 1,
            new MemoryStream(new byte[] { 1, 2 }), 2);

        Func<Task> mismatch = () => _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "coverage-fs", "multipart.txt", init.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = "\"wrong\"" } }
            });
        (await mismatch.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidPart);

        Func<Task> noParts = () => _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "coverage-fs", "multipart.txt", init.UploadId,
            new CompleteMultipartUpload());
        (await noParts.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidPart);

        Func<Task> abortMissing = () => _backend.AbortMultipartUploadService!.AbortMultipartUploadAsync(
            "coverage-fs", "wrong.txt", init.UploadId);
        (await abortMissing.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchUpload);
        await _backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("coverage-fs", "multipart.txt", init.UploadId);

        var sizeInit = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("coverage-fs", "small.txt");
        await _backend.UploadPartService!.UploadPartAsync("coverage-fs", "small.txt", sizeInit.UploadId, 1,
            new MemoryStream(new byte[1024]), 1024);
        await _backend.UploadPartService!.UploadPartAsync("coverage-fs", "small.txt", sizeInit.UploadId, 2,
            new MemoryStream(new byte[] { 1 }), 1);
        _backend.ValidatePartETags = false;
        Func<Task> tooSmall = () => _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "coverage-fs", "small.txt", sizeInit.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part>
                {
                    new() { PartNumber = 1, ETag = null },
                    new() { PartNumber = 2, ETag = null }
                }
            });
        (await tooSmall.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.EntityTooSmall);

        var list = await _backend.ListMultipartUploadsService!.ListMultipartUploadsAsync("coverage-fs");
        list.Should().NotBeNull();
    }

    [TestMethod]
    public async Task CoverageEdges_ObjectMetadataCopyDeleteAndList()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("coverage-object", null);
        await _backend.PutObjectService!.PutObjectAsync("coverage-object", "folder/source.txt",
            new MemoryStream(new byte[] { 1, 2, 3 }), 3, "text/plain",
            new Dictionary<string, string> { ["test"] = "value" });

        await _backend.CopyObjectWithMetadataService!.CopyObjectAsync("coverage-object", "folder/source.txt",
            "coverage-object", "folder/copy.txt",
            new Dictionary<string, string> { ["copy"] = "yes" });
        var metadata = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("coverage-object", "folder/copy.txt");
        metadata.Should().NotBeNull();
        metadata!.Metadata["copy"].Should().Be("yes");

        var versions = await _backend.ListObjectVersionsService!.ListObjectVersionsAsync("coverage-object");
        versions.Versions.Count.Should().BeGreaterThanOrEqualTo(2);

        var list = await _backend.ListObjectsService!.ListObjectsAsync("coverage-object",
            new S3Request("GET", "/", new Dictionary<string, string>
            {
                ["delimiter"] = "/",
                ["list-type"] = "2"
            }, null!, Stream.Null));
        list.CommonPrefixes.Should().Contain(p => p.Prefix == "folder/");

        await _backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("coverage-object",
            new DeleteMultiple
            {
                Objects = new List<SharpS3.Models.Object>
                {
                    new() { Key = "folder/source.txt" },
                    new() { Key = "folder/copy.txt" },
                    new() { Key = "" },
                    new() { Key = "missing.txt" }
                }
            });

        (await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("coverage-object", "folder/source.txt")).Should().BeNull();
        (await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("coverage-object", "folder/copy.txt")).Should().BeNull();
    }

    [TestMethod]
    public async Task CoverageEdges_MultipartCompositeAndMissingPart()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("composite", null);
        var init = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("composite", "object.bin");
        await _backend.UploadPartService!.UploadPartAsync("composite", "object.bin", init.UploadId, 1,
            new MemoryStream(new byte[] { 1, 2, 3 }), 3);

        var etag = (await _backend.ListPartsService!.ListPartsAsync("composite", "object.bin", init.UploadId))
            .Parts.Single().ETag;
        var complete = await _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "composite", "object.bin", init.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = etag } }
            });
        complete.ETag.Should().NotBeNull();

        var missingPartInit = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("composite", "missing-part.bin");
        Func<Task> missingPart = () => _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "composite", "missing-part.bin", missingPartInit.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = "\"wrong\"" } }
            });
        (await missingPart.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidPart);

        Func<Task> missingUpload = () => _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "composite", "missing.bin", "missing-upload",
            new CompleteMultipartUpload());
        (await missingUpload.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task CoverageEdges_PathValidationAndEncodedKeys()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("path-edges", null);

        string tooLong = new string('a', 1025);
        Func<Task> putTooLong = () => _backend.PutObjectService!.PutObjectAsync(
            "path-edges", tooLong, new MemoryStream(new byte[] { 1 }), 1, null);
        (await putTooLong.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.KeyTooLongError);

        await _backend.PutObjectService!.PutObjectAsync("path-edges", "trailing.",
            new MemoryStream(new byte[] { 1 }), 1, null);
        (await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("path-edges", "trailing.")).Should().NotBeNull();

        await _backend.PutObjectService!.PutObjectAsync("path-edges", "trailing ",
            new MemoryStream(new byte[] { 2 }), 1, null);
        (await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("path-edges", "trailing ")).Should().NotBeNull();
    }

    [TestMethod]
    public async Task CoverageEdges_MetadataVersionHeadersAndSse()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("header-edges", null);
        await _backend.PutObjectService!.PutObjectAsync("header-edges", "object.txt",
            new MemoryStream(new byte[] { 1, 2 }), 2, "text/plain",
            new Dictionary<string, string> { ["x-amz-version-id"] = "stored-version" });

        var metadata = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync(
            "header-edges", "object.txt", null);
        metadata.Should().NotBeNull();
        metadata!.Metadata["x-amz-version-id"].Should().Be("stored-version");

        using var payload = await _backend.GetObjectService!.GetObjectAsync(
            "header-edges", "object.txt", versionId: null);
        payload.Headers["x-amz-version-id"].Should().Be("stored-version");

        Func<Task> ssePut = () => _backend.PutObjectService!.PutObjectAsync(
            "header-edges", "encrypted.txt", new MemoryStream(new byte[] { 1 }), 1, null,
            serverSideEncryption: "AES256");
        (await ssePut.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public async Task CoverageEdges_MultipartFallbackDigestAndCorruptInfo()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("multipart-edges", null);
        var init = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("multipart-edges", "fallback.bin");
        await _backend.UploadPartService!.UploadPartAsync("multipart-edges", "fallback.bin", init.UploadId, 1,
            new MemoryStream(new byte[] { 1, 2, 3 }), 3);

        string staging = Path.Combine(_uploadsDir, init.UploadId);
        File.WriteAllText(Path.Combine(staging, "1.part.etag"), "not-a-16-byte-etag");
        _backend.ValidatePartETags = false;

        var complete = await _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "multipart-edges", "fallback.bin", init.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = null } }
            });
        complete.ETag.Should().NotBeNull();

        string corruptUploadId = "a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6";
        string corruptStaging = Path.Combine(_uploadsDir, corruptUploadId);
        Directory.CreateDirectory(corruptStaging);
        File.WriteAllText(Path.Combine(corruptStaging, ".uploadinfo"), "broken");

        Func<Task> corruptAct = () => _backend.ListPartsService!.ListPartsAsync(
            "multipart-edges", "corrupt.bin", corruptUploadId);
        (await corruptAct.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task CoverageEdges_RollbackAndDeleteMultipleBranches()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("rollback-edges", null);
        await _backend.PutObjectService!.PutObjectAsync("rollback-edges", "delete.txt",
            new MemoryStream(new byte[] { 1 }), 1, null);

        await _backend.DeleteObjectService!.DeleteObjectAsync("rollback-edges", "delete.txt");

        await _backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("rollback-edges",
            new DeleteMultiple
            {
                Objects = new List<SharpS3.Models.Object>
                {
                    new() { Key = "delete.txt", VersionId = "missing" },
                    new() { Key = "missing.txt" },
                    new() { Key = "" }
                }
            });
    }

    [TestMethod]
    public async Task CoverageEdges_MultipartNonFinalSuccessAndFallbackUploadState()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("multipart-success", null);
        var init = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("multipart-success", "large.bin");

        await _backend.UploadPartService!.UploadPartAsync("multipart-success", "large.bin", init.UploadId, 1,
            new MemoryStream(new byte[MultipartUploadRules.MinimumNonFinalPartSize]), MultipartUploadRules.MinimumNonFinalPartSize);
        await _backend.UploadPartService!.UploadPartAsync("multipart-success", "large.bin", init.UploadId, 2,
            new MemoryStream(new byte[] { 1 }), 1);

        var parts = await _backend.ListPartsService!.ListPartsAsync("multipart-success", "large.bin", init.UploadId);
        parts.Parts.Count.Should().Be(2);

        var complete = await _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "multipart-success", "large.bin", init.UploadId,
            new CompleteMultipartUpload
            {
                Parts = parts.Parts.Select(p => new Part
                {
                    PartNumber = p.PartNumber,
                    ETag = p.ETag
                }).ToList()
            });
        complete.ETag.Should().NotBeNull();

        await _backend.PutObjectService!.PutObjectAsync("multipart-success", "bare-dir/",
            new MemoryStream(Array.Empty<byte>()), 0, null);
        var bareDir = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("multipart-success", "bare-dir/");
        bareDir.Should().NotBeNull();

        string fallbackId = "b1c2d3e4f5a6b7c8d9e0f1a2b3c4d5e6";
        string staging = Path.Combine(_uploadsDir, fallbackId);
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, ".uploadinfo"),
            "multipart-success\nfallback.bin");

        var fallback = await _backend.ListPartsService!.ListPartsAsync(
            "multipart-success", "fallback.bin", fallbackId);
        fallback.Parts.Should().BeEmpty();
    }

    [TestMethod]
    public async Task CoverageEdges_ListObjectsTruncatedAndCommonPrefix()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("list-edges", null);
        await _backend.PutObjectService!.PutObjectAsync("list-edges", "folder/a.txt",
            new MemoryStream(new byte[] { 1 }), 1, null);
        await _backend.PutObjectService!.PutObjectAsync("list-edges", "folder/b.txt",
            new MemoryStream(new byte[] { 2 }), 1, null);

        var request = new S3Request("GET", "/", new Dictionary<string, string>
        {
            ["delimiter"] = "/",
            ["prefix"] = "folder/",
            ["list-type"] = "2",
            ["max-keys"] = "1"
        }, null!, Stream.Null);
        var result = await _backend.ListObjectsService!.ListObjectsAsync("list-edges", request);
        result.Should().NotBeNull();
    }

    [TestMethod]
    public async Task CoverageEdges_EncodedPathsEmptyDirectoriesAndRollback()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("fs-extra-path", null);

        foreach (string key in new[]
        {
            ".hidden",
            "..",
            "NUL.txt",
            "trailing.",
            "trailing ",
            "percent%20value",
            "double%2525",
            "folder/a:b.txt"
        })
        {
            await _backend.PutObjectService!.PutObjectAsync("fs-extra-path", key,
                new MemoryStream(new byte[] { 1 }), 1, "application/octet-stream");
            (await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("fs-extra-path", key)).Should().NotBeNull();
            (await _backend.GetObjectService!.GetObjectAsync("fs-extra-path", key)).Stream.Dispose();
        }

        await _backend.PutObjectService!.PutObjectAsync("fs-extra-path", "empty-dir/",
            new MemoryStream(Array.Empty<byte>()), 0, "application/x-directory");
        (await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("fs-extra-path", "empty-dir/")).Should().NotBeNull();

        await _backend.DeleteObjectService!.DeleteObjectAsync("fs-extra-path", "empty-dir/");
        (await _backend.GetObjectMetadataService!.GetObjectMetadataAsync("fs-extra-path", "empty-dir/")).Should().BeNull();

        await _backend.CreateBucketService!.CreateBucketAsync("rollback-extra", null);
        await _backend.PutObjectService!.PutObjectAsync("rollback-extra", "file.txt",
            new MemoryStream(new byte[] { 1 }), 1, null);
        await _backend.DeleteObjectService!.DeleteObjectAsync("rollback-extra", "file.txt");

        await _backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("rollback-extra",
            new DeleteMultiple
            {
                Objects = new List<SharpS3.Models.Object>
                {
                    new() { Key = "file.txt", VersionId = "missing" },
                    new() { Key = "missing.txt" },
                    new() { Key = "" }
                }
            });
    }

    [TestMethod]
    public async Task CoverageEdges_MetadataHeadersRangeAndSseBranches()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("fs-header-extra", null);
        await _backend.PutObjectService!.PutObjectAsync("fs-header-extra", "object.txt",
            new MemoryStream(new byte[] { 1, 2, 3, 4 }), 4, "text/plain",
            new Dictionary<string, string> { ["x-amz-version-id"] = "stored-version" });

        var metadataStored = await _backend.GetObjectMetadataService!.GetObjectMetadataAsync(
            "fs-header-extra", "object.txt");
        metadataStored!.Metadata["x-amz-version-id"].Should().Be("stored-version");

        using var ranged = await _backend.GetObjectService!.GetObjectAsync(
            "fs-header-extra", "object.txt", rangeStart: 1, rangeEnd: 2);
        ranged.Headers["x-amz-version-id"].Should().Be("stored-version");
        ranged.ContentLength.Should().Be(2);

        using var full = await _backend.GetObjectService!.GetObjectAsync(
            "fs-header-extra", "object.txt");
        full.Headers["x-amz-version-id"].Should().Be("stored-version");

        Func<Task> putSse = () => _backend.PutObjectService!.PutObjectAsync(
            "fs-header-extra", "encrypted.txt", new MemoryStream(new byte[] { 1 }), 1, null,
            serverSideEncryption: "AES256");
        (await putSse.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NotImplemented);

        Func<Task> copySse = () => _backend.CopyObjectService!.CopyObjectAsync(
            "fs-header-extra", "object.txt", "fs-header-extra", "copy.txt",
            serverSideEncryptionCustomerAlgorithm: "AES256");
        (await copySse.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public async Task CoverageEdges_MultipartFallbackAndListDirectories()
    {
        await _backend.CreateBucketService!.CreateBucketAsync("fs-mp-extra", null);
        var init = await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("fs-mp-extra", "object.bin");
        await _backend.UploadPartService!.UploadPartAsync("fs-mp-extra", "object.bin", init.UploadId, 1,
            new MemoryStream(new byte[MultipartUploadRules.MinimumNonFinalPartSize]),
            MultipartUploadRules.MinimumNonFinalPartSize);
        await _backend.UploadPartService!.UploadPartAsync("fs-mp-extra", "object.bin", init.UploadId, 2,
            new MemoryStream(new byte[] { 1 }), 1);

        var parts = await _backend.ListPartsService!.ListPartsAsync("fs-mp-extra", "object.bin", init.UploadId);
        var complete = await _backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "fs-mp-extra", "object.bin", init.UploadId,
            new CompleteMultipartUpload
            {
                Parts = parts.Parts.Select(p => new Part
                {
                    PartNumber = p.PartNumber,
                    ETag = p.ETag
                }).ToList()
            });
        complete.ETag.Should().NotBeNull();

        await _backend.PutObjectService!.PutObjectAsync("fs-mp-extra", "folder/dir.txt",
            new MemoryStream(new byte[] { 1 }), 1, null);
        var list = await _backend.ListObjectsService!.ListObjectsAsync("fs-mp-extra",
            new S3Request("GET", "/", new Dictionary<string, string>
            {
                ["delimiter"] = "/",
                ["list-type"] = "2",
                ["max-keys"] = "1"
            }, null!, Stream.Null));
        list.IsTruncated.Should().BeTrue();
    }

    #endregion
}

