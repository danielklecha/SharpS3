namespace SharpS3.Storage.MemoryStorage;

public partial class InMemoryStorageBackend
{
    /// <inheritdoc />
    public IS3ListBucketsService? ListBucketsService => _BucketOperations;
    /// <inheritdoc />
    public IS3BucketExistsService? BucketExistsService => _BucketOperations;
    /// <inheritdoc />
    public IS3CreateBucketService? CreateBucketService => _BucketOperations;
    /// <inheritdoc />
    public IS3DeleteBucketService? DeleteBucketService => _BucketOperations;
    /// <inheritdoc />
    public IS3GetBucketLocationService? GetBucketLocationService => _BucketOperations;
    /// <inheritdoc />
    public IS3ListObjectsService? ListObjectsService => _BucketOperations;
    /// <inheritdoc />
    public IS3ListObjectVersionsService? ListObjectVersionsService => _BucketOperations;
    /// <inheritdoc />
    public IS3ListMultipartUploadsService? ListMultipartUploadsService => _BucketOperations;
    /// <inheritdoc />
    public IS3GetBucketAclService? GetBucketAclService => _BucketMetadata;
    /// <inheritdoc />
    public IS3SetBucketAclService? SetBucketAclService => _BucketMetadata;
    /// <inheritdoc />
    public IS3DeleteBucketAclService? DeleteBucketAclService => _BucketMetadata;
    /// <inheritdoc />
    public IS3GetBucketTagsService? GetBucketTagsService => _BucketMetadata;
    /// <inheritdoc />
    public IS3SetBucketTagsService? SetBucketTagsService => _BucketMetadata;
    /// <inheritdoc />
    public IS3DeleteBucketTagsService? DeleteBucketTagsService => _BucketMetadata;
    /// <inheritdoc />
    public IS3GetBucketVersioningService? GetBucketVersioningService => _BucketMetadata;
    /// <inheritdoc />
    public IS3SetBucketVersioningService? SetBucketVersioningService => _BucketMetadata;
    /// <inheritdoc />
    public IS3GetBucketWebsiteService? GetBucketWebsiteService => _BucketMetadata;
    /// <inheritdoc />
    public IS3SetBucketWebsiteService? SetBucketWebsiteService => _BucketMetadata;
    /// <inheritdoc />
    public IS3DeleteBucketWebsiteService? DeleteBucketWebsiteService => _BucketMetadata;
    /// <inheritdoc />
    public IS3GetBucketLoggingService? GetBucketLoggingService => _BucketMetadata;
    /// <inheritdoc />
    public IS3SetBucketLoggingService? SetBucketLoggingService => _BucketMetadata;
    /// <inheritdoc />
    public IS3GetBucketPolicyService? GetBucketPolicyService => _BucketOperations;
    /// <inheritdoc />
    public IS3PutBucketPolicyService? PutBucketPolicyService => _BucketOperations;
    /// <inheritdoc />
    public IS3DeleteBucketPolicyService? DeleteBucketPolicyService => _BucketOperations;
    /// <inheritdoc />
    public IS3GetObjectMetadataService? GetObjectMetadataService => _ObjectOperations;
    /// <inheritdoc />
    public IS3GetObjectService? GetObjectService => _ObjectOperations;
    /// <inheritdoc />
    public IS3PutObjectService? PutObjectService => _ObjectOperations;
    /// <inheritdoc />
    public IS3DeleteObjectService? DeleteObjectService => _ObjectOperations;
    /// <inheritdoc />
    public IS3DeleteMultipleObjectsService? DeleteMultipleObjectsService => _ObjectOperations;
    /// <inheritdoc />
    public IS3CopyObjectService? CopyObjectService => _ObjectOperations;
    /// <inheritdoc />
    public IS3CopyObjectWithMetadataService? CopyObjectWithMetadataService => _ObjectOperations;
    /// <inheritdoc />
    public IS3CreateMultipartUploadService? CreateMultipartUploadService => _MultipartOperations;
    /// <inheritdoc />
    public IS3UploadPartService? UploadPartService => _MultipartOperations;
    /// <inheritdoc />
    public IS3CompleteMultipartUploadService? CompleteMultipartUploadService => _MultipartOperations;
    /// <inheritdoc />
    public IS3AbortMultipartUploadService? AbortMultipartUploadService => _MultipartOperations;
    /// <inheritdoc />
    public IS3ListPartsService? ListPartsService => _MultipartOperations;
    /// <inheritdoc />
    public IS3UploadPartCopyService? UploadPartCopyService => _MultipartOperations;
    /// <inheritdoc />
    public IS3GetObjectTagsService? GetObjectTagsService => _ObjectMetadata;
    /// <inheritdoc />
    public IS3SetObjectTagsService? SetObjectTagsService => _ObjectMetadata;
    /// <inheritdoc />
    public IS3DeleteObjectTagsService? DeleteObjectTagsService => _ObjectMetadata;
    /// <inheritdoc />
    public IS3GetLegalHoldService? GetLegalHoldService => _ObjectLock;
    /// <inheritdoc />
    public IS3SetLegalHoldService? SetLegalHoldService => _ObjectLock;
    /// <inheritdoc />
    public IS3GetRetentionService? GetRetentionService => _ObjectLock;
    /// <inheritdoc />
    public IS3SetRetentionService? SetRetentionService => _ObjectLock;
    /// <inheritdoc />
    public IS3GetObjectAclService? GetObjectAclService => _ObjectMetadata;
    /// <inheritdoc />
    public IS3SetObjectAclService? SetObjectAclService => _ObjectMetadata;
    /// <inheritdoc />
    public IS3DeleteObjectAclService? DeleteObjectAclService => _ObjectMetadata;
}
