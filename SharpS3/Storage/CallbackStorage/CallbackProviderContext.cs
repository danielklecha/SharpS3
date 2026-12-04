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

internal sealed class CallbackProviderContext
{
    internal static S3Exception MissingCallback(string name) =>
        new(new Error(ErrorCode.NotImplemented, $"The {name} callback is not configured."));

    internal S3StorageCapabilities Capabilities { get; set; }
    internal Func<IS3Request, CancellationToken, Task<ListAllMyBucketsResult>>? ListBuckets { get; set; }
    internal Func<string, CancellationToken, Task<bool>>? BucketExists { get; set; }
    internal Func<string, CreateBucketConfiguration?, CancellationToken, Task>? CreateBucket { get; set; }
    internal Func<string, CancellationToken, Task>? DeleteBucket { get; set; }
    internal Func<string, CancellationToken, Task<LocationConstraint>>? GetBucketLocation { get; set; }
    internal Func<string, S3Request, CancellationToken, Task<ListBucketResult>>? ListObjects { get; set; }
    internal Func<string, CancellationToken, Task<ListVersionsResult>>? ListObjectVersions { get; set; }
    internal Func<string, CancellationToken, Task<ListMultipartUploadsResult>>? ListMultipartUploads { get; set; }
    internal Func<string, CancellationToken, Task<AccessControlPolicy>>? GetBucketAcl { get; set; }
    internal Func<string, AccessControlPolicy, CancellationToken, Task>? SetBucketAcl { get; set; }
    internal Func<string, CancellationToken, Task>? DeleteBucketAcl { get; set; }
    internal Func<string, CancellationToken, Task<Tagging>>? GetBucketTags { get; set; }
    internal Func<string, Tagging, CancellationToken, Task>? SetBucketTags { get; set; }
    internal Func<string, CancellationToken, Task>? DeleteBucketTags { get; set; }
    internal Func<string, CancellationToken, Task<VersioningConfiguration>>? GetBucketVersioning { get; set; }
    internal Func<string, VersioningConfiguration, CancellationToken, Task>? SetBucketVersioning { get; set; }
    internal Func<string, CancellationToken, Task<WebsiteConfiguration>>? GetBucketWebsite { get; set; }
    internal Func<string, WebsiteConfiguration, CancellationToken, Task>? SetBucketWebsite { get; set; }
    internal Func<string, CancellationToken, Task>? DeleteBucketWebsite { get; set; }
    internal Func<string, CancellationToken, Task<BucketLoggingStatus>>? GetBucketLogging { get; set; }
    internal Func<string, BucketLoggingStatus, CancellationToken, Task>? SetBucketLogging { get; set; }
    internal Func<string, CancellationToken, Task<string>>? GetBucketPolicy { get; set; }
    internal Func<string, string, CancellationToken, Task>? PutBucketPolicy { get; set; }
    internal Func<string, CancellationToken, Task>? DeleteBucketPolicy { get; set; }
    internal Func<string, string, string?, CancellationToken, Task<ObjectMetadata?>>? GetObjectMetadata { get; set; }
    internal Func<string, string, long?, long?, string?, CancellationToken, Task<S3ObjectPayload>>? GetObject { get; set; }
    internal Func<string, string, Stream, long, string?, Dictionary<string, string>?, string?, string?, string?, string?, string?, CancellationToken, Task<string>>? PutObject { get; set; }
    internal Func<string, string, string?, CancellationToken, Task>? DeleteObject { get; set; }
    internal Func<string, string, string, string, string?, string?, string?, string?, string?, string?, CancellationToken, Task<CopyObjectResult>>? CopyObject { get; set; }
    internal Func<string, string, string, string, Dictionary<string, string>?, string?, string?, string?, string?, string?, string?, CancellationToken, Task<CopyObjectResult>>? CopyObjectWithMetadata { get; set; }
    internal Func<string, DeleteMultiple, CancellationToken, Task<DeleteResult>>? DeleteMultipleObjects { get; set; }
    internal Func<string, string, string?, CancellationToken, Task<Tagging>>? GetObjectTags { get; set; }
    internal Func<string, string, Tagging, string?, CancellationToken, Task>? SetObjectTags { get; set; }
    internal Func<string, string, string?, CancellationToken, Task>? DeleteObjectTags { get; set; }
    internal Func<string, string, CancellationToken, Task<LegalHold>>? GetLegalHold { get; set; }
    internal Func<string, string, LegalHold, CancellationToken, Task>? SetLegalHold { get; set; }
    internal Func<string, string, CancellationToken, Task<Retention>>? GetRetention { get; set; }
    internal Func<string, string, Retention, CancellationToken, Task>? SetRetention { get; set; }
    internal Func<string, string, string?, CancellationToken, Task<AccessControlPolicy>>? GetObjectAcl { get; set; }
    internal Func<string, string, AccessControlPolicy, string?, CancellationToken, Task>? SetObjectAcl { get; set; }
    internal Func<string, string, string?, CancellationToken, Task>? DeleteObjectAcl { get; set; }
    internal Func<string, string, RestoreRequest, CancellationToken, Task<RestoreObjectResult>>? RestoreObject { get; set; }
    internal Func<string, string, CancellationToken, Task<InitiateMultipartUploadResult>>? CreateMultipartUpload { get; set; }
    internal Func<string, string, string, int, Stream, long, CancellationToken, Task<string>>? UploadPart { get; set; }
    internal Func<string, string, string, string, string, int, string?, long?, long?, CancellationToken, Task<CopyPartResult>>? UploadPartCopy { get; set; }
    internal Func<string, string, string, CompleteMultipartUpload, CancellationToken, Task<CompleteMultipartUploadResult>>? CompleteMultipartUpload { get; set; }
    internal Func<string, string, string, CancellationToken, Task>? AbortMultipartUpload { get; set; }
    internal Func<string, string, string, CancellationToken, Task<ListPartsResult>>? ListParts { get; set; }
}
