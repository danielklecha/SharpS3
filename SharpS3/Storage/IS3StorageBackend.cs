namespace SharpS3.Storage;

/// <summary>
/// Pluggable storage backend interface for S3 operations.
/// Consumers implement this interface to back S3 with memory, filesystem, databases, or blob stores.
/// </summary>
/// <remarks>
/// Service availability and capability guarantees must remain stable while the backend is in use,
/// including across requests belonging to the same multipart upload.
/// </remarks>
public interface IS3StorageBackend
{
    /// <summary>Gets cross-cutting storage guarantees, or null when none are supported.</summary>
    IS3StorageCapabilities? StorageCapabilities { get; }

    /// <summary>Gets bounded listing operations, or null when only unbounded listing is available.</summary>
    IS3StorageBackendListingLimits? ListingLimits { get; }

    /// <summary>Gets version-specific Object Lock operations, or null when unsupported.</summary>
    IS3ObjectLockBackend? ObjectLock { get; }

    /// <summary>Gets atomic checksum PUT operations, or null when unsupported.</summary>
    IS3ChecksumPutBackend? ChecksumPut { get; }

    /// <summary>Gets multipart checksum operations, or null when unsupported.</summary>
    IS3MultipartChecksumBackend? MultipartChecksums { get; }

    /// <summary>Gets multipart creation with persisted object attributes, or null when unsupported.</summary>
    IS3MultipartUploadOptionsBackend? MultipartUploadOptions { get; }

    /// <summary>Gets archive restore operations, or null when unsupported.</summary>
    IS3ObjectRestoreBackend? ObjectRestore { get; }

    /// <summary>Gets the ListBuckets operation, or null when unsupported.</summary>
    IS3ListBucketsService? ListBucketsService { get; }

    /// <summary>Gets the BucketExists operation, or null when unsupported.</summary>
    IS3BucketExistsService? BucketExistsService { get; }

    /// <summary>Gets the CreateBucket operation, or null when unsupported.</summary>
    IS3CreateBucketService? CreateBucketService { get; }

    /// <summary>Gets the DeleteBucket operation, or null when unsupported.</summary>
    IS3DeleteBucketService? DeleteBucketService { get; }

    /// <summary>Gets the GetBucketLocation operation, or null when unsupported.</summary>
    IS3GetBucketLocationService? GetBucketLocationService { get; }

    /// <summary>Gets the ListObjects operation, or null when unsupported.</summary>
    IS3ListObjectsService? ListObjectsService { get; }

    /// <summary>Gets the ListObjectVersions operation, or null when unsupported.</summary>
    IS3ListObjectVersionsService? ListObjectVersionsService { get; }

    /// <summary>Gets the ListMultipartUploads operation, or null when unsupported.</summary>
    IS3ListMultipartUploadsService? ListMultipartUploadsService { get; }

    /// <summary>Gets the GetBucketAcl operation, or null when unsupported.</summary>
    IS3GetBucketAclService? GetBucketAclService { get; }

    /// <summary>Gets the SetBucketAcl operation, or null when unsupported.</summary>
    IS3SetBucketAclService? SetBucketAclService { get; }

    /// <summary>Gets the DeleteBucketAcl operation, or null when unsupported.</summary>
    IS3DeleteBucketAclService? DeleteBucketAclService { get; }

    /// <summary>Gets the GetBucketTags operation, or null when unsupported.</summary>
    IS3GetBucketTagsService? GetBucketTagsService { get; }

    /// <summary>Gets the SetBucketTags operation, or null when unsupported.</summary>
    IS3SetBucketTagsService? SetBucketTagsService { get; }

    /// <summary>Gets the DeleteBucketTags operation, or null when unsupported.</summary>
    IS3DeleteBucketTagsService? DeleteBucketTagsService { get; }

    /// <summary>Gets the GetBucketVersioning operation, or null when unsupported.</summary>
    IS3GetBucketVersioningService? GetBucketVersioningService { get; }

    /// <summary>Gets the SetBucketVersioning operation, or null when unsupported.</summary>
    IS3SetBucketVersioningService? SetBucketVersioningService { get; }

    /// <summary>Gets the GetBucketWebsite operation, or null when unsupported.</summary>
    IS3GetBucketWebsiteService? GetBucketWebsiteService { get; }

    /// <summary>Gets the SetBucketWebsite operation, or null when unsupported.</summary>
    IS3SetBucketWebsiteService? SetBucketWebsiteService { get; }

    /// <summary>Gets the DeleteBucketWebsite operation, or null when unsupported.</summary>
    IS3DeleteBucketWebsiteService? DeleteBucketWebsiteService { get; }

    /// <summary>Gets the GetBucketPolicy operation, or null when unsupported.</summary>
    IS3GetBucketPolicyService? GetBucketPolicyService { get; }

    /// <summary>Gets the PutBucketPolicy operation, or null when unsupported.</summary>
    IS3PutBucketPolicyService? PutBucketPolicyService { get; }

    /// <summary>Gets the DeleteBucketPolicy operation, or null when unsupported.</summary>
    IS3DeleteBucketPolicyService? DeleteBucketPolicyService { get; }

    /// <summary>Gets the GetBucketLogging operation, or null when unsupported.</summary>
    IS3GetBucketLoggingService? GetBucketLoggingService { get; }

    /// <summary>Gets the SetBucketLogging operation, or null when unsupported.</summary>
    IS3SetBucketLoggingService? SetBucketLoggingService { get; }

    /// <summary>Gets the GetObjectMetadata operation, or null when unsupported.</summary>
    IS3GetObjectMetadataService? GetObjectMetadataService { get; }

    /// <summary>Gets the GetObject operation, or null when unsupported.</summary>
    IS3GetObjectService? GetObjectService { get; }

    /// <summary>Gets the PutObject operation, or null when unsupported.</summary>
    IS3PutObjectService? PutObjectService { get; }

    /// <summary>Gets the DeleteObject operation, or null when unsupported.</summary>
    IS3DeleteObjectService? DeleteObjectService { get; }

    /// <summary>Gets the DeleteMultipleObjects operation, or null when unsupported.</summary>
    IS3DeleteMultipleObjectsService? DeleteMultipleObjectsService { get; }

    /// <summary>Gets the CopyObject operation, or null when unsupported.</summary>
    IS3CopyObjectService? CopyObjectService { get; }

    /// <summary>Gets the CopyObjectWithMetadata operation, or null when unsupported.</summary>
    IS3CopyObjectWithMetadataService? CopyObjectWithMetadataService { get; }

    /// <summary>Gets the CreateMultipartUpload operation, or null when unsupported.</summary>
    IS3CreateMultipartUploadService? CreateMultipartUploadService { get; }

    /// <summary>Gets the UploadPart operation, or null when unsupported.</summary>
    IS3UploadPartService? UploadPartService { get; }

    /// <summary>Gets the CompleteMultipartUpload operation, or null when unsupported.</summary>
    IS3CompleteMultipartUploadService? CompleteMultipartUploadService { get; }

    /// <summary>Gets the AbortMultipartUpload operation, or null when unsupported.</summary>
    IS3AbortMultipartUploadService? AbortMultipartUploadService { get; }

    /// <summary>Gets the ListParts operation, or null when unsupported.</summary>
    IS3ListPartsService? ListPartsService { get; }

    /// <summary>Gets the UploadPartCopy operation, or null when unsupported.</summary>
    IS3UploadPartCopyService? UploadPartCopyService { get; }

    /// <summary>Gets the GetObjectTags operation, or null when unsupported.</summary>
    IS3GetObjectTagsService? GetObjectTagsService { get; }

    /// <summary>Gets the SetObjectTags operation, or null when unsupported.</summary>
    IS3SetObjectTagsService? SetObjectTagsService { get; }

    /// <summary>Gets the DeleteObjectTags operation, or null when unsupported.</summary>
    IS3DeleteObjectTagsService? DeleteObjectTagsService { get; }

    /// <summary>Gets the GetLegalHold operation, or null when unsupported.</summary>
    IS3GetLegalHoldService? GetLegalHoldService { get; }

    /// <summary>Gets the SetLegalHold operation, or null when unsupported.</summary>
    IS3SetLegalHoldService? SetLegalHoldService { get; }

    /// <summary>Gets the GetRetention operation, or null when unsupported.</summary>
    IS3GetRetentionService? GetRetentionService { get; }

    /// <summary>Gets the SetRetention operation, or null when unsupported.</summary>
    IS3SetRetentionService? SetRetentionService { get; }

    /// <summary>Gets the GetObjectAcl operation, or null when unsupported.</summary>
    IS3GetObjectAclService? GetObjectAclService { get; }

    /// <summary>Gets the SetObjectAcl operation, or null when unsupported.</summary>
    IS3SetObjectAclService? SetObjectAclService { get; }

    /// <summary>Gets the DeleteObjectAcl operation, or null when unsupported.</summary>
    IS3DeleteObjectAclService? DeleteObjectAclService { get; }
}
