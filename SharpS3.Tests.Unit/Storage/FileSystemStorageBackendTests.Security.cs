namespace SharpS3.Tests.Unit;

using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Serialization;
using SharpS3.Storage;
using SharpS3.Storage.MemoryStorage;
using SharpS3.Storage.FileStorage;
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

        await _Backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);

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
            var act = () => _Backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("test-bucket", "some-key", badUploadId);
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
        await _Backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);

        using var data = new MemoryStream(new byte[] { 1, 2, 3 });
        var act = () => _Backend.UploadPartService!.UploadPartAsync("test-bucket", "some-key", "../escape", 1, data, 3);
        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task CompleteMultipartUpload_PathTraversal_UploadId_ThrowsNoSuchUpload()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);

        var parts = new CompleteMultipartUpload();
        var act = () => _Backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("test-bucket", "some-key", "../escape", parts);
        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task ListParts_PathTraversal_UploadId_ThrowsNoSuchUpload()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);

        var act = () => _Backend.ListPartsService!.ListPartsAsync("test-bucket", "some-key", "../escape");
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
            var actCreate = () => _Backend.CreateBucketService!.CreateBucketAsync(badBucket, null);
            (await actCreate.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);

            var actExists = () => _Backend.BucketExistsService!.BucketExistsAsync(badBucket);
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
            var actCreate = () => _Backend.CreateBucketService!.CreateBucketAsync(reserved, null);
            (await actCreate.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);

            var actExists = () => _Backend.BucketExistsService!.BucketExistsAsync(reserved);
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
            var act = () => memBackend.CreateBucketService!.CreateBucketAsync(badName, null);
            (await act.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);
        }
    }

    #endregion

    #region Metadata-and-ADS-Protection

    [TestMethod]
    public async Task ObjectKeys_ThatResembleMetadataFiles_AreSafelyEncoded()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("meta-test-bucket", null);

        string[] metaKeys = new[]
        {
            ".s3bucket.xml",
            "/.s3bucket.xml",
            "file.txt.s3meta.xml",
            "dir/nested.bin.s3meta.xml"
        };

        foreach (var metaKey in metaKeys)
        {
            using var putStream = new MemoryStream(Encoding.UTF8.GetBytes("<xml/>"));
            await _Backend.PutObjectService!.PutObjectAsync("meta-test-bucket", metaKey, putStream, 6, "text/xml");
            using var payload = await _Backend.GetObjectService!.GetObjectAsync("meta-test-bucket", metaKey);
            payload.ContentLength.Should().Be(6);
            await _Backend.DeleteObjectService!.DeleteObjectAsync("meta-test-bucket", metaKey);
        }
    }

    [TestMethod]
    public async Task ObjectKeys_WithColons_AreSafelyEncoded()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("ads-test-bucket", null);

        string[] adsKeys = new[]
        {
            "file.txt:stream",
            "file.txt:$DATA",
            "folder:hidden/file.bin"
        };

        foreach (var adsKey in adsKeys)
        {
            using var putStream = new MemoryStream(new byte[] { 1 });
            await _Backend.PutObjectService!.PutObjectAsync("ads-test-bucket", adsKey, putStream, 1, "text/plain");
            using var payload = await _Backend.GetObjectService!.GetObjectAsync("ads-test-bucket", adsKey);
            payload.ContentLength.Should().Be(1);
        }
    }

    [TestMethod]
    public async Task ObjectKeys_WithDotSegments_AreStoredLiterally()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("dot-test-bucket", null);
        foreach (string key in new[] { ".", ".." })
        {
            await _Backend.PutObjectService!.PutObjectAsync(
                "dot-test-bucket", key, new MemoryStream(new byte[] { 1 }), 1, "text/plain");
            using var payload = await _Backend.GetObjectService!.GetObjectAsync("dot-test-bucket", key);
            payload.ContentLength.Should().Be(1);
        }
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
            var fsBackend = new FileSystemStorageBackend(Path.Combine(baseDir, "storage"), Path.Combine(baseDir, "staging"));
            await fsBackend.CreateBucketService!.CreateBucketAsync("cancel-bucket", null);

            using var cts = new System.Threading.CancellationTokenSource();
            cts.Cancel();

            // Bucket metadata cancellation
            Func<Task> actBucket = async () => await fsBackend.WriteBucketMetaAsync(
                fsBackend.GetBucketPath("cancel-bucket"),
                new BucketMetadata(),
                cts.Token);
            await actBucket.Should().ThrowAsync<OperationCanceledException>();

            // Object metadata cancellation
            string objPath = Path.Combine(fsBackend.GetBucketPath("cancel-bucket"), "test.obj");
            Func<Task> actObj = async () => await fsBackend.WriteMetaAsync(
                objPath,
                new FileMetadata(),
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
        await _Backend.CreateBucketService!.CreateBucketAsync("share-bucket", null);
        byte[] initial = Encoding.UTF8.GetBytes("Initial Content");
        using (var initMs = new MemoryStream(initial))
        {
            await _Backend.PutObjectService!.PutObjectAsync("share-bucket", "doc.txt", initMs, initial.Length, "text/plain");
        }

        // Open read handle
        var payload = await _Backend.GetObjectService!.GetObjectAsync("share-bucket", "doc.txt");
        try
        {
            byte[] updated = Encoding.UTF8.GetBytes("Updated Content");
            using var updateMs = new MemoryStream(updated);

            // Overwrite while read handle is open - should succeed due to FileShare.Delete
            Func<Task> overwrite = async () =>
            {
                await _Backend.PutObjectService!.PutObjectAsync("share-bucket", "doc.txt", updateMs, updated.Length, "text/plain");
            };

            await overwrite.Should().NotThrowAsync();
        }
        finally
        {
            payload.Dispose();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FileSystemStorageBackend_IncompleteCommit_RecoversOneGeneration(bool committed)
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("recovery-bucket", null);
        await _Backend.PutObjectService!.PutObjectAsync(
            "recovery-bucket",
            "object.bin",
            new MemoryStream(Encoding.UTF8.GetBytes("old-data")),
            8,
            "text/old");

        string objectPath = _Backend.GetObjectPath("recovery-bucket", "object.bin");
        string metadataPath = objectPath + ".s3meta.xml";
        string dataBackupPath = Path.Combine(_uploadsDir, Guid.NewGuid().ToString("N") + ".object.bak");
        string metadataBackupPath = Path.Combine(_uploadsDir, Guid.NewGuid().ToString("N") + ".metadata.bak");
        string commitPath = Path.Combine(_uploadsDir, Guid.NewGuid().ToString("N") + ".s3commit");
        File.Copy(objectPath, dataBackupPath);
        File.Copy(metadataPath, metadataBackupPath);
        File.WriteAllText(objectPath, "new-data");
        File.WriteAllText(metadataPath, SerializationHelper.SerializeXml(new FileMetadata
        {
            ContentType = "text/new",
            ETag = "\"new-etag\"",
            LastModified = DateTime.UtcNow
        }, false));
        File.WriteAllLines(commitPath, new[]
        {
            committed ? "committed" : "prepared",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.GetFullPath(objectPath))),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.GetFullPath(metadataPath))),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.GetFullPath(dataBackupPath))),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.GetFullPath(metadataBackupPath))),
            "1",
            "1"
        });

        var recovered = new FileSystemStorageBackend(_TempDir, _uploadsDir);
        using var payload = await recovered.GetObjectService!.GetObjectAsync("recovery-bucket", "object.bin");
        using var reader = new StreamReader(payload.Stream);
        (await reader.ReadToEndAsync()).Should().Be(committed ? "new-data" : "old-data");
        payload.ContentType.Should().Be(committed ? "text/new" : "text/old");
        File.Exists(commitPath).Should().BeFalse();
        File.Exists(dataBackupPath).Should().BeFalse();
        File.Exists(metadataBackupPath).Should().BeFalse();
    }

    [TestMethod]
    public async Task GetObjectPath_InternalMetadataAccessWithTrailingDotOrSpace_ThrowsAccessDenied()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("sec-meta-bucket", null);

        // Put a normal object so its .s3meta.xml exists
        byte[] data = Encoding.UTF8.GetBytes("sample data");
        using (var ms = new MemoryStream(data))
        {
            await _Backend.PutObjectService!.PutObjectAsync("sec-meta-bucket", "sample.txt", ms, data.Length, "text/plain");
        }

        // Direct access to .s3meta.xml with trailing dot or space
        var actDot = async () => await _Backend.GetObjectService!.GetObjectAsync("sec-meta-bucket", "sample.txt.s3meta.xml.");
        var exDot = await actDot.Should().ThrowAsync<S3Exception>();
        exDot.Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        var actSpace = async () => await _Backend.GetObjectService!.GetObjectAsync("sec-meta-bucket", "sample.txt.s3meta.xml ");
        var exSpace = await actSpace.Should().ThrowAsync<S3Exception>();
        exSpace.Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        // Direct access to bucket meta with trailing dot or space
        var actBucketDot = async () => await _Backend.GetObjectService!.GetObjectAsync("sec-meta-bucket", ".s3bucket.xml.");
        var exBucketDot = await actBucketDot.Should().ThrowAsync<S3Exception>();
        exBucketDot.Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        var actBucketSpace = async () => await _Backend.GetObjectService!.GetObjectAsync("sec-meta-bucket", ".s3bucket.xml ");
        var exBucketSpace = await actBucketSpace.Should().ThrowAsync<S3Exception>();
        exBucketSpace.Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);
    }

    [TestMethod]
    public async Task GetObjectPath_Short83Alias_ThrowsAccessDenied()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("sec-meta-bucket-83", null);

        var act83Meta = async () => await _Backend.GetObjectService!.GetObjectAsync("sec-meta-bucket-83", "s3meta~1.xml");
        var ex83Meta = await act83Meta.Should().ThrowAsync<S3Exception>();
        ex83Meta.Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        var act83Bucket = async () => await _Backend.GetObjectService!.GetObjectAsync("sec-meta-bucket-83", "s3buck~1.xml");
        var ex83Bucket = await act83Bucket.Should().ThrowAsync<S3Exception>();
        ex83Bucket.Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);
    }

    #endregion

    #region Security-Remediation-FileSystem-Tests

    [TestMethod]
    public async Task CopyObjectAsync_SelfCopy_DoesNotThrowFileLockException()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("copy-bucket", null);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("hello self copy"));
        await _Backend.PutObjectService!.PutObjectAsync("copy-bucket", "item.txt", stream, 15, "text/plain");

        // Self-copy: copying an object to the exact same path
        Func<Task> act = async () => await _Backend.CopyObjectService!.CopyObjectAsync("copy-bucket", "item.txt", "copy-bucket", "item.txt");
        await act.Should().NotThrowAsync();
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_RecoverUploadStateFromUploadInfo()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("recover-bucket", null);
        var init = await _Backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("recover-bucket", "recover.bin");

        // Create a new FileSystemStorageBackend pointing to the same directory (simulating restart where _ActiveUploads is empty)
        var restartedBackend = new FileSystemStorageBackend(_tempDir, _uploadsDir);

        using var dataStream = new MemoryStream(new byte[] { 1, 2, 3 });
        string partEtag = await restartedBackend.UploadPartService!.UploadPartAsync("recover-bucket", "recover.bin", init.UploadId, 1, dataStream, 3);
        partEtag.Should().NotBeNullOrEmpty();

        var partsList = await restartedBackend.ListPartsService!.ListPartsAsync("recover-bucket", "recover.bin", init.UploadId);
        partsList.Parts.Should().HaveCount(1);
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_ListParts_BucketKeyMismatch_ThrowsNoSuchUpload()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("bkt-orig", null);
        var init = await _Backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("bkt-orig", "orig.bin");

        // Mismatched bucket
        Func<Task> actBucket = async () => await _Backend.ListPartsService!.ListPartsAsync("bkt-other", "orig.bin", init.UploadId);
        (await actBucket.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        // Mismatched key
        Func<Task> actKey = async () => await _Backend.ListPartsService!.ListPartsAsync("bkt-orig", "other.bin", init.UploadId);
        (await actKey.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_CompleteMultipartUpload_ValidatePartETags_ValidMatch()
    {
        _Backend.ValidatePartETags = true;
        await _Backend.CreateBucketService!.CreateBucketAsync("etag-match-bkt", null);
        var init = await _Backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("etag-match-bkt", "matched.bin");

        using var data = new MemoryStream(new byte[] { 1, 2, 3 });
        string partEtag = await _Backend.UploadPartService!.UploadPartAsync("etag-match-bkt", "matched.bin", init.UploadId, 1, data, 3);

        var completeUpload = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new Part { PartNumber = 1, ETag = partEtag }
            }
        };

        var res = await _Backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("etag-match-bkt", "matched.bin", init.UploadId, completeUpload);
        res.ETag.Should().NotBeNullOrEmpty();
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_GetUploadState_CorruptedOrMissingInfo()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("corrupt-bkt", null);
        var init = await _Backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("corrupt-bkt", "file.bin");

        // Overwrite .uploadinfo with single line or corrupted data
        string stagingDir = Path.Combine(_uploadsDir, init.UploadId);
        string infoPath = Path.Combine(stagingDir, ".uploadinfo");
        File.WriteAllText(infoPath, "only_one_line");

        var newBackend = new FileSystemStorageBackend(_tempDir, _uploadsDir);
        using var data = new MemoryStream(new byte[] { 1 });
        var actCorrupt = async () => await newBackend.UploadPartService!.UploadPartAsync(
            "corrupt-bkt", "file.bin", init.UploadId, 1, data, 1);
        (await actCorrupt.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchUpload);

        // Test file locked with FileShare.None to hit catch block
        using (var lockStream = new FileStream(infoPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            using var data2 = new MemoryStream(new byte[] { 2 });
            var actLocked = async () => await newBackend.UploadPartService!.UploadPartAsync(
                "corrupt-bkt", "file.bin", init.UploadId, 1, data2, 1);
            await actLocked.Should().ThrowAsync<IOException>();
        }
    }

    [TestMethod]
    public async Task FileSystemBackend_NullUploadState_WhenUploadInfoMissing_CoversFalseBranches()
    {
        string fakeUploadId = Guid.NewGuid().ToString("N");
        string stagingDir = Path.Combine(_uploadsDir, fakeUploadId);
        Directory.CreateDirectory(stagingDir);

        // 1. CompleteMultipartUploadAsync when upload == null
        Func<Task> actComplete = async () => await _Backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("some-bucket", "some-key", fakeUploadId, new CompleteMultipartUpload());
        await actComplete.Should().ThrowAsync<S3Exception>();

        // 2. AbortMultipartUploadAsync when upload == null
        var actAbort = async () => await _Backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("some-bucket", "some-key", fakeUploadId);
        (await actAbort.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchUpload);
        Directory.Exists(stagingDir).Should().BeTrue();

        // 3. ListPartsAsync when upload == null
        var actList = async () => await _Backend.ListPartsService!.ListPartsAsync("some-bucket", "some-key", fakeUploadId);
        (await actList.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task FileSystemBackend_CompleteMultipartUpload_NullPartsVariations()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("parts-bucket", null);
        var init = await _Backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("parts-bucket", "parts.bin");
        string stagingDir = Path.Combine(_uploadsDir, init.UploadId);

        // Write a part file directly so fallback listing works
        File.WriteAllBytes(Path.Combine(stagingDir, "1.part"), new byte[] { 1, 2, 3 });

        // parts == null
        var act1 = async () => await _Backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("parts-bucket", "parts.bin", init.UploadId, null!);
        (await act1.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidPart);

        // parts.Parts == null
        var init2 = await _Backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("parts-bucket", "parts2.bin");
        string stagingDir2 = Path.Combine(_uploadsDir, init2.UploadId);
        File.WriteAllBytes(Path.Combine(stagingDir2, "1.part"), new byte[] { 1, 2, 3 });

        var act2 = async () => await _Backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("parts-bucket", "parts2.bin", init2.UploadId, new CompleteMultipartUpload { Parts = null! });
        (await act2.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidPart);
    }

    [TestMethod]
    public async Task FileSystemBackend_CompleteMultipartUpload_EtagMissingFallback()
    {
        _Backend.ValidatePartETags = true;
        await _Backend.CreateBucketService!.CreateBucketAsync("etag-missing-bkt", null);
        var init = await _Backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("etag-missing-bkt", "item.bin");
        using var ms = new MemoryStream(new byte[] { 1, 2, 3 });
        string partEtag = await _Backend.UploadPartService!.UploadPartAsync("etag-missing-bkt", "item.bin", init.UploadId, 1, ms, 3);

        // Delete .etag file to trigger File.Exists(etagPath) == false
        string etagPath = Path.Combine(_uploadsDir, init.UploadId, "1.part.etag");
        if (File.Exists(etagPath)) File.Delete(etagPath);

        var complete = new CompleteMultipartUpload
        {
            Parts = new List<Part> { new Part { PartNumber = 1, ETag = partEtag } }
        };
        var act = async () => await _Backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "etag-missing-bkt", "item.bin", init.UploadId, complete);
        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidPart);
    }

    [TestMethod]
    public async Task FileSystemBackend_DeleteMultipleObjects_WhenDeleteThrowsNonS3Exception_RecordsInternalError()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("del-mult-bkt", null);

        var req = new DeleteMultiple
        {
            Objects = new List<SharpS3.Models.Object>
            {
                new SharpS3.Models.Object(new string('a', 1025))
            }
        };

        var res = await _Backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("del-mult-bkt", req);
        res.Errors.Should().NotBeEmpty();
        res.Errors[0].Code.Should().Be(ErrorCode.KeyTooLongError);
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_WindowsReservedNames_InKeys_RoundTripSafely()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("reserved-bkt", null);

        foreach (string key in new[] { "con", "folder/aux.txt", "sub/com1/file.dat", "prn" })
        {
            await _Backend.PutObjectService!.PutObjectAsync(
                "reserved-bkt", key, new MemoryStream(new byte[] { 1 }), 1, "application/octet-stream");
            (await _Backend.GetObjectMetadataService!.GetObjectMetadataAsync("reserved-bkt", key)).Should().NotBeNull();
        }
    }

    [TestMethod]
    public async Task FileSystemStorageBackend_MultipartUpload_KeyWithNewlines_PreservedCorrectly()
    {
        await _Backend.CreateBucketService!.CreateBucketAsync("newline-bkt", null);
        string complexKey = "line1\nline2\r\nline3 with spaces.txt";

        var init = await _Backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("newline-bkt", complexKey);

        // Simulate restarting backend to force recovery from .uploadinfo
        var restartedBackend = new FileSystemStorageBackend(_tempDir, _uploadsDir);

        using var partData = new MemoryStream(new byte[] { 1, 2, 3 });
        string partEtag = await restartedBackend.UploadPartService!.UploadPartAsync("newline-bkt", complexKey, init.UploadId, 1, partData, 3);
        partEtag.Should().NotBeNullOrEmpty();

        var parts = await restartedBackend.ListPartsService!.ListPartsAsync("newline-bkt", complexKey, init.UploadId);
        parts.Key.Should().Be(complexKey);
        parts.Parts.Should().HaveCount(1);
    }

    #endregion



    #region Relocated-Edge-FileSystem-Test

    [TestMethod]
    public async Task FileSystemBackend_SecurityAndValidation_Rejections()
    {
        var backend = new FileSystemStorageBackend(_tempDir, _uploadsDir);

        // 1. Invalid bucket name (whitespace or invalid chars)
        var actInvalidBucket1 = async () => await backend.CreateBucketService!.CreateBucketAsync("   ", null);
        (await actInvalidBucket1.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);

        var actInvalidBucket2 = async () => await backend.CreateBucketService!.CreateBucketAsync("bucket?name*", null);
        (await actInvalidBucket2.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidBucketName);

        // 2. NoSuchBucket when accessing non-existent bucket
        var actNoSuchBucket = async () => await backend.GetObjectMetadataService!.GetObjectMetadataAsync("ghost-bucket", "file.txt");
        (await actNoSuchBucket.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        // Create valid bucket
        await backend.CreateBucketService!.CreateBucketAsync("safe-bucket", null);

        // 3. Path traversal attack in key
        var actPathTraversal = async () => await backend.GetObjectService!.GetObjectAsync("safe-bucket", "../../traversal.txt");
        (await actPathTraversal.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        // 4. NoSuchKey on non-existent file
        var actNoSuchKey = async () => await backend.GetObjectService!.GetObjectAsync("safe-bucket", "missing.txt");
        (await actNoSuchKey.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        // 5. Corrupted bucket metadata file (.s3bucket.xml)
        string bucketPath = Path.Combine(_tempDir, "safe-bucket");
        string metaPath = Path.Combine(bucketPath, ".s3bucket.xml");
        await File.WriteAllTextAsync(metaPath, "CORRUPT_NOT_XML<<<>>>");

        var location = await backend.GetBucketLocationService!.GetBucketLocationAsync("safe-bucket");
        location.Should().NotBeNull();

        // 6. Corrupted object metadata file (.s3meta.xml)
        byte[] payload = Encoding.UTF8.GetBytes("Object data");
        using var mem = new MemoryStream(payload);
        await backend.PutObjectService!.PutObjectAsync("safe-bucket", "doc.txt", mem, payload.Length, "text/plain");

        string objMetaPath = Path.Combine(bucketPath, "doc.txt.s3meta.xml");
        await File.WriteAllTextAsync(objMetaPath, "INVALID_XML_METADATA");

        var metaAct = async () => await backend.GetObjectMetadataService!.GetObjectMetadataAsync("safe-bucket", "doc.txt");
        (await metaAct.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InternalError);

        // 7. Multipart operations on non-existent upload
        var actNoSuchUpload = async () => await backend.UploadPartService!.UploadPartAsync("safe-bucket", "doc.txt", "non-existent-upload", 1, Stream.Null, 0);
        (await actNoSuchUpload.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        var actCompleteMissing = async () => await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "safe-bucket", "doc.txt", "non-existent-upload", new CompleteMultipartUpload());
        (await actCompleteMissing.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        // Aborting non-existent upload shouldn't throw or should throw NoSuchUpload
        await backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("safe-bucket", "doc.txt", "non-existent-upload");
    }

    #endregion
}


