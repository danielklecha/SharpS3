# Custom Storage Backend

SharpS3 makes it straightforward to bridge Amazon S3 requests to any custom persistence mechanism—such as Azure Blob Storage, Google Cloud Storage, MongoDB GridFS, SQLite, or relational databases—by implementing the `IS3StorageBackend` interface.

---

## 1. Implementing `IS3StorageBackend`

To create a custom backend, expose the operation services you support through `IS3StorageBackend`.
Deriving from `S3StorageBackendBase` leaves all services null by default, so a provider can override only
the operations it implements.

The code below is an illustrative skeleton, **not a working or safe backend**. In particular, its placeholder
responses and no-op methods do not persist data. Replace them with real implementations or reject unsupported
operations explicitly; do not deploy the example as written.

Backends must stage writes and parts and clean up their own failed operations without deleting an existing or
concurrently written object or part. The dispatcher verifies supported upload checksums and supplied payload hashes before invoking the backend,
but does not roll back backend failures. Implement Object Lock only if holds and retention are actually enforced
across overwrite, deletion and version operations; otherwise reject its operations with `NotImplemented`.
To support bucket configuration, version-specific operations, and Object Lock upload/copy headers, expose
an `IS3ObjectLockBackend` through `ObjectLock`. Without that service, the dispatcher rejects those controls. Governance bypass
and event hold request headers are rejected.

Use `StorageCapabilities` to declare cross-cutting guarantees such as versioning, and expose `ChecksumPut` only
when a previously verified PUT checksum can be committed with the object and returned on subsequent reads.
`ObjectLockPolicy` contains reusable rules, but applying them outside the backend's atomic mutation boundary
does not enforce Object Lock. The caller of `IS3ChecksumPutBackend` must verify the checksum first.
For multipart checksums, expose an `IS3MultipartChecksumBackend` through `MultipartChecksums`.
The backend must atomically associate each checksum with its part, validate a stable part set before
committing, and persist the completed checksum alongside the object. `MultipartChecksumService` and
`ChecksumCalculator` provide shared calculation and validation rules but do not supply transactional storage.

```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;

public class AzureBlobStorageBackend : S3StorageBackendBase, IS3ListBucketsService
{
    public override IS3ListBucketsService? ListBucketsService => null;

    // Inject Azure BlobServiceClient or database connection
    public AzureBlobStorageBackend(/* Azure clients */)
    {
    }

    #region Service Operations

    public async Task<ListAllMyBucketsResult> ListBucketsAsync(IS3Request request, CancellationToken cancellationToken = default)
    {
        var result = new ListAllMyBucketsResult
        {
            Owner = new Owner { Id = "custom-owner", DisplayName = "Custom" },
            Buckets = new Buckets()
        };

        // Enumerate containers / buckets
        result.Buckets.BucketList.Add(new Bucket { Name = "my-bucket", CreationDate = DateTime.UtcNow });
        return result;
    }

    #endregion

    #region Bucket Operations

    public Task<bool> BucketExistsAsync(string bucket, CancellationToken cancellationToken = default)
    {
        // Check container existence
        return Task.FromResult(true);
    }

    public Task CreateBucketAsync(string bucket, CreateBucketConfiguration? configuration, CancellationToken cancellationToken = default)
    {
        // Create container
        return Task.CompletedTask;
    }

    public Task DeleteBucketAsync(string bucket, CancellationToken cancellationToken = default)
    {
        // Delete container
        return Task.CompletedTask;
    }

    public Task<LocationConstraint> GetBucketLocationAsync(string bucket, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(new LocationConstraint { Value = "us-east-1" });
    }

    public Task<ListBucketResult> ListObjectsAsync(string bucket, S3Request request, CancellationToken cancellationToken = default)
    {
        // List blobs under prefix
        return Task.FromResult(new ListBucketResult { Name = bucket, KeyCount = 0 });
    }

    // ... Implement remaining bucket operations (ACL, Tags, Versioning, Website, Logging) ...

    #endregion

    #region Object Operations

    public async Task<S3ObjectPayload> GetObjectAsync(
        string bucket,
        string key,
        long? rangeStart = null,
        long? rangeEnd = null,
        string? versionId = null,
        CancellationToken cancellationToken = default)
    {
        // Download blob stream or range
        Stream blobStream = /* download from blob storage */ Stream.Null;

        return new S3ObjectPayload
        {
            Stream = blobStream,
            ContentLength = 1024,
            ContentType = "application/octet-stream",
            ETag = "\"etag-12345\"",
            LastModified = DateTime.UtcNow
        };
    }

    public async Task<string> PutObjectAsync(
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
        CancellationToken cancellationToken = default)
    {
        // Upload data stream to blob storage
        string computedEtag = "\"computed-md5-or-etag\"";
        return computedEtag;
    }

    public Task<ObjectMetadata?> GetObjectMetadataAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        // Return blob properties without downloading payload
        return Task.FromResult<ObjectMetadata?>(new ObjectMetadata
        {
            Key = key,
            Size = 1024,
            ETag = "\"etag-12345\"",
            LastModified = DateTime.UtcNow
        });
    }

    public Task DeleteObjectAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        // Delete blob
        return Task.CompletedTask;
    }

    public Task<DeleteResult> DeleteMultipleObjectsAsync(string bucket, DeleteMultiple request, CancellationToken cancellationToken = default)
    {
        var result = new DeleteResult();
        foreach (var obj in request.Objects)
        {
            result.Deleted.Add(new Deleted { Key = obj.Key });
        }
        return Task.FromResult(result);
    }

    public Task<CopyObjectResult> CopyObjectAsync(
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
        CancellationToken cancellationToken = default)
        => CopyObjectAsync(
            srcBucket, srcKey, destBucket, destKey, metadata: null,
            sourceVersionId: sourceVersionId,
            serverSideEncryption: serverSideEncryption,
            serverSideEncryptionCustomerAlgorithm: serverSideEncryptionCustomerAlgorithm,
            serverSideEncryptionCustomerKey: serverSideEncryptionCustomerKey,
            serverSideEncryptionCustomerKeyMd5: serverSideEncryptionCustomerKeyMd5,
            serverSideEncryptionAwsKmsKeyId: serverSideEncryptionAwsKmsKeyId,
            cancellationToken: cancellationToken);

    public Task<CopyObjectResult> CopyObjectAsync(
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
        CancellationToken cancellationToken = default)
    {
        // Copy the object, applying replacement metadata when supplied.
        return Task.FromResult(new CopyObjectResult
        {
            ETag = "\"copy-etag\"",
            LastModified = DateTime.UtcNow
        });
    }

    // ... Implement Multipart, Tagging, and Locking operations ...
    #endregion

    // Reject unsupported optional S3 features rather than fabricating successful responses.
    public Task<ListVersionsResult> ListObjectVersionsAsync(string bucket, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<ListMultipartUploadsResult> ListMultipartUploadsAsync(string bucket, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<AccessControlPolicy> GetBucketAclAsync(string bucket, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task SetBucketAclAsync(string bucket, AccessControlPolicy acl, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task DeleteBucketAclAsync(string bucket, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<Tagging> GetBucketTagsAsync(string bucket, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task SetBucketTagsAsync(string bucket, Tagging tags, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task DeleteBucketTagsAsync(string bucket, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<VersioningConfiguration> GetBucketVersioningAsync(string bucket, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task SetBucketVersioningAsync(string bucket, VersioningConfiguration configuration, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<WebsiteConfiguration> GetBucketWebsiteAsync(string bucket, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task SetBucketWebsiteAsync(string bucket, WebsiteConfiguration configuration, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task DeleteBucketWebsiteAsync(string bucket, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<BucketLoggingStatus> GetBucketLoggingAsync(string bucket, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task SetBucketLoggingAsync(string bucket, BucketLoggingStatus logging, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<InitiateMultipartUploadResult> CreateMultipartUploadAsync(string bucket, string key, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<string> UploadPartAsync(string bucket, string key, string uploadId, int partNumber, Stream data, long contentLength, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<CompleteMultipartUploadResult> CompleteMultipartUploadAsync(string bucket, string key, string uploadId, CompleteMultipartUpload parts, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task AbortMultipartUploadAsync(string bucket, string key, string uploadId, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<ListPartsResult> ListPartsAsync(string bucket, string key, string uploadId, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<CopyPartResult> UploadPartCopyAsync(string srcBucket, string srcKey, string destBucket, string destKey, string uploadId, int partNumber, string? sourceVersionId = null, long? rangeStart = null, long? rangeEnd = null, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<Tagging> GetObjectTagsAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task SetObjectTagsAsync(string bucket, string key, Tagging tags, string? versionId = null, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task DeleteObjectTagsAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<LegalHold> GetLegalHoldAsync(string bucket, string key, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task SetLegalHoldAsync(string bucket, string key, LegalHold legalHold, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<Retention> GetRetentionAsync(string bucket, string key, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task SetRetentionAsync(string bucket, string key, Retention retention, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task<AccessControlPolicy> GetObjectAclAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task SetObjectAclAsync(string bucket, string key, AccessControlPolicy acl, string? versionId = null, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
    public Task DeleteObjectAclAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default) => throw new S3Exception(new Error(ErrorCode.NotImplemented));
}
```

This skeleton leaves every service unsupported. Once listing is implemented, return `this` from
`ListBucketsService`. For each additional operation, implement its service interface and override the matching
property; methods alone do not enable dispatch. Services may be separate objects sharing a provider-owned
state or synchronization context. Expose a service only when its contract is implemented. Callback providers
expose each configured callback independently.

Object ACL and tagging services accept an optional `versionId` before the cancellation token, and part-copy services
accept `sourceVersionId`. Providers without versioning must reject non-empty IDs instead of silently operating on the
latest version. Multipart options should be snapshotted at initiation so later caller mutations cannot change the
completed object's ACL or tags.

### Verified Uploads

For `PutObject` and `UploadPart` requests with a verifiable `x-amz-content-sha256` or `Content-MD5`, SharpS3 first
stages the body and verifies it before invoking the backend. Bodies up to `SharpS3Settings.PayloadMemoryStagingThreshold`
are staged in memory; larger bodies go to a delete-on-close file in `SharpS3Settings.PayloadStagingDirectory`
(the operating system's temporary directory by default). The backend receives the verified, seekable staged stream.
Allow enough staging capacity for concurrent uploads; the configured operation limits still bound the request size.

### Object attributes and multipart uploads

Standard object headers (`Cache-Control`, `Content-Disposition`, `Content-Encoding`, `Content-Language`, `Expires`,
`x-amz-website-redirect-location`, `x-amz-storage-class`) are passed to backends inside the metadata dictionary
under keys prefixed with `S3SystemMetadata.Prefix` (`sys:`). Persist the dictionary as-is; the dispatcher restores
the headers on GET/HEAD. A `:` cannot appear in an HTTP header name, so these keys never collide with user metadata.

Expose `IS3MultipartUploadOptionsBackend` through `MultipartUploadOptions` to persist the content type, metadata,
ACL, tags, checksum and Object Lock settings supplied when a multipart upload is created. Without it, completed
objects receive default attributes and ACL or tagging headers on CreateMultipartUpload are rejected with
`NotImplemented`.

---

## 2. Registering in Dependency Injection

Once implemented, register your custom backend in your DI container:

```csharp
builder.Services.AddSingleton<IS3StorageBackend, AzureBlobStorageBackend>();
```

After implementing and exposing the required services, the server can dispatch supported requests to your
provider. Unsupported operations return `NotImplemented`.
