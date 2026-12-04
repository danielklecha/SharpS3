namespace SharpS3.Tests.Unit;

using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.CallbackStorage;

[TestClass]
public class CallbackStorageBranchCoverageTests
{
    [TestMethod]
    public void UnconfiguredServices_ReportUnsupported()
    {
        var backend = new CallbackStorageBackend();

        object?[] services =
        [
            backend.ListBucketsService,
            backend.BucketExistsService,
            backend.CreateBucketService,
            backend.DeleteBucketService,
            backend.GetBucketLocationService,
            backend.ListObjectsService,
            backend.ListObjectVersionsService,
            backend.ListMultipartUploadsService,
            backend.GetBucketAclService,
            backend.SetBucketAclService,
            backend.DeleteBucketAclService,
            backend.GetBucketTagsService,
            backend.SetBucketTagsService,
            backend.DeleteBucketTagsService,
            backend.GetBucketVersioningService,
            backend.SetBucketVersioningService,
            backend.GetBucketWebsiteService,
            backend.SetBucketWebsiteService,
            backend.DeleteBucketWebsiteService,
            backend.GetBucketLoggingService,
            backend.SetBucketLoggingService,
            backend.GetBucketPolicyService,
            backend.PutBucketPolicyService,
            backend.DeleteBucketPolicyService,
            backend.GetObjectMetadataService,
            backend.GetObjectService,
            backend.PutObjectService,
            backend.DeleteObjectService,
            backend.DeleteMultipleObjectsService,
            backend.CopyObjectService,
            backend.CopyObjectWithMetadataService,
            backend.CreateMultipartUploadService,
            backend.UploadPartService,
            backend.CompleteMultipartUploadService,
            backend.AbortMultipartUploadService,
            backend.ListPartsService,
            backend.UploadPartCopyService,
            backend.GetObjectTagsService,
            backend.SetObjectTagsService,
            backend.DeleteObjectTagsService,
            backend.GetLegalHoldService,
            backend.SetLegalHoldService,
            backend.GetRetentionService,
            backend.SetRetentionService,
            backend.GetObjectAclService,
            backend.SetObjectAclService,
            backend.DeleteObjectAclService,
        ];

        services.Should().AllSatisfy(service => service.Should().BeNull());
    }

    [TestMethod]
    public async Task CapturedProviders_RejectCallbacksRemovedAfterConfiguration()
    {
        var backend = new CallbackStorageBackend
        {
            ListBuckets = (_, _) => Task.FromResult(new ListAllMyBucketsResult()),
        };
        IS3BucketOperationProvider buckets = (IS3BucketOperationProvider)backend.ListBucketsService!;
        var request = new S3Request(
            "GET",
            "/",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null);
        backend.ListBuckets = null;

        await AssertMissingCallback(() => buckets.ListBucketsAsync(request));
        await AssertMissingCallback(() => buckets.BucketExistsAsync("bucket"));
        await AssertMissingCallback(() => buckets.CreateBucketAsync("bucket", null));
        await AssertMissingCallback(() => buckets.DeleteBucketAsync("bucket"));
        await AssertMissingCallback(() => buckets.GetBucketLocationAsync("bucket"));
        await AssertMissingCallback(() => buckets.ListObjectsAsync("bucket", request));
        await AssertMissingCallback(() => buckets.ListObjectVersionsAsync("bucket"));
        await AssertMissingCallback(() => buckets.ListMultipartUploadsAsync("bucket"));

        backend.GetBucketAcl = (_, _) => Task.FromResult(new AccessControlPolicy());
        IS3BucketMetadataOperationProvider bucketMetadata =
            (IS3BucketMetadataOperationProvider)backend.GetBucketAclService!;
        backend.GetBucketAcl = null;

        await AssertMissingCallback(() => bucketMetadata.GetBucketAclAsync("bucket"));
        await AssertMissingCallback(() => bucketMetadata.SetBucketAclAsync("bucket", new AccessControlPolicy()));
        await AssertMissingCallback(() => bucketMetadata.DeleteBucketAclAsync("bucket"));
        await AssertMissingCallback(() => bucketMetadata.GetBucketTagsAsync("bucket"));
        await AssertMissingCallback(() => bucketMetadata.SetBucketTagsAsync("bucket", new Tagging()));
        await AssertMissingCallback(() => bucketMetadata.DeleteBucketTagsAsync("bucket"));
        await AssertMissingCallback(() => bucketMetadata.GetBucketVersioningAsync("bucket"));
        await AssertMissingCallback(() => bucketMetadata.SetBucketVersioningAsync("bucket", new VersioningConfiguration()));
        await AssertMissingCallback(() => bucketMetadata.GetBucketWebsiteAsync("bucket"));
        await AssertMissingCallback(() => bucketMetadata.SetBucketWebsiteAsync("bucket", new WebsiteConfiguration()));
        await AssertMissingCallback(() => bucketMetadata.DeleteBucketWebsiteAsync("bucket"));
        await AssertMissingCallback(() => bucketMetadata.GetBucketLoggingAsync("bucket"));
        await AssertMissingCallback(() => bucketMetadata.SetBucketLoggingAsync("bucket", new BucketLoggingStatus()));

        backend.GetObjectMetadata = (_, _, _, _) => Task.FromResult<ObjectMetadata?>(null);
        IS3ObjectDataOperationProvider objects =
            (IS3ObjectDataOperationProvider)backend.GetObjectMetadataService!;
        backend.GetObjectMetadata = null;

        await AssertMissingCallback(() => objects.GetObjectMetadataAsync("bucket", "key"));
        await AssertMissingCallback(() => objects.GetObjectAsync("bucket", "key"));
        await AssertMissingCallback(() => objects.PutObjectAsync("bucket", "key", Stream.Null, 0, null));
        await AssertMissingCallback(() => objects.DeleteObjectAsync("bucket", "key"));
        await AssertMissingCallback(() => objects.DeleteMultipleObjectsAsync("bucket", new DeleteMultiple()));
        await AssertMissingCallback(() => objects.CopyObjectAsync("source", "key", "destination", "key"));
        await AssertMissingCallback(() => ((IS3CopyObjectWithMetadataService)objects).CopyObjectAsync(
            "source", "key", "destination", "key", new Dictionary<string, string>()));

        backend.GetObjectTags = (_, _, _, _) => Task.FromResult(new Tagging());
        IS3ObjectMetadataOperationProvider objectMetadata =
            (IS3ObjectMetadataOperationProvider)backend.GetObjectTagsService!;
        backend.GetObjectTags = null;

        await AssertMissingCallback(() => objectMetadata.GetObjectTagsAsync("bucket", "key"));
        await AssertMissingCallback(() => objectMetadata.SetObjectTagsAsync("bucket", "key", new Tagging()));
        await AssertMissingCallback(() => objectMetadata.DeleteObjectTagsAsync("bucket", "key"));
        await AssertMissingCallback(() => objectMetadata.GetObjectAclAsync("bucket", "key"));
        await AssertMissingCallback(() => objectMetadata.SetObjectAclAsync("bucket", "key", new AccessControlPolicy()));
        await AssertMissingCallback(() => objectMetadata.DeleteObjectAclAsync("bucket", "key"));

        backend.GetLegalHold = (_, _, _) => Task.FromResult(new LegalHold());
        IS3ObjectLockOperationProvider objectLock =
            (IS3ObjectLockOperationProvider)backend.GetLegalHoldService!;
        backend.GetLegalHold = null;

        await AssertMissingCallback(() => objectLock.GetLegalHoldAsync("bucket", "key"));
        await AssertMissingCallback(() => objectLock.SetLegalHoldAsync("bucket", "key", new LegalHold()));
        await AssertMissingCallback(() => objectLock.GetRetentionAsync("bucket", "key"));
        await AssertMissingCallback(() => objectLock.SetRetentionAsync("bucket", "key", new Retention()));

        backend.CreateMultipartUpload = (_, _, _) => Task.FromResult(new InitiateMultipartUploadResult());
        IS3MultipartOperationProvider multipart =
            (IS3MultipartOperationProvider)backend.CreateMultipartUploadService!;
        backend.CreateMultipartUpload = null;

        await AssertMissingCallback(() => multipart.CreateMultipartUploadAsync("bucket", "key"));
        await AssertMissingCallback(() => multipart.UploadPartAsync("bucket", "key", "upload", 1, Stream.Null, 0));
        await AssertMissingCallback(() => multipart.CompleteMultipartUploadAsync(
            "bucket", "key", "upload", new CompleteMultipartUpload()));
        await AssertMissingCallback(() => multipart.AbortMultipartUploadAsync("bucket", "key", "upload"));
        await AssertMissingCallback(() => multipart.ListPartsAsync("bucket", "key", "upload"));
        await AssertMissingCallback(() => multipart.UploadPartCopyAsync(
            "source", "key", "destination", "key", "upload", 1));

        backend.GetBucketPolicy = (_, _) => Task.FromResult("policy");
        IS3GetBucketPolicyService getPolicy = backend.GetBucketPolicyService!;
        backend.GetBucketPolicy = null;
        await AssertMissingCallback(() => getPolicy.GetBucketPolicyAsync("bucket"));

        backend.PutBucketPolicy = (_, _, _) => Task.CompletedTask;
        IS3PutBucketPolicyService putPolicy = backend.PutBucketPolicyService!;
        backend.PutBucketPolicy = null;
        await AssertMissingCallback(() => putPolicy.PutBucketPolicyAsync("bucket", "policy"));

        backend.DeleteBucketPolicy = (_, _) => Task.CompletedTask;
        IS3DeleteBucketPolicyService deletePolicy = backend.DeleteBucketPolicyService!;
        backend.DeleteBucketPolicy = null;
        await AssertMissingCallback(() => deletePolicy.DeleteBucketPolicyAsync("bucket"));

        backend.RestoreObject = (_, _, _, _) => Task.FromResult(new RestoreObjectResult());
        IS3ObjectRestoreBackend restore = backend.ObjectRestore!;
        backend.RestoreObject = null;
        await AssertMissingCallback(() => restore.RestoreObjectAsync("bucket", "key", new RestoreRequest()));
    }

    private static async Task AssertMissingCallback(Func<Task> action)
    {
        var exception = await Assert.ThrowsExactlyAsync<S3Exception>(action);
        exception.Error.Code.Should().Be(ErrorCode.NotImplemented);
    }
}
