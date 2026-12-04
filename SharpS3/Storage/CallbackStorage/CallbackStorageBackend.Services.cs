namespace SharpS3.Storage.CallbackStorage;

public partial class CallbackStorageBackend
{
    /// <inheritdoc />
    public virtual IS3ListBucketsService? ListBucketsService => ListBuckets != null ? _BucketOperations : null;
    /// <inheritdoc />
    public virtual IS3BucketExistsService? BucketExistsService => BucketExists != null ? _BucketOperations : null;
    /// <inheritdoc />
    public virtual IS3CreateBucketService? CreateBucketService => CreateBucket != null ? _BucketOperations : null;
    /// <inheritdoc />
    public virtual IS3DeleteBucketService? DeleteBucketService => DeleteBucket != null ? _BucketOperations : null;
    /// <inheritdoc />
    public virtual IS3GetBucketLocationService? GetBucketLocationService => GetBucketLocation != null ? _BucketOperations : null;
    /// <inheritdoc />
    public virtual IS3ListObjectsService? ListObjectsService => ListObjects != null ? _BucketOperations : null;
    /// <inheritdoc />
    public virtual IS3ListObjectVersionsService? ListObjectVersionsService => ListObjectVersions != null ? _BucketOperations : null;
    /// <inheritdoc />
    public virtual IS3ListMultipartUploadsService? ListMultipartUploadsService => ListMultipartUploads != null ? _BucketOperations : null;
    /// <inheritdoc />
    public virtual IS3GetBucketAclService? GetBucketAclService => GetBucketAcl != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3SetBucketAclService? SetBucketAclService => SetBucketAcl != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3DeleteBucketAclService? DeleteBucketAclService => DeleteBucketAcl != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3GetBucketTagsService? GetBucketTagsService => GetBucketTags != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3SetBucketTagsService? SetBucketTagsService => SetBucketTags != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3DeleteBucketTagsService? DeleteBucketTagsService => DeleteBucketTags != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3GetBucketVersioningService? GetBucketVersioningService => GetBucketVersioning != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3SetBucketVersioningService? SetBucketVersioningService => SetBucketVersioning != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3GetBucketWebsiteService? GetBucketWebsiteService => GetBucketWebsite != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3SetBucketWebsiteService? SetBucketWebsiteService => SetBucketWebsite != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3DeleteBucketWebsiteService? DeleteBucketWebsiteService => DeleteBucketWebsite != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3GetBucketLoggingService? GetBucketLoggingService => GetBucketLogging != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3SetBucketLoggingService? SetBucketLoggingService => SetBucketLogging != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3GetBucketPolicyService? GetBucketPolicyService => GetBucketPolicy != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3PutBucketPolicyService? PutBucketPolicyService => PutBucketPolicy != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3DeleteBucketPolicyService? DeleteBucketPolicyService => DeleteBucketPolicy != null ? _BucketMetadata : null;
    /// <inheritdoc />
    public virtual IS3GetObjectMetadataService? GetObjectMetadataService => GetObjectMetadata != null ? _ObjectOperations : null;
    /// <inheritdoc />
    public virtual IS3GetObjectService? GetObjectService => GetObject != null ? _ObjectOperations : null;
    /// <inheritdoc />
    public virtual IS3PutObjectService? PutObjectService => PutObject != null ? _ObjectOperations : null;
    /// <inheritdoc />
    public virtual IS3DeleteObjectService? DeleteObjectService => DeleteObject != null ? _ObjectOperations : null;
    /// <inheritdoc />
    public virtual IS3DeleteMultipleObjectsService? DeleteMultipleObjectsService => DeleteMultipleObjects != null ? _ObjectOperations : null;
    /// <inheritdoc />
    public virtual IS3CopyObjectService? CopyObjectService => CopyObject != null || CopyObjectWithMetadata != null ? _ObjectOperations : null;
    /// <inheritdoc />
    public virtual IS3CopyObjectWithMetadataService? CopyObjectWithMetadataService => CopyObjectWithMetadata != null ? _ObjectOperations : null;
    /// <inheritdoc />
    public virtual IS3CreateMultipartUploadService? CreateMultipartUploadService => CreateMultipartUpload != null ? _MultipartOperations : null;
    /// <inheritdoc />
    public virtual IS3UploadPartService? UploadPartService => UploadPart != null ? _MultipartOperations : null;
    /// <inheritdoc />
    public virtual IS3CompleteMultipartUploadService? CompleteMultipartUploadService => CompleteMultipartUpload != null ? _MultipartOperations : null;
    /// <inheritdoc />
    public virtual IS3AbortMultipartUploadService? AbortMultipartUploadService => AbortMultipartUpload != null ? _MultipartOperations : null;
    /// <inheritdoc />
    public virtual IS3ListPartsService? ListPartsService => ListParts != null ? _MultipartOperations : null;
    /// <inheritdoc />
    public virtual IS3UploadPartCopyService? UploadPartCopyService => UploadPartCopy != null ? _MultipartOperations : null;
    /// <inheritdoc />
    public virtual IS3GetObjectTagsService? GetObjectTagsService => GetObjectTags != null ? _ObjectMetadata : null;
    /// <inheritdoc />
    public virtual IS3SetObjectTagsService? SetObjectTagsService => SetObjectTags != null ? _ObjectMetadata : null;
    /// <inheritdoc />
    public virtual IS3DeleteObjectTagsService? DeleteObjectTagsService => DeleteObjectTags != null ? _ObjectMetadata : null;
    /// <inheritdoc />
    public virtual IS3GetLegalHoldService? GetLegalHoldService => GetLegalHold != null ? _ObjectLockOperations : null;
    /// <inheritdoc />
    public virtual IS3SetLegalHoldService? SetLegalHoldService => SetLegalHold != null ? _ObjectLockOperations : null;
    /// <inheritdoc />
    public virtual IS3GetRetentionService? GetRetentionService => GetRetention != null ? _ObjectLockOperations : null;
    /// <inheritdoc />
    public virtual IS3SetRetentionService? SetRetentionService => SetRetention != null ? _ObjectLockOperations : null;
    /// <inheritdoc />
    public virtual IS3GetObjectAclService? GetObjectAclService => GetObjectAcl != null ? _ObjectMetadata : null;
    /// <inheritdoc />
    public virtual IS3SetObjectAclService? SetObjectAclService => SetObjectAcl != null ? _ObjectMetadata : null;
    /// <inheritdoc />
    public virtual IS3DeleteObjectAclService? DeleteObjectAclService => DeleteObjectAcl != null ? _ObjectMetadata : null;
}
