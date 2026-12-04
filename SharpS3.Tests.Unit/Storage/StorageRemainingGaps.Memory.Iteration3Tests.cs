namespace SharpS3.Tests.Unit;

using System.Text;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.MemoryStorage;

[TestClass]
public sealed class StorageRemainingGapsMemoryIteration3Tests
{
    [TestMethod]
    public async Task MemoryBackend_AccountsForNullDataDeleteMarkers()
    {
        var deleteContext = new InMemoryProviderContext();
        var deleteBucket = new System.Collections.Concurrent.ConcurrentDictionary<string, StoredObject>();
        deleteBucket["delete-marker"] = new StoredObject
        {
            Versions =
            [
                new ObjectVersionEntry
                {
                    VersionId = "null",
                    IsDeleteMarker = true,
                    Data = null
                }
            ]
        };
        deleteContext._Buckets["bucket"] = deleteBucket;
        await new ObjectOperations(deleteContext).DeleteObjectAsync("bucket", "delete-marker");

        var suspendedContext = new InMemoryProviderContext();
        var suspendedBucket = new System.Collections.Concurrent.ConcurrentDictionary<string, StoredObject>();
        suspendedBucket["suspended"] = new StoredObject
        {
            Versions = [new ObjectVersionEntry { VersionId = "null", IsDeleteMarker = true }]
        };
        suspendedContext._Buckets["bucket"] = suspendedBucket;
        suspendedContext._BucketMeta["bucket"] = new StoredBucketMeta
        {
            Versioning = new VersioningConfiguration { Status = VersioningStatusEnum.Suspended },
            HasBeenVersioned = true
        };
        await new ObjectOperations(suspendedContext).DeleteObjectAsync("bucket", "suspended");

        var copyContext = new InMemoryProviderContext();
        var source = new System.Collections.Concurrent.ConcurrentDictionary<string, StoredObject>();
        var destination = new System.Collections.Concurrent.ConcurrentDictionary<string, StoredObject>();
        source["source"] = new StoredObject
        {
            Versions = [new ObjectVersionEntry { VersionId = "null", Data = [1] }]
        };
        destination["destination"] = new StoredObject
        {
            Versions = [new ObjectVersionEntry { VersionId = "null", IsDeleteMarker = true }]
        };
        copyContext._Buckets["source-bucket"] = source;
        copyContext._Buckets["destination-bucket"] = destination;
        await new ObjectOperations(copyContext).CopyObjectAsync(
            "source-bucket", "source", "destination-bucket", "destination");

        var multipartContext = new InMemoryProviderContext();
        var multipartBucket = new System.Collections.Concurrent.ConcurrentDictionary<string, StoredObject>();
        multipartBucket["key"] = new StoredObject
        {
            Versions = [new ObjectVersionEntry { VersionId = "null", IsDeleteMarker = true }]
        };
        multipartContext._Buckets["bucket"] = multipartBucket;
        var upload = new StoredUpload { UploadId = "upload", Bucket = "bucket", Key = "key" };
        upload.Parts[1] = new StoredPart
        {
            PartNumber = 1,
            ETag = "\"part\"",
            Data = [1],
            LastModified = DateTime.UtcNow
        };
        multipartContext._Uploads[upload.UploadId] = upload;
        await new MultipartOperations(multipartContext).CompleteMultipartUploadAsync(
            "bucket",
            "key",
            "upload",
            new CompleteMultipartUpload
            {
                Parts = [new Part { PartNumber = 1, ETag = "\"part\"" }]
            });
    }

    [TestMethod]
    public async Task MemoryBackend_CoversMissingMetadataAndLocationAlternatives()
    {
        var context = new InMemoryProviderContext();
        context._Buckets["bucket"] =
            new System.Collections.Concurrent.ConcurrentDictionary<string, StoredObject>();
        var buckets = new BucketOperations(context);
        (await buckets.ListBucketsAsync(null!)).Buckets.BucketList.Should().ContainSingle();
        (await buckets.GetBucketLocationAsync("bucket")).Text.Should().Be("us-east-1");
        context._BucketMeta["bucket"] = new StoredBucketMeta { Location = "eu-west-1" };
        (await buckets.ListBucketsAsync(null!)).Buckets.BucketList.Should().ContainSingle();
        (await buckets.GetBucketLocationAsync("bucket")).Text.Should().Be("eu-west-1");

        context._Buckets["bucket"]["delete-marker"] = new StoredObject
        {
            Versions =
            [
                new ObjectVersionEntry
                {
                    VersionId = "null",
                    IsDeleteMarker = true
                }
            ]
        };
        await Assert.ThrowsExactlyAsync<S3Exception>(() =>
            new ObjectMetadataOperations(context).GetObjectTagsAsync("bucket", "delete-marker"));
    }

    [TestMethod]
    public async Task MemoryBackend_CoversUnconfiguredMetadataAndNonLatestVersions()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("branch-bucket", null);
        (await backend.GetBucketLocationService!.GetBucketLocationAsync("branch-bucket"))
            .Text.Should().Be("us-east-1");

        await backend.PutObjectService!.PutObjectAsync(
            "branch-bucket", "key", new MemoryStream(new byte[] { 1 }), 1, null);
        await Assert.ThrowsExactlyAsync<S3Exception>(() =>
            backend.GetObjectTagsService!.GetObjectTagsAsync("branch-bucket", "key", "missing"));

        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(
            "branch-bucket", new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.PutObjectService.PutObjectAsync(
            "branch-bucket", "versioned", new MemoryStream(new byte[] { 1 }), 1, null);
        await backend.PutObjectService.PutObjectAsync(
            "branch-bucket", "versioned", new MemoryStream(new byte[] { 2 }), 1, null);
        var versionIds = (await backend.ListObjectVersionsService!.ListObjectVersionsAsync("branch-bucket"))
            .Versions.Where(entry => entry.Key == "versioned").Select(entry => entry.VersionId).ToArray();
        versionIds.Should().HaveCount(2);
        string first = versionIds[1];
        await backend.SetObjectTagsService!.SetObjectTagsAsync(
            "branch-bucket", "versioned", new Tagging(new TagSet([new Tag("old", "value")])), first);

        await backend.SetObjectAclService!.SetObjectAclAsync(
            "branch-bucket", "versioned",
            S3MetadataHelper.CreateDefaultPolicy(new Owner("old", "old")), first);

        var oldTags = await backend.GetObjectTagsService.GetObjectTagsAsync(
            "branch-bucket", "versioned", first);
        oldTags.Tags.Tags.Should().ContainSingle();
    }

    [TestMethod]
    public void ConcurrencyInvariantHelpersRejectStaleState()
    {
        var context = new SharpS3.Storage.MemoryStorage.InMemoryProviderContext();
        string bucket = "stale-state";
        var currentBucket = new System.Collections.Concurrent.ConcurrentDictionary<string, StoredObject>();
        context._Buckets[bucket] = currentBucket;
        var staleBucket = new System.Collections.Concurrent.ConcurrentDictionary<string, StoredObject>();
        Action bucketRace = () => context.EnsureBucketIsCurrent(bucket, staleBucket);
        bucketRace.Should().Throw<S3Exception>()
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        var upload = new StoredUpload { UploadId = "upload", Bucket = bucket, Key = "key" };
        context._Uploads[upload.UploadId] = upload;
        Action uploadRace = () => context.EnsureUploadIsCurrent(upload.UploadId, new StoredUpload());
        uploadRace.Should().Throw<S3Exception>()
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);
        context._Uploads.TryRemove(upload.UploadId, out _);
        uploadRace = () => context.EnsureUploadIsCurrent(upload.UploadId, upload);
        uploadRace.Should().Throw<S3Exception>()
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public void MultipartChecksumValidationRejectsMultipleValuesBeforeValidation()
    {
        var part = new Part { ChecksumCRC32 = "one", ChecksumSHA256 = "two" };
        Action act = () => MultipartChecksumService.ValidatePart(
            new MultipartChecksumOptions("CRC32"),
            part,
            new ObjectChecksum { Algorithm = "CRC32", Value = "one" });

        act.Should().Throw<S3Exception>()
            .Which.Error.Code.Should().Be(ErrorCode.InvalidPart);
    }

    [TestMethod]
    public async Task MultipartOptions_CopyAllAttributesAndRejectNullArguments()
    {
        var backend = new InMemoryStorageBackend();
        await backend.ObjectLock.CreateLockedBucketAsync("memory-options", null);

        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            () => backend.MultipartUploadOptions.CreateMultipartUploadAsync("memory-options", "key", null!));
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            () => backend.MultipartChecksums.CreateChecksumMultipartUploadAsync(
                "memory-options", "key", null!, null, null));

        var retention = new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(2));
        var acl = S3MetadataHelper.CreateDefaultPolicy(new Owner("owner", "owner-name"));
        var tags = new Tagging(new TagSet(new List<Tag> { new("environment", "coverage") }));
        var upload = await backend.MultipartUploadOptions.CreateMultipartUploadAsync(
            "memory-options",
            "complete",
            new MultipartUploadOptions
            {
                ContentType = "application/coverage",
                Metadata = new Dictionary<string, string> { ["source"] = "iteration-3" },
                Checksum = new MultipartChecksumOptions("SHA256", "COMPOSITE"),
                LegalHold = new LegalHold("ON"),
                Retention = retention,
                Acl = acl,
                Tagging = tags
            });

        byte[] data = Encoding.UTF8.GetBytes("multipart data");
        Part part = await backend.MultipartChecksums.UploadChecksumPartAsync(
            "memory-options", "complete", upload.UploadId, 1, new MemoryStream(data), data.Length, null);
        var completed = await backend.MultipartChecksums.CompleteChecksumMultipartUploadAsync(
            "memory-options",
            "complete",
            upload.UploadId,
            new CompleteMultipartUpload { Parts = new List<Part> { part } },
            null,
            null,
            data.Length);

        completed.ChecksumSHA256.Should().NotBeNullOrEmpty();
        var payload = await backend.GetObjectService!.GetObjectAsync(
            "memory-options", "complete", versionId: completed.VersionId);
        payload.ContentType.Should().Be("application/coverage");
        payload.Headers["x-amz-meta-source"].Should().Be("iteration-3");
        payload.Headers["x-amz-object-lock-legal-hold"].Should().Be("ON");
        payload.Headers["x-amz-object-lock-mode"].Should().Be("GOVERNANCE");
        (await backend.GetObjectTagsService!.GetObjectTagsAsync(
            "memory-options", "complete", completed.VersionId)).Tags.Tags.Should().ContainSingle();

        var simpleLockUpload = await backend.ObjectLock.CreateLockedMultipartUploadAsync(
            "memory-options", "locked-upload", new LegalHold("OFF"), null);
        (await backend.ListPartsService!.ListPartsAsync(
            "memory-options", "locked-upload", simpleLockUpload.UploadId)).Parts.Should().BeEmpty();
    }

    [TestMethod]
    public async Task MultipartReplacement_ReleasesBytesAndCompletionAccountsForStoredParts()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("memory-replace", null);
        await backend.PutObjectService!.PutObjectAsync(
            "memory-replace", "replace", new MemoryStream(new byte[20]), 20, null);

        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(
            "memory-replace", "replace");
        await backend.UploadPartService!.UploadPartAsync(
            "memory-replace", "replace", upload.UploadId, 1,
            new MemoryStream(new byte[7]), 7);
        string etag = await backend.UploadPartService!.UploadPartAsync(
            "memory-replace", "replace", upload.UploadId, 1,
            new MemoryStream(new byte[] { 1, 2 }), 2);

        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "memory-replace",
            "replace",
            upload.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = etag } }
            });

        using var payload = await backend.GetObjectService!.GetObjectAsync("memory-replace", "replace");
        payload.ContentLength.Should().Be(2);
    }

    [TestMethod]
    public async Task UploadPartCopy_ReplacesExistingPartAndHandlesEmptySource()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("copy-source", null);
        await backend.CreateBucketService!.CreateBucketAsync("copy-destination", null);
        await backend.PutObjectService!.PutObjectAsync(
            "copy-source", "large", new MemoryStream(new byte[6]), 6, null);
        await backend.PutObjectService!.PutObjectAsync(
            "copy-source", "empty", Stream.Null, 0, null);

        var upload = await backend.MultipartChecksums.CreateChecksumMultipartUploadAsync(
            "copy-destination", "target",
            new MultipartChecksumOptions("CRC32", "FULL_OBJECT"), null, null);
        await backend.UploadPartCopyService!.UploadPartCopyAsync(
            "copy-source", "large", "copy-destination", "target", upload.UploadId, 1);
        var replacement = await backend.UploadPartCopyService!.UploadPartCopyAsync(
            "copy-source", "empty", "copy-destination", "target", upload.UploadId, 1);
        replacement.ChecksumCRC32.Should().NotBeNullOrEmpty();

        var ranged = await backend.UploadPartCopyService!.UploadPartCopyAsync(
            "copy-source", "large", "copy-destination", "target", upload.UploadId, 2,
            rangeStart: 1, rangeEnd: 2);
        ranged.ETag.Should().NotBeNullOrEmpty();
        var parts = await backend.ListPartsService!.ListPartsAsync(
            "copy-destination", "target", upload.UploadId);
        parts.Parts.Should().Contain(part => part.PartNumber == 1 && part.Size == 0);
        parts.Parts.Should().Contain(part => part.PartNumber == 2 && part.Size == 2);
    }

    [TestMethod]
    public async Task VersionSpecificMetadata_OnOlderVersionDoesNotMutateLatest()
    {
        var backend = new InMemoryStorageBackend();
        const string bucket = "metadata-versions";
        await backend.ObjectLock.CreateLockedBucketAsync(bucket, null);
        var first = await backend.ObjectLock.PutLockedObjectAsync(
            bucket, "versions", new MemoryStream(new byte[] { 1 }), 1, null, null, null, null);
        var latest = await backend.ObjectLock.PutLockedObjectAsync(
            bucket, "versions", new MemoryStream(new byte[] { 2 }), 1, null, null, null, null);
        var tags = new Tagging(new TagSet(new List<Tag> { new("version", "first") }));
        var acl = S3MetadataHelper.CreateDefaultPolicy(new Owner("old-owner", "old"));

        await backend.SetObjectTagsService!.SetObjectTagsAsync(bucket, "versions", tags, first.VersionId);
        await backend.SetObjectAclService!.SetObjectAclAsync(bucket, "versions", acl, first.VersionId);

        (await backend.GetObjectTagsService!.GetObjectTagsAsync(
            bucket, "versions", first.VersionId)).Tags.Tags.Should().ContainSingle();
        (await backend.GetObjectTagsService!.GetObjectTagsAsync(
            bucket, "versions", latest.VersionId)).Tags.Tags.Should().BeEmpty();
        await backend.SetObjectTagsService.SetObjectTagsAsync(bucket, "versions", tags, latest.VersionId);
        (await backend.GetObjectAclService!.GetObjectAclAsync(
            bucket, "versions", first.VersionId)).Owner.ID.Should().Be("old-owner");

        await Assert.ThrowsExactlyAsync<S3Exception>(
            () => backend.GetObjectTagsService.GetObjectTagsAsync(bucket, "versions", "missing-version"));

        await backend.DeleteObjectService!.DeleteObjectAsync(bucket, "versions");
        var deleteMarker = () => backend.ObjectLock.GetLegalHoldAsync(bucket, "versions", null);
        (await deleteMarker.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);
    }

    [TestMethod]
    public async Task ObjectLockOperations_CoverConfigurationAndVersionErrorPaths()
    {
        var backend = new InMemoryStorageBackend();
        const string bucket = "lock-coverage";
        await backend.ObjectLock.CreateLockedBucketAsync(bucket, null);
        await backend.ObjectLock.SetObjectLockConfigurationAsync(
            bucket,
            new ObjectLockConfiguration
            {
                ObjectLockEnabled = "Enabled",
                Rule = new ObjectLockRule
                {
                    DefaultRetention = new DefaultRetention
                    {
                        Mode = RetentionModeEnum.Compliance,
                        Days = 1
                    }
                }
            });
        var configuration = await backend.ObjectLock.GetObjectLockConfigurationAsync(bucket);
        configuration.Rule!.DefaultRetention!.Days.Should().Be(1);

        var version = await backend.ObjectLock.PutLockedObjectAsync(
            bucket, "locked", new MemoryStream(new byte[] { 1 }), 1, null, null,
            new LegalHold("OFF"), null);
        (await backend.ObjectLock.GetRetentionAsync(
            bucket, "locked", version.VersionId)).RetainUntilDate.Should().HaveValue();

        await backend.ObjectLock.SetObjectLockConfigurationAsync(
            bucket,
            new ObjectLockConfiguration { ObjectLockEnabled = "Enabled" });
        var noRuleVersion = await backend.ObjectLock.PutLockedObjectAsync(
            bucket, "no-rule", new MemoryStream(new byte[] { 1 }), 1, null, null, null, null);
        (await backend.ObjectLock.GetRetentionAsync(
            bucket, "no-rule", noRuleVersion.VersionId)).RetainUntilDate.Should().BeNull();

        await Assert.ThrowsExactlyAsync<S3Exception>(
            () => backend.ObjectLock.GetLegalHoldAsync(bucket, "locked", "missing"));

        await backend.CreateBucketService!.CreateBucketAsync("ordinary", null);
        await backend.PutObjectService!.PutObjectAsync(
            "ordinary", "object", new MemoryStream(new byte[] { 1 }), 1, null);
        var disabled = () => backend.ObjectLock.GetLegalHoldAsync("ordinary", "object", null);
        (await disabled.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);
    }

    [TestMethod]
    public async Task ObjectHeaders_EmitGovernanceAndComplianceLockModes()
    {
        var backend = new InMemoryStorageBackend();
        const string bucket = "lock-headers";
        await backend.ObjectLock.CreateLockedBucketAsync(bucket, null);
        var governance = await backend.ObjectLock.PutLockedObjectAsync(
            bucket, "governance", new MemoryStream(new byte[] { 1 }), 1, null, null, null,
            new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(1)));
        var compliance = await backend.ObjectLock.PutLockedObjectAsync(
            bucket, "compliance", new MemoryStream(new byte[] { 1 }), 1, null, null, null,
            new Retention(RetentionModeEnum.Compliance, DateTime.UtcNow.AddDays(1)));

        using var first = await backend.GetObjectService!.GetObjectAsync(
            bucket, "governance", versionId: governance.VersionId);
        using var second = await backend.GetObjectService!.GetObjectAsync(
            bucket, "compliance", versionId: compliance.VersionId);
        first.Headers["x-amz-object-lock-mode"].Should().Be("GOVERNANCE");
        second.Headers["x-amz-object-lock-mode"].Should().Be("COMPLIANCE");
    }

    [TestMethod]
    public async Task CapacityAndChecksumArgumentsCoverValidationBranches()
    {
        var backend = new InMemoryStorageBackend
        {
            MaxTotalBytes = 10
        };
        backend.MaxTotalBytes.Should().Be(10);
        Action negative = () => backend.MaxTotalBytes = -1;
        negative.Should().Throw<ArgumentOutOfRangeException>();
        backend.MaxTotalBytes = null;

        await backend.CreateBucketService!.CreateBucketAsync("argument-branches", null);
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            () => backend.ChecksumPut.PutObjectWithChecksumAsync(
                "argument-branches", "object", Stream.Null, 0, null, null, null!, null, null));

        await backend.PutObjectService!.PutObjectAsync(
            "argument-branches", "listed", new MemoryStream(new byte[] { 1 }), 1, null);
        var listing = await backend.ListObjectsService!.ListObjectsAsync(
            "argument-branches",
            new S3Request(
                "GET",
                "/argument-branches",
                new Dictionary<string, string>(),
                new Dictionary<string, string[]>(),
                Stream.Null));
        listing.Contents.Should().ContainSingle();

        await backend.CreateBucketService.CreateBucketAsync("other-uploads", null);
        await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(
            "other-uploads", "ignored-upload");
        (await backend.ListMultipartUploadsService!.ListMultipartUploadsAsync("argument-branches"))
            .Uploads.Should().BeEmpty();
    }
}
