namespace SharpS3.Dispatch;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Serialization;
using SharpS3.Storage;
using SharpS3.Streams;

public partial class S3RequestDispatcher
{
    private async Task<S3ServerResponse> InternalDispatchAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        using var callbackStage = rt?.StartCallback(req.RequestType.ToString());
        switch (req.RequestType)
        {
            #region Service

            case S3RequestType.ServiceExists:
                return CreateEmptyResponse(200, ("x-amz-bucket-region", "us-east-1"));

            case S3RequestType.ListBuckets:
                var buckets = await RequireStorageService(_Backend.ListBucketsService, nameof(IS3StorageBackend.ListBucketsService)).ListBucketsAsync(req, cancellationToken).ConfigureAwait(false);
                if (_Settings.EnableSignatures && req.Principal is { IsAnonymous: false } listPrincipal)
                {
                    var owned = new List<Bucket>();
                    foreach (Bucket bucket in buckets.Buckets?.BucketList ?? new List<Bucket>())
                    {
                        if (await _Authorizer.IsBucketOwnerAsync(bucket.Name, listPrincipal, cancellationToken).ConfigureAwait(false))
                            owned.Add(bucket);
                    }
                    buckets = new ListAllMyBucketsResult(S3AclPolicyBuilder.CreateOwner(listPrincipal.AccessKey!), new Buckets(owned));
                }
                return CreateXmlResponse(200, buckets);

            #endregion

            #region Bucket

            case S3RequestType.BucketExists:
                return await HandleBucketExistsAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketWrite:
                return await HandleBucketWriteAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketReadObjectLock:
                return await HandleBucketReadObjectLockAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketWriteObjectLock:
                return await HandleBucketWriteObjectLockAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketDelete:
                return await HandleBucketDeleteAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketRead:
                return await HandleBucketReadAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketReadLocation:
                return await HandleBucketReadLocationAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketReadVersions:
                return await HandleBucketReadVersionsAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketReadMultipartUploads:
                return await HandleBucketReadMultipartUploadsAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketReadAcl:
                return await HandleBucketReadAclAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketWriteAcl:
                return await HandleBucketWriteAclAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketDeleteAcl:
                return await HandleBucketDeleteAclAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketReadTags:
                return await HandleBucketReadTagsAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketWriteTags:
                return await HandleBucketWriteTagsAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketDeleteTags:
                return await HandleBucketDeleteTagsAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketReadVersioning:
                return await HandleBucketReadVersioningAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketWriteVersioning:
                return await HandleBucketWriteVersioningAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketReadWebsite:
                return await HandleBucketReadWebsiteAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketWriteWebsite:
                return await HandleBucketWriteWebsiteAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketDeleteWebsite:
                return await HandleBucketDeleteWebsiteAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketReadPolicy:
                return await HandleBucketReadPolicyAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketWritePolicy:
                return await HandleBucketWritePolicyAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketDeletePolicy:
                return await HandleBucketDeletePolicyAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketReadLogging:
                return await HandleBucketReadLoggingAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.BucketWriteLogging:
                return await HandleBucketWriteLoggingAsync(req, rt, cancellationToken).ConfigureAwait(false);

            #endregion

            #region Object

            case S3RequestType.ObjectExists:
                return await HandleObjectExistsAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectRead:
                return await HandleObjectReadAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectReadRange:
                return await HandleObjectReadRangeAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectWrite:
                return await HandleObjectWriteAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectCopy:
                return await HandleObjectCopyAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectDelete:
                return await HandleObjectDeleteAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectDeleteMultiple:
                return await HandleObjectDeleteMultipleAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectDeleteAcl:
                return await HandleObjectDeleteAclAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectReadLegalHold:
                return await HandleObjectReadLegalHoldAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectWriteLegalHold:
                return await HandleObjectWriteLegalHoldAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectReadRetention:
                return await HandleObjectReadRetentionAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectWriteRetention:
                return await HandleObjectWriteRetentionAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectRestore:
                return await HandleObjectRestoreAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectSelectContent:
                throw new S3Exception(new Error(ErrorCode.NotImplemented,
                    "SelectObjectContent is not supported."));

            #endregion

            #region Multipart-Uploads

            case S3RequestType.ObjectCreateMultipartUpload:
                return await HandleObjectCreateMultipartUploadAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectUploadPart:
                return await HandleObjectUploadPartAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectUploadPartCopy:
                return await HandleObjectUploadPartCopyAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectCompleteMultipartUpload:
                return await HandleObjectCompleteMultipartUploadAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectAbortMultipartUpload:
                return await HandleObjectAbortMultipartUploadAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectReadParts:
                return await HandleObjectReadPartsAsync(req, rt, cancellationToken).ConfigureAwait(false);

            #endregion

            #region Tags-and-Acl

            case S3RequestType.ObjectReadTags:
                return await HandleObjectReadTagsAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectWriteTags:
                return await HandleObjectWriteTagsAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectDeleteTags:
                return await HandleObjectDeleteTagsAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectReadAcl:
                return await HandleObjectReadAclAsync(req, rt, cancellationToken).ConfigureAwait(false);

            case S3RequestType.ObjectWriteAcl:
                return await HandleObjectWriteAclAsync(req, rt, cancellationToken).ConfigureAwait(false);

            #endregion

            case S3RequestType.Options:
                return CreateEmptyResponse(200);

            case S3RequestType.Unsupported:
                if (_Settings.DefaultRequestHandler != null)
                {
                    var customResponse = await _Settings.DefaultRequestHandler(req).ConfigureAwait(false);
                    if (customResponse != null) return customResponse;
                }
                throw new S3Exception(new Error(ErrorCode.NotImplemented,
                    "The requested sub-resource is not supported."));

            default:
                if (_Settings.DefaultRequestHandler != null)
                {
                    var defaultResponse = await _Settings.DefaultRequestHandler(req).ConfigureAwait(false);
                    if (defaultResponse != null) return defaultResponse;
                }
                throw new S3Exception(new Error(ErrorCode.InvalidRequest));

        }
    }
}
