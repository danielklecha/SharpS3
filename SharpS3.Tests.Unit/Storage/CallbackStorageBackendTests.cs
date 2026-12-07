namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Dispatch;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.CallbackStorage;
using SharpS3.Storage.MemoryStorage;

[TestClass]
public class CallbackStorageBackendTests
{
    [TestMethod]
    public void Capabilities_ReturnsConfiguredValue()
    {
        var backend = new CallbackStorageBackend
        {
            Capabilities = S3StorageCapabilities.Versioning
        };

        backend.Capabilities.Should().Be(S3StorageCapabilities.Versioning);
    }

    [TestMethod]
    public async Task CapturedServices_UseSharedCallbackStateWithoutUsingTheBackendAsAService()
    {
        var backend = new CallbackStorageBackend
        {
            CreateBucket = (_, _, _) => Task.CompletedTask,
            GetBucketTags = (_, _) => Task.FromResult(new Tagging()),
            PutObject = (_, _, _, _, _, _, _, _, _, _, _, _) => Task.FromResult("etag"),
            GetObjectTags = (_, _, _, _) => Task.FromResult(new Tagging()),
            GetLegalHold = (_, _, _) => Task.FromResult(new LegalHold()),
            CreateMultipartUpload = (_, _, _) => Task.FromResult(new InitiateMultipartUploadResult()),
            RestoreObject = (_, _, _, _) => Task.FromResult(new RestoreObjectResult())
        };
        var create = backend.CreateBucketService!;
        var capabilities = backend.StorageCapabilities!;
        object[] services =
        {
            create, backend.GetBucketTagsService!, backend.PutObjectService!,
            backend.GetObjectTagsService!, backend.GetLegalHoldService!,
            backend.CreateMultipartUploadService!, backend.ObjectRestore!, capabilities
        };
        foreach (var service in services)
            service.Should().NotBeSameAs(backend);
        services.Should().OnlyHaveUniqueItems();
        backend.CreateBucketService.Should().BeSameAs(create);
        backend.DeleteBucketService.Should().BeNull();

        string? calledWith = null;
        backend.CreateBucket = (bucket, _, _) => { calledWith = bucket; return Task.CompletedTask; };
        await create.CreateBucketAsync("updated", null);
        calledWith.Should().Be("updated");
        backend.Capabilities = S3StorageCapabilities.Versioning;
        capabilities.Capabilities.Should().Be(S3StorageCapabilities.Versioning);

        backend.CreateBucket = null;
        backend.CreateBucketService.Should().BeNull();
        var removed = () => create.CreateBucketAsync("removed", null);
        (await removed.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public async Task OperationServices_AreIndividuallyDiscoverableAndDispatched()
    {
        int created = 0;
        var backend = new CallbackStorageBackend
        {
            CreateBucket = (_, _, _) => { created++; return Task.CompletedTask; }
        };
        backend.CreateBucketService.Should().NotBeNull();
        backend.DeleteBucketService.Should().BeNull();
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());

        using var createdResponse = await dispatcher.DispatchAsync(new S3Request(
            "PUT", "/bucket", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null));
        createdResponse.StatusCode.Should().Be(200);
        created.Should().Be(1);

        var delete = () => dispatcher.DispatchAsync(new S3Request(
            "DELETE", "/bucket", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null));
        (await delete.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public async Task IndependentOperationService_IsUsedWithoutImplementingItOnTheBackend()
    {
        var service = new CreateBucketService();
        IS3StorageBackend backend = new CreateOnlyBackend(service);
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());

        using var response = await dispatcher.DispatchAsync(new S3Request(
            "PUT", "/bucket", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null));
        response.StatusCode.Should().Be(200);
        service.Bucket.Should().Be("bucket");
        backend.DeleteBucketService.Should().BeNull();
    }

    [TestMethod]
    public async Task CopyServices_DistinguishPlainAndMetadataReplacement()
    {
        int copied = 0;
        var backend = new CallbackStorageBackend
        {
            CopyObject = (_, _, _, _, _, _, _, _, _, _, _) =>
            {
                copied++;
                return Task.FromResult(new CopyObjectResult("\"etag\"", DateTime.UtcNow));
            }
        };
        backend.CopyObjectService.Should().NotBeNull();
        backend.CopyObjectWithMetadataService.Should().BeNull();
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var headers = new Dictionary<string, string[]> { ["x-amz-copy-source"] = new[] { "/source/key" } };
        using var response = await dispatcher.DispatchAsync(new S3Request(
            "PUT", "/destination/key", new Dictionary<string, string>(), headers, Stream.Null));
        response.StatusCode.Should().Be(200);
        copied.Should().Be(1);

        headers["x-amz-metadata-directive"] = new[] { "REPLACE" };
        var replace = () => dispatcher.DispatchAsync(new S3Request(
            "PUT", "/destination/key", new Dictionary<string, string>(), headers, Stream.Null));
        (await replace.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
        copied.Should().Be(1);
    }

    [TestMethod]
    public async Task MetadataCopyService_CanHandleAnOrdinaryCopyWithoutASeparateCopyService()
    {
        var service = new MetadataCopyService();
        IS3StorageBackend backend = new MetadataCopyOnlyBackend(service);
        backend.CopyObjectService.Should().BeNull();
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());

        using var response = await dispatcher.DispatchAsync(new S3Request(
            "PUT", "/destination/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["x-amz-copy-source"] = new[] { "/source/key" } },
            Stream.Null));
        response.StatusCode.Should().Be(200);
        service.WasCalled.Should().BeTrue();
        service.Metadata.Should().BeNull();
    }

    private sealed class CreateOnlyBackend(IS3CreateBucketService createBucket) : S3StorageBackendBase
    {
        public override IS3CreateBucketService CreateBucketService => createBucket;
    }

    private sealed class CreateBucketService : IS3CreateBucketService
    {
        public string? Bucket { get; private set; }

        public Task CreateBucketAsync(string bucket, CreateBucketConfiguration? configuration,
            CancellationToken cancellationToken = default)
        {
            Bucket = bucket;
            return Task.CompletedTask;
        }
    }

    private sealed class MetadataCopyOnlyBackend(IS3CopyObjectWithMetadataService copy) : S3StorageBackendBase
    {
        public override IS3CopyObjectWithMetadataService CopyObjectWithMetadataService => copy;
    }

    private sealed class MetadataCopyService : IS3CopyObjectWithMetadataService
    {
        public bool WasCalled { get; private set; }
        public Dictionary<string, string>? Metadata { get; private set; }

        public Task<CopyObjectResult> CopyObjectAsync(string srcBucket, string srcKey, string destBucket,
            string destKey, Dictionary<string, string>? metadata, string? sourceVersionId = null,
            string? serverSideEncryption = null, string? serverSideEncryptionCustomerAlgorithm = null,
            string? serverSideEncryptionCustomerKey = null, string? serverSideEncryptionCustomerKeyMd5 = null,
            string? serverSideEncryptionAwsKmsKeyId = null, CancellationToken cancellationToken = default)
        {
            WasCalled = true;
            Metadata = metadata;
            return Task.FromResult(new CopyObjectResult("\"etag\"", DateTime.UtcNow));
        }
    }

    [TestMethod]
    public async Task ObjectRestoreService_IsAvailableOnlyWhenItsCallbackIsConfigured()
    {
        var unsupportedBackend = new CallbackStorageBackend();
        unsupportedBackend.ObjectRestore.Should().BeNull();
        var dispatcher = new S3RequestDispatcher(unsupportedBackend, TestSharpS3Settings.Unsigned());

        S3Request CreateRequest() => new("POST", "/bucket/key",
            new Dictionary<string, string> { ["restore"] = "" },
            new Dictionary<string, string[]>(),
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<RestoreRequest><Days>1</Days></RestoreRequest>")));

        var unsupported = () => dispatcher.DispatchAsync(CreateRequest());
        (await unsupported.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NotImplemented);

        bool invoked = false;
        var backend = new CallbackStorageBackend
        {
            RestoreObject = (_, _, _, _) =>
            {
                invoked = true;
                return Task.FromResult(new RestoreObjectResult());
            }
        };
        backend.ObjectRestore.Should().NotBeNull();
        var configuredDispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        using var response = await configuredDispatcher.DispatchAsync(CreateRequest());
        response.StatusCode.Should().Be(202);
        invoked.Should().BeTrue();
    }

    [TestMethod]
    public async Task VersionedCallbacks_ReceiveRequestedVersionIds()
    {
        string? metadataVersion = null;
        string? partSourceVersion = null;
        var backend = new CallbackStorageBackend
        {
            GetObjectTags = (_, _, versionId, _) =>
            {
                metadataVersion = versionId;
                return Task.FromResult(new Tagging());
            },
            UploadPartCopy = (_, _, _, _, _, _, versionId, _, _, _) =>
            {
                partSourceVersion = versionId;
                return Task.FromResult(new CopyPartResult());
            }
        };

        await backend.GetObjectTagsService!.GetObjectTagsAsync("bucket", "key", "metadata-v1");
        await backend.UploadPartCopyService!.UploadPartCopyAsync(
            "source", "key", "destination", "key", "upload", 1, sourceVersionId: "part-v2");

        metadataVersion.Should().Be("metadata-v1");
        partSourceVersion.Should().Be("part-v2");
    }

    [TestMethod]
    public async Task SeparateObjectLockAndListingServices_AreUsedForDispatch()
    {
        var storage = new InMemoryStorageBackend();
        await storage.ObjectLock.CreateLockedBucketAsync("locked-bucket", null);
        var dispatcher = new S3RequestDispatcher(new SeparateServicesBackend(storage), TestSharpS3Settings.Unsigned());

        var lockRequest = new S3Request("GET", "/locked-bucket",
            new Dictionary<string, string> { ["object-lock"] = "" },
            new Dictionary<string, string[]>(), Stream.Null);
        using var lockResponse = await dispatcher.DispatchAsync(lockRequest);
        lockResponse.StatusCode.Should().Be(200);

        var versionsRequest = new S3Request("GET", "/locked-bucket",
            new Dictionary<string, string> { ["versions"] = "" },
            new Dictionary<string, string[]>(), Stream.Null);
        using var versionsResponse = await dispatcher.DispatchAsync(versionsRequest);
        versionsResponse.StatusCode.Should().Be(200);
    }

    private sealed class SeparateServicesBackend(InMemoryStorageBackend storage) : CallbackStorageBackend
    {
        public override IS3ObjectLockBackend ObjectLock => storage.ObjectLock;
        public override IS3StorageBackendListingLimits ListingLimits => storage.ListingLimits;
    }

    [TestMethod]
    public async Task RemovedCallbacks_FailRatherThanPretendToStoreData()
    {
        var backend = new CallbackStorageBackend
        {
            CreateBucket = (_, _, _) => Task.CompletedTask,
            PutObject = (_, _, _, _, _, _, _, _, _, _, _, _) => Task.FromResult("etag"),
            DeleteObject = (_, _, _, _) => Task.CompletedTask,
            CompleteMultipartUpload = (_, _, _, _, _) => Task.FromResult(new CompleteMultipartUploadResult())
        };
        var create = backend.CreateBucketService!;
        var put = backend.PutObjectService!;
        var delete = backend.DeleteObjectService!;
        var complete = backend.CompleteMultipartUploadService!;
        backend.CreateBucket = null;
        backend.PutObject = null;
        backend.DeleteObject = null;
        backend.CompleteMultipartUpload = null;
        using var data = new MemoryStream(new byte[] { 1, 2, 3 });
        Func<Task>[] operations =
        {
            () => create.CreateBucketAsync("bucket", null),
            () => put.PutObjectAsync("bucket", "key", data, 3, null),
            () => delete.DeleteObjectAsync("bucket", "key"),
            () => complete.CompleteMultipartUploadAsync("bucket", "key", "upload", new CompleteMultipartUpload())
        };
        foreach (var operation in operations)
            (await operation.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
        data.Position.Should().Be(0);
    }

    [TestMethod]
    public async Task CopyWithReplacementMetadata_RequiresMetadataAwareCallback()
    {
        var backend = new CallbackStorageBackend
        {
            CopyObject = (sb, sk, db, dk, version, sse, algorithm, key, md5, kms, ct) =>
                Task.FromResult(new CopyObjectResult()),
            CopyObjectWithMetadata = (sb, sk, db, dk, metadata, version, sse, algorithm, key, md5, kms, ct) =>
                Task.FromResult(new CopyObjectResult())
        };
        var service = backend.CopyObjectWithMetadataService!;
        backend.CopyObjectWithMetadata = null;
        backend.CopyObjectWithMetadataService.Should().BeNull();
        Func<Task> copy = () => service.CopyObjectAsync("source", "key", "destination", "key", new Dictionary<string, string>());
        (await copy.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public async Task VersioningRequiresDeclaredCapability()
    {
        bool invoked = false;
        var backend = new CallbackStorageBackend
        {
            SetBucketVersioning = (bucket, configuration, ct) => { invoked = true; return Task.CompletedTask; }
        };
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var request = new S3Request("PUT", "/bucket", new Dictionary<string, string> { ["versioning"] = "" },
            new Dictionary<string, string[]>(),
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<VersioningConfiguration><Status>Enabled</Status></VersioningConfiguration>")));
        Func<Task> configure = () => dispatcher.DispatchAsync(request);
        (await configure.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
        invoked.Should().BeFalse();
    }

    [TestMethod]
    public async Task CallbackStorageBackend_WhenCallbacksAreSet_InvokesDelegates()
    {
        var backend = new CallbackStorageBackend();
        var dummyReq = new S3Request("GET", "/", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);

        bool listBucketsCalled = false;
        backend.ListBuckets = (req, ct) => { listBucketsCalled = true; return Task.FromResult(new ListAllMyBucketsResult()); };

        bool bucketExistsCalled = false;
        backend.BucketExists = (b, ct) => { bucketExistsCalled = true; return Task.FromResult(true); };

        bool createBucketCalled = false;
        backend.CreateBucket = (b, conf, ct) => { createBucketCalled = true; return Task.CompletedTask; };

        bool deleteBucketCalled = false;
        backend.DeleteBucket = (b, ct) => { deleteBucketCalled = true; return Task.CompletedTask; };

        bool getBucketLocationCalled = false;
        backend.GetBucketLocation = (b, ct) => { getBucketLocationCalled = true; return Task.FromResult(new LocationConstraint("us-east-1")); };

        bool listObjectsCalled = false;
        backend.ListObjects = (b, req, ct) => { listObjectsCalled = true; return Task.FromResult(new ListBucketResult { Name = b }); };

        bool listObjectVersionsCalled = false;
        backend.ListObjectVersions = (b, ct) => { listObjectVersionsCalled = true; return Task.FromResult(new ListVersionsResult { Name = b }); };

        bool listMultipartUploadsCalled = false;
        backend.ListMultipartUploads = (b, ct) => { listMultipartUploadsCalled = true; return Task.FromResult(new ListMultipartUploadsResult { Bucket = b }); };

        bool getBucketAclCalled = false;
        backend.GetBucketAcl = (b, ct) => { getBucketAclCalled = true; return Task.FromResult(new AccessControlPolicy()); };

        bool setBucketAclCalled = false;
        backend.SetBucketAcl = (b, acl, ct) => { setBucketAclCalled = true; return Task.CompletedTask; };

        bool deleteBucketAclCalled = false;
        backend.DeleteBucketAcl = (b, ct) => { deleteBucketAclCalled = true; return Task.CompletedTask; };

        bool getBucketTagsCalled = false;
        backend.GetBucketTags = (b, ct) => { getBucketTagsCalled = true; return Task.FromResult(new Tagging()); };

        bool setBucketTagsCalled = false;
        backend.SetBucketTags = (b, t, ct) => { setBucketTagsCalled = true; return Task.CompletedTask; };

        bool deleteBucketTagsCalled = false;
        backend.DeleteBucketTags = (b, ct) => { deleteBucketTagsCalled = true; return Task.CompletedTask; };

        bool getBucketVersioningCalled = false;
        backend.GetBucketVersioning = (b, ct) => { getBucketVersioningCalled = true; return Task.FromResult(new VersioningConfiguration()); };

        bool setBucketVersioningCalled = false;
        backend.SetBucketVersioning = (b, conf, ct) => { setBucketVersioningCalled = true; return Task.CompletedTask; };

        bool getBucketWebsiteCalled = false;
        backend.GetBucketWebsite = (b, ct) => { getBucketWebsiteCalled = true; return Task.FromResult(new WebsiteConfiguration()); };

        bool setBucketWebsiteCalled = false;
        backend.SetBucketWebsite = (b, conf, ct) => { setBucketWebsiteCalled = true; return Task.CompletedTask; };

        bool deleteBucketWebsiteCalled = false;
        backend.DeleteBucketWebsite = (b, ct) => { deleteBucketWebsiteCalled = true; return Task.CompletedTask; };

        bool getBucketLoggingCalled = false;
        backend.GetBucketLogging = (b, ct) => { getBucketLoggingCalled = true; return Task.FromResult(new BucketLoggingStatus()); };

        bool setBucketLoggingCalled = false;
        backend.SetBucketLogging = (b, l, ct) => { setBucketLoggingCalled = true; return Task.CompletedTask; };

        bool getObjectMetadataCalled = false;
        backend.GetObjectMetadata = (b, k, versionId, ct) => { getObjectMetadataCalled = true; return Task.FromResult<ObjectMetadata?>(new ObjectMetadata()); };

        bool getObjectCalled = false;
        backend.GetObject = (b, k, start, end, versionId, ct) => { getObjectCalled = true; return Task.FromResult(new S3ObjectPayload { Stream = Stream.Null, ContentLength = 0, ContentType = "text/plain", ETag = "\"etag\"" }); };

        bool putObjectCalled = false;
        backend.PutObject = (b, k, stream, len, type, meta, sse, sseCAlgorithm, sseCKey, sseCMd5, kmsKeyId, ct) => { putObjectCalled = true; return Task.FromResult("\"etag-put\""); };

        bool deleteObjectCalled = false;
        backend.DeleteObject = (b, k, vid, ct) => { deleteObjectCalled = true; return Task.CompletedTask; };

        bool copyObjectCalled = false;
        backend.CopyObject = (sb, sk, db, dk, versionId, sse, sseCAlgorithm, sseCKey, sseCMd5, kmsKeyId, ct) => { copyObjectCalled = true; return Task.FromResult(new CopyObjectResult()); };

        bool deleteMultipleObjectsCalled = false;
        backend.DeleteMultipleObjects = (b, objs, ct) => { deleteMultipleObjectsCalled = true; return Task.FromResult(new DeleteResult()); };

        bool getObjectTagsCalled = false;
        backend.GetObjectTags = (b, k, versionId, ct) => { getObjectTagsCalled = true; return Task.FromResult(new Tagging()); };

        bool setObjectTagsCalled = false;
        backend.SetObjectTags = (b, k, t, versionId, ct) => { setObjectTagsCalled = true; return Task.CompletedTask; };

        bool deleteObjectTagsCalled = false;
        backend.DeleteObjectTags = (b, k, versionId, ct) => { deleteObjectTagsCalled = true; return Task.CompletedTask; };

        bool getLegalHoldCalled = false;
        backend.GetLegalHold = (b, k, ct) => { getLegalHoldCalled = true; return Task.FromResult(new LegalHold()); };

        bool setLegalHoldCalled = false;
        backend.SetLegalHold = (b, k, lh, ct) => { setLegalHoldCalled = true; return Task.CompletedTask; };

        bool getRetentionCalled = false;
        backend.GetRetention = (b, k, ct) => { getRetentionCalled = true; return Task.FromResult(new Retention()); };

        bool setRetentionCalled = false;
        backend.SetRetention = (b, k, r, ct) => { setRetentionCalled = true; return Task.CompletedTask; };

        bool getObjectAclCalled = false;
        backend.GetObjectAcl = (b, k, versionId, ct) => { getObjectAclCalled = true; return Task.FromResult(new AccessControlPolicy()); };

        bool setObjectAclCalled = false;
        backend.SetObjectAcl = (b, k, acl, versionId, ct) => { setObjectAclCalled = true; return Task.CompletedTask; };

        bool deleteObjectAclCalled = false;
        backend.DeleteObjectAcl = (b, k, versionId, ct) => { deleteObjectAclCalled = true; return Task.CompletedTask; };

        bool restoreObjectCalled = false;
        backend.RestoreObject = (b, k, r, ct) => { restoreObjectCalled = true; return Task.FromResult(new RestoreObjectResult()); };

        bool createMultipartUploadCalled = false;
        backend.CreateMultipartUpload = (b, k, ct) => { createMultipartUploadCalled = true; return Task.FromResult(new InitiateMultipartUploadResult()); };

        bool uploadPartCalled = false;
        backend.UploadPart = (b, k, u, num, s, len, ct) => { uploadPartCalled = true; return Task.FromResult("\"etag-part\""); };

        bool uploadPartCopyCalled = false;
        backend.UploadPartCopy = (sb, sk, db, dk, u, num, versionId, start, end, ct) => { uploadPartCopyCalled = true; return Task.FromResult(new CopyPartResult()); };

        bool completeMultipartUploadCalled = false;
        backend.CompleteMultipartUpload = (b, k, u, parts, ct) => { completeMultipartUploadCalled = true; return Task.FromResult(new CompleteMultipartUploadResult()); };

        bool abortMultipartUploadCalled = false;
        backend.AbortMultipartUpload = (b, k, u, ct) => { abortMultipartUploadCalled = true; return Task.CompletedTask; };

        bool listPartsCalled = false;
        backend.ListParts = (b, k, u, ct) => { listPartsCalled = true; return Task.FromResult(new ListPartsResult()); };

        // Execute all methods
        await backend.ListBucketsService!.ListBucketsAsync(dummyReq);
        await backend.BucketExistsService!.BucketExistsAsync("b");
        await backend.CreateBucketService!.CreateBucketAsync("b", null);
        await backend.DeleteBucketService!.DeleteBucketAsync("b");
        await backend.GetBucketLocationService!.GetBucketLocationAsync("b");
        await backend.ListObjectsService!.ListObjectsAsync("b", dummyReq);
        await backend.ListObjectVersionsService!.ListObjectVersionsAsync("b");
        await backend.ListMultipartUploadsService!.ListMultipartUploadsAsync("b");
        await backend.GetBucketAclService!.GetBucketAclAsync("b");
        await backend.SetBucketAclService!.SetBucketAclAsync("b", new AccessControlPolicy());
        await backend.DeleteBucketAclService!.DeleteBucketAclAsync("b");
        await backend.GetBucketTagsService!.GetBucketTagsAsync("b");
        await backend.SetBucketTagsService!.SetBucketTagsAsync("b", new Tagging());
        await backend.DeleteBucketTagsService!.DeleteBucketTagsAsync("b");
        await backend.GetBucketVersioningService!.GetBucketVersioningAsync("b");
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("b", new VersioningConfiguration());
        await backend.GetBucketWebsiteService!.GetBucketWebsiteAsync("b");
        await backend.SetBucketWebsiteService!.SetBucketWebsiteAsync("b", new WebsiteConfiguration());
        await backend.DeleteBucketWebsiteService!.DeleteBucketWebsiteAsync("b");
        await backend.GetBucketLoggingService!.GetBucketLoggingAsync("b");
        await backend.SetBucketLoggingService!.SetBucketLoggingAsync("b", new BucketLoggingStatus());

        await backend.GetObjectMetadataService!.GetObjectMetadataAsync("b", "k");
        await backend.GetObjectService!.GetObjectAsync("b", "k");
        await backend.PutObjectService!.PutObjectAsync("b", "k", Stream.Null, 0, null);
        await backend.DeleteObjectService!.DeleteObjectAsync("b", "k");
        await backend.CopyObjectService!.CopyObjectAsync("b1", "k1", "b2", "k2");
        await backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("b", new DeleteMultiple());
        await backend.GetObjectTagsService!.GetObjectTagsAsync("b", "k");
        await backend.SetObjectTagsService!.SetObjectTagsAsync("b", "k", new Tagging());
        await backend.DeleteObjectTagsService!.DeleteObjectTagsAsync("b", "k");
        await backend.GetLegalHoldService!.GetLegalHoldAsync("b", "k");
        await backend.SetLegalHoldService!.SetLegalHoldAsync("b", "k", new LegalHold());
        await backend.GetRetentionService!.GetRetentionAsync("b", "k");
        await backend.SetRetentionService!.SetRetentionAsync("b", "k", new Retention());
        await backend.GetObjectAclService!.GetObjectAclAsync("b", "k");
        await backend.SetObjectAclService!.SetObjectAclAsync("b", "k", new AccessControlPolicy());
        await backend.DeleteObjectAclService!.DeleteObjectAclAsync("b", "k");
        await backend.ObjectRestore!.RestoreObjectAsync("b", "k", new RestoreRequest());
        await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("b", "k");
        await backend.UploadPartService!.UploadPartAsync("b", "k", "u", 1, Stream.Null, 0);
        await backend.UploadPartCopyService!.UploadPartCopyAsync("b1", "k1", "b2", "k2", "u", 1);
        await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("b", "k", "u", new CompleteMultipartUpload());
        await backend.AbortMultipartUploadService!.AbortMultipartUploadAsync("b", "k", "u");
        await backend.ListPartsService!.ListPartsAsync("b", "k", "u");

        // Assert all were invoked
        listBucketsCalled.Should().BeTrue();
        bucketExistsCalled.Should().BeTrue();
        createBucketCalled.Should().BeTrue();
        deleteBucketCalled.Should().BeTrue();
        getBucketLocationCalled.Should().BeTrue();
        listObjectsCalled.Should().BeTrue();
        listObjectVersionsCalled.Should().BeTrue();
        listMultipartUploadsCalled.Should().BeTrue();
        getBucketAclCalled.Should().BeTrue();
        setBucketAclCalled.Should().BeTrue();
        deleteBucketAclCalled.Should().BeTrue();
        getBucketTagsCalled.Should().BeTrue();
        setBucketTagsCalled.Should().BeTrue();
        deleteBucketTagsCalled.Should().BeTrue();
        getBucketVersioningCalled.Should().BeTrue();
        setBucketVersioningCalled.Should().BeTrue();
        getBucketWebsiteCalled.Should().BeTrue();
        setBucketWebsiteCalled.Should().BeTrue();
        deleteBucketWebsiteCalled.Should().BeTrue();
        getBucketLoggingCalled.Should().BeTrue();
        setBucketLoggingCalled.Should().BeTrue();
        getObjectMetadataCalled.Should().BeTrue();
        getObjectCalled.Should().BeTrue();
        putObjectCalled.Should().BeTrue();
        deleteObjectCalled.Should().BeTrue();
        copyObjectCalled.Should().BeTrue();
        deleteMultipleObjectsCalled.Should().BeTrue();
        getObjectTagsCalled.Should().BeTrue();
        setObjectTagsCalled.Should().BeTrue();
        deleteObjectTagsCalled.Should().BeTrue();
        getLegalHoldCalled.Should().BeTrue();
        setLegalHoldCalled.Should().BeTrue();
        getRetentionCalled.Should().BeTrue();
        setRetentionCalled.Should().BeTrue();
        getObjectAclCalled.Should().BeTrue();
        setObjectAclCalled.Should().BeTrue();
        deleteObjectAclCalled.Should().BeTrue();
        restoreObjectCalled.Should().BeTrue();
        createMultipartUploadCalled.Should().BeTrue();
        uploadPartCalled.Should().BeTrue();
        uploadPartCopyCalled.Should().BeTrue();
        completeMultipartUploadCalled.Should().BeTrue();
        abortMultipartUploadCalled.Should().BeTrue();
        listPartsCalled.Should().BeTrue();
    }

    [TestMethod]
    public async Task CallbackStorageBackend_CopyObjectWithMetadata_WhenSet_InvokesDelegate()
    {
        var backend = new CallbackStorageBackend();
        bool copyObjectWithMetadataCalled = false;
        backend.CopyObjectWithMetadata = (sb, sk, db, dk, meta, versionId, sse, sseCAlgorithm, sseCKey, sseCMd5, kmsKeyId, ct) =>
        {
            copyObjectWithMetadataCalled = true;
            meta.Should().NotBeNull();
            meta!["custom"].Should().Be("val");
            return Task.FromResult(new CopyObjectResult("\"copied-etag\"", DateTime.UtcNow));
        };

        var res = await backend.CopyObjectWithMetadataService!.CopyObjectAsync("b1", "k1", "b2", "k2", new Dictionary<string, string> { ["custom"] = "val" });
        copyObjectWithMetadataCalled.Should().BeTrue();
        res.ETag.Should().Be("\"copied-etag\"");
    }

    [TestMethod]
    public async Task CopyObjectWithoutMetadata_ForwardsAllArguments()
    {
        var backend = new CallbackStorageBackend();
        using var cancellation = new CancellationTokenSource();
        bool called = false;
        backend.CopyObjectWithMetadata = (sb, sk, db, dk, metadata, versionId, sse, algorithm, key, keyMd5, kmsKeyId, ct) =>
        {
            called = true;
            sb.Should().Be("source-bucket");
            sk.Should().Be("source-key");
            db.Should().Be("destination-bucket");
            dk.Should().Be("destination-key");
            metadata.Should().BeNull();
            versionId.Should().Be("version");
            sse.Should().Be("encryption");
            algorithm.Should().Be("algorithm");
            key.Should().Be("key");
            keyMd5.Should().Be("key-md5");
            kmsKeyId.Should().Be("kms-key");
            ct.Should().Be(cancellation.Token);
            return Task.FromResult(new CopyObjectResult("\"copied-etag\"", DateTime.UtcNow));
        };

        var result = await backend.CopyObjectService!.CopyObjectAsync(
            "source-bucket", "source-key", "destination-bucket", "destination-key",
            "version", "encryption", "algorithm", "key", "key-md5", "kms-key", cancellation.Token);

        called.Should().BeTrue();
        result.ETag.Should().Be("\"copied-etag\"");
    }
}
