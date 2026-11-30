namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage.FileStorage;

public partial class FileSystemStorageBackendTests
{
    [TestMethod]
    public async Task FileSystemBackend_VersionAndUploadListingsHonorEnumerationLimits()
    {
        const string bucket = "listing-bounds";
        await _backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await _backend.PutObjectService!.PutObjectAsync(bucket, "first", Stream.Null, 0, "text/plain");
        await _backend.PutObjectService!.PutObjectAsync(bucket, "second", Stream.Null, 0, "text/plain");
        await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "first-upload");
        await _backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "second-upload");

        var versions = async () => await _backend.ListingLimits.ListObjectVersionsAsync(bucket, 1);
        (await versions.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SlowDown);

        var uploads = async () => await _backend.ListingLimits.ListMultipartUploadsAsync(bucket, 1);
        (await uploads.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SlowDown);
    }

    [TestMethod]
    public void FileSystemBackend_TryGetStoredVersionIdHandlesNullAndMissingMetadata()
    {
        FileSystemStorageBackend.TryGetStoredVersionId(null, out _).Should().BeFalse();
        FileSystemStorageBackend.TryGetStoredVersionId(
            new FileMetadata { UserMetadata = null! },
            out _).Should().BeFalse();
        FileSystemStorageBackend.TryGetStoredVersionId(
            new FileMetadata { UserMetadata = new Dictionary<string, string> { ["author"] = "test" } },
            out _).Should().BeFalse();

        FileSystemStorageBackend.TryGetStoredVersionId(
            new FileMetadata
            {
                UserMetadata = new Dictionary<string, string> { ["x-amz-version-id"] = "stored" }
            },
            out var versionId).Should().BeTrue();
        versionId.Should().Be("stored");
    }

    [TestMethod]
    public async Task FileSystemBackend_NullVersionHeadersAreReturnedForFilesAndDirectories()
    {
        const string bucket = "version-headers";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        byte[] content = Encoding.UTF8.GetBytes("versioned");
        await _Backend.PutObjectService!.PutObjectAsync(
            bucket,
            "folder/file.txt",
            new MemoryStream(content),
            content.Length,
            "text/plain",
            new Dictionary<string, string> { ["x-amz-version-id"] = "stored-version" });

        var fileMetadata = await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "folder/file.txt", "null");
        fileMetadata!.Metadata["x-amz-version-id"].Should().Be("null");
        var storedVersionMetadata = await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "folder/file.txt");
        storedVersionMetadata!.Metadata["x-amz-version-id"].Should().Be("stored-version");
        await _Backend.PutObjectService!.PutObjectAsync(
            bucket,
            "metadata-without-version.txt",
            new MemoryStream(content),
            content.Length,
            "text/plain",
            new Dictionary<string, string> { ["author"] = "test" });
        var metadataWithoutVersion = await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "metadata-without-version.txt");
        metadataWithoutVersion!.Metadata.Should().ContainKey("author");

        var directoryMetadata = await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "folder/", "null");
        directoryMetadata!.Metadata["x-amz-version-id"].Should().Be("null");

        using var fullPayload = await _Backend.GetObjectService!.GetObjectAsync(bucket, "folder/file.txt", versionId: "null");
        fullPayload.Headers["x-amz-version-id"].Should().Be("null");

        using var rangedPayload = await _Backend.GetObjectService!.GetObjectAsync(
            bucket,
            "folder/file.txt",
            rangeStart: 0,
            rangeEnd: 1,
            versionId: "null");
        rangedPayload.Headers["x-amz-version-id"].Should().Be("null");

        using var storedVersionPayload = await _Backend.GetObjectService!.GetObjectAsync(bucket, "folder/file.txt");
        storedVersionPayload.Headers["x-amz-version-id"].Should().Be("stored-version");
        using var storedVersionRange = await _Backend.GetObjectService!.GetObjectAsync(
            bucket,
            "folder/file.txt",
            rangeStart: 0,
            rangeEnd: 1);
        storedVersionRange.Headers["x-amz-version-id"].Should().Be("stored-version");
        using var noVersionPayload = await _Backend.GetObjectService!.GetObjectAsync(bucket, "metadata-without-version.txt");
        noVersionPayload.Headers.Should().NotContainKey("x-amz-version-id");
        using var noVersionRange = await _Backend.GetObjectService!.GetObjectAsync(
            bucket,
            "metadata-without-version.txt",
            rangeStart: 0,
            rangeEnd: 1);
        noVersionRange.Headers.Should().NotContainKey("x-amz-version-id");
    }

    [TestMethod]
    public async Task FileSystemBackend_RejectsInvalidMultipartKeysAndExcessiveListing()
    {
        const string bucket = "listing-limit";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        var invalidKey = async () => await _Backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, " ");
        (await invalidKey.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);

        var upload = await _Backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "missing-etag");
        byte[] partData = { 1, 2, 3 };
        string partEtag = await _Backend.UploadPartService!.UploadPartAsync(
            bucket,
            "missing-etag",
            upload.UploadId,
            1,
            new MemoryStream(partData),
            partData.Length);
        File.Delete(Path.Combine(_Backend.GetStagingDirectory(upload.UploadId), "1.part.etag"));
        _Backend.ValidatePartETags = false;
        var completed = await _Backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            bucket,
            "missing-etag",
            upload.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = partEtag } }
            });
        completed.ETag.Should().NotBeNullOrEmpty();

        await _Backend.PutObjectService!.PutObjectAsync(bucket, "first", new MemoryStream(new byte[] { 1 }), 1, null);
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "second", new MemoryStream(new byte[] { 2 }), 1, null);
        var request = new S3Request(
            "GET",
            $"/{bucket}",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null)
        {
            MaxListObjectsEntries = 1
        };
        var tooManyObjects = async () => await _Backend.ListObjectsService!.ListObjectsAsync(bucket, request);
        (await tooManyObjects.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SlowDown);

        string rawObjectPath = _Backend.GetObjectPath(bucket, "without-meta");
        File.WriteAllBytes(rawObjectPath, new byte[] { 9 });

        var unlimitedRequest = new S3Request(
            "GET",
            $"/{bucket}",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null)
        {
            MaxListObjectsEntries = 0
        };
        var listResult = await _Backend.ListObjectsService!.ListObjectsAsync(bucket, unlimitedRequest);
        listResult.Contents.Should().ContainSingle(item => item.Key == "without-meta")
            .Which.ETag.Should().Be("\"\"");
        var rawObjectMetadata = await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "without-meta");
        rawObjectMetadata!.ETag.Should().Be("\"\"");
        using var rawObjectPayload = await _Backend.GetObjectService!.GetObjectAsync(bucket, "without-meta");
        rawObjectPayload.ContentLength.Should().Be(1);

        var veryLargeLimitRequest = new S3Request(
            "GET",
            $"/{bucket}",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null)
        {
            MaxListObjectsEntries = (long)int.MaxValue + 1
        };
        (await _Backend.ListObjectsService!.ListObjectsAsync(bucket, veryLargeLimitRequest)).Should().NotBeNull();

        string uploadsRoot = Path.GetDirectoryName(_Backend.GetStagingDirectory("valid-upload-id"))!;
        Directory.CreateDirectory(Path.Combine(uploadsRoot, "bad..upload"));
        var multipartResult = await _Backend.ListMultipartUploadsService!.ListMultipartUploadsAsync(bucket);
        multipartResult.Uploads.Should().BeEmpty();
    }

    [TestMethod]
    public async Task FileSystemBackend_RejectsNegativeLengthAndRollsBackMetadataFailures()
    {
        var negativeLength = async () => await _Backend.WriteStreamToFileWithEtagAsync(
            Path.Combine(_TempDir, "negative-length"),
            Stream.Null,
            -1,
            CancellationToken.None);
        (await negativeLength.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);

        const string bucket = "metadata-rollback";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        var invalidMetadata = new Dictionary<string, string> { ["bad"] = "invalid\u0001xml" };

        byte[] newContent = Encoding.UTF8.GetBytes("new object");
        var newObjectFailure = async () => await _Backend.PutObjectService!.PutObjectAsync(
            bucket,
            "new.txt",
            new MemoryStream(newContent),
            newContent.Length,
            "text/plain",
            invalidMetadata);
        await newObjectFailure.Should().ThrowAsync<ArgumentException>();
        (await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "new.txt")).Should().BeNull();

        byte[] originalContent = Encoding.UTF8.GetBytes("original object");
        await _Backend.PutObjectService!.PutObjectAsync(
            bucket,
            "existing.txt",
            new MemoryStream(originalContent),
            originalContent.Length,
            "text/plain");

        byte[] replacementContent = Encoding.UTF8.GetBytes("replacement");
        var overwriteFailure = async () => await _Backend.PutObjectService!.PutObjectAsync(
            bucket,
            "existing.txt",
            new MemoryStream(replacementContent),
            replacementContent.Length,
            "text/plain",
            invalidMetadata);
        await overwriteFailure.Should().ThrowAsync<ArgumentException>();

        using var restored = await _Backend.GetObjectService!.GetObjectAsync(bucket, "existing.txt");
        using var restoredContent = new MemoryStream();
        await restored.Stream.CopyToAsync(restoredContent);
        restoredContent.ToArray().Should().Equal(originalContent);
    }

    [TestMethod]
    public async Task CopyObject_MetadataFailurePreservesExistingOrAbsentDestination()
    {
        const string bucket = "copy-commit-rollback";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        byte[] source = Encoding.UTF8.GetBytes("source");
        byte[] original = Encoding.UTF8.GetBytes("original");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "source", new MemoryStream(source), source.Length, "text/plain");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "existing", new MemoryStream(original), original.Length, "text/plain",
            new Dictionary<string, string> { ["author"] = "original" });
        var originalMetadata = await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "existing");
        var metadata = new Dictionary<string, string> { ["bad"] = "invalid\u0001xml" };

        foreach (string key in new[] { "existing", "new" })
        {
            var copy = () => _Backend.CopyObjectWithMetadataService!.CopyObjectAsync(bucket, "source", bucket, key, metadata);
            await copy.Should().ThrowAsync<ArgumentException>();
        }

        (await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "new")).Should().BeNull();
        (await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "existing"))!.ETag.Should().Be(originalMetadata!.ETag);
        (await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "existing"))!.Metadata["author"].Should().Be("original");
        using var payload = await _Backend.GetObjectService!.GetObjectAsync(bucket, "existing");
        using var content = new MemoryStream();
        await payload.Stream.CopyToAsync(content);
        content.ToArray().Should().Equal(original);
    }

    [TestMethod]
    public async Task DirectoryMarker_MetadataFailureDoesNotCreateDestination()
    {
        const string bucket = "directory-commit-rollback";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "source/", Stream.Null, 0, "text/plain");
        var metadata = new Dictionary<string, string> { ["bad"] = "invalid\u0001xml" };

        var put = () => _Backend.PutObjectService!.PutObjectAsync(bucket, "put/", Stream.Null, 0, "text/plain", metadata);
        await put.Should().ThrowAsync<ArgumentException>();
        (await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "put/")).Should().BeNull();

        var copy = () => _Backend.CopyObjectWithMetadataService!.CopyObjectAsync(bucket, "source/", bucket, "copy/", metadata);
        await copy.Should().ThrowAsync<ArgumentException>();
        (await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "copy/")).Should().BeNull();
    }

    [TestMethod]
    public async Task MultipartCompletion_MetadataFailurePreservesObjectStateAndUpload()
    {
        const string bucket = "multipart-commit-rollback";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        byte[] original = Encoding.UTF8.GetBytes("original");
        byte[] replacement = Encoding.UTF8.GetBytes("replacement");
        await _Backend.PutObjectService!.PutObjectAsync(bucket, "existing", new MemoryStream(original), original.Length, "text/plain");
        foreach (string key in new[] { "existing", "new" })
        {
            var upload = await _Backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, key);
            string etag = await _Backend.UploadPartService!.UploadPartAsync(bucket, key, upload.UploadId, 1, new MemoryStream(replacement), replacement.Length);
            var parts = new CompleteMultipartUpload { Parts = new List<Part> { new() { PartNumber = 1, ETag = etag } } };
            string metaPath = Path.Combine(_Backend.GetBucketPath(bucket), key + ".s3meta.xml");
            File.Delete(metaPath);
            Directory.CreateDirectory(metaPath);
            var complete = () => _Backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(bucket, key, upload.UploadId, parts);
            await complete.Should().ThrowAsync<IOException>();
            Directory.Delete(metaPath);

            if (key == "existing")
            {
                using var payload = await _Backend.GetObjectService!.GetObjectAsync(bucket, key);
                using var content = new MemoryStream();
                await payload.Stream.CopyToAsync(content);
                content.ToArray().Should().Equal(original);
            }
            else
            {
                (await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, key)).Should().BeNull();
            }
            (await _Backend.ListPartsService!.ListPartsAsync(bucket, key, upload.UploadId)).Parts.Should().ContainSingle();
            await _Backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(bucket, key, upload.UploadId, parts);
            using var completed = await _Backend.GetObjectService!.GetObjectAsync(bucket, key);
            using var completedContent = new MemoryStream();
            await completed.Stream.CopyToAsync(completedContent);
            completedContent.ToArray().Should().Equal(replacement);
        }
    }

    [TestMethod]
    public async Task FileSystemBackend_RejectsReparsePointsInObjectPaths()
    {
        const string bucket = "reparse-path";
        await _Backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        string outsideDirectory = Path.Combine(_TempDir, "outside");
        Directory.CreateDirectory(outsideDirectory);

        string linkPath = Path.Combine(_Backend.GetBucketPath(bucket), "linked");
        Directory.CreateSymbolicLink(linkPath, outsideDirectory);

        Action resolveLinkedObject = () => _Backend.GetObjectPath(bucket, "linked/object.txt");
        resolveLinkedObject.Should().Throw<S3Exception>()
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);

        var deleteResult = await _Backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync(
            bucket,
            new DeleteMultiple
            {
                Objects = new List<SharpS3.Models.Object> { new() { Key = "linked/object.txt" } }
            });
        deleteResult.Errors.Should().ContainSingle();
        deleteResult.Errors.Should().Contain(error => error.Code == ErrorCode.InvalidRequest);
    }

    [TestMethod]
    public void FileSystemPathResolver_EnforcesTheBucketRootBoundary()
    {
        string bucketPath = Path.GetFullPath(Path.Combine(_TempDir, "bucket"));
        string childPath = Path.Combine(bucketPath, "object.txt");
        string outsidePath = Path.GetFullPath(Path.Combine(_TempDir, "outside.txt"));

        FileSystemPathResolver.EnsureResolvedPathIsWithinBucket(bucketPath, childPath);
        FileSystemPathResolver.EnsureResolvedPathIsWithinBucket(bucketPath, bucketPath);
        Action outsideBucket = () =>
            FileSystemPathResolver.EnsureResolvedPathIsWithinBucket(bucketPath, outsidePath);
        outsideBucket.Should().Throw<S3Exception>()
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);
    }

    [TestMethod]
    public void FileSystemBackend_DeleteErrorMappingHandlesS3AndGenericExceptions()
    {
        var s3Error = FileSystemStorageBackend.CreateDeleteError(
            new S3Exception(new Error(ErrorCode.NoSuchKey, "missing")),
            "object",
            "version");
        s3Error.Code.Should().Be(ErrorCode.NoSuchKey);
        s3Error.Key.Should().Be("object");
        s3Error.VersionId.Should().Be("version");

        var s3WithoutError = FileSystemStorageBackend.CreateDeleteError(
            new S3Exception(),
            "object",
            string.Empty);
        s3WithoutError.Code.Should().Be(ErrorCode.InternalError);

        var genericError = FileSystemStorageBackend.CreateDeleteError(
            new IOException("disk failure"),
            "object",
            string.Empty);
        genericError.Code.Should().Be(ErrorCode.InternalError);
    }

    [TestMethod]
    [SupportedOSPlatform("windows")]
    public void FileSystemPathResolver_UnauthorizedDirectoryEnumerationReturnsFalse()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Directory ACL coverage requires Windows.");

        string directory = Path.Combine(_TempDir, "inaccessible");
        Directory.CreateDirectory(directory);
        var directoryInfo = new DirectoryInfo(directory);
        DirectorySecurity originalSecurity = directoryInfo.GetAccessControl();

        try
        {
            var deniedSecurity = new DirectorySecurity();
            deniedSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            deniedSecurity.AddAccessRule(new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User!,
                FileSystemRights.ListDirectory,
                AccessControlType.Deny));
            directoryInfo.SetAccessControl(deniedSecurity);

            FileSystemStorageBackend.IsEmptyDirectory(directory).Should().BeFalse();
        }
        finally
        {
            directoryInfo.SetAccessControl(originalSecurity);
        }
    }
}
