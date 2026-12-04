namespace SharpS3.Storage;

/// <summary>Base for providers that implement a subset of storage services.</summary>
/// <remarks>All services are unsupported until overridden by the provider.</remarks>
public abstract class S3StorageBackendBase : IS3StorageBackend
{
    /// <inheritdoc />
    public virtual IS3StorageCapabilities? StorageCapabilities => null;
    /// <inheritdoc />
    public virtual IS3StorageBackendListingLimits? ListingLimits => null;
    /// <inheritdoc />
    public virtual IS3ObjectLockBackend? ObjectLock => null;
    /// <inheritdoc />
    public virtual IS3ChecksumPutBackend? ChecksumPut => null;
    /// <inheritdoc />
    public virtual IS3MultipartChecksumBackend? MultipartChecksums => null;

    /// <inheritdoc />
    public virtual IS3MultipartUploadOptionsBackend? MultipartUploadOptions => null;
    /// <inheritdoc />
    public virtual IS3ObjectRestoreBackend? ObjectRestore => null;
    /// <inheritdoc />
    public virtual IS3ListBucketsService? ListBucketsService => null;
    /// <inheritdoc />
    public virtual IS3BucketExistsService? BucketExistsService => null;
    /// <inheritdoc />
    public virtual IS3CreateBucketService? CreateBucketService => null;
    /// <inheritdoc />
    public virtual IS3DeleteBucketService? DeleteBucketService => null;
    /// <inheritdoc />
    public virtual IS3GetBucketLocationService? GetBucketLocationService => null;
    /// <inheritdoc />
    public virtual IS3ListObjectsService? ListObjectsService => null;
    /// <inheritdoc />
    public virtual IS3ListObjectVersionsService? ListObjectVersionsService => null;
    /// <inheritdoc />
    public virtual IS3ListMultipartUploadsService? ListMultipartUploadsService => null;
    /// <inheritdoc />
    public virtual IS3GetBucketAclService? GetBucketAclService => null;
    /// <inheritdoc />
    public virtual IS3SetBucketAclService? SetBucketAclService => null;
    /// <inheritdoc />
    public virtual IS3DeleteBucketAclService? DeleteBucketAclService => null;
    /// <inheritdoc />
    public virtual IS3GetBucketTagsService? GetBucketTagsService => null;
    /// <inheritdoc />
    public virtual IS3SetBucketTagsService? SetBucketTagsService => null;
    /// <inheritdoc />
    public virtual IS3DeleteBucketTagsService? DeleteBucketTagsService => null;
    /// <inheritdoc />
    public virtual IS3GetBucketVersioningService? GetBucketVersioningService => null;
    /// <inheritdoc />
    public virtual IS3SetBucketVersioningService? SetBucketVersioningService => null;
    /// <inheritdoc />
    public virtual IS3GetBucketWebsiteService? GetBucketWebsiteService => null;
    /// <inheritdoc />
    public virtual IS3SetBucketWebsiteService? SetBucketWebsiteService => null;
    /// <inheritdoc />
    public virtual IS3DeleteBucketWebsiteService? DeleteBucketWebsiteService => null;
    /// <inheritdoc />
    public virtual IS3GetBucketLoggingService? GetBucketLoggingService => null;
    /// <inheritdoc />
    public virtual IS3SetBucketLoggingService? SetBucketLoggingService => null;
    /// <inheritdoc />
    public virtual IS3GetBucketPolicyService? GetBucketPolicyService => null;
    /// <inheritdoc />
    public virtual IS3PutBucketPolicyService? PutBucketPolicyService => null;
    /// <inheritdoc />
    public virtual IS3DeleteBucketPolicyService? DeleteBucketPolicyService => null;
    /// <inheritdoc />
    public virtual IS3GetObjectMetadataService? GetObjectMetadataService => null;
    /// <inheritdoc />
    public virtual IS3GetObjectService? GetObjectService => null;
    /// <inheritdoc />
    public virtual IS3PutObjectService? PutObjectService => null;
    /// <inheritdoc />
    public virtual IS3DeleteObjectService? DeleteObjectService => null;
    /// <inheritdoc />
    public virtual IS3DeleteMultipleObjectsService? DeleteMultipleObjectsService => null;
    /// <inheritdoc />
    public virtual IS3CopyObjectService? CopyObjectService => null;
    /// <inheritdoc />
    public virtual IS3CopyObjectWithMetadataService? CopyObjectWithMetadataService => null;
    /// <inheritdoc />
    public virtual IS3CreateMultipartUploadService? CreateMultipartUploadService => null;
    /// <inheritdoc />
    public virtual IS3UploadPartService? UploadPartService => null;
    /// <inheritdoc />
    public virtual IS3CompleteMultipartUploadService? CompleteMultipartUploadService => null;
    /// <inheritdoc />
    public virtual IS3AbortMultipartUploadService? AbortMultipartUploadService => null;
    /// <inheritdoc />
    public virtual IS3ListPartsService? ListPartsService => null;
    /// <inheritdoc />
    public virtual IS3UploadPartCopyService? UploadPartCopyService => null;
    /// <inheritdoc />
    public virtual IS3GetObjectTagsService? GetObjectTagsService => null;
    /// <inheritdoc />
    public virtual IS3SetObjectTagsService? SetObjectTagsService => null;
    /// <inheritdoc />
    public virtual IS3DeleteObjectTagsService? DeleteObjectTagsService => null;
    /// <inheritdoc />
    public virtual IS3GetLegalHoldService? GetLegalHoldService => null;
    /// <inheritdoc />
    public virtual IS3SetLegalHoldService? SetLegalHoldService => null;
    /// <inheritdoc />
    public virtual IS3GetRetentionService? GetRetentionService => null;
    /// <inheritdoc />
    public virtual IS3SetRetentionService? SetRetentionService => null;
    /// <inheritdoc />
    public virtual IS3GetObjectAclService? GetObjectAclService => null;
    /// <inheritdoc />
    public virtual IS3SetObjectAclService? SetObjectAclService => null;
    /// <inheritdoc />
    public virtual IS3DeleteObjectAclService? DeleteObjectAclService => null;
}
