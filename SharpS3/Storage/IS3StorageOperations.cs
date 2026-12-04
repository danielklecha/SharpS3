namespace SharpS3.Storage;

using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Models;
using SharpS3.Protocol;

/// <summary>Provides the ListBuckets storage operation.</summary>
public interface IS3ListBucketsService
{
    /// <summary>Executes the ListBuckets operation.</summary>
    Task<ListAllMyBucketsResult> ListBucketsAsync(IS3Request request, CancellationToken cancellationToken = default);
}

/// <summary>Provides the BucketExists storage operation.</summary>
public interface IS3BucketExistsService
{
    /// <summary>Executes the BucketExists operation.</summary>
    Task<bool> BucketExistsAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the CreateBucket storage operation.</summary>
public interface IS3CreateBucketService
{
    /// <summary>Executes the CreateBucket operation.</summary>
    Task CreateBucketAsync(string bucket, CreateBucketConfiguration? configuration, CancellationToken cancellationToken = default);
}

/// <summary>Provides the DeleteBucket storage operation.</summary>
public interface IS3DeleteBucketService
{
    /// <summary>Executes the DeleteBucket operation.</summary>
    Task DeleteBucketAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the GetBucketLocation storage operation.</summary>
public interface IS3GetBucketLocationService
{
    /// <summary>Executes the GetBucketLocation operation.</summary>
    Task<LocationConstraint> GetBucketLocationAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the ListObjects storage operation.</summary>
public interface IS3ListObjectsService
{
    /// <summary>Executes the ListObjects operation.</summary>
    Task<ListBucketResult> ListObjectsAsync(string bucket, S3Request request, CancellationToken cancellationToken = default);
}

/// <summary>Provides the ListObjectVersions storage operation.</summary>
public interface IS3ListObjectVersionsService
{
    /// <summary>Executes the ListObjectVersions operation.</summary>
    Task<ListVersionsResult> ListObjectVersionsAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the ListMultipartUploads storage operation.</summary>
public interface IS3ListMultipartUploadsService
{
    /// <summary>Executes the ListMultipartUploads operation.</summary>
    Task<ListMultipartUploadsResult> ListMultipartUploadsAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the GetBucketAcl storage operation.</summary>
public interface IS3GetBucketAclService
{
    /// <summary>Executes the GetBucketAcl operation.</summary>
    Task<AccessControlPolicy> GetBucketAclAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the SetBucketAcl storage operation.</summary>
public interface IS3SetBucketAclService
{
    /// <summary>Executes the SetBucketAcl operation.</summary>
    Task SetBucketAclAsync(string bucket, AccessControlPolicy acl, CancellationToken cancellationToken = default);
}

/// <summary>Provides the DeleteBucketAcl storage operation.</summary>
public interface IS3DeleteBucketAclService
{
    /// <summary>Executes the DeleteBucketAcl operation.</summary>
    Task DeleteBucketAclAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the GetBucketTags storage operation.</summary>
public interface IS3GetBucketTagsService
{
    /// <summary>Executes the GetBucketTags operation.</summary>
    Task<Tagging> GetBucketTagsAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the SetBucketTags storage operation.</summary>
public interface IS3SetBucketTagsService
{
    /// <summary>Executes the SetBucketTags operation.</summary>
    Task SetBucketTagsAsync(string bucket, Tagging tags, CancellationToken cancellationToken = default);
}

/// <summary>Provides the DeleteBucketTags storage operation.</summary>
public interface IS3DeleteBucketTagsService
{
    /// <summary>Executes the DeleteBucketTags operation.</summary>
    Task DeleteBucketTagsAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the GetBucketPolicy storage operation.</summary>
public interface IS3GetBucketPolicyService
{
    /// <summary>Executes the GetBucketPolicy operation.</summary>
    Task<string> GetBucketPolicyAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the PutBucketPolicy storage operation.</summary>
public interface IS3PutBucketPolicyService
{
    /// <summary>Executes the PutBucketPolicy operation.</summary>
    Task PutBucketPolicyAsync(string bucket, string policy, CancellationToken cancellationToken = default);
}

/// <summary>Provides the DeleteBucketPolicy storage operation.</summary>
public interface IS3DeleteBucketPolicyService
{
    /// <summary>Executes the DeleteBucketPolicy operation.</summary>
    Task DeleteBucketPolicyAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the GetBucketVersioning storage operation.</summary>
public interface IS3GetBucketVersioningService
{
    /// <summary>Executes the GetBucketVersioning operation.</summary>
    Task<VersioningConfiguration> GetBucketVersioningAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the SetBucketVersioning storage operation.</summary>
public interface IS3SetBucketVersioningService
{
    /// <summary>Executes the SetBucketVersioning operation.</summary>
    Task SetBucketVersioningAsync(string bucket, VersioningConfiguration configuration, CancellationToken cancellationToken = default);
}

/// <summary>Provides the GetBucketWebsite storage operation.</summary>
public interface IS3GetBucketWebsiteService
{
    /// <summary>Executes the GetBucketWebsite operation.</summary>
    Task<WebsiteConfiguration> GetBucketWebsiteAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the SetBucketWebsite storage operation.</summary>
public interface IS3SetBucketWebsiteService
{
    /// <summary>Executes the SetBucketWebsite operation.</summary>
    Task SetBucketWebsiteAsync(string bucket, WebsiteConfiguration configuration, CancellationToken cancellationToken = default);
}

/// <summary>Provides the DeleteBucketWebsite storage operation.</summary>
public interface IS3DeleteBucketWebsiteService
{
    /// <summary>Executes the DeleteBucketWebsite operation.</summary>
    Task DeleteBucketWebsiteAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the GetBucketLogging storage operation.</summary>
public interface IS3GetBucketLoggingService
{
    /// <summary>Executes the GetBucketLogging operation.</summary>
    Task<BucketLoggingStatus> GetBucketLoggingAsync(string bucket, CancellationToken cancellationToken = default);
}

/// <summary>Provides the SetBucketLogging storage operation.</summary>
public interface IS3SetBucketLoggingService
{
    /// <summary>Executes the SetBucketLogging operation.</summary>
    Task SetBucketLoggingAsync(string bucket, BucketLoggingStatus logging, CancellationToken cancellationToken = default);
}

/// <summary>Provides the GetObjectMetadata storage operation.</summary>
public interface IS3GetObjectMetadataService
{
    /// <summary>Executes the GetObjectMetadata operation.</summary>
    Task<ObjectMetadata?> GetObjectMetadataAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default);
}

/// <summary>Provides the GetObject storage operation.</summary>
public interface IS3GetObjectService
{
    /// <summary>Executes the GetObject operation.</summary>
    Task<S3ObjectPayload> GetObjectAsync(string bucket, string key, long? rangeStart = null, long? rangeEnd = null, string? versionId = null, CancellationToken cancellationToken = default);
}

/// <summary>Provides the PutObject storage operation.</summary>
public interface IS3PutObjectService
{
    /// <summary>Executes the PutObject operation.</summary>
    Task<string> PutObjectAsync(
        string bucket,
        string key,
        Stream data,
        long contentLength,
        string? contentType,
        Dictionary<string, string>? metadata = null,
        string? serverSideEncryption = null,
        string? serverSideEncryptionCustomerAlgorithm = null,
        string? serverSideEncryptionCustomerKey = null,
        string? serverSideEncryptionCustomerKeyMd5 = null,
        string? serverSideEncryptionAwsKmsKeyId = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Provides the DeleteObject storage operation.</summary>
public interface IS3DeleteObjectService
{
    /// <summary>Executes the DeleteObject operation.</summary>
    Task DeleteObjectAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default);
}

/// <summary>Provides the DeleteMultipleObjects storage operation.</summary>
public interface IS3DeleteMultipleObjectsService
{
    /// <summary>Executes the DeleteMultipleObjects operation.</summary>
    Task<DeleteResult> DeleteMultipleObjectsAsync(string bucket, DeleteMultiple request, CancellationToken cancellationToken = default);
}

/// <summary>Provides the CopyObject storage operation.</summary>
public interface IS3CopyObjectService
{
    /// <summary>Executes the CopyObject operation.</summary>
    Task<CopyObjectResult> CopyObjectAsync(
        string srcBucket,
        string srcKey,
        string destBucket,
        string destKey,
        string? sourceVersionId = null,
        string? serverSideEncryption = null,
        string? serverSideEncryptionCustomerAlgorithm = null,
        string? serverSideEncryptionCustomerKey = null,
        string? serverSideEncryptionCustomerKeyMd5 = null,
        string? serverSideEncryptionAwsKmsKeyId = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Provides the CopyObjectWithMetadata storage operation.</summary>
public interface IS3CopyObjectWithMetadataService
{
    /// <summary>Executes the CopyObjectWithMetadata operation.</summary>
    Task<CopyObjectResult> CopyObjectAsync(
        string srcBucket,
        string srcKey,
        string destBucket,
        string destKey,
        Dictionary<string, string>? metadata,
        string? sourceVersionId = null,
        string? serverSideEncryption = null,
        string? serverSideEncryptionCustomerAlgorithm = null,
        string? serverSideEncryptionCustomerKey = null,
        string? serverSideEncryptionCustomerKeyMd5 = null,
        string? serverSideEncryptionAwsKmsKeyId = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Provides the CreateMultipartUpload storage operation.</summary>
public interface IS3CreateMultipartUploadService
{
    /// <summary>Executes the CreateMultipartUpload operation.</summary>
    Task<InitiateMultipartUploadResult> CreateMultipartUploadAsync(string bucket, string key, CancellationToken cancellationToken = default);
}

/// <summary>Provides the UploadPart storage operation.</summary>
public interface IS3UploadPartService
{
    /// <summary>Executes the UploadPart operation.</summary>
    Task<string> UploadPartAsync(string bucket, string key, string uploadId, int partNumber, Stream data, long contentLength, CancellationToken cancellationToken = default);
}

/// <summary>Provides the CompleteMultipartUpload storage operation.</summary>
public interface IS3CompleteMultipartUploadService
{
    /// <summary>Executes the CompleteMultipartUpload operation.</summary>
    Task<CompleteMultipartUploadResult> CompleteMultipartUploadAsync(string bucket, string key, string uploadId, CompleteMultipartUpload parts, CancellationToken cancellationToken = default);
}

/// <summary>Provides the AbortMultipartUpload storage operation.</summary>
public interface IS3AbortMultipartUploadService
{
    /// <summary>Executes the AbortMultipartUpload operation.</summary>
    Task AbortMultipartUploadAsync(string bucket, string key, string uploadId, CancellationToken cancellationToken = default);
}

/// <summary>Provides the ListParts storage operation.</summary>
public interface IS3ListPartsService
{
    /// <summary>Executes the ListParts operation.</summary>
    Task<ListPartsResult> ListPartsAsync(string bucket, string key, string uploadId, CancellationToken cancellationToken = default);
}

/// <summary>Provides the UploadPartCopy storage operation.</summary>
public interface IS3UploadPartCopyService
{
    /// <summary>Executes the UploadPartCopy operation.</summary>
    Task<CopyPartResult> UploadPartCopyAsync(string srcBucket, string srcKey, string destBucket, string destKey, string uploadId, int partNumber, string? sourceVersionId = null, long? rangeStart = null, long? rangeEnd = null, CancellationToken cancellationToken = default);
}

/// <summary>Provides the GetObjectTags storage operation.</summary>
public interface IS3GetObjectTagsService
{
    /// <summary>Executes the GetObjectTags operation.</summary>
    Task<Tagging> GetObjectTagsAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default);
}

/// <summary>Provides the SetObjectTags storage operation.</summary>
public interface IS3SetObjectTagsService
{
    /// <summary>Executes the SetObjectTags operation.</summary>
    Task SetObjectTagsAsync(string bucket, string key, Tagging tags, string? versionId = null, CancellationToken cancellationToken = default);
}

/// <summary>Provides the DeleteObjectTags storage operation.</summary>
public interface IS3DeleteObjectTagsService
{
    /// <summary>Executes the DeleteObjectTags operation.</summary>
    Task DeleteObjectTagsAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default);
}

/// <summary>Provides the GetLegalHold storage operation.</summary>
public interface IS3GetLegalHoldService
{
    /// <summary>Executes the GetLegalHold operation.</summary>
    Task<LegalHold> GetLegalHoldAsync(string bucket, string key, CancellationToken cancellationToken = default);
}

/// <summary>Provides the SetLegalHold storage operation.</summary>
public interface IS3SetLegalHoldService
{
    /// <summary>Executes the SetLegalHold operation.</summary>
    Task SetLegalHoldAsync(string bucket, string key, LegalHold legalHold, CancellationToken cancellationToken = default);
}

/// <summary>Provides the GetRetention storage operation.</summary>
public interface IS3GetRetentionService
{
    /// <summary>Executes the GetRetention operation.</summary>
    Task<Retention> GetRetentionAsync(string bucket, string key, CancellationToken cancellationToken = default);
}

/// <summary>Provides the SetRetention storage operation.</summary>
public interface IS3SetRetentionService
{
    /// <summary>Executes the SetRetention operation.</summary>
    Task SetRetentionAsync(string bucket, string key, Retention retention, CancellationToken cancellationToken = default);
}

/// <summary>Provides the GetObjectAcl storage operation.</summary>
public interface IS3GetObjectAclService
{
    /// <summary>Executes the GetObjectAcl operation.</summary>
    Task<AccessControlPolicy> GetObjectAclAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default);
}

/// <summary>Provides the SetObjectAcl storage operation.</summary>
public interface IS3SetObjectAclService
{
    /// <summary>Executes the SetObjectAcl operation.</summary>
    Task SetObjectAclAsync(string bucket, string key, AccessControlPolicy acl, string? versionId = null, CancellationToken cancellationToken = default);
}

/// <summary>Provides the DeleteObjectAcl storage operation.</summary>
public interface IS3DeleteObjectAclService
{
    /// <summary>Executes the DeleteObjectAcl operation.</summary>
    Task DeleteObjectAclAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default);
}

internal interface IS3BucketOperationProvider :
    IS3ListBucketsService,
    IS3BucketExistsService,
    IS3CreateBucketService,
    IS3DeleteBucketService,
    IS3GetBucketLocationService,
    IS3ListObjectsService,
    IS3ListObjectVersionsService,
    IS3ListMultipartUploadsService
{
}

internal interface IS3ObjectDataOperationProvider :
    IS3GetObjectMetadataService,
    IS3GetObjectService,
    IS3PutObjectService,
    IS3DeleteObjectService,
    IS3DeleteMultipleObjectsService,
    IS3CopyObjectService,
    IS3CopyObjectWithMetadataService
{
}

internal interface IS3ObjectLockOperationProvider :
    IS3GetLegalHoldService,
    IS3SetLegalHoldService,
    IS3GetRetentionService,
    IS3SetRetentionService
{
}

internal interface IS3MultipartOperationProvider :
    IS3CreateMultipartUploadService,
    IS3UploadPartService,
    IS3CompleteMultipartUploadService,
    IS3AbortMultipartUploadService,
    IS3ListPartsService,
    IS3UploadPartCopyService
{
}

internal interface IS3ObjectMetadataOperationProvider :
    IS3GetObjectTagsService,
    IS3SetObjectTagsService,
    IS3DeleteObjectTagsService,
    IS3GetObjectAclService,
    IS3SetObjectAclService,
    IS3DeleteObjectAclService
{
}

internal interface IS3BucketMetadataOperationProvider :
    IS3GetBucketAclService,
    IS3SetBucketAclService,
    IS3DeleteBucketAclService,
    IS3GetBucketTagsService,
    IS3SetBucketTagsService,
    IS3DeleteBucketTagsService,
    IS3GetBucketVersioningService,
    IS3SetBucketVersioningService,
    IS3GetBucketWebsiteService,
    IS3SetBucketWebsiteService,
    IS3DeleteBucketWebsiteService,
    IS3GetBucketLoggingService,
    IS3SetBucketLoggingService
{
}

