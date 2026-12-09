# SharpS3 Operations

The `ISharpS3Client` interface exposes the following strongly-typed S3 operations. Each operation below links to a dedicated example page.

## Service Operations

| Operation | Method | Example |
| --- | --- | --- |
| List-Buckets | `ListBucketsAsync` | [ListBuckets.md](ListBuckets.md) |

## Bucket Operations

| Operation | Method | Example |
| --- | --- | --- |
| Create-Bucket | `CreateBucketAsync` | [CreateBucket.md](CreateBucket.md) |
| Delete-Bucket | `DeleteBucketAsync` | [DeleteBucket.md](DeleteBucket.md) |
| Bucket-Exists | `BucketExistsAsync` | [BucketExists.md](BucketExists.md) |
| Get-Bucket-Location | `GetBucketLocationAsync` | [GetBucketLocation.md](GetBucketLocation.md) |
| Get-Bucket-Acl | `GetBucketAclAsync` | [GetBucketAcl.md](GetBucketAcl.md) |
| Set-Bucket-Acl | `SetBucketAclAsync` | [SetBucketAcl.md](SetBucketAcl.md) |
| Get-Bucket-Tags | `GetBucketTagsAsync` | [GetBucketTags.md](GetBucketTags.md) |
| Set-Bucket-Tags | `SetBucketTagsAsync` | [SetBucketTags.md](SetBucketTags.md) |
| Delete-Bucket-Tags | `DeleteBucketTagsAsync` | [DeleteBucketTags.md](DeleteBucketTags.md) |
| Get-Bucket-Versioning | `GetBucketVersioningAsync` | [GetBucketVersioning.md](GetBucketVersioning.md) |
| Set-Bucket-Versioning | `SetBucketVersioningAsync` | [SetBucketVersioning.md](SetBucketVersioning.md) |
| Get/Set-Bucket-Object-Lock | `GetBucketObjectLockConfigurationAsync`, `SetBucketObjectLockConfigurationAsync` | [Backend limitations](../Storage/InMemoryBackend.md#object-lock) |
| Get-Bucket-Website | `GetBucketWebsiteAsync` | [GetBucketWebsite.md](GetBucketWebsite.md) |
| Set-Bucket-Website | `SetBucketWebsiteAsync` | [SetBucketWebsite.md](SetBucketWebsite.md) |
| Delete-Bucket-Website | `DeleteBucketWebsiteAsync` | [DeleteBucketWebsite.md](DeleteBucketWebsite.md) |
| Get-Bucket-Logging | `GetBucketLoggingAsync` | [GetBucketLogging.md](GetBucketLogging.md) |
| Set-Bucket-Logging | `SetBucketLoggingAsync` | [SetBucketLogging.md](SetBucketLogging.md) |
| Get/Put/Delete-Bucket-Policy | `GetBucketPolicyAsync`, `PutBucketPolicyAsync`, `DeleteBucketPolicyAsync` | [BucketPolicy.md](BucketPolicy.md) |

## Object Operations

| Operation | Method | Example |
| --- | --- | --- |
| Get-Object | `GetObjectAsync` | [GetObject.md](GetObject.md) |
| Get-Object-Version | `GetObjectVersionAsync` | [ObjectVersions.md](ObjectVersions.md) |
| Put-Object | `PutObjectAsync` | [PutObject.md](PutObject.md) |
| Head-Object | `HeadObjectAsync` | [HeadObject.md](HeadObject.md) |
| Head-Object-Version | `HeadObjectVersionAsync` | [ObjectVersions.md](ObjectVersions.md) |
| Object-Exists | `ObjectExistsAsync` | [ObjectExists.md](ObjectExists.md) |
| Delete-Object | `DeleteObjectAsync` | [DeleteObject.md](DeleteObject.md) |
| Delete-Object-Version | `DeleteObjectVersionAsync` | [ObjectVersions.md](ObjectVersions.md) |
| Delete-Objects | `DeleteObjectsAsync` | [DeleteObjects.md](DeleteObjects.md) |
| Copy-Object | `CopyObjectAsync` | [CopyObject.md](CopyObject.md) |
| Copy-Object-Version | `CopyObjectAsync` (with `sourceVersionId`) | [CopyObject.md](CopyObject.md#copy-a-specific-object-version) |
| List-Objects-V2 | `ListObjectsV2Async` | [ListObjectsV2.md](ListObjectsV2.md) |
| List-Object-Versions | `ListObjectVersionsAsync` | [ObjectVersions.md](ObjectVersions.md) |
| List-All-Objects | `ListAllObjectsAsync` | [ListAllObjects.md](ListAllObjects.md) |
| Get-Object-Tags | `GetObjectTagsAsync` | [GetObjectTags.md](GetObjectTags.md) |
| Get-Object-Tags-Version | `GetObjectTagsAsync` (with `versionId`) | Version-specific overload accepts `versionId`. |
| Set-Object-Tags | `SetObjectTagsAsync` | [SetObjectTags.md](SetObjectTags.md) |
| Set-Object-Tags-Version | `SetObjectTagsAsync` (with `versionId`) | Version-specific overload accepts `versionId`. |
| Delete-Object-Tags | `DeleteObjectTagsAsync` | [DeleteObjectTags.md](DeleteObjectTags.md) |
| Delete-Object-Tags-Version | `DeleteObjectTagsAsync` (with `versionId`) | Version-specific overload accepts `versionId`. |
| Get-Object-Acl | `GetObjectAclAsync` | [GetObjectAcl.md](GetObjectAcl.md) |
| Get-Object-Acl-Version | `GetObjectAclAsync` (with `versionId`) | Version-specific overload accepts `versionId`. |
| Set-Object-Acl | `SetObjectAclAsync` | [SetObjectAcl.md](SetObjectAcl.md) |
| Set-Object-Acl-Version | `SetObjectAclAsync` (with `versionId`) | Version-specific overload accepts `versionId`. |
| Get/Set-Legal-Hold | `GetObjectLegalHoldAsync`, `SetObjectLegalHoldAsync` | Version-specific overloads accept `versionId`. |
| Get/Set-Retention | `GetObjectRetentionAsync`, `SetObjectRetentionAsync` | Version-specific overloads accept `versionId`. |

The SharpS3 client does not currently expose Object Lock headers on PUT, copy, or multipart initiation.
Use an S3 client that supports those headers when protection must be attached atomically at creation.

## High-Level Convenience & Presigned URLs

| Operation | Method | Example |
| --- | --- | --- |
| Upload-File | `UploadFileAsync` | [UploadFile.md](UploadFile.md) |
| Download-File | `DownloadFileAsync` | [DownloadFile.md](DownloadFile.md) |
| Generate-Presigned-Url | `GeneratePresignedUrl` | [GeneratePresignedUrl.md](GeneratePresignedUrl.md) |

## Multipart Upload Operations

| Operation | Method | Example |
| --- | --- | --- |
| Initiate-Multipart-Upload | `InitiateMultipartUploadAsync` | [InitiateMultipartUpload.md](InitiateMultipartUpload.md) |
| Upload-Part | `UploadPartAsync` | [UploadPart.md](UploadPart.md) |
| Complete-Multipart-Upload | `CompleteMultipartUploadAsync` | [CompleteMultipartUpload.md](CompleteMultipartUpload.md) |
| Abort-Multipart-Upload | `AbortMultipartUploadAsync` | [AbortMultipartUpload.md](AbortMultipartUpload.md) |
