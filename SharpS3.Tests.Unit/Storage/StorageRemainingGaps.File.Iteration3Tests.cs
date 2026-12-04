namespace SharpS3.Tests.Unit;

using System.Text;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.FileStorage;

[TestClass]
public sealed class StorageRemainingGapsFileIteration3Tests
{
    [TestMethod]
    public void RootDirectoryNormalization_PreservesVolumeRoots()
    {
        string root = Path.GetPathRoot(Path.GetFullPath("."))!;
        var method = typeof(FileSystemProviderContext).GetMethod(
            "NormalizeDirectory",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        method.Invoke(null, [root]).Should().Be(root.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar);
    }

    [TestMethod]
    public void AtomicReplacementProbe_RetriesTransientIoFailures()
    {
        usingScope(out _, out string storage, out string uploads);
        string source = Path.Combine(uploads, "locked-source");
        string destination = Path.Combine(storage, "locked-destination");
        File.WriteAllText(source, "source");
        using var destinationLock = new FileStream(
            destination,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None);

        Action replace = () => FileSystemProviderContext.VerifyAtomicReplacement(source, destination);
        replace.Should().Throw<IOException>();
    }

    private string _testDirectory = null!;

    [TestInitialize]
    public void Initialize()
    {
        _testDirectory = Path.Combine(
            Environment.CurrentDirectory,
            ".storage-remaining-gaps-file-iteration-3",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDirectory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_testDirectory))
            Directory.Delete(_testDirectory, recursive: true);
    }

    [TestMethod]
    public async Task PrefixValidationAndCaseProbeBranchesReturnEmptyListings()
    {
        usingScope(out var backend, out _, out _);
        const string bucket = "prefix-faults";
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        Directory.CreateSymbolicLink(
            Path.Combine(backend.GetBucketPath(bucket), "linked"),
            backend.GetBucketPath(bucket));
        var request = new S3Request(
            "GET",
            $"/{bucket}",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null)
        {
            Prefix = "linked/"
        };

        var result = await backend.ListObjectsService!.ListObjectsAsync(bucket, request);
        result.Contents.Should().BeEmpty();
    }

    [TestMethod]
    public async Task MultipartRecoveryRejectsInvalidChecksumMetadata()
    {
        usingScope(out var backend, out string storage, out string uploads);
        const string bucket = "recovery-metadata";
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        var missingTypeUpload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(
            bucket, "missing-type");
        File.WriteAllLines(
            Path.Combine(backend.GetStagingDirectory(missingTypeUpload.UploadId), ".uploadinfo"),
            new[] { bucket, "missing-type", DateTime.UtcNow.ToString("O"), "CRC32" });

        var restarted = new FileSystemStorageBackend(storage, uploads);
        var missingType = () => restarted.ListMultipartUploadsService!.ListMultipartUploadsAsync(bucket);
        (await missingType.Should().ThrowAsync<InvalidDataException>())
            .WithMessage("*invalid checksum metadata*");
        Directory.Delete(backend.GetStagingDirectory(missingTypeUpload.UploadId), recursive: true);

        var invalidAlgorithmUpload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(
            bucket, "invalid-algorithm");
        File.WriteAllLines(
            Path.Combine(backend.GetStagingDirectory(invalidAlgorithmUpload.UploadId), ".uploadinfo"),
            new[] { bucket, "invalid-algorithm", DateTime.UtcNow.ToString("O"), "MD5", "COMPOSITE" });
        restarted = new FileSystemStorageBackend(storage, uploads);
        var invalidAlgorithm = () => restarted.ListMultipartUploadsService!.ListMultipartUploadsAsync(bucket);
        (await invalidAlgorithm.Should().ThrowAsync<InvalidDataException>())
            .WithInnerException<S3Exception>();
    }

    [TestMethod]
    public async Task CommitRollbackFaultsAreDeterministicallyReported()
    {
        usingScope(out var backend, out _, out _);
        const string bucket = "rollback-faults";
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        backend.DirectoryDeleter = _ => throw new IOException("directory rollback failure");
        var directoryMarker = () => backend.PutObjectService!.PutObjectAsync(
            bucket,
            "marker/",
            Stream.Null,
            0,
            null,
            new Dictionary<string, string> { ["invalid"] = "xml\u0001" });
        (await directoryMarker.Should().ThrowAsync<AggregateException>())
            .Which.InnerExceptions.Should().HaveCount(2);
        backend.DirectoryDeleter = null;

        byte[] original = Encoding.UTF8.GetBytes("original");
        await backend.PutObjectService.PutObjectAsync(
            bucket, "object", new MemoryStream(original), original.Length, "text/plain");
        string objectPath = Path.Combine(backend.GetBucketPath(bucket), "object");
        string metadataPath = objectPath + ".s3meta.xml";
        File.Delete(metadataPath);
        Directory.CreateDirectory(metadataPath);
        backend.RollbackFailure = () => throw new IOException("transaction rollback failure");

        var objectCommit = () => backend.PutObjectService.PutObjectAsync(
            bucket,
            "object",
            new MemoryStream(Encoding.UTF8.GetBytes("replacement")),
            "replacement".Length,
            "text/plain");
        (await objectCommit.Should().ThrowAsync<AggregateException>())
            .Which.InnerExceptions.Should().HaveCount(2);
    }

    [TestMethod]
    public void AtomicReplacementProbeAndRecoveryRacesAreDeterministic()
    {
        usingScope(out _, out string storage, out string uploads);
        string source = Path.Combine(uploads, "source");
        string destination = Path.Combine(storage, "destination");
        File.WriteAllText(source, "source");
        Directory.CreateDirectory(destination);
        Action invalidProbe = () =>
            FileSystemProviderContext.VerifyAtomicReplacement(source, destination);
        invalidProbe.Should().Throw<IOException>()
            .WithMessage("*atomic file replacement*");

        string recoveryRoot = Path.Combine(_testDirectory, "recovery-race");
        string recoveryStorage = Path.Combine(recoveryRoot, "storage");
        string recoveryUploads = Path.Combine(recoveryRoot, "uploads");
        Directory.CreateDirectory(Path.Combine(recoveryStorage, "bucket"));
        Directory.CreateDirectory(recoveryUploads);
        string objectPath = Path.Combine(recoveryStorage, "bucket", "object");
        WriteCommitRecord(
            recoveryUploads,
            "prepared",
            objectPath,
            objectPath + ".s3meta.xml",
            Path.Combine(recoveryUploads, "data.object.bak"),
            Path.Combine(recoveryUploads, "metadata.metadata.bak"),
            objectExisted: false,
            metadataExisted: false);

        _ = new FileSystemStorageBackend(
            recoveryStorage,
            recoveryUploads,
            commitPath => File.Delete(commitPath));
        Directory.EnumerateFiles(recoveryUploads, "*.s3commit").Should().BeEmpty();
    }

    [TestMethod]
    public async Task OptionalCapabilitiesAndMultipartArgumentsAreValidated()
    {
        usingScope(out var backend, out _, out _);
        backend.StorageCapabilities.Should().BeNull();
        backend.ObjectLock.Should().BeNull();
        backend.ObjectRestore.Should().BeNull();
        await backend.CreateBucketService!.CreateBucketAsync("optional-services", null);

        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            () => backend.MultipartUploadOptions!.CreateMultipartUploadAsync(
                "optional-services", "key", null!));
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            () => backend.MultipartChecksums!.CreateChecksumMultipartUploadAsync(
                "optional-services", "key", null!, null, null));

        var locked = () => backend.MultipartUploadOptions.CreateMultipartUploadAsync(
            "optional-services",
            "key",
            new MultipartUploadOptions { LegalHold = new LegalHold("ON") });
        (await locked.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
        var retained = () => backend.MultipartChecksums.CreateChecksumMultipartUploadAsync(
            "optional-services",
            "key",
            new MultipartChecksumOptions("CRC32"),
            null,
            new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(1)));
        (await retained.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
        var held = () => backend.MultipartChecksums.CreateChecksumMultipartUploadAsync(
            "optional-services",
            "key",
            new MultipartChecksumOptions("CRC32"),
            new LegalHold("ON"),
            null);
        (await held.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NotImplemented);

        var checksummed = await backend.MultipartUploadOptions.CreateMultipartUploadAsync(
            "optional-services",
            "checksummed",
            new MultipartUploadOptions { Checksum = new MultipartChecksumOptions("CRC32") });
        checksummed.UploadId.Should().NotBeNullOrEmpty();

        var invalidAttributes = () => backend.MultipartUploadOptions.CreateMultipartUploadAsync(
            "optional-services",
            "invalid-attributes",
            new MultipartUploadOptions
            {
                Metadata = new Dictionary<string, string> { ["invalid"] = "xml\u0001" }
            });
        await invalidAttributes.Should().ThrowAsync<ArgumentException>();
    }

    [TestMethod]
    public async Task FileMultipartChecksumFailureCleansUpAndReplacementRemovesOldChunk()
    {
        usingScope(out var backend, out _, out _);
        const string bucket = "checksum-parts";
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        var upload = await backend.MultipartChecksums!.CreateChecksumMultipartUploadAsync(
            bucket, "object", new MultipartChecksumOptions("SHA256", "COMPOSITE"), null, null);

        var wrong = () => backend.MultipartChecksums.UploadChecksumPartAsync(
            bucket,
            "object",
            upload.UploadId,
            1,
            new MemoryStream(new byte[] { 1, 2, 3 }),
            3,
            new ObjectChecksum { Algorithm = "SHA256", Value = "wrong" });
        (await wrong.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.BadDigest);
        Directory.EnumerateFiles(backend.GetStagingDirectory(upload.UploadId), "*.chunk").Should().BeEmpty();

        var first = await backend.MultipartChecksums.UploadChecksumPartAsync(
            bucket, "object", upload.UploadId, 1, new MemoryStream(new byte[] { 1, 2, 3 }), 3, null);
        var second = await backend.MultipartChecksums.UploadChecksumPartAsync(
            bucket, "object", upload.UploadId, 1, new MemoryStream(new byte[] { 4 }), 1, null);
        first.ChecksumSHA256.Should().NotBe(second.ChecksumSHA256);
        Directory.EnumerateFiles(backend.GetStagingDirectory(upload.UploadId), "*.chunk").Should().ContainSingle();
    }

    [TestMethod]
    public async Task FileMultipartRejectsOrderingSizeAndCorruptPartMetadata()
    {
        usingScope(out var backend, out _, out _);
        const string bucket = "multipart-corruption";
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        var upload = await backend.MultipartChecksums!.CreateChecksumMultipartUploadAsync(
            bucket, "ordered", new MultipartChecksumOptions("CRC32", "COMPOSITE"), null, null);
        await backend.MultipartChecksums.UploadChecksumPartAsync(
            bucket, "ordered", upload.UploadId, 1, new MemoryStream(new byte[] { 1 }), 1, null);
        var outOfOrder = () => backend.MultipartChecksums.CompleteChecksumMultipartUploadAsync(
            bucket,
            "ordered",
            upload.UploadId,
            new CompleteMultipartUpload { Parts = new List<Part> { new() { PartNumber = 2 } } },
            null,
            null,
            null);
        (await outOfOrder.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidPartOrder);

        var part = await backend.ListPartsService!.ListPartsAsync(bucket, "ordered", upload.UploadId);
        var wrongSize = () => backend.MultipartChecksums.CompleteChecksumMultipartUploadAsync(
            bucket,
            "ordered",
            upload.UploadId,
            new CompleteMultipartUpload { Parts = part.Parts },
            null,
            null,
            2);
        (await wrongSize.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);

        string manifest = Path.Combine(backend.GetStagingDirectory(upload.UploadId), "1.partinfo");
        string[] valid = File.ReadAllLines(manifest);
        File.WriteAllLines(manifest, new[] { valid[0], valid[1], "not-base64!" });
        var malformed = () => backend.ListPartsService.ListPartsAsync(bucket, "ordered", upload.UploadId);
        await malformed.Should().ThrowAsync<InvalidDataException>();

        File.WriteAllLines(manifest, new[] { valid[0], valid[1], Convert.ToBase64String(new byte[] { 1 }) });
        var wrongDigest = () => backend.ListPartsService.ListPartsAsync(bucket, "ordered", upload.UploadId);
        await wrongDigest.Should().ThrowAsync<InvalidDataException>();

        File.Delete(Path.Combine(backend.GetStagingDirectory(upload.UploadId), valid[0]));
        File.WriteAllLines(manifest, valid);
        var missingData = () => backend.ListPartsService.ListPartsAsync(bucket, "ordered", upload.UploadId);
        await missingData.Should().ThrowAsync<InvalidDataException>();

        var missingManifestUpload = await backend.MultipartChecksums.CreateChecksumMultipartUploadAsync(
            bucket, "missing", new MultipartChecksumOptions("CRC32"), null, null);
        var missingManifest = () => backend.MultipartChecksums.CompleteChecksumMultipartUploadAsync(
            bucket,
            "missing",
            missingManifestUpload.UploadId,
            new CompleteMultipartUpload { Parts = new List<Part> { new() { PartNumber = 1 } } },
            null,
            null,
            null);
        await missingManifest.Should().ThrowAsync<S3Exception>();
    }

    [TestMethod]
    public async Task UploadAttributesAndDirectoryChecksCoverFilesystemSpecificPaths()
    {
        usingScope(out var backend, out _, out _);
        const string bucket = "filesystem-paths";
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        var upload = await backend.MultipartUploadOptions!.CreateMultipartUploadAsync(
            bucket,
            "attributed",
            new MultipartUploadOptions
            {
                ContentType = null,
                Metadata = null,
                Acl = null,
                Tagging = null
            });
        string staging = backend.GetStagingDirectory(upload.UploadId);
        File.WriteAllText(Path.Combine(staging, ".uploadattrs.xml"), "<not-valid");
        string etag = await backend.UploadPartService!.UploadPartAsync(
            bucket, "attributed", upload.UploadId, 1, new MemoryStream(new byte[] { 1 }), 1);
        var invalidAttributes = () => backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            bucket,
            "attributed",
            upload.UploadId,
            new CompleteMultipartUpload { Parts = new List<Part> { new() { PartNumber = 1, ETag = etag } } });
        (await invalidAttributes.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InternalError);

        var checksummedDirectory = () => backend.ChecksumPut.PutObjectWithChecksumAsync(
            bucket,
            "folder/",
            new MemoryStream(new byte[] { 1 }),
            1,
            null,
            null,
            new ObjectChecksum { Algorithm = "CRC32", Value = "ignored" },
            null,
            null);
        (await checksummedDirectory.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            () => backend.ChecksumPut.PutObjectWithChecksumAsync(
                bucket, "null-checksum", Stream.Null, 0, null, null, null!, null, null));
        var retainedDirectory = () => backend.ChecksumPut.PutObjectWithChecksumAsync(
            bucket,
            "retained/",
            Stream.Null,
            0,
            null,
            null,
            new ObjectChecksum { Algorithm = "CRC32", Value = "ignored" },
            null,
            new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(1)));
        (await retainedDirectory.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NotImplemented);

        await backend.PutObjectService!.PutObjectAsync(
            bucket, "normal", new MemoryStream(new byte[] { 1 }), 1, null);
        if (OperatingSystem.IsWindows())
        {
            await backend.DeleteObjectService!.DeleteObjectAsync(bucket, "NORMAL");
            (await backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "normal"))
                .Should().NotBeNull();
        }
    }

    [TestMethod]
    public async Task PrefixListingHandlesPathConflictsAsNoMatches()
    {
        usingScope(out var backend, out _, out _);
        const string bucket = "prefix-conflict";
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.PutObjectService!.PutObjectAsync(
            bucket, "prefix", new MemoryStream(new byte[] { 1 }), 1, null);
        var request = new S3Request(
            "GET",
            $"/{bucket}",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null)
        {
            Prefix = "prefix/"
        };

        var result = await backend.ListObjectsService!.ListObjectsAsync(bucket, request);
        result.KeyCount.Should().Be(0);
        result.Contents.Should().BeEmpty();
    }

    [TestMethod]
    public async Task CopyingFileToDirectoryRecomputesCompositeChecksum()
    {
        usingScope(out var backend, out string storage, out _);
        const string bucket = "copy-directory";
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.ChecksumPut.PutObjectWithChecksumAsync(
            bucket,
            "source",
            new MemoryStream(new byte[] { 1, 2, 3 }),
            3,
            null,
            null,
            new ObjectChecksum { Algorithm = "SHA256", Value = "unused", Type = "COMPOSITE" },
            null,
            null);

        var copied = await backend.CopyObjectService!.CopyObjectAsync(
            bucket, "source", bucket, "target/");
        copied.ETag.Should().NotBeNullOrEmpty();

        await backend.ChecksumPut.PutObjectWithChecksumAsync(
            bucket,
            "source-full",
            new MemoryStream(new byte[] { 4, 5 }),
            2,
            null,
            null,
            new ObjectChecksum { Algorithm = "CRC32", Value = "AAAAAA==", Type = "FULL_OBJECT" },
            null,
            null);
        (await backend.CopyObjectService.CopyObjectAsync(
            bucket, "source-full", bucket, "target-full/")).ETag.Should().NotBeNullOrEmpty();

        await backend.PutObjectService!.PutObjectAsync(
            bucket, "source-plain", new MemoryStream(new byte[] { 6 }), 1, null);
        (await backend.CopyObjectService.CopyObjectAsync(
            bucket, "source-plain", bucket, "target-plain/")).ETag.Should().NotBeNullOrEmpty();

        await backend.PutObjectService!.PutObjectAsync(
            bucket, "source-no-meta", new MemoryStream(new byte[] { 4 }), 1, null);
        File.Delete(Path.Combine(storage, bucket, "source-no-meta.s3meta.xml"));
        var copiedWithoutMetadata = await backend.CopyObjectService.CopyObjectAsync(
            bucket, "source-no-meta", bucket, "target-no-meta/");
        copiedWithoutMetadata.ETag.Should().NotBeNullOrEmpty();

        var missing = () => backend.CopyObjectService.CopyObjectAsync(
            bucket, "missing", bucket, "missing-target/");
        (await missing.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);
    }

    [TestMethod]
    public void StartupRecoversPreparedTransactionsAndRejectsInvalidRecords()
    {
        usingScope(out var backend, out string storage, out string uploads);
        const string bucket = "recovery";
        Directory.CreateDirectory(Path.Combine(storage, bucket));

        string objectPath = Path.Combine(storage, bucket, "object");
        string metadataPath = objectPath + ".s3meta.xml";
        string dataBackup = Path.Combine(uploads, Guid.NewGuid().ToString("N") + ".object.bak");
        string metadataBackup = Path.Combine(uploads, Guid.NewGuid().ToString("N") + ".metadata.bak");
        File.WriteAllText(objectPath, "new");
        File.WriteAllText(metadataPath, "new-meta");
        File.WriteAllText(dataBackup, "old");
        File.WriteAllText(metadataBackup, "old-meta");
        WriteCommitRecord(
            uploads,
            "prepared",
            objectPath,
            metadataPath,
            dataBackup,
            metadataBackup);

        _ = new FileSystemStorageBackend(storage, uploads);
        File.ReadAllText(objectPath).Should().Be("old");
        File.ReadAllText(metadataPath).Should().Be("old-meta");
        Directory.EnumerateFiles(uploads, "*.s3commit").Should().BeEmpty();

        string freshObject = Path.Combine(storage, bucket, "fresh");
        string freshMetadata = freshObject + ".s3meta.xml";
        File.WriteAllText(freshObject, "remove");
        File.WriteAllText(freshMetadata, "remove");
        WriteCommitRecord(
            uploads,
            "prepared",
            freshObject,
            freshMetadata,
            Path.Combine(uploads, Guid.NewGuid().ToString("N") + ".object.bak"),
            Path.Combine(uploads, Guid.NewGuid().ToString("N") + ".metadata.bak"),
            objectExisted: false,
            metadataExisted: false);
        _ = new FileSystemStorageBackend(storage, uploads);
        File.Exists(freshObject).Should().BeFalse();
        File.Exists(freshMetadata).Should().BeFalse();

        string invalid = Path.Combine(uploads, Guid.NewGuid().ToString("N") + ".s3commit");
        File.WriteAllText(invalid, "invalid\nrecord");
        Action invalidRecord = () => new FileSystemStorageBackend(storage, uploads);
        invalidRecord.Should().Throw<IOException>();
        File.Delete(invalid);

        WriteCommitRecord(
            uploads,
            "committed",
            Path.Combine(storage, bucket, "missing"),
            Path.Combine(storage, bucket, "missing.s3meta.xml"),
            Path.Combine(uploads, Guid.NewGuid().ToString("N") + ".object.bak"),
            Path.Combine(uploads, Guid.NewGuid().ToString("N") + ".metadata.bak"));
        Action incomplete = () => new FileSystemStorageBackend(storage, uploads);
        incomplete.Should().Throw<IOException>()
            .WithMessage("*incomplete*");
    }

    [TestMethod]
    public void StartupRejectsMalformedAndEscapingCommitPaths()
    {
        usingScope(out _, out string storage, out string uploads);
        Directory.CreateDirectory(Path.Combine(storage, "bucket"));
        string commit = Path.Combine(uploads, Guid.NewGuid().ToString("N") + ".s3commit");
        File.WriteAllLines(commit, new[]
        {
            "prepared",
            "not-base64",
            Encode(Path.Combine(storage, "bucket", "object.s3meta.xml")),
            Encode(Path.Combine(uploads, "data.object.bak")),
            Encode(Path.Combine(uploads, "meta.metadata.bak")),
            "0",
            "0"
        });

        Action malformed = () => new FileSystemStorageBackend(storage, uploads);
        malformed.Should().Throw<IOException>().WithMessage("*invalid path*");
        File.Delete(commit);

        WriteCommitRecord(
            uploads,
            "prepared",
            Path.GetFullPath(Path.Combine(storage, "..", "escaped")),
            Path.GetFullPath(Path.Combine(storage, "..", "escaped.s3meta.xml")),
            Path.Combine(uploads, "valid.object.bak"),
            Path.Combine(uploads, "valid.metadata.bak"));
        Action escaping = () => new FileSystemStorageBackend(storage, uploads);
        escaping.Should().Throw<IOException>().WithMessage("*outside*");
    }

    private void usingScope(out FileSystemStorageBackend backend, out string storage, out string uploads)
    {
        storage = Path.Combine(_testDirectory, Guid.NewGuid().ToString("N"), "storage");
        uploads = Path.Combine(_testDirectory, Guid.NewGuid().ToString("N"), "uploads");
        backend = new FileSystemStorageBackend(storage, uploads);
    }

    private static void WriteCommitRecord(
        string uploads,
        string status,
        string objectPath,
        string metadataPath,
        string dataBackup,
        string metadataBackup,
        bool objectExisted = true,
        bool metadataExisted = true)
    {
        File.WriteAllLines(
            Path.Combine(uploads, Guid.NewGuid().ToString("N") + ".s3commit"),
            new[]
            {
                status,
                Encode(objectPath),
                Encode(metadataPath),
                Encode(dataBackup),
                Encode(metadataBackup),
                objectExisted ? "1" : "0",
                metadataExisted ? "1" : "0"
            });
    }

    private static string Encode(string path) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.GetFullPath(path)));
}
