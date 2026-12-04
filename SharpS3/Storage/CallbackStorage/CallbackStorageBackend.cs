namespace SharpS3.Storage.CallbackStorage;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;

/// <summary>
/// A delegate-driven storage backend that allows operations to be provided via individual callbacks,
/// providing direct parity for applications migrating from callback-based S3 servers.
/// </summary>
public partial class CallbackStorageBackend : IS3StorageBackend
{
    /// <inheritdoc />
    public virtual IS3StorageBackendListingLimits? ListingLimits => null;
    /// <inheritdoc />
    public virtual IS3StorageCapabilities? StorageCapabilities => _Capabilities;
    /// <inheritdoc />
    public virtual IS3ObjectLockBackend? ObjectLock => null;
    /// <inheritdoc />
    public virtual IS3ChecksumPutBackend? ChecksumPut => null;
    /// <inheritdoc />
    public virtual IS3MultipartChecksumBackend? MultipartChecksums => null;

    /// <inheritdoc />
    public virtual IS3MultipartUploadOptionsBackend? MultipartUploadOptions => null;
    /// <inheritdoc />
    public virtual IS3ObjectRestoreBackend? ObjectRestore => RestoreObject != null ? _RestoreOperations : null;

    /// <summary>
    /// Advanced capabilities provided and enforced by the configured callbacks.
    /// </summary>
    public S3StorageCapabilities Capabilities { get => _Context.Capabilities; set => _Context.Capabilities = value; }

    private readonly CallbackProviderContext _Context = new();
    private readonly BucketOperations _BucketOperations;
    private readonly BucketMetadataOperations _BucketMetadata;
    private readonly ObjectOperations _ObjectOperations;
    private readonly ObjectMetadataOperations _ObjectMetadata;
    private readonly ObjectLockOperations _ObjectLockOperations;
    private readonly MultipartOperations _MultipartOperations;
    private readonly RestoreOperations _RestoreOperations;
    private readonly CapabilityOperations _Capabilities;

    /// <summary>Creates a callback storage backend.</summary>
    public CallbackStorageBackend()
    {
        _BucketOperations = new BucketOperations(_Context);
        _BucketMetadata = new BucketMetadataOperations(_Context);
        _ObjectOperations = new ObjectOperations(_Context);
        _ObjectMetadata = new ObjectMetadataOperations(_Context);
        _ObjectLockOperations = new ObjectLockOperations(_Context);
        _MultipartOperations = new MultipartOperations(_Context);
        _RestoreOperations = new RestoreOperations(_Context);
        _Capabilities = new CapabilityOperations(_Context);
    }



    #region Service-Callbacks

    /// <summary>
    /// Lists all buckets.
    /// </summary>
    public Func<IS3Request, CancellationToken, Task<ListAllMyBucketsResult>>? ListBuckets { get => _Context.ListBuckets; set => _Context.ListBuckets = value; }

    #endregion

    #region Bucket-Callbacks

    /// <summary>
    /// Checks whether a bucket exists.
    /// </summary>
    public Func<string, CancellationToken, Task<bool>>? BucketExists { get => _Context.BucketExists; set => _Context.BucketExists = value; }

    /// <summary>
    /// Creates a bucket.
    /// </summary>
    public Func<string, CreateBucketConfiguration?, CancellationToken, Task>? CreateBucket { get => _Context.CreateBucket; set => _Context.CreateBucket = value; }

    /// <summary>
    /// Deletes a bucket.
    /// </summary>
    public Func<string, CancellationToken, Task>? DeleteBucket { get => _Context.DeleteBucket; set => _Context.DeleteBucket = value; }

    /// <summary>
    /// Gets bucket location constraint.
    /// </summary>
    public Func<string, CancellationToken, Task<LocationConstraint>>? GetBucketLocation { get => _Context.GetBucketLocation; set => _Context.GetBucketLocation = value; }

    /// <summary>
    /// Lists objects in a bucket.
    /// </summary>
    public Func<string, S3Request, CancellationToken, Task<ListBucketResult>>? ListObjects { get => _Context.ListObjects; set => _Context.ListObjects = value; }

    /// <summary>
    /// Lists object versions in a bucket.
    /// </summary>
    public Func<string, CancellationToken, Task<ListVersionsResult>>? ListObjectVersions { get => _Context.ListObjectVersions; set => _Context.ListObjectVersions = value; }

    /// <summary>
    /// Lists in-progress multipart uploads.
    /// </summary>
    public Func<string, CancellationToken, Task<ListMultipartUploadsResult>>? ListMultipartUploads { get => _Context.ListMultipartUploads; set => _Context.ListMultipartUploads = value; }

    /// <summary>
    /// Gets a bucket's ACL.
    /// </summary>
    public Func<string, CancellationToken, Task<AccessControlPolicy>>? GetBucketAcl { get => _Context.GetBucketAcl; set => _Context.GetBucketAcl = value; }

    /// <summary>
    /// Sets a bucket's ACL.
    /// </summary>
    public Func<string, AccessControlPolicy, CancellationToken, Task>? SetBucketAcl { get => _Context.SetBucketAcl; set => _Context.SetBucketAcl = value; }

    /// <summary>
    /// Deletes a bucket's ACL.
    /// </summary>
    public Func<string, CancellationToken, Task>? DeleteBucketAcl { get => _Context.DeleteBucketAcl; set => _Context.DeleteBucketAcl = value; }

    /// <summary>
    /// Gets a bucket's tags.
    /// </summary>
    public Func<string, CancellationToken, Task<Tagging>>? GetBucketTags { get => _Context.GetBucketTags; set => _Context.GetBucketTags = value; }

    /// <summary>
    /// Sets a bucket's tags.
    /// </summary>
    public Func<string, Tagging, CancellationToken, Task>? SetBucketTags { get => _Context.SetBucketTags; set => _Context.SetBucketTags = value; }

    /// <summary>
    /// Deletes a bucket's tags.
    /// </summary>
    public Func<string, CancellationToken, Task>? DeleteBucketTags { get => _Context.DeleteBucketTags; set => _Context.DeleteBucketTags = value; }

    /// <summary>
    /// Gets a bucket's versioning configuration.
    /// </summary>
    public Func<string, CancellationToken, Task<VersioningConfiguration>>? GetBucketVersioning { get => _Context.GetBucketVersioning; set => _Context.GetBucketVersioning = value; }

    /// <summary>
    /// Sets a bucket's versioning configuration.
    /// </summary>
    public Func<string, VersioningConfiguration, CancellationToken, Task>? SetBucketVersioning { get => _Context.SetBucketVersioning; set => _Context.SetBucketVersioning = value; }

    /// <summary>
    /// Gets a bucket's website configuration.
    /// </summary>
    public Func<string, CancellationToken, Task<WebsiteConfiguration>>? GetBucketWebsite { get => _Context.GetBucketWebsite; set => _Context.GetBucketWebsite = value; }

    /// <summary>
    /// Sets a bucket's website configuration.
    /// </summary>
    public Func<string, WebsiteConfiguration, CancellationToken, Task>? SetBucketWebsite { get => _Context.SetBucketWebsite; set => _Context.SetBucketWebsite = value; }

    /// <summary>
    /// Deletes a bucket's website configuration.
    /// </summary>
    public Func<string, CancellationToken, Task>? DeleteBucketWebsite { get => _Context.DeleteBucketWebsite; set => _Context.DeleteBucketWebsite = value; }

    /// <summary>
    /// Gets a bucket's logging status.
    /// </summary>
    public Func<string, CancellationToken, Task<BucketLoggingStatus>>? GetBucketLogging { get => _Context.GetBucketLogging; set => _Context.GetBucketLogging = value; }

    /// <summary>
    /// Sets a bucket's logging status.
    /// </summary>
    public Func<string, BucketLoggingStatus, CancellationToken, Task>? SetBucketLogging { get => _Context.SetBucketLogging; set => _Context.SetBucketLogging = value; }

    /// <summary>
    /// Gets a bucket's policy.
    /// </summary>
    public Func<string, CancellationToken, Task<string>>? GetBucketPolicy { get => _Context.GetBucketPolicy; set => _Context.GetBucketPolicy = value; }

    /// <summary>
    /// Sets a bucket's policy.
    /// </summary>
    public Func<string, string, CancellationToken, Task>? PutBucketPolicy { get => _Context.PutBucketPolicy; set => _Context.PutBucketPolicy = value; }

    /// <summary>
    /// Deletes a bucket's policy.
    /// </summary>
    public Func<string, CancellationToken, Task>? DeleteBucketPolicy { get => _Context.DeleteBucketPolicy; set => _Context.DeleteBucketPolicy = value; }

    #endregion

    #region Object-Callbacks

    /// <summary>
    /// Gets object metadata without downloading payload.
    /// </summary>
    public Func<string, string, string?, CancellationToken, Task<ObjectMetadata?>>? GetObjectMetadata { get => _Context.GetObjectMetadata; set => _Context.GetObjectMetadata = value; }

    /// <summary>
    /// Downloads an object or byte range.
    /// </summary>
    public Func<string, string, long?, long?, string?, CancellationToken, Task<S3ObjectPayload>>? GetObject { get => _Context.GetObject; set => _Context.GetObject = value; }

    /// <summary>
    /// Uploads an object.
    /// </summary>
    public Func<string, string, Stream, long, string?, Dictionary<string, string>?, string?, string?, string?, string?, string?, CancellationToken, Task<string>>? PutObject { get => _Context.PutObject; set => _Context.PutObject = value; }

    /// <summary>
    /// Deletes an object.
    /// </summary>
    public Func<string, string, string?, CancellationToken, Task>? DeleteObject { get => _Context.DeleteObject; set => _Context.DeleteObject = value; }

    /// <summary>
    /// Copies an object.
    /// </summary>
    public Func<string, string, string, string, string?, string?, string?, string?, string?, string?, CancellationToken, Task<CopyObjectResult>>? CopyObject { get => _Context.CopyObject; set => _Context.CopyObject = value; }

    /// <summary>
    /// Copies an object, optionally replacing user metadata.
    /// </summary>
    public Func<string, string, string, string, Dictionary<string, string>?, string?, string?, string?, string?, string?, string?, CancellationToken, Task<CopyObjectResult>>? CopyObjectWithMetadata { get => _Context.CopyObjectWithMetadata; set => _Context.CopyObjectWithMetadata = value; }

    /// <summary>
    /// Deletes multiple objects.
    /// </summary>
    public Func<string, DeleteMultiple, CancellationToken, Task<DeleteResult>>? DeleteMultipleObjects { get => _Context.DeleteMultipleObjects; set => _Context.DeleteMultipleObjects = value; }

    /// <summary>
    /// Gets object tags.
    /// </summary>
    public Func<string, string, string?, CancellationToken, Task<Tagging>>? GetObjectTags { get => _Context.GetObjectTags; set => _Context.GetObjectTags = value; }

    /// <summary>
    /// Sets object tags.
    /// </summary>
    public Func<string, string, Tagging, string?, CancellationToken, Task>? SetObjectTags { get => _Context.SetObjectTags; set => _Context.SetObjectTags = value; }

    /// <summary>
    /// Deletes object tags.
    /// </summary>
    public Func<string, string, string?, CancellationToken, Task>? DeleteObjectTags { get => _Context.DeleteObjectTags; set => _Context.DeleteObjectTags = value; }

    /// <summary>
    /// Gets object legal hold.
    /// </summary>
    public Func<string, string, CancellationToken, Task<LegalHold>>? GetLegalHold { get => _Context.GetLegalHold; set => _Context.GetLegalHold = value; }

    /// <summary>
    /// Sets object legal hold.
    /// </summary>
    public Func<string, string, LegalHold, CancellationToken, Task>? SetLegalHold { get => _Context.SetLegalHold; set => _Context.SetLegalHold = value; }

    /// <summary>
    /// Gets object retention.
    /// </summary>
    public Func<string, string, CancellationToken, Task<Retention>>? GetRetention { get => _Context.GetRetention; set => _Context.GetRetention = value; }

    /// <summary>
    /// Sets object retention.
    /// </summary>
    public Func<string, string, Retention, CancellationToken, Task>? SetRetention { get => _Context.SetRetention; set => _Context.SetRetention = value; }

    /// <summary>
    /// Gets object ACL.
    /// </summary>
    public Func<string, string, string?, CancellationToken, Task<AccessControlPolicy>>? GetObjectAcl { get => _Context.GetObjectAcl; set => _Context.GetObjectAcl = value; }

    /// <summary>
    /// Sets object ACL.
    /// </summary>
    public Func<string, string, AccessControlPolicy, string?, CancellationToken, Task>? SetObjectAcl { get => _Context.SetObjectAcl; set => _Context.SetObjectAcl = value; }

    /// <summary>
    /// Deletes object ACL.
    /// </summary>
    public Func<string, string, string?, CancellationToken, Task>? DeleteObjectAcl { get => _Context.DeleteObjectAcl; set => _Context.DeleteObjectAcl = value; }

    /// <summary>
    /// Restores an archived object.
    /// </summary>
    public Func<string, string, RestoreRequest, CancellationToken, Task<RestoreObjectResult>>? RestoreObject { get => _Context.RestoreObject; set => _Context.RestoreObject = value; }

    #endregion

    #region Multipart-Callbacks

    /// <summary>
    /// Initiates a multipart upload.
    /// </summary>
    public Func<string, string, CancellationToken, Task<InitiateMultipartUploadResult>>? CreateMultipartUpload { get => _Context.CreateMultipartUpload; set => _Context.CreateMultipartUpload = value; }

    /// <summary>
    /// Uploads a multipart upload part.
    /// </summary>
    public Func<string, string, string, int, Stream, long, CancellationToken, Task<string>>? UploadPart { get => _Context.UploadPart; set => _Context.UploadPart = value; }

    /// <summary>
    /// Uploads a part by copying from another object.
    /// </summary>
    public Func<string, string, string, string, string, int, string?, long?, long?, CancellationToken, Task<CopyPartResult>>? UploadPartCopy { get => _Context.UploadPartCopy; set => _Context.UploadPartCopy = value; }

    /// <summary>
    /// Completes a multipart upload.
    /// </summary>
    public Func<string, string, string, CompleteMultipartUpload, CancellationToken, Task<CompleteMultipartUploadResult>>? CompleteMultipartUpload { get => _Context.CompleteMultipartUpload; set => _Context.CompleteMultipartUpload = value; }

    /// <summary>
    /// Aborts a multipart upload.
    /// </summary>
    public Func<string, string, string, CancellationToken, Task>? AbortMultipartUpload { get => _Context.AbortMultipartUpload; set => _Context.AbortMultipartUpload = value; }

    /// <summary>
    /// Lists parts of a multipart upload.
    /// </summary>
    public Func<string, string, string, CancellationToken, Task<ListPartsResult>>? ListParts { get => _Context.ListParts; set => _Context.ListParts = value; }

    #endregion

}
