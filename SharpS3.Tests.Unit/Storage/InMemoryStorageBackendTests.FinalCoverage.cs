namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage.MemoryStorage;

public partial class InMemoryStorageBackendTests
{
    [TestMethod]
    public async Task InMemoryBackend_ConfigurationAndInternalStoresReflectCurrentState()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("internal-stores", null);
        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("internal-stores", "key");

        backend.ValidatePartETags.Should().BeTrue();
        backend.MaxObjectSize.Should().BeNull();
        backend.Buckets.Should().ContainKey("internal-stores");
        backend.Uploads.Should().ContainKey(upload.UploadId);

        backend.ValidatePartETags = false;
        backend.MaxObjectSize = 42;
        backend.ValidatePartETags.Should().BeFalse();
        backend.MaxObjectSize.Should().Be(42);
    }

    [TestMethod]
    public async Task VersionedDelete_HidesCurrentObjectAndSuspensionPreservesHistory()
    {
        const string bucket = "version-suspension";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(bucket, new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.PutObjectService!.PutObjectAsync(bucket, "folder/item", new MemoryStream(new byte[] { 1 }), 1, null);
        string originalVersion = (await backend.ListObjectVersionsService!.ListObjectVersionsAsync(bucket)).Versions.Single().VersionId;
        await backend.DeleteObjectService!.DeleteObjectAsync(bucket, "folder/item");

        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "folder/item")).Should().BeNull();
        var readDeleted = () => backend.GetObjectService!.GetObjectAsync(bucket, "folder/item");
        (await readDeleted.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);
        var listing = new S3Request("GET", "/" + bucket, new Dictionary<string, string>(),
            new Dictionary<string, string[]>(), Stream.Null) { Delimiter = "/" };
        (await backend.ListObjectsService!.ListObjectsAsync(bucket, listing)).CommonPrefixes.Should().BeEmpty();
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "folder/item", originalVersion)).Should().NotBeNull();

        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(bucket, new VersioningConfiguration { Status = VersioningStatusEnum.Suspended });
        await backend.PutObjectService!.PutObjectAsync(bucket, "folder/item", new MemoryStream(new byte[] { 2 }), 1, null);
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "folder/item", "null")).Should().NotBeNull();
        (await backend.ListObjectVersionsService!.ListObjectVersionsAsync(bucket)).Versions.Select(v => v.VersionId)
            .Should().Contain(originalVersion).And.Contain("null");
        await backend.DeleteObjectService!.DeleteObjectAsync(bucket, "folder/item");
        var afterDelete = await backend.ListObjectVersionsService!.ListObjectVersionsAsync(bucket);
        afterDelete.Versions.Select(v => v.VersionId).Should().Contain(originalVersion).And.NotContain("null");
        afterDelete.DeleteMarkers.Should().Contain(m => m.VersionId == "null" && m.IsLatest == true);
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "folder/item")).Should().BeNull();
        await backend.DeleteObjectService!.DeleteObjectAsync(bucket, "folder/item", "null");
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "folder/item")).Should().BeNull();
    }

    [TestMethod]
    public async Task ExplicitNullVersion_SelectsNullVersionRatherThanLatestVersion()
    {
        const string bucket = "explicit-null-version";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.PutObjectService!.PutObjectAsync(bucket, "key", new MemoryStream(new byte[] { 1 }), 1, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(bucket, new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.PutObjectService!.PutObjectAsync(bucket, "key", new MemoryStream(new byte[] { 2, 3 }), 2, null);
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "key", "null"))!.Size.Should().Be(1);
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "key"))!.Size.Should().Be(2);
    }

    [TestMethod]
    public async Task ListObjects_ContinuationAfterCommonPrefixAdvances()
    {
        const string bucket = "prefix-pagination";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.PutObjectService!.PutObjectAsync(bucket, "logs/a", Stream.Null, 0, null);
        await backend.PutObjectService!.PutObjectAsync(bucket, "logs/b", Stream.Null, 0, null);
        await backend.PutObjectService!.PutObjectAsync(bucket, "next", Stream.Null, 0, null);
        var request = new S3Request("GET", "/" + bucket,
            new Dictionary<string, string> { ["list-type"] = "2" },
            new Dictionary<string, string[]>(), Stream.Null) { Delimiter = "/", MaxKeys = 1 };
        var first = await backend.ListObjectsService!.ListObjectsAsync(bucket, request);
        first.CommonPrefixes.Should().ContainSingle().Which.Prefix.Should().Be("logs/");
        first.IsTruncated.Should().BeTrue();
        request.ContinuationToken = first.NextContinuationToken;
        var second = await backend.ListObjectsService!.ListObjectsAsync(bucket, request);
        second.CommonPrefixes.Should().BeEmpty();
        second.Contents.Should().ContainSingle().Which.Key.Should().Be("next");
        second.IsTruncated.Should().BeFalse();
    }

    [TestMethod]
    public async Task SuspendedCopyAndMultipartCompletion_PreserveOlderVersions()
    {
        const string bucket = "suspended-writes";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(bucket, new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.PutObjectService!.PutObjectAsync(bucket, "source", new MemoryStream(new byte[] { 1 }), 1, null);
        await backend.PutObjectService!.PutObjectAsync(bucket, "copy", new MemoryStream(new byte[] { 2 }), 1, null);
        await backend.PutObjectService!.PutObjectAsync(bucket, "multipart", new MemoryStream(new byte[] { 3 }), 1, null);
        var before = await backend.ListObjectVersionsService!.ListObjectVersionsAsync(bucket);
        string copyVersion = before.Versions.Single(v => v.Key == "copy").VersionId;
        string multipartVersion = before.Versions.Single(v => v.Key == "multipart").VersionId;
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(bucket, new VersioningConfiguration { Status = VersioningStatusEnum.Suspended });

        await backend.CopyObjectService!.CopyObjectAsync(bucket, "source", bucket, "copy");
        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "multipart");
        string etag = await backend.UploadPartService!.UploadPartAsync(bucket, "multipart", upload.UploadId, 1, new MemoryStream(new byte[] { 4 }), 1);
        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(bucket, "multipart", upload.UploadId,
            new CompleteMultipartUpload { Parts = new List<Part> { new() { PartNumber = 1, ETag = etag } } });

        var after = await backend.ListObjectVersionsService!.ListObjectVersionsAsync(bucket);
        after.Versions.Where(v => v.Key == "copy").Select(v => v.VersionId).Should().BeEquivalentTo(copyVersion, "null");
        after.Versions.Where(v => v.Key == "multipart").Select(v => v.VersionId).Should().BeEquivalentTo(multipartVersion, "null");
    }

    [TestMethod]
    public async Task DeleteMultiple_ReportsActualDeleteMarkers()
    {
        const string bucket = "delete-marker-result";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(bucket, new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        var deleted = await backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync(bucket,
            new DeleteMultiple { Objects = new List<SharpS3.Models.Object> { new() { Key = "missing" } } });
        var entry = deleted.DeletedObjects.Should().ContainSingle().Subject;
        entry.DeleteMarker.Should().BeTrue();
        entry.DeleteMarkerVersionId.Should().NotBeNullOrEmpty();
        var stored = await backend.ListObjectVersionsService!.ListObjectVersionsAsync(bucket);
        stored.DeleteMarkers.Should().ContainSingle().Which.VersionId.Should().Be(entry.DeleteMarkerVersionId);

        var removed = await backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync(bucket,
            new DeleteMultiple { Objects = new List<SharpS3.Models.Object> { new() { Key = "missing", VersionId = entry.DeleteMarkerVersionId } } });
        removed.DeletedObjects.Should().ContainSingle().Which.DeleteMarker.Should().BeTrue();
        (await backend.ListObjectVersionsService!.ListObjectVersionsAsync(bucket)).DeleteMarkers.Should().BeEmpty();
    }

    [TestMethod]
    public async Task InMemoryBackend_UploadPartCopyBindsUploadIdToDestination()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("copy-source", null);
        await backend.CreateBucketService!.CreateBucketAsync("copy-target", null);
        await backend.CreateBucketService!.CreateBucketAsync("copy-other", null);
        byte[] source = Encoding.UTF8.GetBytes("source");
        await backend.PutObjectService!.PutObjectAsync(
            "copy-source",
            "source.txt",
            new MemoryStream(source),
            source.Length,
            "text/plain");
        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("copy-target", "target.txt");

        var wrongBucket = async () => await backend.UploadPartCopyService!.UploadPartCopyAsync(
            "copy-source",
            "source.txt",
            "copy-other",
            "target.txt",
            upload.UploadId,
            1);
        (await wrongBucket.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        var wrongKey = async () => await backend.UploadPartCopyService!.UploadPartCopyAsync(
            "copy-source",
            "source.txt",
            "copy-target",
            "other.txt",
            upload.UploadId,
            1);
        (await wrongKey.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        var invalidPartNumber = async () => await backend.UploadPartCopyService!.UploadPartCopyAsync(
            "copy-source",
            "source.txt",
            "copy-target",
            "target.txt",
            upload.UploadId,
            0);
        (await invalidPartNumber.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);

        (await backend.ListPartsService!.ListPartsAsync("copy-target", "target.txt", upload.UploadId))
            .Parts.Should().BeEmpty();
    }

    [TestMethod]
    public async Task InMemoryBackend_VersionAndUploadListingsHonorEnumerationLimits()
    {
        const string bucket = "listing-bounds";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(
            bucket,
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.PutObjectService!.PutObjectAsync(bucket, "first", Stream.Null, 0, "text/plain");
        await backend.PutObjectService!.PutObjectAsync(bucket, "second", Stream.Null, 0, "text/plain");
        await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "first-upload");
        await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "second-upload");

        var versions = async () => await backend.ListingLimits.ListObjectVersionsAsync(bucket, 1);
        (await versions.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SlowDown);

        var uploads = async () => await backend.ListingLimits.ListMultipartUploadsAsync(bucket, 1);
        (await uploads.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SlowDown);
    }

    [TestMethod]
    public async Task InMemoryBackend_RejectsShortAndOverlongDeclaredBodies()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("body-lengths", null);

        var shortBody = async () => await backend.PutObjectService!.PutObjectAsync(
            "body-lengths",
            "short",
            new MemoryStream(new byte[] { 1 }),
            2,
            "application/octet-stream");
        (await shortBody.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.IncompleteBody);

        var overlongBody = async () => await backend.PutObjectService!.PutObjectAsync(
            "body-lengths",
            "overlong",
            new MemoryStream(new byte[] { 1, 2, 3 }),
            2,
            "application/octet-stream");
        (await overlongBody.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);
    }

    [TestMethod]
    public async Task InMemoryBackend_MissingAndInvalidStoredVersionsReturnNoSuchKey()
    {
        const string bucket = "version-state";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);

        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "missing")).Should().BeNull();
        var missingObject = async () => await backend.GetObjectService!.GetObjectAsync(bucket, "missing");
        (await missingObject.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        var buckets = backend.Buckets;
        var objects = buckets[bucket];
        objects["empty-versions"] = new StoredObject();
        objects["null-data"] = new StoredObject
        {
            Versions =
            {
                new ObjectVersionEntry
                {
                    VersionId = "null",
                    Data = null,
                    IsDeleteMarker = false
                }
            }
        };

        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "null-data"))!.Size.Should().Be(0);
        var listingRequest = new S3Request(
            "GET",
            $"/{bucket}",
            new System.Collections.Generic.Dictionary<string, string>(),
            new System.Collections.Generic.Dictionary<string, string[]>(),
            Stream.Null);
        var listing = await backend.ListObjectsService!.ListObjectsAsync(bucket, listingRequest);
        listing.Contents.Should().ContainSingle(item => item.Key == "null-data" && item.Size == 0);

        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync(bucket, "empty-versions")).Should().BeNull();

        var nullData = async () => await backend.GetObjectService!.GetObjectAsync(bucket, "null-data");
        (await nullData.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);
        var emptyVersions = async () => await backend.GetObjectService!.GetObjectAsync(bucket, "empty-versions");
        (await emptyVersions.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        backend.MaxObjectSize = 1;
        var copyNullData = await backend.CopyObjectService!.CopyObjectAsync(
            bucket,
            "null-data",
            bucket,
            "copied-null-data");
        copyNullData.Should().NotBeNull();
        var copyPartNullData = async () => await backend.UploadPartCopyService!.UploadPartCopyAsync(
            bucket,
            "null-data",
            bucket,
            "copied-part-null-data",
            "missing-upload",
            1);
        (await copyPartNullData.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);
    }

    [TestMethod]
    public async Task InMemoryBackend_CopyingLatestDeleteMarkerFailsWithNoSuchKey()
    {
        const string bucket = "copy-delete-marker";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(
            bucket,
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        byte[] source = Encoding.UTF8.GetBytes("source");
        await backend.PutObjectService!.PutObjectAsync(bucket, "source.txt", new MemoryStream(source), source.Length, "text/plain");
        await backend.DeleteObjectService!.DeleteObjectAsync(bucket, "source.txt");
        var buckets = backend.Buckets;
        buckets[bucket]["marker-only.txt"] = new StoredObject
        {
            Versions =
            {
                new ObjectVersionEntry
                {
                    VersionId = "marker",
                    IsDeleteMarker = true,
                    Data = null
                }
            }
        };
        buckets[bucket]["marker-only.txt"].Versions
            .Should().ContainSingle(version => version.IsDeleteMarker);

        var copyDeleteMarker = async () => await backend.CopyObjectService!.CopyObjectAsync(
            bucket,
            "source.txt",
            bucket,
            "copy.txt",
            sourceVersionId: "null");
        (await copyDeleteMarker.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        var copyPartDeleteMarker = async () => await backend.UploadPartCopyService!.UploadPartCopyAsync(
            bucket,
            "marker-only.txt",
            bucket,
            "destination.txt",
            "missing-upload",
            1);
        (await copyPartDeleteMarker.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        var listRequest = new S3Request(
            "GET",
            $"/{bucket}",
            new System.Collections.Generic.Dictionary<string, string>(),
            new System.Collections.Generic.Dictionary<string, string[]>(),
            Stream.Null);
        var listed = await backend.ListObjectsService!.ListObjectsAsync(bucket, listRequest);
        listed.Contents.Should().NotContain(item => item.Key == "marker-only.txt");

        const string markerListingBucket = "marker-only-listing";
        await backend.CreateBucketService!.CreateBucketAsync(markerListingBucket, null);
        buckets[markerListingBucket] = new ConcurrentDictionary<string, StoredObject>();
        buckets[markerListingBucket]["marker-only"] = new StoredObject
        {
            Versions =
            {
                new ObjectVersionEntry
                {
                    VersionId = "marker",
                    IsDeleteMarker = true,
                    Data = null
                }
            }
        };
        await backend.PutObjectService!.PutObjectAsync(
            markerListingBucket,
            "ordinary",
            new MemoryStream(source),
            source.Length,
            "text/plain");
        var markerOnlyRequest = new S3Request(
            "GET",
            $"/{markerListingBucket}",
            new System.Collections.Generic.Dictionary<string, string>(),
            new System.Collections.Generic.Dictionary<string, string[]>(),
            Stream.Null);
        var markerOnlyListing = await backend.ListObjectsService!.ListObjectsAsync(markerListingBucket, markerOnlyRequest);
        markerOnlyListing.Contents.Should().ContainSingle(item => item.Key == "ordinary");
        markerOnlyListing.Contents.Should().NotContain(item => item.Key == "marker-only");
    }

    [TestMethod]
    public async Task InMemoryBackend_CopyHonorsMaximumObjectSize()
    {
        const string bucket = "copy-size-limit";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        byte[] source = { 1, 2 };
        await backend.PutObjectService!.PutObjectAsync(bucket, "source", new MemoryStream(source), source.Length, null);
        var unrestrictedCopy = await backend.CopyObjectService!.CopyObjectAsync(
            bucket,
            "source",
            bucket,
            "unrestricted-destination");
        unrestrictedCopy.Should().NotBeNull();
        backend.MaxObjectSize = 1;

        var copy = async () => await backend.CopyObjectService!.CopyObjectAsync(bucket, "source", bucket, "destination");
        (await copy.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);

        backend.MaxObjectSize = 3;
        var allowedCopy = await backend.CopyObjectService!.CopyObjectAsync(bucket, "source", bucket, "allowed-destination");
        allowedCopy.Should().NotBeNull();
    }

    [TestMethod]
    public async Task InMemoryBackend_ListObjectVersionsMarksOnlyNewestVersionAsLatest()
    {
        const string bucket = "version-latest-flags";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        var buckets = backend.Buckets;
        buckets[bucket]["history"] = new StoredObject
        {
            Versions =
            {
                new ObjectVersionEntry
                {
                    VersionId = "newest",
                    IsDeleteMarker = false,
                    Data = new byte[] { 1 },
                    LastModified = DateTime.UtcNow
                },
                new ObjectVersionEntry
                {
                    VersionId = "older",
                    IsDeleteMarker = false,
                    Data = new byte[] { 2 },
                    LastModified = DateTime.UtcNow.AddMinutes(-1)
                },
                new ObjectVersionEntry
                {
                    VersionId = "null-data",
                    IsDeleteMarker = false,
                    Data = null,
                    LastModified = DateTime.UtcNow.AddMinutes(-2)
                }
            }
        };
        // Maintain accounting for direct state manipulation in tests
        backend.GetType().GetField("_Context", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(backend)!
            .GetType().GetField("_StoredBytes", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(backend.GetType().GetField("_Context", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(backend)!, 3L);

        var versions = await backend.ListObjectVersionsService!.ListObjectVersionsAsync(bucket);
        versions.Versions.Should().ContainSingle(version => version.VersionId == "newest" && version.IsLatest == true);
        versions.Versions.Should().ContainSingle(version => version.VersionId == "older" && version.IsLatest == false);
        versions.Versions.Should().ContainSingle(version => version.VersionId == "null-data" && version.Size == 0);
    }
}
