namespace SharpS3.Tests.Unit;

using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Storage;
using SharpS3.Storage.MemoryStorage;

[TestClass]
public partial class InMemoryStorageBackendTests
{
    [TestMethod]
    public async Task Can_Create_List_And_Delete_Buckets()
    {
        var backend = new InMemoryStorageBackend();

        // Initially no buckets
        var list1 = await backend.ListBucketsService!.ListBucketsAsync(null!);
        list1.Buckets.BucketList.Should().BeEmpty();

        // Create bucket
        await backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);
        (await backend.BucketExistsService!.BucketExistsAsync("test-bucket")).Should().BeTrue();

        // List buckets
        var list2 = await backend.ListBucketsService!.ListBucketsAsync(null!);
        list2.Buckets.BucketList.Should().ContainSingle();
        list2.Buckets.BucketList[0].Name.Should().Be("test-bucket");

        // Delete bucket
        await backend.DeleteBucketService!.DeleteBucketAsync("test-bucket");
        (await backend.BucketExistsService!.BucketExistsAsync("test-bucket")).Should().BeFalse();
    }

    [TestMethod]
    public async Task DeleteBucket_RejectsInProgressMultipartUploads()
    {
        const string bucket = "multipart-delete-bucket";
        const string key = "pending-object";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, key);

        Func<Task> deleteBucket = () => backend.DeleteBucketService!.DeleteBucketAsync(bucket);
        (await deleteBucket.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.BucketNotEmpty);
        (await backend.BucketExistsService!.BucketExistsAsync(bucket)).Should().BeTrue();

        await backend.AbortMultipartUploadService!.AbortMultipartUploadAsync(bucket, key, upload.UploadId);
        await backend.DeleteBucketService!.DeleteBucketAsync(bucket);
        (await backend.BucketExistsService!.BucketExistsAsync(bucket)).Should().BeFalse();
    }

    [TestMethod]
    public async Task Versioning_DefaultsWhenBucketHasOtherMetadata()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("metadata-bucket", null);
        await backend.SetBucketTagsService!.SetBucketTagsAsync("metadata-bucket", new Tagging());

        (await backend.GetBucketVersioningService!.GetBucketVersioningAsync("metadata-bucket")).Should().NotBeNull();
        await backend.PutObjectService!.PutObjectAsync("metadata-bucket", "key", Stream.Null, 0, "text/plain");
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("metadata-bucket", "key")).Should().NotBeNull();
    }

    [TestMethod]
    public async Task ListObjects_RejectsNegativeMaximumAndEnumerationOverflow()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("limited-bucket", null);
        await backend.PutObjectService!.PutObjectAsync("limited-bucket", "one", Stream.Null, 0, null);
        await backend.PutObjectService!.PutObjectAsync("limited-bucket", "two", Stream.Null, 0, null);
        var request = new S3Request("GET", "/limited-bucket", null!, null!, Stream.Null);
        request.MaxKeys = -1;
        Func<Task> invalidMaximum = () => backend.ListObjectsService!.ListObjectsAsync("limited-bucket", request);
        (await invalidMaximum.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);

        request.MaxKeys = 1000;
        request.MaxListObjectsEntries = 1;
        Func<Task> tooMany = () => backend.ListObjectsService!.ListObjectsAsync("limited-bucket", request);
        (await tooMany.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.SlowDown);

        request.MaxListObjectsEntries = 2;
        (await backend.ListObjectsService!.ListObjectsAsync("limited-bucket", request)).Contents.Should().HaveCount(2);
    }

    [TestMethod]
    public async Task PutObject_RejectsEmptyOrWhitespaceKey()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("key-validation", null);
        foreach (string key in new[] { "", "   " })
        {
            Func<Task> put = () => backend.PutObjectService!.PutObjectAsync("key-validation", key, Stream.Null, 0, null);
            (await put.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);
        }
    }

    [TestMethod]
    public void MultipartPartSize_OnlyRequiresMinimumForNonFinalParts()
    {
        Action smallNonFinal = () => MultipartUploadRules.ValidateNonFinalPartSize(1, 0, 2);
        smallNonFinal.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.EntityTooSmall);
        Action smallFinal = () => MultipartUploadRules.ValidateNonFinalPartSize(1, 1, 2);
        smallFinal.Should().NotThrow();
    }

    [TestMethod]
    public async Task Can_Put_Get_And_Delete_Object()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("bucket-1", null);

        byte[] payload = Encoding.UTF8.GetBytes("Hello World from SharpS3!");
        using var stream = new MemoryStream(payload);

        // PutObject
        string etag = await backend.PutObjectService!.PutObjectAsync("bucket-1", "hello.txt", stream, payload.Length, "text/plain");
        etag.Should().NotBeNull();

        // HeadObject
        var metadata = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("bucket-1", "hello.txt");
        metadata.Should().NotBeNull();
        metadata!.Size.Should().Be(payload.Length);
        metadata.ContentType.Should().Be("text/plain");

        // GetObject
        using var getObj = await backend.GetObjectService!.GetObjectAsync("bucket-1", "hello.txt");
        getObj.ContentLength.Should().Be(payload.Length);
        using var ms = new MemoryStream();
        await getObj.Stream.CopyToAsync(ms);
        string retrievedText = Encoding.UTF8.GetString(ms.ToArray());
        retrievedText.Should().Be("Hello World from SharpS3!");

        // DeleteObject
        await backend.DeleteObjectService!.DeleteObjectAsync("bucket-1", "hello.txt");
        var metadataAfter = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("bucket-1", "hello.txt");
        metadataAfter.Should().BeNull();
    }

    [TestMethod]
    public async Task Can_Perform_Range_Read()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("bucket-range", null);

        byte[] payload = Encoding.UTF8.GetBytes("0123456789ABCDEF");
        using var stream = new MemoryStream(payload);
        await backend.PutObjectService!.PutObjectAsync("bucket-range", "digits.txt", stream, payload.Length, "text/plain");

        // Read range 5 to 9 -> "56789"
        using var rangeObj = await backend.GetObjectService!.GetObjectAsync("bucket-range", "digits.txt", 5, 9);
        rangeObj.ContentLength.Should().Be(5);
        rangeObj.TotalSize.Should().Be(16);
        using var ms = new MemoryStream();
        await rangeObj.Stream.CopyToAsync(ms);
        string rangeText = Encoding.UTF8.GetString(ms.ToArray());
        rangeText.Should().Be("56789");
    }

    [TestMethod]
    public async Task Can_Perform_Multipart_Upload()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("mp-bucket", null);

        // 1. Initiate
        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mp-bucket", "large.dat");
        init.UploadId.Should().NotBeNull();

        // 2. Upload Part 1
        byte[] part1 = new byte[5 * 1024 * 1024];
        Array.Fill(part1, (byte)'A');
        using var s1 = new MemoryStream(part1);
        string etag1 = await backend.UploadPartService!.UploadPartAsync("mp-bucket", "large.dat", init.UploadId, 1, s1, part1.Length);

        // 3. Upload Part 2
        byte[] part2 = Encoding.UTF8.GetBytes("Part2Data!");
        using var s2 = new MemoryStream(part2);
        string etag2 = await backend.UploadPartService!.UploadPartAsync("mp-bucket", "large.dat", init.UploadId, 2, s2, part2.Length);

        // 4. List Parts
        var partsList = await backend.ListPartsService!.ListPartsAsync("mp-bucket", "large.dat", init.UploadId);
        partsList.Parts.Count.Should().Be(2);

        // 5. Complete
        var completeReq = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new() { PartNumber = 1, ETag = etag1 },
                new() { PartNumber = 2, ETag = etag2 }
            }
        };
        var completeResult = await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("mp-bucket", "large.dat", init.UploadId, completeReq);
        completeResult.ETag.Should().NotBeNull();

        // 6. Verify assembled object
        using var finalObj = await backend.GetObjectService!.GetObjectAsync("mp-bucket", "large.dat");
        finalObj.ContentLength.Should().Be(part1.Length + part2.Length);
        using var ms = new MemoryStream();
        await finalObj.Stream.CopyToAsync(ms);
        byte[] assembled = ms.ToArray();
        assembled.Take(part1.Length).Should().OnlyContain(value => value == (byte)'A');
        assembled.Skip(part1.Length).Should().Equal(part2);
    }

    [TestMethod]
    public async Task UploadPartAsync_WhenContentLengthExceedsMaxObjectSize_ThrowsEntityTooLarge()
    {
        var backend = new InMemoryStorageBackend { MaxObjectSize = 50 };
        await backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);
        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("test-bucket", "large.dat");

        byte[] payload = new byte[100];
        using var stream = new MemoryStream(payload);

        var act = async () => await backend.UploadPartService!.UploadPartAsync("test-bucket", "large.dat", init.UploadId, 1, stream, 100);
        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);
    }

    [TestMethod]
    public async Task UploadPartAsync_WhenStreamEndsBeforeContentLength_BreaksAndResizesBuffer()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);
        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("test-bucket", "early-eof.dat");

        byte[] actualData = Encoding.UTF8.GetBytes("ExactFive");
        using var stream = new MemoryStream(actualData);

        // Claim contentLength is 50, but stream only has 9 bytes
        var act = async () => await backend.UploadPartService!.UploadPartAsync(
            "test-bucket", "early-eof.dat", init.UploadId, 1, stream, 50);
        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.IncompleteBody);
    }

    [TestMethod]
    public async Task UploadPartAsync_WhenStreamExceedsMaxObjectSize_ThrowsEntityTooLarge()
    {
        var backend = new InMemoryStorageBackend { MaxObjectSize = 50 };
        await backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);
        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("test-bucket", "stream-large.dat");

        byte[] largeData = new byte[100];
        using var stream = new MemoryStream(largeData);

        // contentLength <= 0 triggers the streaming loop
        var act = async () => await backend.UploadPartService!.UploadPartAsync("test-bucket", "stream-large.dat", init.UploadId, 1, stream, 0);
        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);
    }

    [TestMethod]
    public async Task UploadPartAsync_Validation_NullData_And_IntMaxExceeded()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);
        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("test-bucket", "val.dat");

        var actNull = async () => await backend.UploadPartService!.UploadPartAsync("test-bucket", "val.dat", init.UploadId, 1, null!, 10);
        await actNull.Should().ThrowAsync<ArgumentNullException>();

        var actTooLarge = async () => await backend.UploadPartService!.UploadPartAsync("test-bucket", "val.dat", init.UploadId, 1, Stream.Null, (long)int.MaxValue + 1);
        var ex = await actTooLarge.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);
    }

    [TestMethod]
    public async Task PutObjectAsync_WhenStreamEndsBeforeContentLength_BreaksAndResizesBuffer()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);

        byte[] actualData = Encoding.UTF8.GetBytes("ShortBody");
        using var stream = new MemoryStream(actualData);

        // Claim contentLength is 100, but only 9 bytes provided
        var act = async () =>
            await backend.PutObjectService!.PutObjectAsync("test-bucket", "short.txt", stream, 100, "text/plain");
        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.IncompleteBody);
    }

    [TestMethod]
    public async Task PutObjectAsync_Validation_NullData_And_IntMaxExceeded()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);

        var actNull = async () => await backend.PutObjectService!.PutObjectAsync("test-bucket", "null.txt", null!, 10, "text/plain");
        await actNull.Should().ThrowAsync<ArgumentNullException>();

        var actTooLarge = async () => await backend.PutObjectService!.PutObjectAsync("test-bucket", "huge.txt", Stream.Null, (long)int.MaxValue + 1, "text/plain");
        var ex = await actTooLarge.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);
    }

    [TestMethod]
    public async Task GetBucket_WhenBucketNullOrEmpty_ThrowsNoSuchBucket()
    {
        var backend = new InMemoryStorageBackend();

        var actNull = () => backend.GetBucketLocationService!.GetBucketLocationAsync(null!);
        await actNull.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchBucket);

        var actEmpty = () => backend.GetBucketLocationService!.GetBucketLocationAsync("");
        await actEmpty.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchBucket);
    }

    [TestMethod]
    public async Task BucketMetadata_NullPropertyBranches_ThrowAppropriateExceptions()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("meta-b", null);

        // 1. GetBucketTagsAsync and GetBucketWebsiteAsync on completely fresh bucket (_BucketMeta has NO entry, TryGetValue is false)
        var actTagsFresh = () => backend.GetBucketTagsService!.GetBucketTagsAsync("meta-b");
        await actTagsFresh.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchTagSet);

        var actWebFresh = () => backend.GetBucketWebsiteService!.GetBucketWebsiteAsync("meta-b");
        await actWebFresh.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchWebsiteConfiguration);

        // 2. Populate _BucketMeta without setting tags or website (TryGetValue is true, but Tags/Website is null)
        await backend.SetBucketAclService!.SetBucketAclAsync("meta-b", new AccessControlPolicy(backend.DefaultOwner, new AccessControlList()));

        // GetBucketTagsAsync when _BucketMeta exists but Tags == null
        var actTags = () => backend.GetBucketTagsService!.GetBucketTagsAsync("meta-b");
        await actTags.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchTagSet);

        // GetBucketWebsiteAsync when _BucketMeta exists but Website == null
        var actWeb = () => backend.GetBucketWebsiteService!.GetBucketWebsiteAsync("meta-b");
        await actWeb.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchWebsiteConfiguration);

        // Also test DeleteBucketTagsAsync then GetBucketTagsAsync
        await backend.SetBucketTagsService!.SetBucketTagsAsync("meta-b", new Tagging(new TagSet(new System.Collections.Generic.List<Tag> { new("k", "v") })));
        await backend.DeleteBucketTagsService!.DeleteBucketTagsAsync("meta-b");
        await actTags.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchTagSet);

        // DeleteBucketWebsiteAsync then GetBucketWebsiteAsync
        await backend.SetBucketWebsiteService!.SetBucketWebsiteAsync("meta-b", new WebsiteConfiguration());
        await backend.DeleteBucketWebsiteService!.DeleteBucketWebsiteAsync("meta-b");
        await actWeb.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchWebsiteConfiguration);
    }

    [TestMethod]
    public async Task ListObjectsAsync_PaginationAndMarker_Branches()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("list-b", null);

        foreach (var key in new[] { "apple", "banana", "cherry", "date" })
        {
            await backend.PutObjectService!.PutObjectAsync("list-b", key, new MemoryStream(new byte[] { 1 }), 1, "text/plain");
        }

        // V1 Marker: marker is "banana". "apple" and "banana" <= marker (continue), "cherry" and "date" > marker (yielded)
        var reqV1 = new S3Request("GET", "/list-b?marker=banana", new System.Collections.Generic.Dictionary<string, string> { { "marker", "banana" } }, new System.Collections.Generic.Dictionary<string, string[]>(), Stream.Null);
        reqV1.Marker = "banana";
        var resV1 = await backend.ListObjectsService!.ListObjectsAsync("list-b", reqV1);
        resV1.Contents.Select(c => c.Key).Should().Equal("cherry", "date");

        // V2 ContinuationToken: continuation token is "banana"
        var reqV2 = new S3Request("GET", "/list-b?list-type=2&continuation-token=banana", new System.Collections.Generic.Dictionary<string, string> { { "list-type", "2" }, { "continuation-token", "banana" } }, new System.Collections.Generic.Dictionary<string, string[]>(), Stream.Null);
        reqV2.ContinuationToken = "banana";
        var resV2 = await backend.ListObjectsService!.ListObjectsAsync("list-b", reqV2);
        resV2.Contents.Select(c => c.Key).Should().Equal("cherry", "date");
        resV2.KeyCount.Should().Be(2);

        // V2 StartAfter: start-after is "apple"
        var reqV2Sa = new S3Request("GET", "/list-b?list-type=2&start-after=apple", new System.Collections.Generic.Dictionary<string, string> { { "list-type", "2" }, { "start-after", "apple" } }, new System.Collections.Generic.Dictionary<string, string[]>(), Stream.Null);
        reqV2Sa.StartAfter = "apple";
        var resV2Sa = await backend.ListObjectsService!.ListObjectsAsync("list-b", reqV2Sa);
        resV2Sa.Contents.Select(c => c.Key).Should().Equal("banana", "cherry", "date");
    }

    [TestMethod]
    public async Task GetObjectAsync_RangeAndMetadataPrefixing_Branches()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("get-b", null);

        var metadata = new System.Collections.Generic.Dictionary<string, string>
        {
            ["x-amz-meta-custom"] = "val1",
            ["plain-key"] = "val2"
        };
        byte[] data = Encoding.UTF8.GetBytes("0123456789");
        await backend.PutObjectService!.PutObjectAsync("get-b", "obj.txt", new MemoryStream(data), data.Length, "text/plain", metadata);

        // 1. Full read: verify metadata prefixing
        using var fullObj = await backend.GetObjectService!.GetObjectAsync("get-b", "obj.txt");
        fullObj.Headers["x-amz-meta-custom"].Should().Be("val1");
        fullObj.Headers["x-amz-meta-plain-key"].Should().Be("val2");

        // 2. Range read with rangeStart specified and rangeEnd == null (rangeEnd ?? (total - 1))
        using var rangeNoEnd = await backend.GetObjectService!.GetObjectAsync("get-b", "obj.txt", rangeStart: 4, rangeEnd: null);
        rangeNoEnd.ContentLength.Should().Be(6); // 4..9 -> 6 bytes
        rangeNoEnd.Headers["x-amz-meta-custom"].Should().Be("val1");
        rangeNoEnd.Headers["x-amz-meta-plain-key"].Should().Be("val2");
        using var ms1 = new MemoryStream();
        await rangeNoEnd.Stream.CopyToAsync(ms1);
        Encoding.UTF8.GetString(ms1.ToArray()).Should().Be("456789");

        // 3. Range read with rangeStart == null and rangeEnd specified (rangeStart ?? 0)
        using var rangeNoStart = await backend.GetObjectService!.GetObjectAsync("get-b", "obj.txt", rangeStart: null, rangeEnd: 3);
        rangeNoStart.ContentLength.Should().Be(4); // 0..3 -> 4 bytes
        using var ms2 = new MemoryStream();
        await rangeNoStart.Stream.CopyToAsync(ms2);
        Encoding.UTF8.GetString(ms2.ToArray()).Should().Be("0123");
    }

    [TestMethod]
    public async Task DeleteMultipleObjectsAsync_NullGuards_AndEmptyKeys()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("del-b", null);

        // 1. request == null
        var resNullReq = await backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("del-b", null!);
        resNullReq.DeletedObjects.Should().BeEmpty();

        // 2. request.Objects == null
        var resNullObjs = await backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("del-b", new DeleteMultiple { Objects = null! });
        resNullObjs.DeletedObjects.Should().BeEmpty();

        // 3. request.Objects with empty or null keys
        var delWithEmptyKey = new DeleteMultiple
        {
            Objects = new System.Collections.Generic.List<SharpS3.Models.Object>
            {
                new SharpS3.Models.Object { Key = "" },
                new SharpS3.Models.Object { Key = null! }
            }
        };
        var resEmptyKeys = await backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("del-b", delWithEmptyKey);
        resEmptyKeys.DeletedObjects.Should().BeEmpty();
    }

    [TestMethod]
    public async Task ObjectOperations_NoSuchKey_ThrowsException()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("key-b", null);
        string nonExistentKey = "missing-key";

        var actGetTags = () => backend.GetObjectTagsService!.GetObjectTagsAsync("key-b", nonExistentKey);
        await actGetTags.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchKey);

        var actSetTags = () => backend.SetObjectTagsService!.SetObjectTagsAsync("key-b", nonExistentKey, new Tagging());
        await actSetTags.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchKey);

        var actDelTags = () => backend.DeleteObjectTagsService!.DeleteObjectTagsAsync("key-b", nonExistentKey);
        await actDelTags.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchKey);

        var actGetHold = () => backend.GetLegalHoldService!.GetLegalHoldAsync("key-b", nonExistentKey);
        await actGetHold.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchKey);

        var actSetHold = () => backend.SetLegalHoldService!.SetLegalHoldAsync("key-b", nonExistentKey, new LegalHold("ON"));
        await actSetHold.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchKey);

        var actGetRet = () => backend.GetRetentionService!.GetRetentionAsync("key-b", nonExistentKey);
        await actGetRet.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchKey);

        var actSetRet = () => backend.SetRetentionService!.SetRetentionAsync("key-b", nonExistentKey, new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(1)));
        await actSetRet.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchKey);

        var actGetAcl = () => backend.GetObjectAclService!.GetObjectAclAsync("key-b", nonExistentKey);
        await actGetAcl.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchKey);

        var actSetAcl = () => backend.SetObjectAclService!.SetObjectAclAsync("key-b", nonExistentKey, new AccessControlPolicy(backend.DefaultOwner, new AccessControlList()));
        await actSetAcl.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchKey);

        var actDelAcl = () => backend.DeleteObjectAclService!.DeleteObjectAclAsync("key-b", nonExistentKey);
        await actDelAcl.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchKey);

        backend.ObjectRestore.Should().BeNull();
    }

    [TestMethod]
    public async Task ObjectProperties_Defaults_And_SetValues()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("prop-b", null);
        await backend.PutObjectService!.PutObjectAsync("prop-b", "file.dat", new MemoryStream(new byte[] { 1 }), 1, "text/plain");

        // Object Tags default when null is empty Tagging
        var tagsDefault = await backend.GetObjectTagsService!.GetObjectTagsAsync("prop-b", "file.dat");
        tagsDefault.Tags.Tags.Should().BeEmpty();

        await backend.SetObjectTagsService!.SetObjectTagsAsync("prop-b", "file.dat", new Tagging(new TagSet(new System.Collections.Generic.List<Tag> { new("env", "test") })));
        var tagsSet = await backend.GetObjectTagsService!.GetObjectTagsAsync("prop-b", "file.dat");
        tagsSet.Tags.Tags.Should().ContainSingle();

        await backend.DeleteObjectTagsService!.DeleteObjectTagsAsync("prop-b", "file.dat");
        var tagsAfterDelete = await backend.GetObjectTagsService!.GetObjectTagsAsync("prop-b", "file.dat");
        tagsAfterDelete.Tags.Tags.Should().BeEmpty();

        // Object ACL default when null
        var aclDefault = await backend.GetObjectAclService!.GetObjectAclAsync("prop-b", "file.dat");
        aclDefault.Owner.Should().BeEquivalentTo(backend.DefaultOwner);

        var customAcl = new AccessControlPolicy(new Owner("custom", "Custom"), new AccessControlList());
        await backend.SetObjectAclService!.SetObjectAclAsync("prop-b", "file.dat", customAcl);
        var aclSet = await backend.GetObjectAclService!.GetObjectAclAsync("prop-b", "file.dat");
        aclSet.Owner.ID.Should().Be("custom");

        await backend.DeleteObjectAclService!.DeleteObjectAclAsync("prop-b", "file.dat");
        var aclAfterDelete = await backend.GetObjectAclService!.GetObjectAclAsync("prop-b", "file.dat");
        aclAfterDelete.Owner.Should().BeEquivalentTo(backend.DefaultOwner);

        backend.ObjectRestore.Should().BeNull();
    }

    [TestMethod]
    public async Task UploadPartCopyAsync_RangeClamping_And_FullCopy()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("src-b", null);
        await backend.CreateBucketService!.CreateBucketAsync("dest-b", null);

        byte[] srcData = Encoding.UTF8.GetBytes("0123456789");
        await backend.PutObjectService!.PutObjectAsync("src-b", "source.bin", new MemoryStream(srcData), srcData.Length, "application/octet-stream");

        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("dest-b", "dest.bin");

        // Clamping branch: rangeEnd (50) >= srcData.Length (10) -> clamped to 9 (length becomes 10 - 2 = 8 bytes)
        var copyPartRes = await backend.UploadPartCopyService!.UploadPartCopyAsync("src-b", "source.bin", "dest-b", "dest.bin", init.UploadId, 1, rangeStart: 2, rangeEnd: 50);
        copyPartRes.ETag.Should().NotBeNull();

        var parts = await backend.ListPartsService!.ListPartsAsync("dest-b", "dest.bin", init.UploadId);
        parts.Parts.Should().ContainSingle();
        parts.Parts[0].Size.Should().Be(8);
    }

    [TestMethod]
    public async Task ListObjectsAsync_Prefixes_Delimiters_And_Truncation_Branches()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("list-deep-b", null);

        var keys = new[]
        {
            "photos/2026/jan.jpg",
            "photos/2026/feb.jpg",
            "photos/summer.png",
            "root.txt",
            "zebra.txt"
        };
        foreach (var key in keys)
        {
            await backend.PutObjectService!.PutObjectAsync("list-deep-b", key, new MemoryStream(new byte[] { 1 }), 1, "text/plain");
        }

        // 1. Delimiter "/" with prefix "photos/"
        // Expect common prefix "photos/2026/" (duplicate suppressed) and content "photos/summer.png"
        var reqDelim = new S3Request("GET", "/list-deep-b?prefix=photos/&delimiter=/", new Dictionary<string, string> { { "prefix", "photos/" }, { "delimiter", "/" } }, new Dictionary<string, string[]>(), Stream.Null);
        reqDelim.Prefix = "photos/";
        reqDelim.Delimiter = "/";
        var resDelim = await backend.ListObjectsService!.ListObjectsAsync("list-deep-b", reqDelim);
        resDelim.CommonPrefixes.Select(cp => cp.Prefix).Should().Equal("photos/2026/");
        resDelim.Contents.Select(c => c.Key).Should().Equal("photos/summer.png");

        // 2. V1 Truncation: max-keys = 2, prefix = null
        var reqV1Trunc = new S3Request("GET", "/list-deep-b?max-keys=2", new Dictionary<string, string> { { "max-keys", "2" } }, new Dictionary<string, string[]>(), Stream.Null);
        reqV1Trunc.MaxKeys = 2;
        reqV1Trunc.Prefix = null;
        var resV1Trunc = await backend.ListObjectsService!.ListObjectsAsync("list-deep-b", reqV1Trunc);
        resV1Trunc.IsTruncated.Should().BeTrue();
        resV1Trunc.NextMarker.Should().Be("photos/2026/jan.jpg");
        resV1Trunc.NextContinuationToken.Should().BeNull();
        resV1Trunc.Contents.Count.Should().Be(2);

        // 3. V2 Truncation with StartAfter: max-keys = 1, start-after = "photos/2026/jan.jpg"
        var reqV2Trunc = new S3Request("GET", "/list-deep-b?list-type=2&max-keys=1&start-after=photos/2026/jan.jpg", new Dictionary<string, string> { { "list-type", "2" }, { "max-keys", "1" }, { "start-after", "photos/2026/jan.jpg" } }, new Dictionary<string, string[]>(), Stream.Null);
        reqV2Trunc.MaxKeys = 1;
        reqV2Trunc.StartAfter = "photos/2026/jan.jpg";
        var resV2Trunc = await backend.ListObjectsService!.ListObjectsAsync("list-deep-b", reqV2Trunc);
        resV2Trunc.IsTruncated.Should().BeTrue();
        resV2Trunc.NextContinuationToken.Should().Be("photos/summer.png");
        resV2Trunc.KeyCount.Should().Be(1);

        // 4. MaxKeys supports zero and clamps values above the S3 maximum
        var reqMin = new S3Request("GET", "/list-deep-b", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        reqMin.MaxKeys = 0;
        var resMin = await backend.ListObjectsService!.ListObjectsAsync("list-deep-b", reqMin);
        resMin.MaxKeys.Should().Be(0);
        resMin.Contents.Should().BeEmpty();
        resMin.IsTruncated.Should().BeTrue();

        var reqMax = new S3Request("GET", "/list-deep-b", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        reqMax.MaxKeys = 5000;
        var resMax = await backend.ListObjectsService!.ListObjectsAsync("list-deep-b", reqMax);
        resMax.MaxKeys.Should().Be(1000);
    }

    [TestMethod]
    public async Task RangeRequests_EdgeCases_And_Clamping_Full()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("range-full-b", null);

        byte[] payload = Encoding.UTF8.GetBytes("0123456789"); // 10 bytes: 0..9
        await backend.PutObjectService!.PutObjectAsync("range-full-b", "numbers.txt", new MemoryStream(payload), payload.Length, "text/plain");

        // 1. GetObjectAsync: end >= total clamps to total - 1
        using var clampedObj = await backend.GetObjectService!.GetObjectAsync("range-full-b", "numbers.txt", rangeStart: 5, rangeEnd: 100);
        clampedObj.ContentLength.Should().Be(5); // 5..9 -> 5 bytes
        using var msClamped = new MemoryStream();
        await clampedObj.Stream.CopyToAsync(msClamped);
        Encoding.UTF8.GetString(msClamped.ToArray()).Should().Be("56789");

        // 2. GetObjectAsync: start > end throws InvalidRange
        var actStartGtEnd = () => backend.GetObjectService!.GetObjectAsync("range-full-b", "numbers.txt", rangeStart: 6, rangeEnd: 4);
        await actStartGtEnd.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.InvalidRange);

        // 3. GetObjectAsync: start >= total throws InvalidRange
        var actStartGteTotal = () => backend.GetObjectService!.GetObjectAsync("range-full-b", "numbers.txt", rangeStart: 10, rangeEnd: 15);
        await actStartGteTotal.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.InvalidRange);

        // 4. UploadPartCopyAsync range validations
        await backend.CreateBucketService!.CreateBucketAsync("dest-range-b", null);
        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("dest-range-b", "dest.dat");

        // start < 0
        var actNegStart = () => backend.UploadPartCopyService!.UploadPartCopyAsync("range-full-b", "numbers.txt", "dest-range-b", "dest.dat", init.UploadId, 1, rangeStart: -1, rangeEnd: 5);
        await actNegStart.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.InvalidRange);

        // start > end
        var actCopyStartGtEnd = () => backend.UploadPartCopyService!.UploadPartCopyAsync("range-full-b", "numbers.txt", "dest-range-b", "dest.dat", init.UploadId, 1, rangeStart: 5, rangeEnd: 2);
        await actCopyStartGtEnd.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.InvalidRange);

        // start >= srcData.Length
        var actCopyStartGteTotal = () => backend.UploadPartCopyService!.UploadPartCopyAsync("range-full-b", "numbers.txt", "dest-range-b", "dest.dat", init.UploadId, 1, rangeStart: 10, rangeEnd: 20);
        await actCopyStartGteTotal.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.InvalidRange);

        // rangeStart == null && rangeEnd == null -> full copy (0..9)
        var copyFullRes = await backend.UploadPartCopyService!.UploadPartCopyAsync("range-full-b", "numbers.txt", "dest-range-b", "dest.dat", init.UploadId, 1, rangeStart: null, rangeEnd: null);
        copyFullRes.ETag.Should().NotBeNull();

        // rangeStart == null && rangeEnd != null -> suffix copy (0..3)
        var copyPrefixRes = await backend.UploadPartCopyService!.UploadPartCopyAsync("range-full-b", "numbers.txt", "dest-range-b", "dest.dat", init.UploadId, 2, rangeStart: null, rangeEnd: 3);
        copyPrefixRes.ETag.Should().NotBeNull();

        // rangeStart != null && rangeEnd == null -> open-ended copy (7..9)
        var copySuffixRes = await backend.UploadPartCopyService!.UploadPartCopyAsync("range-full-b", "numbers.txt", "dest-range-b", "dest.dat", init.UploadId, 3, rangeStart: 7, rangeEnd: null);
        copySuffixRes.ETag.Should().NotBeNull();

        var parts = await backend.ListPartsService!.ListPartsAsync("dest-range-b", "dest.dat", init.UploadId);
        parts.Parts.Should().HaveCount(3);
        parts.Parts[0].Size.Should().Be(10);
        parts.Parts[1].Size.Should().Be(4);
        parts.Parts[2].Size.Should().Be(3);
    }

    [TestMethod]
    public async Task BucketMetadata_AllProperties_SetGetDelete_AllBranches()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("meta-all-b", null);

        // 1. GetBucketLocationAsync on valid bucket
        var loc = await backend.GetBucketLocationService!.GetBucketLocationAsync("meta-all-b");
        loc.Text.Should().Be("us-east-1");

        // 2. Bucket ACL: default -> set -> get -> delete -> get
        var aclService = backend.GetBucketAclService!;
        aclService.Should().NotBeSameAs(backend);
        backend.GetBucketAclService.Should().BeSameAs(aclService);
        backend.DefaultOwner = new Owner("updated-owner", "updated");
        var defaultAcl = await aclService.GetBucketAclAsync("meta-all-b");
        defaultAcl.Owner.Should().BeEquivalentTo(backend.DefaultOwner);

        var customAcl = new AccessControlPolicy(new Owner("custom-owner", "Custom"), new AccessControlList());
        await backend.SetBucketAclService!.SetBucketAclAsync("meta-all-b", customAcl);
        var getCustomAcl = await backend.GetBucketAclService!.GetBucketAclAsync("meta-all-b");
        getCustomAcl.Owner.ID.Should().Be("custom-owner");

        await backend.DeleteBucketAclService!.DeleteBucketAclAsync("meta-all-b");
        var afterDelAcl = await backend.GetBucketAclService!.GetBucketAclAsync("meta-all-b");
        afterDelAcl.Owner.Should().BeEquivalentTo(backend.DefaultOwner);

        // DeleteBucketAclAsync on bucket with no _BucketMeta entry
        await backend.CreateBucketService!.CreateBucketAsync("fresh-meta-b", null);
        await backend.DeleteBucketAclService!.DeleteBucketAclAsync("fresh-meta-b");

        // 3. Bucket Tags: set -> get -> delete
        var tags = new Tagging(new TagSet(new System.Collections.Generic.List<Tag> { new("team", "infra") }));
        await backend.SetBucketTagsService!.SetBucketTagsAsync("meta-all-b", tags);
        var getTags = await backend.GetBucketTagsService!.GetBucketTagsAsync("meta-all-b");
        getTags.Tags.Tags.Should().ContainSingle();

        await backend.DeleteBucketTagsService!.DeleteBucketTagsAsync("meta-all-b");
        var actTagsAfterDel = () => backend.GetBucketTagsService!.GetBucketTagsAsync("meta-all-b");
        await actTagsAfterDel.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchTagSet);

        // DeleteBucketTagsAsync on bucket with no _BucketMeta entry
        await backend.DeleteBucketTagsService!.DeleteBucketTagsAsync("fresh-meta-b");

        // 4. Bucket Versioning: default (Suspended) -> set -> get
        var defaultVer = await backend.GetBucketVersioningService!.GetBucketVersioningAsync("fresh-meta-b");
        defaultVer.Status.Should().Be(VersioningStatusEnum.Suspended);

        var verConfig = new VersioningConfiguration { Status = VersioningStatusEnum.Enabled };
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("meta-all-b", verConfig);
        var getVer = await backend.GetBucketVersioningService!.GetBucketVersioningAsync("meta-all-b");
        getVer.Status.Should().Be(VersioningStatusEnum.Enabled);

        // 5. Bucket Website: set -> get -> delete -> delete on fresh
        var webConfig = new WebsiteConfiguration { IndexDocument = new IndexDocument { Suffix = "index.html" } };
        await backend.SetBucketWebsiteService!.SetBucketWebsiteAsync("meta-all-b", webConfig);
        var getWeb = await backend.GetBucketWebsiteService!.GetBucketWebsiteAsync("meta-all-b");
        getWeb.IndexDocument!.Suffix.Should().Be("index.html");

        await backend.DeleteBucketWebsiteService!.DeleteBucketWebsiteAsync("meta-all-b");
        var actWebAfterDel = () => backend.GetBucketWebsiteService!.GetBucketWebsiteAsync("meta-all-b");
        await actWebAfterDel.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchWebsiteConfiguration);

        await backend.DeleteBucketWebsiteService!.DeleteBucketWebsiteAsync("fresh-meta-b");

        // 6. Bucket Logging: default -> set -> get
        var defaultLog = await backend.GetBucketLoggingService!.GetBucketLoggingAsync("fresh-meta-b");
        defaultLog.Enabled.Should().NotBeNull();

        var logStatus = new BucketLoggingStatus();
        await backend.SetBucketLoggingService!.SetBucketLoggingAsync("meta-all-b", logStatus);
        var getLog = await backend.GetBucketLoggingService!.GetBucketLoggingAsync("meta-all-b");
        getLog.Should().NotBeNull();

        // 7. DeleteBucketAsync on non-empty bucket throws BucketNotEmpty
        await backend.PutObjectService!.PutObjectAsync("meta-all-b", "dummy.txt", new MemoryStream(new byte[] { 1 }), 1, "text/plain");
        var actDelNonEmpty = () => backend.DeleteBucketService!.DeleteBucketAsync("meta-all-b");
        await actDelNonEmpty.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.BucketNotEmpty);
    }

    [TestMethod]
    public async Task StreamReading_ZeroByte_And_EarlyEof_And_ContentTypeTernary()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("stream-opt-b", null);

        // 1. Zero-byte stream PutObjectAsync
        string emptyEtag = await backend.PutObjectService!.PutObjectAsync("stream-opt-b", "empty.dat", Stream.Null, 0, null);
        emptyEtag.Should().Be("\"d41d8cd98f00b204e9800998ecf8427e\"");

        using var emptyObj = await backend.GetObjectService!.GetObjectAsync("stream-opt-b", "empty.dat");
        emptyObj.ContentLength.Should().Be(0);
        emptyObj.ContentType.Should().Be(Constants.ContentTypeOctetStream);

        // 2. ContentType branches: "" -> Constants.ContentTypeOctetStream, "image/png" -> "image/png"
        await backend.PutObjectService!.PutObjectAsync("stream-opt-b", "empty-str.dat", Stream.Null, 0, "");
        using var emptyStrObj = await backend.GetObjectService!.GetObjectAsync("stream-opt-b", "empty-str.dat");
        emptyStrObj.ContentType.Should().Be(Constants.ContentTypeOctetStream);

        await backend.PutObjectService!.PutObjectAsync("stream-opt-b", "image.png", new MemoryStream(new byte[] { 1 }), 1, "image/png");
        using var imgObj = await backend.GetObjectService!.GetObjectAsync("stream-opt-b", "image.png");
        imgObj.ContentType.Should().Be("image/png");

        // 3. CopyObjectAsync with custom metadata & MaxObjectSize enforcement
        var meta = new Dictionary<string, string> { { "project", "sharps3" } };
        await backend.PutObjectService!.PutObjectAsync("stream-opt-b", "original.txt", new MemoryStream(new byte[] { 1, 2, 3 }), 3, "text/plain", meta);

        await backend.CreateBucketService!.CreateBucketAsync("dest-opt-b", null);
        var copyRes = await backend.CopyObjectService!.CopyObjectAsync("stream-opt-b", "original.txt", "dest-opt-b", "copied.txt");
        copyRes.ETag.Should().NotBeNull();

        var copiedMeta = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("dest-opt-b", "copied.txt");
        copiedMeta!.Metadata.Should().ContainKey("project");
        copiedMeta.Metadata["project"].Should().Be("sharps3");

        // CopyObjectAsync exceeding MaxObjectSize
        var limitedBackend = new InMemoryStorageBackend { MaxObjectSize = 2 };
        await limitedBackend.CreateBucketService!.CreateBucketAsync("lim-b", null);
        await limitedBackend.PutObjectService!.PutObjectAsync("lim-b", "orig.bin", new MemoryStream(new byte[] { 1, 2 }), 2, "application/octet-stream");
        // Pretend object length was enlarged or MaxObjectSize decreased to 1
        limitedBackend.MaxObjectSize = 1;
        var actCopyTooLarge = () => limitedBackend.CopyObjectService!.CopyObjectAsync("lim-b", "orig.bin", "lim-b", "copy.bin");
        await actCopyTooLarge.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.EntityTooLarge);

        // 4. DeleteMultipleObjectsAsync with valid keys
        var delReq = new DeleteMultiple
        {
            Objects = new System.Collections.Generic.List<SharpS3.Models.Object>
            {
                new SharpS3.Models.Object { Key = "original.txt" }
            }
        };
        var delRes = await backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("stream-opt-b", delReq);
        delRes.DeletedObjects.Should().ContainSingle();
        delRes.DeletedObjects[0].Key.Should().Be("original.txt");
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("stream-opt-b", "original.txt")).Should().BeNull();
    }

    [TestMethod]
    public async Task Multipart_Lifecycle_ErrorHandling_And_Limits()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("mp-life-b", null);

        // 1. ListObjectVersionsAsync
        await backend.PutObjectService!.PutObjectAsync("mp-life-b", "doc1.txt", new MemoryStream(new byte[] { 1 }), 1, "text/plain");
        await backend.PutObjectService!.PutObjectAsync("mp-life-b", "doc2.txt", new MemoryStream(new byte[] { 2 }), 1, "text/plain");
        var versions = await backend.ListObjectVersionsService!.ListObjectVersionsAsync("mp-life-b");
        versions.Versions.Should().HaveCount(2);
        versions.Versions[0].VersionId.Should().Be("null");

        // 2. ListMultipartUploadsAsync
        var init1 = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mp-life-b", "file1.bin");
        var init2 = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mp-life-b", "file2.bin");
        var mpList = await backend.ListMultipartUploadsService!.ListMultipartUploadsAsync("mp-life-b");
        mpList.Uploads.Should().HaveCount(2);
        mpList.Uploads[0].Key.Should().Be("file1.bin");
        mpList.Uploads[0].Owner.Should().Be(backend.DefaultOwner);

        // 3. AbortMultipartUploadAsync validations
        var actAbortNoBucket = () => backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("nonexistent-b", "file1.bin", init1.UploadId);
        await actAbortNoBucket.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchBucket);

        var actAbortNoUpload = () => backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("mp-life-b", "file1.bin", "nonexistent-upload");
        await actAbortNoUpload.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchUpload);

        await backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("mp-life-b", "file1.bin", init1.UploadId);

        // 4. ListPartsAsync validations
        var actListPartsNoBucket = () => backend.ListPartsService!.ListPartsAsync("nonexistent-b", "file2.bin", init2.UploadId);
        await actListPartsNoBucket.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchBucket);

        var actListPartsNoUpload = () => backend.ListPartsService!.ListPartsAsync("mp-life-b", "file2.bin", "nonexistent-upload");
        await actListPartsNoUpload.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchUpload);

        // 5. CompleteMultipartUploadAsync validations
        var actCompleteNoBucket = () => backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("nonexistent-b", "file2.bin", init2.UploadId, new CompleteMultipartUpload());
        await actCompleteNoBucket.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchBucket);

        var actCompleteNoUpload = () => backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("mp-life-b", "file2.bin", "nonexistent-upload", new CompleteMultipartUpload());
        await actCompleteNoUpload.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchUpload);

        // 6. CompleteMultipartUploadAsync exceeding MaxObjectSize
        var limitedBackend = new InMemoryStorageBackend { MaxObjectSize = 5 * 1024 * 1024 };
        await limitedBackend.CreateBucketService!.CreateBucketAsync("mp-lim-b", null);
        var limInit = await limitedBackend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mp-lim-b", "lim.bin");
        string limitedEtag1 = await limitedBackend.UploadPartService!.UploadPartAsync(
            "mp-lim-b", "lim.bin", limInit.UploadId, 1,
            new MemoryStream(new byte[5 * 1024 * 1024]), 5 * 1024 * 1024);
        string limitedEtag2 = await limitedBackend.UploadPartService!.UploadPartAsync(
            "mp-lim-b", "lim.bin", limInit.UploadId, 2,
            new MemoryStream(new byte[] { 1 }), 1);

        var actCompleteTooLarge = () => limitedBackend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "mp-lim-b",
            "lim.bin",
            limInit.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part>
                {
                    new() { PartNumber = 1, ETag = limitedEtag1 },
                    new() { PartNumber = 2, ETag = limitedEtag2 }
                }
            });
        await actCompleteTooLarge.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.EntityTooLarge);

        // 7. UploadPartCopyAsync destination bucket validation and MaxObjectSize enforcement
        await backend.CreateBucketService!.CreateBucketAsync("src-mp-b", null);
        await backend.PutObjectService!.PutObjectAsync("src-mp-b", "src.bin", new MemoryStream(new byte[10]), 10, "application/octet-stream");

        var actCopyPartNoDestBucket = () => backend.UploadPartCopyService!.UploadPartCopyAsync("src-mp-b", "src.bin", "missing-dest-b", "dest.bin", init2.UploadId, 1);
        await actCopyPartNoDestBucket.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.NoSuchBucket);

        backend.MaxObjectSize = 5;
        var actCopyPartTooLarge = () => backend.UploadPartCopyService!.UploadPartCopyAsync("src-mp-b", "src.bin", "mp-life-b", "file2.bin", init2.UploadId, 1);
        await actCopyPartTooLarge.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.EntityTooLarge);
    }

    [TestMethod]
    public async Task CopyObjectAsync_WithTags_CopiesTags()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("tag-src-b", null);
        await backend.CreateBucketService!.CreateBucketAsync("tag-dst-b", null);
        await backend.PutObjectService!.PutObjectAsync("tag-src-b", "orig.txt", new MemoryStream(new byte[] { 1, 2 }), 2, "text/plain");
        var tagging = new Tagging
        {
            Tags = new TagSet
            {
                Tags = new List<Tag> { new Tag("Env", "Prod") }
            }
        };
        await backend.SetObjectTagsService!.SetObjectTagsAsync("tag-src-b", "orig.txt", tagging);

        var copyRes = await backend.CopyObjectService!.CopyObjectAsync("tag-src-b", "orig.txt", "tag-dst-b", "copied.txt");
        copyRes.Should().NotBeNull();

        var dstTags = await backend.GetObjectTagsService!.GetObjectTagsAsync("tag-dst-b", "copied.txt");
        dstTags.Tags.Tags.Should().ContainSingle(t => t.Key == "Env" && t.Value == "Prod");
    }

    [TestMethod]
    public async Task CopyObjectAsync_InvalidTagSerialization_DoesNotOverwriteDestination()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("copy-bucket", null);
        await backend.PutObjectService!.PutObjectAsync("copy-bucket", "source", new MemoryStream(new byte[] { 1 }), 1, "text/plain");
        await backend.PutObjectService!.PutObjectAsync("copy-bucket", "destination", new MemoryStream(new byte[] { 2 }), 1, "text/plain");
        await backend.SetObjectTagsService!.SetObjectTagsAsync("copy-bucket", "source", new Tagging(new TagSet(new List<Tag> { new("key", "\u0001") })));

        Func<Task> copy = async () => await backend.CopyObjectService!.CopyObjectAsync("copy-bucket", "source", "copy-bucket", "destination");
        await copy.Should().ThrowAsync<ArgumentException>();
        using var destination = await backend.GetObjectService!.GetObjectAsync("copy-bucket", "destination");
        destination.Stream.ReadByte().Should().Be(2);
    }

    #region Security-Remediation-InMemory-Tests

    [TestMethod]
    public async Task MultipartUpload_CrossTenant_InMemory_BucketMismatch_ThrowsNoSuchUpload()
    {
        var memBackend = new InMemoryStorageBackend();
        await memBackend.CreateBucketService!.CreateBucketAsync("tenant-a", null);
        await memBackend.CreateBucketService!.CreateBucketAsync("tenant-b", null);

        var init = await memBackend.CreateMultipartUploadService!.CreateMultipartUploadAsync("tenant-a", "doc.txt");

        using var partData = new MemoryStream(new byte[] { 1, 2 });
        Func<Task> actPart = async () => await memBackend.UploadPartService!.UploadPartAsync("tenant-b", "doc.txt", init.UploadId, 1, partData, 2);
        (await actPart.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task InMemoryStorageBackend_Validation_And_Multipart_Branches()
    {
        var mem = new InMemoryStorageBackend();
        await mem.CreateBucketService!.CreateBucketAsync("mem-bucket", null);
        var init = await mem.CreateMultipartUploadService!.CreateMultipartUploadAsync("mem-bucket", "item.bin");

        // Invalid part numbers < 1 or > 10000 on UploadPartAsync
        using var stream1 = new MemoryStream(new byte[] { 1 });
        Func<Task> actZero = async () => await mem.UploadPartService!.UploadPartAsync("mem-bucket", "item.bin", init.UploadId, 0, stream1, 1);
        (await actZero.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);

        using var stream2 = new MemoryStream(new byte[] { 1 });
        Func<Task> actLarge = async () => await mem.UploadPartService!.UploadPartAsync("mem-bucket", "item.bin", init.UploadId, 10001, stream2, 1);
        (await actLarge.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);

        // Upload valid parts 1 and 2
        using var streamPart1 = new MemoryStream(new byte[] { 10, 20 });
        string etag1 = await mem.UploadPartService!.UploadPartAsync("mem-bucket", "item.bin", init.UploadId, 1, streamPart1, 2);
        using var streamPart2 = new MemoryStream(new byte[] { 30, 40 });
        string etag2 = await mem.UploadPartService!.UploadPartAsync("mem-bucket", "item.bin", init.UploadId, 2, streamPart2, 2);

        // CompleteMultipartUpload with bad order [2, 1]
        var badOrder = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new Part { PartNumber = 2, ETag = etag2 },
                new Part { PartNumber = 1, ETag = etag1 }
            }
        };
        Func<Task> actOrder = async () => await mem.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("mem-bucket", "item.bin", init.UploadId, badOrder);
        (await actOrder.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidPartOrder);

        // CompleteMultipartUpload with missing part
        var missingPart = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new Part { PartNumber = 1, ETag = etag1 },
                new Part { PartNumber = 5, ETag = etag2 }
            }
        };
        Func<Task> actMissing = async () => await mem.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("mem-bucket", "item.bin", init.UploadId, missingPart);
        (await actMissing.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidPart);

        // CompleteMultipartUpload with ETag mismatch and ValidatePartETags enabled
        mem.ValidatePartETags = true;
        var mismatchedEtag = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new Part { PartNumber = 1, ETag = "\"wrong-etag\"" },
                new Part { PartNumber = 2, ETag = etag2 }
            }
        };
        Func<Task> actEtag = async () => await mem.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("mem-bucket", "item.bin", init.UploadId, mismatchedEtag);
        (await actEtag.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidPart);
    }

    [TestMethod]
    public async Task InMemoryBackend_CompleteMultipartUpload_NullPartsVariations()
    {
        var memBackend = new InMemoryStorageBackend();
        await memBackend.CreateBucketService!.CreateBucketAsync("mem-bkt", null);
        var init = await memBackend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mem-bkt", "obj.bin");
        await memBackend.UploadPartService!.UploadPartAsync("mem-bkt", "obj.bin", init.UploadId, 1, new MemoryStream(new byte[] { 1 }), 1);

        // parts == null
        var act1 = async () => await memBackend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("mem-bkt", "obj.bin", init.UploadId, null!);
        (await act1.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidPart);

        // parts.Parts == null
        var init2 = await memBackend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mem-bkt", "obj2.bin");
        await memBackend.UploadPartService!.UploadPartAsync("mem-bkt", "obj2.bin", init2.UploadId, 1, new MemoryStream(new byte[] { 1 }), 1);

        var act2 = async () => await memBackend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("mem-bkt", "obj2.bin", init2.UploadId, new CompleteMultipartUpload { Parts = null! });
        (await act2.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidPart);
    }

    #endregion



    #region Relocated-InMemory-Test

    [TestMethod]
    public async Task InMemoryStorageBackend_CompleteMultipartUpload_CompositeETag_And_ReadOnlyStream()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);

        // Test GetObject returns read-only MemoryStream
        byte[] objBytes = Encoding.UTF8.GetBytes("hello");
        using (var putStream = new MemoryStream(objBytes))
        {
            await backend.PutObjectService!.PutObjectAsync("test-bucket", "obj.txt", putStream, objBytes.Length, "text/plain");
        }
        var getObj = await backend.GetObjectService!.GetObjectAsync("test-bucket", "obj.txt");
        getObj.Stream.CanWrite.Should().BeFalse();
        Action writeAttempt = () => getObj.Stream.WriteByte(0xFF);
        writeAttempt.Should().Throw<NotSupportedException>();

        // Test multipart upload composite ETag
        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("test-bucket", "large.bin");
        byte[] part1Bytes = new byte[5 * 1024 * 1024];
        byte[] part2Bytes = Encoding.UTF8.GetBytes("part2-data");

        using var p1 = new MemoryStream(part1Bytes);
        using var p2 = new MemoryStream(part2Bytes);
        string etag1 = await backend.UploadPartService!.UploadPartAsync("test-bucket", "large.bin", init.UploadId, 1, p1, part1Bytes.Length);
        string etag2 = await backend.UploadPartService!.UploadPartAsync("test-bucket", "large.bin", init.UploadId, 2, p2, part2Bytes.Length);

        var complete = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new Part { PartNumber = 1, ETag = etag1 },
                new Part { PartNumber = 2, ETag = etag2 }
            }
        };

        var compRes = await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("test-bucket", "large.bin", init.UploadId, complete);
        compRes.ETag.Should().EndWith("-2\"");
    }

    #endregion


    #region Relocated-Deep-InMemory-Test

    [TestMethod]
    public async Task InMemory_ListObjects_Delimiter_Prefixes_Pagination_And_Limits()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("list-bucket", null);

        var keys = new[]
        {
            "root1.txt",
            "folderA/fileA1.txt",
            "folderA/fileA2.txt",
            "folderB/fileB1.txt",
            "folderB/sub/fileBsub.txt"
        };

        foreach (var k in keys)
        {
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes("content-" + k));
            await backend.PutObjectService!.PutObjectAsync("list-bucket", k, ms, ms.Length, "text/plain");
        }

        // 1. List with delimiter="/" and empty prefix (V2)
        var qParamsV2 = new Dictionary<string, string> { ["list-type"] = "2", ["delimiter"] = "/" };
        var reqDelimV2 = new S3Request("GET", "/list-bucket", qParamsV2, new Dictionary<string, string[]>(), Stream.Null);
        reqDelimV2.RequestType = S3RequestType.BucketRead;
        reqDelimV2.Bucket = "list-bucket";
        reqDelimV2.Delimiter = "/";
        reqDelimV2.MaxKeys = 1000;

        var listV2 = await backend.ListObjectsService!.ListObjectsAsync("list-bucket", reqDelimV2);
        listV2.Contents.Should().ContainSingle(c => c.Key == "root1.txt");
        listV2.CommonPrefixes.Select(cp => cp.Prefix).Should().BeEquivalentTo(new[] { "folderA/", "folderB/" });
        listV2.KeyCount.Should().Be(3);

        // 2. Truncated listing with MaxKeys = 1 (V2 pagination)
        reqDelimV2.MaxKeys = 1;
        var truncListV2 = await backend.ListObjectsService!.ListObjectsAsync("list-bucket", reqDelimV2);
        truncListV2.IsTruncated.Should().BeTrue();
        truncListV2.NextContinuationToken.Should().NotBeNullOrEmpty();

        // 3. Truncated listing with MaxKeys = 1 (V1 pagination)
        var qParamsV1 = new Dictionary<string, string> { ["delimiter"] = "/" };
        var reqDelimV1 = new S3Request("GET", "/list-bucket", qParamsV1, new Dictionary<string, string[]>(), Stream.Null);
        reqDelimV1.RequestType = S3RequestType.BucketRead;
        reqDelimV1.Bucket = "list-bucket";
        reqDelimV1.Delimiter = "/";
        reqDelimV1.MaxKeys = 1;

        var truncListV1 = await backend.ListObjectsService!.ListObjectsAsync("list-bucket", reqDelimV1);
        truncListV1.IsTruncated.Should().BeTrue();
        truncListV1.NextMarker.Should().NotBeNullOrEmpty();

        // 4. ListObjectVersionsAsync
        var versions = await backend.ListObjectVersionsService!.ListObjectVersionsAsync("list-bucket");
        versions.Versions.Count.Should().Be(5);

        // 5. ListMultipartUploadsAsync with active uploads
        var init1 = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("list-bucket", "upload1.bin");
        var init2 = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("list-bucket", "upload2.bin");

        var uploads = await backend.ListMultipartUploadsService!.ListMultipartUploadsAsync("list-bucket");
        uploads.Uploads.Count.Should().Be(2);

        // 6. PutObjectAsync and UploadPartAsync with contentLength <= 0 (stream to end)
        using var streamUnknownLen = new MemoryStream(new byte[] { 10, 20, 30 });
        string etagZeroLen = await backend.PutObjectService!.PutObjectAsync("list-bucket", "stream-put.bin", streamUnknownLen, 0, "application/octet-stream");
        etagZeroLen.Should().NotBeNullOrEmpty();

        using var partStreamUnknownLen = new MemoryStream(new byte[] { 40, 50, 60 });
        string partResp = await backend.UploadPartService!.UploadPartAsync("list-bucket", "upload1.bin", init1.UploadId, 1, partStreamUnknownLen, 0);
        partResp.Should().NotBeNullOrEmpty();
    }

    #endregion


    #region Relocated-Edge-InMemory-Test

    [TestMethod]
    public async Task InMemoryBackend_EdgeCases_And_Rejections()
    {
        var backend = new InMemoryStorageBackend();

        // 1. Bucket operations on non-existent bucket
        var actNoSuchBucket = async () => await backend.GetObjectService!.GetObjectAsync("ghost-bucket", "file.txt");
        (await actNoSuchBucket.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket);

        await backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);
        (await backend.BucketExistsService!.BucketExistsAsync("test-bucket")).Should().BeTrue();

        // 2. Deleting non-empty bucket throws BucketNotEmpty
        using var putData = new MemoryStream(new byte[] { 1, 2, 3 });
        await backend.PutObjectService!.PutObjectAsync("test-bucket", "obj1", putData, 3, "text/plain");
        var actDeleteNonEmpty = async () => await backend.DeleteBucketService!.DeleteBucketAsync("test-bucket");
        (await actDeleteNonEmpty.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.BucketNotEmpty);

        // Delete object so bucket becomes empty, then delete bucket
        await backend.DeleteObjectService!.DeleteObjectAsync("test-bucket", "obj1");
        await backend.DeleteBucketService!.DeleteBucketAsync("test-bucket");
        (await backend.BucketExistsService!.BucketExistsAsync("test-bucket")).Should().BeFalse();

        // Re-create bucket
        await backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);

        // 3. NoSuchKey
        var actNoSuchKey = async () => await backend.GetObjectService!.GetObjectAsync("test-bucket", "ghost.txt");
        (await actNoSuchKey.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        // 4. Multipart operations on non-existent upload
        var actNoSuchUpload = async () => await backend.UploadPartService!.UploadPartAsync("test-bucket", "ghost.txt", "fake-up", 1, Stream.Null, 0);
        (await actNoSuchUpload.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        var actCompleteNoSuchUpload = async () => await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "test-bucket", "ghost.txt", "fake-up", new CompleteMultipartUpload());
        (await actCompleteNoSuchUpload.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        var actAbortNoSuchUpload = async () => await backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("test-bucket", "ghost.txt", "fake-up");
        (await actAbortNoSuchUpload.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        // 5. Invalid range on GetObjectAsync
        using var putObj = new MemoryStream(new byte[] { 1, 2, 3, 4, 5 });
        await backend.PutObjectService!.PutObjectAsync("test-bucket", "data.txt", putObj, 5, "text/plain");

        var actInvalidRange1 = async () => await backend.GetObjectService!.GetObjectAsync("test-bucket", "data.txt", rangeStart: 10, rangeEnd: 5);
        (await actInvalidRange1.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRange);

        var actInvalidRange2 = async () => await backend.GetObjectService!.GetObjectAsync("test-bucket", "data.txt", rangeStart: 20, rangeEnd: 30);
        (await actInvalidRange2.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRange);

        // 6. Multipart completion and invalid range on UploadPartCopy
        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("test-bucket", "multi.txt");

        var actCopyInvalidRange = async () => await backend.UploadPartCopyService!.UploadPartCopyAsync("test-bucket", "data.txt", "test-bucket", "multi.txt", init.UploadId, 1, rangeStart: 10, rangeEnd: 2);
        (await actCopyInvalidRange.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRange);

        var completeAct = async () => await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "test-bucket", "multi.txt", init.UploadId, new CompleteMultipartUpload());
        (await completeAct.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidPart);
    }

    #endregion

    #region Relocated-CoverageCompletion-InMemory-Tests

    [TestMethod]
    public async Task InMemoryStorageBackend_EdgeBranches()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("edge-bucket", null);

        // GetBucketVersioningAsync on bucket with no versioning
        var vConf = await backend.GetBucketVersioningService!.GetBucketVersioningAsync("edge-bucket");
        vConf.Status.Should().Be(VersioningStatusEnum.Suspended);

        // GetBucketLoggingAsync on bucket with no logging
        var logConf = await backend.GetBucketLoggingService!.GetBucketLoggingAsync("edge-bucket");
        logConf.Enabled.Should().NotBeNull();

        // CopyObjectAsync NoSuchKey
        var actCopy = () => backend.CopyObjectService!.CopyObjectAsync("edge-bucket", "nonexistent", "edge-bucket", "dest");
        await actCopy.Should().ThrowAsync<S3Exception>().Where(e => e.Error != null && e.Error.Code == ErrorCode.NoSuchKey);

        // ListPartsAsync NoSuchUpload
        var actListParts = () => backend.ListPartsService!.ListPartsAsync("edge-bucket", "key", "nonexistent-upload");
        await actListParts.Should().ThrowAsync<S3Exception>().Where(e => e.Error != null && e.Error.Code == ErrorCode.NoSuchUpload);

        // UploadPartCopyAsync NoSuchKey
        var actUploadCopy1 = () => backend.UploadPartCopyService!.UploadPartCopyAsync("edge-bucket", "nonexistent", "edge-bucket", "key", "upload-id", 1);
        await actUploadCopy1.Should().ThrowAsync<S3Exception>().Where(e => e.Error != null && e.Error.Code == ErrorCode.NoSuchKey);

        // UploadPartCopyAsync NoSuchUpload
        await backend.PutObjectService!.PutObjectAsync("edge-bucket", "sourceKey", new MemoryStream(new byte[] { 1, 2, 3 }), 3, "text/plain");
        var actUploadCopy2 = () => backend.UploadPartCopyService!.UploadPartCopyAsync("edge-bucket", "sourceKey", "edge-bucket", "key", "nonexistent-upload", 1);
        await actUploadCopy2.Should().ThrowAsync<S3Exception>().Where(e => e.Error != null && e.Error.Code == ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task InMemoryStorageBackend_CompleteMultipartUploadAsync_ExceedsIntMaxValue_ThrowsEntityTooLarge()
    {
        var backend = new InMemoryStorageBackend();
        backend.DefaultOwner = new Owner("custom-owner", "custom");
        backend.DefaultOwner.ID.Should().Be("custom-owner");

        await backend.CreateBucketService!.CreateBucketAsync("mp-huge-bucket", null);
        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mp-huge-bucket", "huge.bin");

        // Reusing the same 1MB byte array across 2100 parts so totalSizeLong exceeds int.MaxValue without allocating 2GB
        byte[] sharedBuffer = new byte[1024 * 1024]; // 1MB
        var upload = backend.Uploads[init.UploadId];
        for (int i = 1; i <= 2100; i++)
        {
            upload.Parts[i] = new StoredPart
            {
                PartNumber = i,
                Data = sharedBuffer,
                ETag = $"\"etag-{i}\"",
                LastModified = DateTime.UtcNow
            };
        }
        upload.StoredBytes = sharedBuffer.LongLength * 2100;

        var hugeCompletion = new CompleteMultipartUpload
        {
            Parts = Enumerable.Range(1, 2100)
                .Select(number => new Part
                {
                    PartNumber = number,
                    ETag = $"\"etag-{number}\""
                })
                .ToList()
        };
        var act = () => backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "mp-huge-bucket", "huge.bin", init.UploadId, hugeCompletion);
        await act.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.EntityTooLarge);
    }

    [TestMethod]
    public async Task InMemoryStorageBackend_UploadPartCopyAsync_MaxObjectSize_Enforcement()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("copy-src", null);
        await backend.CreateBucketService!.CreateBucketAsync("copy-dest", null);

        byte[] srcData = new byte[20];
        await backend.PutObjectService!.PutObjectAsync("copy-src", "data.bin", new MemoryStream(srcData), srcData.Length, "application/octet-stream");

        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("copy-dest", "part.bin");

        backend.MaxObjectSize = 10;

        // Part copy within MaxObjectSize (5 bytes <= 10)
        var copyPartOk = await backend.UploadPartCopyService!.UploadPartCopyAsync("copy-src", "data.bin", "copy-dest", "part.bin", init.UploadId, 1, rangeStart: 0, rangeEnd: 4);
        copyPartOk.ETag.Should().NotBeNullOrEmpty();

        // Part copy exceeding MaxObjectSize (15 bytes > 10)
        var actTooLarge = () => backend.UploadPartCopyService!.UploadPartCopyAsync("copy-src", "data.bin", "copy-dest", "part.bin", init.UploadId, 2, rangeStart: 0, rangeEnd: 14);
        await actTooLarge.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.EntityTooLarge);

        // Without MaxObjectSize, larger copy succeeds
        backend.MaxObjectSize = null;
        var copyPartNoLimit = await backend.UploadPartCopyService!.UploadPartCopyAsync("copy-src", "data.bin", "copy-dest", "part.bin", init.UploadId, 2, rangeStart: 0, rangeEnd: 14);
        copyPartNoLimit.ETag.Should().NotBeNullOrEmpty();
    }

    [TestMethod]
    public async Task InMemoryStorageBackend_PopulateMetadataHeaders_And_NullMetadata_Handling()
    {
        // 1. Direct unit test of PopulateMetadataHeaders with null metadata
        var payload1 = new S3ObjectPayload();
        S3MetadataHelper.PopulateMetadataHeaders(payload1, null);
        payload1.Headers.Should().BeEmpty();

        // 2. Direct unit test of PopulateMetadataHeaders with prefixed and non-prefixed keys
        var payload2 = new S3ObjectPayload();
        var metadata = new Dictionary<string, string>
        {
            ["x-amz-meta-custom"] = "value1",
            ["other"] = "value2"
        };
        S3MetadataHelper.PopulateMetadataHeaders(payload2, metadata);
        payload2.Headers["x-amz-meta-custom"].Should().Be("value1");
        payload2.Headers["x-amz-meta-other"].Should().Be("value2");

        // 3. End-to-end integration via backend: object without metadata
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("meta-bucket", null);
        await backend.PutObjectService!.PutObjectAsync("meta-bucket", "no-meta.txt", new MemoryStream(new byte[] { 1, 2, 3 }), 3, "text/plain");

        using (var getNoMeta = await backend.GetObjectService!.GetObjectAsync("meta-bucket", "no-meta.txt"))
        {
            getNoMeta.Headers.Should().BeEmpty();
        }

        var metaNoMeta = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("meta-bucket", "no-meta.txt");
        metaNoMeta.Should().NotBeNull();
        metaNoMeta!.Metadata.Should().BeEmpty();

        // 4. End-to-end integration: object with metadata
        await backend.PutObjectService!.PutObjectAsync("meta-bucket", "with-meta.txt", new MemoryStream(new byte[] { 4, 5, 6 }), 3, "text/plain", metadata);
        using (var getWithMeta = await backend.GetObjectService!.GetObjectAsync("meta-bucket", "with-meta.txt"))
        {
            getWithMeta.Headers["x-amz-meta-custom"].Should().Be("value1");
            getWithMeta.Headers["x-amz-meta-other"].Should().Be("value2");
        }

        var metaWithMeta = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("meta-bucket", "with-meta.txt");
        metaWithMeta.Should().NotBeNull();
        metaWithMeta!.Metadata["x-amz-meta-custom"].Should().Be("value1");
        metaWithMeta!.Metadata["other"].Should().Be("value2");

        // 5. CopyObjectAsync for both null and non-null metadata
        await backend.CopyObjectService!.CopyObjectAsync("meta-bucket", "no-meta.txt", "meta-bucket", "no-meta-copy.txt");
        var copyNoMeta = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("meta-bucket", "no-meta-copy.txt");
        copyNoMeta!.Metadata.Should().BeEmpty();

        await backend.CopyObjectService!.CopyObjectAsync("meta-bucket", "with-meta.txt", "meta-bucket", "with-meta-copy.txt");
        var copyWithMeta = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("meta-bucket", "with-meta-copy.txt");
        copyWithMeta!.Metadata["x-amz-meta-custom"].Should().Be("value1");
    }

    [TestMethod]
    public async Task CoverageEdges_RollbackMultipartAndDeleteVersioning()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("edge-bucket", null);
        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("edge-bucket", "edge-key");

        await backend.UploadPartService!.UploadPartAsync("edge-bucket", "edge-key", init.UploadId, 1,
            new MemoryStream(new byte[10]), 10);
        Func<Task> mismatch = () => backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "edge-bucket", "edge-key", init.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = "\"wrong\"" } }
            });
        (await mismatch.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidPart);

        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("edge-bucket",
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.PutObjectService!.PutObjectAsync("edge-bucket", "a.txt",
            new MemoryStream(new byte[] { 1, 2 }), 2, "text/plain");
        await backend.DeleteObjectService!.DeleteObjectAsync("edge-bucket", "a.txt");
        var versions = await backend.ListObjectVersionsService!.ListObjectVersionsAsync("edge-bucket");
        versions.DeleteMarkers.Should().NotBeEmpty();
        var marker = versions.DeleteMarkers.Single();
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("edge-bucket", "a.txt", marker.VersionId)).Should().BeNull();

        await backend.PutObjectService!.PutObjectAsync("edge-bucket", "copy.txt",
            new MemoryStream(new byte[] { 3, 4 }), 2, null);
        await backend.CopyObjectService!.CopyObjectAsync("edge-bucket", "copy.txt", "edge-bucket", "copy2.txt");
        await backend.DeleteObjectService!.DeleteObjectAsync("edge-bucket", "copy.txt", "missing");
        await backend.DeleteObjectService!.DeleteObjectAsync("edge-bucket", "missing.txt");

        var deleteResult = await backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("edge-bucket",
            new DeleteMultiple
            {
                Objects = new List<SharpS3.Models.Object>
                {
                    new() { Key = "copy2.txt", VersionId = "missing" },
                    new() { Key = "missing.txt" },
                    new() { Key = "" }
                }
            });
        deleteResult.DeletedObjects.Should().NotBeEmpty();
    }

    [TestMethod]
    public async Task CoverageEdges_ReadValidationAndListBranches()
    {
        var backend = new InMemoryStorageBackend { MaxObjectSize = 5 };
        await backend.CreateBucketService!.CreateBucketAsync("limits", null);

        Func<Task> negative = () => backend.PutObjectService!.PutObjectAsync(
            "limits", "negative", new MemoryStream(new byte[1]), -1, null);
        (await negative.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidRequest);

        Func<Task> tooLarge = () => backend.PutObjectService!.PutObjectAsync(
            "limits", "large", new MemoryStream(new byte[6]), 6, null);
        (await tooLarge.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.EntityTooLarge);

        Func<Task> badKey = () => backend.PutObjectService!.PutObjectAsync(
            "limits", "///", new MemoryStream(), 0, null);
        (await badKey.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidRequest);

        await backend.PutObjectService!.PutObjectAsync("limits", "folder/a.txt",
            new MemoryStream(new byte[] { 1 }), 1, null);
        await backend.PutObjectService!.PutObjectAsync("limits", "folder/b.txt",
            new MemoryStream(new byte[] { 2 }), 1, null);

        var request = new S3Request("GET", "/", new Dictionary<string, string>
        {
            ["delimiter"] = "/",
            ["list-type"] = "2"
        }, null!, Stream.Null);
        var result = await backend.ListObjectsService!.ListObjectsAsync("limits", request);
        result.CommonPrefixes.Should().Contain(p => p.Prefix == "folder/");
    }

    [TestMethod]
    public async Task CoverageEdges_VersionDeleteMultipleCopyAndMultipartAbort()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("coverage-src", null);
        await backend.CreateBucketService!.CreateBucketAsync("coverage-dst", null);

        await backend.DeleteObjectService!.DeleteObjectAsync("coverage-src", "missing");
        await backend.DeleteObjectService!.DeleteObjectAsync("coverage-src", "missing", "some-version");

        await backend.PutObjectService!.PutObjectAsync("coverage-src", "version.txt",
            new MemoryStream(new byte[] { 1 }), 1, null);
        var md = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("coverage-src", "version.txt");
        md.Should().NotBeNull();
        md!.ETag.Should().NotBeNull();

        await backend.DeleteObjectService!.DeleteObjectAsync("coverage-src", "version.txt", "missing");
        await backend.DeleteObjectService!.DeleteObjectAsync("coverage-src", "version.txt", "null");
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("coverage-src", "version.txt")).Should().BeNull();

        await backend.PutObjectService!.PutObjectAsync("coverage-dst", "delete.txt",
            new MemoryStream(new byte[] { 2 }), 1, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("coverage-dst",
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.PutObjectService!.PutObjectAsync("coverage-dst", "delete.txt",
            new MemoryStream(new byte[] { 3, 4 }), 2, null);

        var deleted = await backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("coverage-dst",
            new DeleteMultiple
            {
                Objects = new List<SharpS3.Models.Object>
                {
                    new() { Key = "delete.txt" },
                    new() { Key = "delete.txt", VersionId = "missing" },
                    new() { Key = "missing.txt" },
                    new() { Key = "" }
                }
            });
        deleted.DeletedObjects.Should().HaveCount(3);

        await backend.PutObjectService!.PutObjectAsync("coverage-src", "copy.txt",
            new MemoryStream(new byte[] { 5, 6 }), 2, null);
        await backend.CopyObjectWithMetadataService!.CopyObjectAsync("coverage-src", "copy.txt", "coverage-dst", "copy.txt",
            new Dictionary<string, string> { ["copied"] = "yes" });
        var copied = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("coverage-dst", "copy.txt");
        copied!.Metadata["copied"].Should().Be("yes");

        await backend.CopyObjectService!.CopyObjectAsync("coverage-src", "copy.txt", "coverage-dst", "copy2.txt");
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("coverage-dst",
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.CopyObjectService!.CopyObjectAsync("coverage-src", "copy.txt", "coverage-dst", "copy2.txt");

        Func<Task> missingSource = () => backend.CopyObjectService!.CopyObjectAsync(
            "coverage-src", "missing.txt", "coverage-dst", "dest.txt");
        (await missingSource.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchKey);

        Func<Task> sse = () => backend.CopyObjectService!.CopyObjectAsync(
            "coverage-src", "copy.txt", "coverage-dst", "encrypted.txt",
            serverSideEncryption: "AES256");
        (await sse.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NotImplemented);

        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("coverage-src", "abort.txt");
        await backend.UploadPartService!.UploadPartAsync("coverage-src", "abort.txt", init.UploadId, 1,
            new MemoryStream(new byte[] { 1 }), 1);
        await backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("coverage-src", "abort.txt", init.UploadId);

        Func<Task> abortMismatch = () => backend.AbortMultipartUploadService!.AbortMultipartUploadAsync(
            "coverage-src", "wrong", init.UploadId);
        (await abortMismatch.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchUpload);

        Func<Task> listMismatch = () => backend.ListPartsService!.ListPartsAsync(
            "coverage-src", "wrong", init.UploadId);
        (await listMismatch.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task CoverageEdges_MultipartPartCopySizeAndETagRules()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("multipart-src", null);
        await backend.CreateBucketService!.CreateBucketAsync("multipart-dst", null);
        await backend.PutObjectService!.PutObjectAsync("multipart-src", "source.txt",
            new MemoryStream(new byte[] { 1, 2, 3 }), 3, null);

        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("multipart-dst", "target.txt");
        var copy = await backend.UploadPartCopyService!.UploadPartCopyAsync(
            "multipart-src", "source.txt", "multipart-dst", "target.txt",
            init.UploadId, 1, rangeStart: 0, rangeEnd: 1);
        copy.ETag.Should().NotBeNull();

        var copyResult = await backend.ListPartsService!.ListPartsAsync(
            "multipart-dst", "target.txt", init.UploadId);
        copyResult.Parts.Should().ContainSingle();

        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "multipart-dst", "target.txt", init.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = copy.ETag } }
            });

        var emptyInit = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("multipart-dst", "empty.txt");
        await backend.PutObjectService!.PutObjectAsync("multipart-src", "empty",
            new MemoryStream(Array.Empty<byte>()), 0, null);
        await backend.UploadPartCopyService!.UploadPartCopyAsync(
            "multipart-src", "empty", "multipart-dst", "empty.txt",
            emptyInit.UploadId, 1);

        Func<Task> invalidEmptyRange = () => backend.UploadPartCopyService!.UploadPartCopyAsync(
            "multipart-src", "empty", "multipart-dst", "empty.txt",
            emptyInit.UploadId, 2, rangeStart: 1, rangeEnd: 1);
        (await invalidEmptyRange.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidRange);

        Func<Task> missingCopyUpload = () => backend.UploadPartCopyService!.UploadPartCopyAsync(
            "multipart-src", "source.txt", "multipart-dst", "target.txt",
            "missing", 1);
        (await missingCopyUpload.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchUpload);

        backend.ValidatePartETags = false;
        var disabledInit = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("multipart-dst", "disabled.txt");
        await backend.UploadPartService!.UploadPartAsync("multipart-dst", "disabled.txt", disabledInit.UploadId, 1,
            new MemoryStream(new byte[] { 7 }), 1);
        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "multipart-dst", "disabled.txt", disabledInit.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = null } }
            });
    }

    [TestMethod]
    public async Task CoverageEdges_VersionDeleteAndMultipartCompletionBranches()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("branches", null);

        await backend.PutObjectService!.PutObjectAsync("branches", "delete.txt",
            new MemoryStream(new byte[] { 1, 2 }), 2, null);
        var version = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("branches", "delete.txt");
        await backend.DeleteObjectService!.DeleteObjectAsync("branches", "delete.txt", version!.ETag);
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("branches", "delete.txt")).Should().NotBeNull();

        await backend.DeleteObjectService!.DeleteObjectAsync("branches", "delete.txt", "missing-version");
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("branches", "delete.txt")).Should().NotBeNull();

        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("branches",
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.PutObjectService!.PutObjectAsync("branches", "delete.txt",
            new MemoryStream(new byte[] { 3 }), 1, null);

        var multiple = new DeleteMultiple
        {
            Objects = new List<SharpS3.Models.Object>
            {
                new() { Key = "delete.txt", VersionId = "null" },
                new() { Key = "delete.txt" },
                new() { Key = "missing.txt" }
            }
        };
        var deleted = await backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("branches", multiple);
        deleted.DeletedObjects.Should().HaveCount(3);

        await backend.PutObjectService!.PutObjectAsync("branches", "multipart.txt",
            new MemoryStream(new byte[] { 1 }), 1, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("branches",
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("branches", "multipart.txt");
        await backend.UploadPartService!.UploadPartAsync("branches", "multipart.txt", init.UploadId, 1,
            new MemoryStream(new byte[] { 4, 5 }), 2);
        backend.ValidatePartETags = false;
        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "branches", "multipart.txt", init.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = null } }
            });
        var latest = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("branches", "multipart.txt");
        latest.Should().NotBeNull();

        Func<Task> missingUpload = () => backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "branches", "multipart.txt", "missing-upload",
            new CompleteMultipartUpload());
        (await missingUpload.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task CoverageEdges_DeleteMarkersMissingVersionsAndCopyFailures()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("marker-src", null);
        await backend.CreateBucketService!.CreateBucketAsync("marker-dst", null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("marker-src",
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.PutObjectService!.PutObjectAsync("marker-src", "source.txt",
            new MemoryStream(new byte[] { 1, 2, 3 }), 3, null);
        await backend.DeleteObjectService!.DeleteObjectAsync("marker-src", "source.txt");

        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("marker-src", "source.txt", "null")).Should().BeNull();
        Func<Task> copyMissing = () => backend.CopyObjectService!.CopyObjectAsync(
            "marker-src", "missing.txt", "marker-dst", "copy.txt");
        (await copyMissing.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchKey);

        Func<Task> copyMissingVersion = () => backend.CopyObjectService!.CopyObjectAsync(
            "marker-src", "source.txt", "marker-dst", "missing.txt",
            sourceVersionId: "missing");
        (await copyMissingVersion.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchKey);
    }

    [TestMethod]
    public async Task CoverageEdges_PartETagsAndNonFinalSizeRules()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("rule-bucket", null);

        var exact = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("rule-bucket", "exact.bin");
        await backend.UploadPartService!.UploadPartAsync("rule-bucket", "exact.bin", exact.UploadId, 1,
            new MemoryStream(new byte[] { 1 }), 1);
        var etag = (await backend.ListPartsService!.ListPartsAsync("rule-bucket", "exact.bin", exact.UploadId)).Parts.Single().ETag;

        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "rule-bucket", "exact.bin", exact.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = etag.Trim('"') } }
            });

        backend.ValidatePartETags = true;
        var missing = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("rule-bucket", "missing-etag.bin");
        await backend.UploadPartService!.UploadPartAsync("rule-bucket", "missing-etag.bin", missing.UploadId, 1,
            new MemoryStream(new byte[] { 2 }), 1);
        Func<Task> missingAct = () => backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "rule-bucket", "missing-etag.bin", missing.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = null } }
            });
        (await missingAct.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidPart);

        var size = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("rule-bucket", "size.bin");
        await backend.UploadPartService!.UploadPartAsync("rule-bucket", "size.bin", size.UploadId, 1,
            new MemoryStream(new byte[1024]), 1024);
        await backend.UploadPartService!.UploadPartAsync("rule-bucket", "size.bin", size.UploadId, 2,
            new MemoryStream(new byte[] { 3 }), 1);
        backend.ValidatePartETags = false;
        Func<Task> sizeAct = () => backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "rule-bucket", "size.bin", size.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part>
                {
                    new() { PartNumber = 1, ETag = null },
                    new() { PartNumber = 2, ETag = null }
                }
            });
        (await sizeAct.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.EntityTooSmall);
    }

    [TestMethod]
    public async Task CoverageEdges_VersionHeadersAndDeleteSpecificLastVersion()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("version-bucket", null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("version-bucket",
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });

        await backend.PutObjectService!.PutObjectAsync("version-bucket", "versioned.txt",
            new MemoryStream(new byte[] { 1, 2 }), 2, "text/plain");
        var versions = await backend.ListObjectVersionsService!.ListObjectVersionsAsync("version-bucket");
        string versionId = versions.Versions.Single().VersionId;

        var metadata = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("version-bucket", "versioned.txt", versionId);
        metadata.Should().NotBeNull();

        using var payload = await backend.GetObjectService!.GetObjectAsync("version-bucket", "versioned.txt", versionId: versionId);
        payload.Headers["x-amz-version-id"].Should().Be(versionId);

        var deleted = await backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("version-bucket",
            new DeleteMultiple
            {
                Objects = new List<SharpS3.Models.Object>
                {
                    new() { Key = "versioned.txt", VersionId = versionId }
                }
            });
        deleted.DeletedObjects.Should().ContainSingle();
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("version-bucket", "versioned.txt")).Should().BeNull();

    }

    [TestMethod]
    public async Task CoverageEdges_CopyDestVersionAndNullMetadataBranches()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("copy-source", null);
        await backend.CreateBucketService!.CreateBucketAsync("copy-dest", null);

        await backend.PutObjectService!.PutObjectAsync("copy-source", "source.txt",
            new MemoryStream(new byte[] { 1, 2, 3 }), 3, null);
        await backend.PutObjectService!.PutObjectAsync("copy-dest", "target.txt",
            new MemoryStream(new byte[] { 9 }), 1, null);
        await backend.PutObjectService!.PutObjectAsync("copy-dest", "target.txt",
            new MemoryStream(new byte[] { 8 }), 1, null);

        await backend.CopyObjectService!.CopyObjectAsync("copy-source", "source.txt", "copy-dest", "target.txt");
        await backend.CopyObjectWithMetadataService!.CopyObjectAsync("copy-source", "source.txt", "copy-dest", "copy.txt",
            new Dictionary<string, string> { ["custom"] = "value" });

        var copy = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("copy-dest", "copy.txt");
        copy.Should().NotBeNull();
        copy!.Metadata["custom"].Should().Be("value");

        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("copy-dest",
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.CopyObjectService!.CopyObjectAsync("copy-source", "source.txt", "copy-dest", "copy.txt");
        var versions = await backend.ListObjectVersionsService!.ListObjectVersionsAsync("copy-dest");
        versions.Versions.Count(v => v.Key == "copy.txt").Should().BeGreaterThanOrEqualTo(2);
    }

    [TestMethod]
    public async Task CoverageEdges_MissingObjectAndDeleteMarkerBranches()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("missing-bucket", null);

        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("missing-bucket", "missing.txt")).Should().BeNull();
        Func<Task> getMissing = () => backend.GetObjectService!.GetObjectAsync("missing-bucket", "missing.txt");
        (await getMissing.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchKey);

        await backend.PutObjectService!.PutObjectAsync("missing-bucket", "marker.txt",
            new MemoryStream(new byte[] { 1 }), 1, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("missing-bucket",
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.DeleteObjectService!.DeleteObjectAsync("missing-bucket", "marker.txt");

        var markerVersions = await backend.ListObjectVersionsService!.ListObjectVersionsAsync("missing-bucket");
        string markerId = markerVersions.DeleteMarkers.Single().VersionId;
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("missing-bucket", "marker.txt", markerId)).Should().BeNull();
        Func<Task> getMarker = () => backend.GetObjectService!.GetObjectAsync("missing-bucket", "marker.txt", versionId: markerId);
        (await getMarker.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchKey);
    }

    [TestMethod]
    public async Task CoverageEdges_MultipartVersionPruningAndListingBranches()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("branch-bucket", null);

        await backend.PutObjectService!.PutObjectAsync("branch-bucket", "existing.txt",
            new MemoryStream(new byte[] { 9 }), 1, null);
        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("branch-bucket", "existing.txt");
        await backend.UploadPartService!.UploadPartAsync("branch-bucket", "existing.txt", init.UploadId, 1,
            new MemoryStream(new byte[] { 1 }), 1);
        backend.ValidatePartETags = false;
        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "branch-bucket", "existing.txt", init.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1, ETag = null } }
            });

        await backend.PutObjectService!.PutObjectAsync("branch-bucket", "large-part.txt",
            new MemoryStream(new byte[] { 7 }), 1, null);
        var sizeInit = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("branch-bucket", "large-part.txt");
        await backend.UploadPartService!.UploadPartAsync("branch-bucket", "large-part.txt", sizeInit.UploadId, 1,
            new MemoryStream(new byte[MultipartUploadRules.MinimumNonFinalPartSize]), MultipartUploadRules.MinimumNonFinalPartSize);
        await backend.UploadPartService!.UploadPartAsync("branch-bucket", "large-part.txt", sizeInit.UploadId, 2,
            new MemoryStream(new byte[] { 8 }), 1);
        backend.ValidatePartETags = false;
        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "branch-bucket", "large-part.txt", sizeInit.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part>
                {
                    new() { PartNumber = 1, ETag = null },
                    new() { PartNumber = 2, ETag = null }
                }
            });

        await backend.PutObjectService!.PutObjectAsync("branch-bucket", "a.txt",
            new MemoryStream(new byte[] { 1 }), 1, null);
        await backend.PutObjectService!.PutObjectAsync("branch-bucket", "b.txt",
            new MemoryStream(new byte[] { 2 }), 1, null);

        var first = await backend.ListObjectsService!.ListObjectsAsync("branch-bucket",
            new S3Request("GET", "/", new Dictionary<string, string>
            {
                ["max-keys"] = "1"
            }, null!, Stream.Null));
        first.Should().NotBeNull();

        var truncated = await backend.ListObjectsService!.ListObjectsAsync("branch-bucket",
            new S3Request("GET", "/", new Dictionary<string, string>
            {
                ["delimiter"] = "/",
                ["prefix"] = ""
            }, null!, Stream.Null));
        truncated.Should().NotBeNull();
    }

    [TestMethod]
    public async Task CoverageEdges_EmptySourceAndRangeUploadPartCopy()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("empty-src", null);
        await backend.CreateBucketService!.CreateBucketAsync("empty-dst", null);
        await backend.PutObjectService!.PutObjectAsync("empty-src", "empty",
            new MemoryStream(Array.Empty<byte>()), 0, null);
        var init = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("empty-dst", "empty-copy");

        await backend.UploadPartCopyService!.UploadPartCopyAsync(
            "empty-src", "empty", "empty-dst", "empty-copy",
            init.UploadId, 1);

        Func<Task> badRange = () => backend.UploadPartCopyService!.UploadPartCopyAsync(
            "empty-src", "empty", "empty-dst", "empty-copy",
            init.UploadId, 2, rangeStart: 1, rangeEnd: null);
        (await badRange.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidRange);
    }

    [TestMethod]
    public async Task CoverageEdges_MultipartRulesAndPartCopyRanges()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("rules-extra", null);

        var exactInit = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("rules-extra", "exact.bin");
        await backend.UploadPartService!.UploadPartAsync("rules-extra", "exact.bin", exactInit.UploadId, 1,
            new MemoryStream(new byte[MultipartUploadRules.MinimumNonFinalPartSize]),
            MultipartUploadRules.MinimumNonFinalPartSize);
        await backend.UploadPartService!.UploadPartAsync("rules-extra", "exact.bin", exactInit.UploadId, 2,
            new MemoryStream(new byte[] { 1 }), 1);
        backend.ValidatePartETags = false;
        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "rules-extra", "exact.bin", exactInit.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part>
                {
                    new() { PartNumber = 1 },
                    new() { PartNumber = 2 }
                }
            });

        var singleInit = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("rules-extra", "single.bin");
        await backend.UploadPartService!.UploadPartAsync("rules-extra", "single.bin", singleInit.UploadId, 1,
            new MemoryStream(new byte[] { 1 }), 1);
        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
            "rules-extra", "single.bin", singleInit.UploadId,
            new CompleteMultipartUpload
            {
                Parts = new List<Part> { new() { PartNumber = 1 } }
            });

        await backend.PutObjectService!.PutObjectAsync("rules-extra", "source.txt",
            new MemoryStream(new byte[] { 1, 2, 3, 4, 5 }), 5, null);
        var copyInit = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("rules-extra", "copy.txt");

        await backend.UploadPartCopyService!.UploadPartCopyAsync(
            "rules-extra", "source.txt", "rules-extra", "copy.txt",
            copyInit.UploadId, 1, rangeStart: 2, rangeEnd: 50);

        Func<Task> reversed = () => backend.UploadPartCopyService!.UploadPartCopyAsync(
            "rules-extra", "source.txt", "rules-extra", "copy.txt",
            copyInit.UploadId, 2, rangeStart: 4, rangeEnd: 2);
        (await reversed.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidRange);

        Func<Task> pastEnd = () => backend.UploadPartCopyService!.UploadPartCopyAsync(
            "rules-extra", "source.txt", "rules-extra", "copy.txt",
            copyInit.UploadId, 3, rangeStart: 10, rangeEnd: 20);
        (await pastEnd.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.InvalidRange);
    }

    [TestMethod]
    public async Task CoverageEdges_ListTruncationV1AndV2()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("listing-extra", null);
        await backend.PutObjectService!.PutObjectAsync("listing-extra", "a.txt",
            new MemoryStream(new byte[] { 1 }), 1, null);
        await backend.PutObjectService!.PutObjectAsync("listing-extra", "b.txt",
            new MemoryStream(new byte[] { 2 }), 1, null);
        await backend.PutObjectService!.PutObjectAsync("listing-extra", "folder/c.txt",
            new MemoryStream(new byte[] { 3 }), 1, null);

        var v1 = await backend.ListObjectsService!.ListObjectsAsync("listing-extra",
            new S3Request("GET", "/", new Dictionary<string, string>
            {
                ["max-keys"] = "1"
            }, null!, Stream.Null));
        v1.IsTruncated.Should().BeTrue();
        v1.NextMarker.Should().NotBeNullOrEmpty();

        var v2 = await backend.ListObjectsService!.ListObjectsAsync("listing-extra",
            new S3Request("GET", "/", new Dictionary<string, string>
            {
                ["list-type"] = "2",
                ["max-keys"] = "1"
            }, null!, Stream.Null));
        v2.IsTruncated.Should().BeTrue();
        v2.NextContinuationToken.Should().NotBeNullOrEmpty();
        v2.KeyCount.Should().Be(1);

        var prefix = await backend.ListObjectsService!.ListObjectsAsync("listing-extra",
            new S3Request("GET", "/", new Dictionary<string, string>
            {
                ["prefix"] = "folder/",
                ["delimiter"] = "/"
            }, null!, Stream.Null));
        prefix.Contents.Should().ContainSingle();
    }

    [TestMethod]
    public async Task CoverageEdges_MetadataDeleteMarkerAndMissingObject()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("metadata-extra", null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("metadata-extra",
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });

        await backend.PutObjectService!.PutObjectAsync("metadata-extra", "object.txt",
            new MemoryStream(new byte[] { 1, 2, 3 }), 3, "text/plain",
            new Dictionary<string, string> { ["custom"] = "value" });
        var current = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("metadata-extra", "object.txt");
        current.Should().NotBeNull();
        current!.Metadata["custom"].Should().Be("value");

        await backend.DeleteObjectService!.DeleteObjectAsync("metadata-extra", "object.txt");
        var versions = await backend.ListObjectVersionsService!.ListObjectVersionsAsync("metadata-extra");
        string markerId = versions.DeleteMarkers.Single().VersionId;

        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("metadata-extra", "object.txt", markerId)).Should().BeNull();
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("metadata-extra", "missing.txt")).Should().BeNull();
        Func<Task> getMarker = () => backend.GetObjectService!.GetObjectAsync("metadata-extra", "object.txt", versionId: markerId);
        (await getMarker.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchKey);

        Func<Task> getMissing = () => backend.GetObjectService!.GetObjectAsync("metadata-extra", "missing.txt");
        (await getMissing.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.NoSuchKey);

        await backend.DeleteObjectService!.DeleteObjectAsync("metadata-extra", "object.txt", "missing-version");
        await backend.DeleteObjectService!.DeleteObjectAsync("metadata-extra", "missing.txt");
    }

    private class NonSeekableStream : Stream
    {
        private readonly Stream _Inner;
        public NonSeekableStream(Stream inner) => _Inner = inner;
        public override bool CanRead => _Inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _Inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => _Inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            _Inner.ReadAsync(buffer, offset, count, cancellationToken);
    }

    #endregion
}
