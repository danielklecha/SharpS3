namespace SharpS3.Tests.Unit;

using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Storage;
using SharpS3.Streams;

public partial class FileSystemStorageBackendTests
{
    

    #region UploadId-Path-Traversal-Defense

    [TestMethod]
    public async Task AbortMultipartUpload_PathTraversal_DoesNotDeleteHostDirectories()
    {
        // Create a sensitive canary directory outside _UploadsDirectory
        string canaryDir = Path.Combine(_TempDir, "CanaryImportantDir");
        Directory.CreateDirectory(canaryDir);
        File.WriteAllText(Path.Combine(canaryDir, "important.txt"), "DO NOT DELETE");

        await _Backend.CreateBucketAsync("test-bucket", null);

        string[] maliciousUploadIds = new[]
        {
            "..",
            "../CanaryImportantDir",
            @"..\CanaryImportantDir",
            "../../",
            @"..\..\",
            Path.Combine("..", "CanaryImportantDir")
        };

        foreach (var badUploadId in maliciousUploadIds)
        {
            var act = () => _Backend.AbortMultipartUploadAsync("test-bucket", "some-key", badUploadId);
            (await act.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);
        }

        // Verify the canary directory and file were protected and still exist
        Directory.Exists(canaryDir).Should().BeTrue();
        File.Exists(Path.Combine(canaryDir, "important.txt")).Should().BeTrue();
    }

    [TestMethod]
    public async Task UploadPart_PathTraversal_UploadId_ThrowsNoSuchUpload()
    {
        await _Backend.CreateBucketAsync("test-bucket", null);

        using var data = new MemoryStream(new byte[] { 1, 2, 3 });
        var act = () => _Backend.UploadPartAsync("test-bucket", "some-key", "../escape", 1, data, 3);
        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task CompleteMultipartUpload_PathTraversal_UploadId_ThrowsNoSuchUpload()
    {
        await _Backend.CreateBucketAsync("test-bucket", null);

        var parts = new CompleteMultipartUpload();
        var act = () => _Backend.CompleteMultipartUploadAsync("test-bucket", "some-key", "../escape", parts);
        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task ListParts_PathTraversal_UploadId_ThrowsNoSuchUpload()
    {
        await _Backend.CreateBucketAsync("test-bucket", null);

        var act = () => _Backend.ListPartsAsync("test-bucket", "some-key", "../escape");
        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    #endregion

    #region Bucket-Name-Hardening

    [TestMethod]
    public async Task BucketName_StartingWithDot_Or_SystemDirectoryCollision_Rejected()
    {
        string[] dotBuckets = new[]
        {
            ".uploads",
            ".hidden",
            ".",
            "..",
            "...test",
            "mybucket."
        };

        foreach (var badBucket in dotBuckets)
        {
            var actCreate = () => _Backend.CreateBucketAsync(badBucket, null);
            (await actCreate.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);

            var actExists = () => _Backend.BucketExistsAsync(badBucket);
            (await actExists.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);
        }
    }

    [TestMethod]
    public async Task BucketName_WindowsReservedDeviceNames_Rejected()
    {
        string[] reservedNames = new[]
        {
            "con", "CON", "prn", "PRN", "aux", "AUX", "nul", "NUL",
            "com1", "COM9", "lpt1", "LPT9"
        };

        foreach (var reserved in reservedNames)
        {
            var actCreate = () => _Backend.CreateBucketAsync(reserved, null);
            (await actCreate.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);

            var actExists = () => _Backend.BucketExistsAsync(reserved);
            (await actExists.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);
        }
    }

    [TestMethod]
    public async Task InMemoryStorageBackend_BucketNameValidation_RejectsInvalidNames()
    {
        var memBackend = new InMemoryStorageBackend();

        string[] invalidNames = new[]
        {
            "",
            "   ",
            ".uploads",
            ".hidden",
            "trailingdot.",
            "slash/in/name",
            "backslash\\in\\name"
        };

        foreach (var badName in invalidNames)
        {
            var act = () => memBackend.CreateBucketAsync(badName, null);
            (await act.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);
        }
    }

    #endregion

    #region Metadata-and-ADS-Protection

    [TestMethod]
    public async Task ObjectKey_DirectMetadataFileAccess_Forbidden()
    {
        await _Backend.CreateBucketAsync("meta-test-bucket", null);

        string[] metaKeys = new[]
        {
            ".s3bucket.xml",
            "/.s3bucket.xml",
            "file.txt.s3meta.xml",
            "dir/nested.bin.s3meta.xml"
        };

        foreach (var metaKey in metaKeys)
        {
            // Get
            var actGet = () => _Backend.GetObjectAsync("meta-test-bucket", metaKey);
            (await actGet.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.AccessDenied);

            // Put
            using var putStream = new MemoryStream(Encoding.UTF8.GetBytes("<xml/>"));
            var actPut = () => _Backend.PutObjectAsync("meta-test-bucket", metaKey, putStream, 6, "text/xml");
            (await actPut.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.AccessDenied);

            // Delete
            var actDel = () => _Backend.DeleteObjectAsync("meta-test-bucket", metaKey);
            (await actDel.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
        }
    }

    [TestMethod]
    public async Task ObjectKey_NtfsAlternateDataStreamColon_Forbidden()
    {
        await _Backend.CreateBucketAsync("ads-test-bucket", null);

        string[] adsKeys = new[]
        {
            "file.txt:stream",
            "file.txt:$DATA",
            "folder:hidden/file.bin"
        };

        foreach (var adsKey in adsKeys)
        {
            var actGet = () => _Backend.GetObjectAsync("ads-test-bucket", adsKey);
            (await actGet.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);

            using var putStream = new MemoryStream(new byte[] { 1 });
            var actPut = () => _Backend.PutObjectAsync("ads-test-bucket", adsKey, putStream, 1, "text/plain");
            (await actPut.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);
        }
    }

    [TestMethod]
    public async Task ObjectKey_DotAndDoubleDot_RejectedAsInvalidRequest()
    {
        await _Backend.CreateBucketAsync("dot-test-bucket", null);

        var actDot = () => _Backend.GetObjectAsync("dot-test-bucket", ".");
        (await actDot.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);

        var actDotDot = () => _Backend.GetObjectAsync("dot-test-bucket", "..");
        (await actDotDot.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);
    }

    #endregion

    #region Stream-Hardening

    [TestMethod]
    public async Task AwsChunkedDecodingStream_MaxChunkSize_Exceeded_ThrowsInvalidDataException()
    {
        // 0x100 = 256 bytes declared in header
        var payload = Encoding.ASCII.GetBytes("100\r\n" + new string('a', 256) + "\r\n0\r\n\r\n");
        using var ms = new MemoryStream(payload);
        using var chunkedStream = new AwsChunkedDecodingStream(ms)
        {
            MaxChunkSize = 128 // Limit to 128 bytes
        };

        byte[] buf = new byte[512];
        var act = () => chunkedStream.ReadAsync(buf, 0, buf.Length);
        await act.Should().ThrowAsync<InvalidDataException>()
            .WithMessage("*exceeds maximum allowed limit*");
    }

    [TestMethod]
    public async Task AwsChunkedDecodingStream_MaxLineLength_Exceeded_ThrowsInvalidDataException()
    {
        // Very long header line exceeding MaxLineLength
        string longLine = new string('F', 200) + "\r\n";
        using var ms = new MemoryStream(Encoding.ASCII.GetBytes(longLine));
        using var chunkedStream = new AwsChunkedDecodingStream(ms)
        {
            MaxLineLength = 50 // Limit to 50 characters
        };

        byte[] buf = new byte[64];
        var act = () => chunkedStream.ReadAsync(buf, 0, buf.Length);
        await act.Should().ThrowAsync<InvalidDataException>()
            .WithMessage("*exceeds maximum length*");
    }

    [TestMethod]
    public async Task AwsChunkedDecodingStream_MaxTrailersCount_Exceeded_ThrowsInvalidDataException()
    {
        // 0-length chunk with 4 trailers
        var payload = "0\r\nTrailer-A: 1\r\nTrailer-B: 2\r\nTrailer-C: 3\r\nTrailer-D: 4\r\n\r\n";
        using var ms = new MemoryStream(Encoding.ASCII.GetBytes(payload));
        using var chunkedStream = new AwsChunkedDecodingStream(ms)
        {
            MaxTrailersCount = 2 // Limit to 2 trailers
        };

        byte[] buf = new byte[64];
        var act = () => chunkedStream.ReadAsync(buf, 0, buf.Length);
        await act.Should().ThrowAsync<InvalidDataException>()
            .WithMessage("*exceeds maximum limit*");
    }

    #endregion

    #region Internal-Metadata-And-Security-Remediations

    [TestMethod]
    public async Task FileSystemStorageBackend_MetadataWrites_CancelledToken_ThrowsOperationCanceledException()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "SharpS3_CancelledMetaTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(baseDir);
        try
        {
            var fsBackend = new FileSystemStorageBackend(baseDir);
            await fsBackend.CreateBucketAsync("cancel-bucket", null);

            using var cts = new System.Threading.CancellationTokenSource();
            cts.Cancel();

            // Bucket metadata cancellation
            Func<Task> actBucket = async () => await fsBackend.WriteBucketMetaAsync(
                fsBackend.GetBucketPath("cancel-bucket"),
                new FileSystemStorageBackend.BucketMetadata(),
                cts.Token);
            await actBucket.Should().ThrowAsync<OperationCanceledException>();

            // Object metadata cancellation
            string objPath = Path.Combine(fsBackend.GetBucketPath("cancel-bucket"), "test.obj");
            Func<Task> actObj = async () => await fsBackend.WriteMetaAsync(
                objPath,
                new FileSystemStorageBackend.FileMetadata(),
                cts.Token);
            await actObj.Should().ThrowAsync<OperationCanceledException>();
        }
        finally
        {
            try { Directory.Delete(baseDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_FileShareDelete_AllowsConcurrentOverwrite()
    {
        await _Backend.CreateBucketAsync("share-bucket", null);
        byte[] initial = Encoding.UTF8.GetBytes("Initial Content");
        using (var initMs = new MemoryStream(initial))
        {
            await _Backend.PutObjectAsync("share-bucket", "doc.txt", initMs, initial.Length, "text/plain");
        }

        // Open read handle
        var payload = await _Backend.GetObjectAsync("share-bucket", "doc.txt");
        try
        {
            byte[] updated = Encoding.UTF8.GetBytes("Updated Content");
            using var updateMs = new MemoryStream(updated);

            // Overwrite while read handle is open - should succeed due to FileShare.Delete
            Func<Task> overwrite = async () =>
            {
                await _Backend.PutObjectAsync("share-bucket", "doc.txt", updateMs, updated.Length, "text/plain");
            };

            await overwrite.Should().NotThrowAsync();
        }
        finally
        {
            payload.Dispose();
        }
    }

    [TestMethod]
    public async Task GetObjectPath_InternalMetadataAccessWithTrailingDotOrSpace_ThrowsAccessDenied()
    {
        await _Backend.CreateBucketAsync("sec-meta-bucket", null);

        // Put a normal object so its .s3meta.xml exists
        byte[] data = Encoding.UTF8.GetBytes("sample data");
        using (var ms = new MemoryStream(data))
        {
            await _Backend.PutObjectAsync("sec-meta-bucket", "sample.txt", ms, data.Length, "text/plain");
        }

        // Direct access to .s3meta.xml with trailing dot or space
        var actDot = async () => await _Backend.GetObjectAsync("sec-meta-bucket", "sample.txt.s3meta.xml.");
        var exDot = await actDot.Should().ThrowAsync<S3Exception>();
        exDot.Which.Error.Code.Should().Be(ErrorCode.AccessDenied);

        var actSpace = async () => await _Backend.GetObjectAsync("sec-meta-bucket", "sample.txt.s3meta.xml ");
        var exSpace = await actSpace.Should().ThrowAsync<S3Exception>();
        exSpace.Which.Error.Code.Should().Be(ErrorCode.AccessDenied);

        // Direct access to bucket meta with trailing dot or space
        var actBucketDot = async () => await _Backend.GetObjectAsync("sec-meta-bucket", ".s3bucket.xml.");
        var exBucketDot = await actBucketDot.Should().ThrowAsync<S3Exception>();
        exBucketDot.Which.Error.Code.Should().Be(ErrorCode.AccessDenied);

        var actBucketSpace = async () => await _Backend.GetObjectAsync("sec-meta-bucket", ".s3bucket.xml ");
        var exBucketSpace = await actBucketSpace.Should().ThrowAsync<S3Exception>();
        exBucketSpace.Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
    }

    [TestMethod]
    public async Task GetObjectPath_Short83Alias_ThrowsAccessDenied()
    {
        await _Backend.CreateBucketAsync("sec-meta-bucket-83", null);

        var act83Meta = async () => await _Backend.GetObjectAsync("sec-meta-bucket-83", "s3meta~1.xml");
        var ex83Meta = await act83Meta.Should().ThrowAsync<S3Exception>();
        ex83Meta.Which.Error.Code.Should().Be(ErrorCode.AccessDenied);

        var act83Bucket = async () => await _Backend.GetObjectAsync("sec-meta-bucket-83", "s3buck~1.xml");
        var ex83Bucket = await act83Bucket.Should().ThrowAsync<S3Exception>();
        ex83Bucket.Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
    }

    #endregion

    #region Security-Remediation-FileSystem-Tests

    [TestMethod]
    public async Task CopyObjectAsync_SelfCopy_DoesNotThrowFileLockException()
    {
        await _Backend.CreateBucketAsync("copy-bucket", null);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("hello self copy"));
        await _Backend.PutObjectAsync("copy-bucket", "item.txt", stream, 15, "text/plain");

        // Self-copy: copying an object to the exact same path
        Func<Task> act = async () => await _Backend.CopyObjectAsync("copy-bucket", "item.txt", "copy-bucket", "item.txt");
        await act.Should().NotThrowAsync();
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_RecoverUploadStateFromUploadInfo()
    {
        await _Backend.CreateBucketAsync("recover-bucket", null);
        var init = await _Backend.CreateMultipartUploadAsync("recover-bucket", "recover.bin");

        // Create a new FileSystemStorageBackend pointing to the same directory (simulating restart where _ActiveUploads is empty)
        var restartedBackend = new FileSystemStorageBackend(_tempDir);

        using var dataStream = new MemoryStream(new byte[] { 1, 2, 3 });
        string partEtag = await restartedBackend.UploadPartAsync("recover-bucket", "recover.bin", init.UploadId, 1, dataStream, 3);
        partEtag.Should().NotBeNullOrEmpty();

        var partsList = await restartedBackend.ListPartsAsync("recover-bucket", "recover.bin", init.UploadId);
        partsList.Parts.Should().HaveCount(1);
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_ListParts_BucketKeyMismatch_ThrowsNoSuchUpload()
    {
        await _Backend.CreateBucketAsync("bkt-orig", null);
        var init = await _Backend.CreateMultipartUploadAsync("bkt-orig", "orig.bin");

        // Mismatched bucket
        Func<Task> actBucket = async () => await _Backend.ListPartsAsync("bkt-other", "orig.bin", init.UploadId);
        (await actBucket.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        // Mismatched key
        Func<Task> actKey = async () => await _Backend.ListPartsAsync("bkt-orig", "other.bin", init.UploadId);
        (await actKey.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_CompleteMultipartUpload_ValidatePartETags_ValidMatch()
    {
        _Backend.ValidatePartETags = true;
        await _Backend.CreateBucketAsync("etag-match-bkt", null);
        var init = await _Backend.CreateMultipartUploadAsync("etag-match-bkt", "matched.bin");

        using var data = new MemoryStream(new byte[] { 1, 2, 3 });
        string partEtag = await _Backend.UploadPartAsync("etag-match-bkt", "matched.bin", init.UploadId, 1, data, 3);

        var completeUpload = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new Part { PartNumber = 1, ETag = partEtag }
            }
        };

        var res = await _Backend.CompleteMultipartUploadAsync("etag-match-bkt", "matched.bin", init.UploadId, completeUpload);
        res.ETag.Should().NotBeNullOrEmpty();
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_GetUploadState_CorruptedOrMissingInfo()
    {
        await _Backend.CreateBucketAsync("corrupt-bkt", null);
        var init = await _Backend.CreateMultipartUploadAsync("corrupt-bkt", "file.bin");

        // Overwrite .uploadinfo with single line or corrupted data
        string stagingDir = Path.Combine(_tempDir, ".uploads", init.UploadId);
        string infoPath = Path.Combine(stagingDir, ".uploadinfo");
        File.WriteAllText(infoPath, "only_one_line");

        var newBackend = new FileSystemStorageBackend(_tempDir);
        // UploadState returns null because file has < 2 lines, fallback proceeds gracefully
        using var data = new MemoryStream(new byte[] { 1 });
        string partEtag = await newBackend.UploadPartAsync("corrupt-bkt", "file.bin", init.UploadId, 1, data, 1);
        partEtag.Should().NotBeNullOrEmpty();

        // Test file locked with FileShare.None to hit catch block
        using (var lockStream = new FileStream(infoPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            using var data2 = new MemoryStream(new byte[] { 2 });
            string partEtag2 = await newBackend.UploadPartAsync("corrupt-bkt", "file.bin", init.UploadId, 1, data2, 1);
            partEtag2.Should().NotBeNullOrEmpty();
        }
    }

    [TestMethod]
    public async Task FileSystemBackend_NullUploadState_WhenUploadInfoMissing_CoversFalseBranches()
    {
        string fakeUploadId = Guid.NewGuid().ToString("N");
        string stagingDir = Path.Combine(_tempDir, ".uploads", fakeUploadId);
        Directory.CreateDirectory(stagingDir);

        // 1. CompleteMultipartUploadAsync when upload == null
        Func<Task> actComplete = async () => await _Backend.CompleteMultipartUploadAsync("some-bucket", "some-key", fakeUploadId, new CompleteMultipartUpload());
        await actComplete.Should().ThrowAsync<S3Exception>();

        // 2. AbortMultipartUploadAsync when upload == null
        await _Backend.AbortMultipartUploadAsync("some-bucket", "some-key", fakeUploadId);
        Directory.Exists(stagingDir).Should().BeFalse();

        // 3. ListPartsAsync when upload == null
        Directory.CreateDirectory(stagingDir);
        var listParts = await _Backend.ListPartsAsync("some-bucket", "some-key", fakeUploadId);
        listParts.Parts.Should().BeEmpty();
    }

    [TestMethod]
    public async Task FileSystemBackend_CompleteMultipartUpload_NullPartsVariations()
    {
        await _Backend.CreateBucketAsync("parts-bucket", null);
        var init = await _Backend.CreateMultipartUploadAsync("parts-bucket", "parts.bin");
        string stagingDir = Path.Combine(_tempDir, ".uploads", init.UploadId);

        // Write a part file directly so fallback listing works
        File.WriteAllBytes(Path.Combine(stagingDir, "1.part"), new byte[] { 1, 2, 3 });

        // parts == null
        var res1 = await _Backend.CompleteMultipartUploadAsync("parts-bucket", "parts.bin", init.UploadId, null!);
        res1.Bucket.Should().Be("parts-bucket");

        // parts.Parts == null
        var init2 = await _Backend.CreateMultipartUploadAsync("parts-bucket", "parts2.bin");
        string stagingDir2 = Path.Combine(_tempDir, ".uploads", init2.UploadId);
        File.WriteAllBytes(Path.Combine(stagingDir2, "1.part"), new byte[] { 1, 2, 3 });

        var res2 = await _Backend.CompleteMultipartUploadAsync("parts-bucket", "parts2.bin", init2.UploadId, new CompleteMultipartUpload { Parts = null! });
        res2.Bucket.Should().Be("parts-bucket");
    }

    [TestMethod]
    public async Task FileSystemBackend_CompleteMultipartUpload_EtagMissingFallback()
    {
        _Backend.ValidatePartETags = true;
        await _Backend.CreateBucketAsync("etag-missing-bkt", null);
        var init = await _Backend.CreateMultipartUploadAsync("etag-missing-bkt", "item.bin");
        using var ms = new MemoryStream(new byte[] { 1, 2, 3 });
        string partEtag = await _Backend.UploadPartAsync("etag-missing-bkt", "item.bin", init.UploadId, 1, ms, 3);

        // Delete .etag file to trigger File.Exists(etagPath) == false
        string etagPath = Path.Combine(_tempDir, ".uploads", init.UploadId, "1.part.etag");
        if (File.Exists(etagPath)) File.Delete(etagPath);

        // If part etag in CompleteMultipartUpload is "\"\"" or empty, recordedEtag falls back to "\"\"" and matches!
        var complete = new CompleteMultipartUpload
        {
            Parts = new List<Part> { new Part { PartNumber = 1, ETag = "\"\"" } }
        };
        var res = await _Backend.CompleteMultipartUploadAsync("etag-missing-bkt", "item.bin", init.UploadId, complete);
        res.Bucket.Should().Be("etag-missing-bkt");
    }

    [TestMethod]
    public async Task FileSystemBackend_DeleteMultipleObjects_WhenDeleteThrowsNonS3Exception_RecordsInternalError()
    {
        await _Backend.CreateBucketAsync("del-mult-bkt", null);

        var req = new DeleteMultiple
        {
            Objects = new List<SharpS3.Models.Object>
            {
                new SharpS3.Models.Object("bad\0key")
            }
        };

        var res = await _Backend.DeleteMultipleObjectsAsync("del-mult-bkt", req);
        res.Errors.Should().NotBeEmpty();
        res.Errors[0].Code.Should().Be(ErrorCode.InternalError);
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_WindowsReservedNames_InKeys_ThrowsInvalidRequest()
    {
        await _Backend.CreateBucketAsync("reserved-bkt", null);

        // Reserved base names like CON, AUX.txt, COM1/sub, PRN
        Func<Task> act1 = async () => _Backend.GetObjectMetadataAsync("reserved-bkt", "con");
        (await act1.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);

        Func<Task> act2 = async () => _Backend.GetObjectMetadataAsync("reserved-bkt", "folder/aux.txt");
        (await act2.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);

        Func<Task> act3 = async () => _Backend.GetObjectMetadataAsync("reserved-bkt", "sub/com1/file.dat");
        (await act3.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);

        Func<Task> act4 = async () => _Backend.GetObjectMetadataAsync("reserved-bkt", "prn");
        (await act4.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_MultipartUpload_KeyWithNewlines_PreservedCorrectly()
    {
        await _Backend.CreateBucketAsync("newline-bkt", null);
        string complexKey = "line1\nline2\r\nline3 with spaces.txt";

        var init = await _Backend.CreateMultipartUploadAsync("newline-bkt", complexKey);

        // Simulate restarting backend to force recovery from .uploadinfo
        var restartedBackend = new FileSystemStorageBackend(_tempDir);

        using var partData = new MemoryStream(new byte[] { 1, 2, 3 });
        string partEtag = await restartedBackend.UploadPartAsync("newline-bkt", complexKey, init.UploadId, 1, partData, 3);
        partEtag.Should().NotBeNullOrEmpty();

        var parts = await restartedBackend.ListPartsAsync("newline-bkt", complexKey, init.UploadId);
        parts.Key.Should().Be(complexKey);
        parts.Parts.Should().HaveCount(1);
    }

    #endregion



    #region Relocated-Edge-FileSystem-Test

    [TestMethod]
    public async Task FileSystemBackend_SecurityAndValidation_Rejections()
    {
        var backend = new FileSystemStorageBackend(_tempDir);

        // 1. Invalid bucket name (whitespace or invalid chars)
        var actInvalidBucket1 = async () => await backend.CreateBucketAsync("   ", null);
        (await actInvalidBucket1.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);

        var actInvalidBucket2 = async () => await backend.CreateBucketAsync("bucket?name*", null);
        (await actInvalidBucket2.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);

        // 2. NoSuchBucket when accessing non-existent bucket
        var actNoSuchBucket = async () => await backend.GetObjectMetadataAsync("ghost-bucket", "file.txt");
        (await actNoSuchBucket.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        // Create valid bucket
        await backend.CreateBucketAsync("safe-bucket", null);

        // 3. Path traversal attack in key
        var actPathTraversal = async () => await backend.GetObjectAsync("safe-bucket", "../../traversal.txt");
        (await actPathTraversal.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);

        // 4. NoSuchKey on non-existent file
        var actNoSuchKey = async () => await backend.GetObjectAsync("safe-bucket", "missing.txt");
        (await actNoSuchKey.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        // 5. Corrupted bucket metadata file (.s3bucket.xml)
        string bucketPath = Path.Combine(_tempDir, "safe-bucket");
        string metaPath = Path.Combine(bucketPath, ".s3bucket.xml");
        await File.WriteAllTextAsync(metaPath, "CORRUPT_NOT_XML<<<>>>");

        // Should fall back cleanly to default metadata rather than throwing unhandled exception
        var location = await backend.GetBucketLocationAsync("safe-bucket");
        location.Should().NotBeNull();

        // 6. Corrupted object metadata file (.s3meta.xml)
        byte[] payload = Encoding.UTF8.GetBytes("Object data");
        using var mem = new MemoryStream(payload);
        await backend.PutObjectAsync("safe-bucket", "doc.txt", mem, payload.Length, "text/plain");

        string objMetaPath = Path.Combine(bucketPath, "doc.txt.s3meta.xml");
        await File.WriteAllTextAsync(objMetaPath, "INVALID_XML_METADATA");

        // Metadata getter handles corrupt file gracefully
        var meta = await backend.GetObjectMetadataAsync("safe-bucket", "doc.txt");
        meta.Should().NotBeNull();
        meta!.Key.Should().Be("doc.txt");

        // 7. Multipart operations on non-existent upload
        var actNoSuchUpload = async () => await backend.UploadPartAsync("safe-bucket", "doc.txt", "non-existent-upload", 1, Stream.Null, 0);
        (await actNoSuchUpload.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        var actCompleteMissing = async () => await backend.CompleteMultipartUploadAsync(
            "safe-bucket", "doc.txt", "non-existent-upload", new CompleteMultipartUpload());
        (await actCompleteMissing.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        // Aborting non-existent upload shouldn't throw or should throw NoSuchUpload
        await backend.AbortMultipartUploadAsync("safe-bucket", "doc.txt", "non-existent-upload");
    }

    #endregion
}
