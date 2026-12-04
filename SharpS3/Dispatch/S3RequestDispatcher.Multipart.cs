namespace SharpS3.Dispatch;

using System;
using System.Buffers;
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
    private async Task<S3ServerResponse> HandleObjectCreateMultipartUploadAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        ValidateNewObjectAclHeaders(req);
        var (uploadHold, uploadRetention) = ParseObjectLockHeaders(req);
        string? uploadAlgorithm = SingleChecksumHeader(req, "x-amz-checksum-algorithm");
        string? uploadChecksumType = SingleChecksumHeader(req, "x-amz-checksum-type");
        if (uploadAlgorithm == null && uploadChecksumType != null)
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "A checksum algorithm is required."));
        var uploadOptions = uploadAlgorithm == null ? null : new MultipartChecksumOptions(uploadAlgorithm, uploadChecksumType);
        Tagging? uploadTagging = ParseTaggingHeader(req);
        InitiateMultipartUploadResult initResult;
        if (_Backend.MultipartUploadOptions is { } optionsBackend)
        {
            Owner? initiator = PrincipalOwner(req);
            AccessControlPolicy? uploadAcl = null;
            if (initiator != null || S3AclPolicyBuilder.HasAclHeaders(req))
            {
                Owner? uploadBucketOwner = await GetBucketOwnerAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
                Owner aclOwner = initiator ?? uploadBucketOwner ?? S3AclPolicyBuilder.CreateOwner("owner");
                uploadAcl = S3AclPolicyBuilder.FromHeaders(req, aclOwner, uploadBucketOwner?.ID, forBucket: false)
                    ?? S3AclPolicyBuilder.CreatePrivate(aclOwner);
            }

            initResult = await optionsBackend.CreateMultipartUploadAsync(req.Bucket!, req.Key!, new MultipartUploadOptions
            {
                ContentType = req.ContentType,
                Metadata = BuildObjectMetadata(req),
                Checksum = uploadOptions,
                LegalHold = uploadHold,
                Retention = uploadRetention,
                Acl = uploadAcl,
                Tagging = uploadTagging
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            if (uploadTagging != null || S3AclPolicyBuilder.HasAclHeaders(req))
                throw new S3Exception(new Error(ErrorCode.NotImplemented,
                    "The storage backend cannot persist ACL or tagging headers for multipart uploads."));
            initResult = uploadOptions != null
                ? await RequireMultipartChecksums().CreateChecksumMultipartUploadAsync(
                    req.Bucket!, req.Key!, uploadOptions,
                    uploadHold, uploadRetention, cancellationToken).ConfigureAwait(false)
                : (uploadHold != null || uploadRetention != null)
                ? await RequireObjectLock().CreateLockedMultipartUploadAsync(req.Bucket!, req.Key!, uploadHold, uploadRetention, cancellationToken).ConfigureAwait(false)
                : await RequireStorageService(_Backend.CreateMultipartUploadService, nameof(IS3StorageBackend.CreateMultipartUploadService)).CreateMultipartUploadAsync(req.Bucket!, req.Key!, cancellationToken).ConfigureAwait(false);
        }
        var initResponse = CreateXmlResponse(200, initResult);
        if (uploadOptions != null)
        {
            initResponse.Headers["x-amz-checksum-algorithm"] = uploadOptions.Algorithm;
            initResponse.Headers["x-amz-checksum-type"] = uploadOptions.Type;
        }
        return initResponse;
    }

    private async Task<S3ServerResponse> HandleObjectUploadPartAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key) || string.IsNullOrEmpty(req.UploadId))
            throw new S3Exception(new Error(ErrorCode.InvalidRequest));
        if (req.PartNumber < 1 || req.PartNumber > 10000)
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Part number must be an integer between 1 and 10000."));
        
        // Note: UploadPart conditional headers (If-Match, If-None-Match) are not standard for part uploads.
        // Each part gets its own ETag on completion. Conditional headers on CompleteMultipartUpload
        // apply to the final object, which is evaluated during completion.

        long partLength = req.DecodedContentLength ?? 0;
        bool hasExpectedPartLength = req.DecodedContentLength.HasValue;
        if (partLength <= 0 && !req.Chunked)
        {
            if (req.Headers.TryGetValue("content-length", out var partClVals) && partClVals.Length > 0)
            {
                if (long.TryParse(partClVals[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedPartLength))
                {
                    partLength = parsedPartLength;
                    hasExpectedPartLength = true;
                }
            }
        }
        Stream partStream = req.BodyStream;
        using var preparedPart = await PreparePayloadAsync(
            req,
            partLength,
            hasExpectedPartLength,
            _Settings.OperationLimits?.MaxUploadPartSize ?? long.MaxValue,
            cancellationToken).ConfigureAwait(false);
        partStream = preparedPart.Stream;
        partLength = preparedPart.ContentLength;

        ObjectChecksum? requestPartChecksum = preparedPart.ChecksumHeader == null || preparedPart.ChecksumValue == null
            ? null : new ObjectChecksum
            {
                Algorithm = preparedPart.ChecksumHeader.Substring("x-amz-checksum-".Length).ToUpperInvariant(),
                Value = preparedPart.ChecksumValue
            };
        Part? storedPart = SupportsMultipartChecksums
            ? await RequireMultipartChecksums().UploadChecksumPartAsync(
                req.Bucket!, req.Key!, req.UploadId!, req.PartNumber, partStream, partLength, requestPartChecksum, cancellationToken).ConfigureAwait(false)
            : null;
        string partEtag = storedPart?.ETag ?? await RequireStorageService(_Backend.UploadPartService, nameof(IS3StorageBackend.UploadPartService)).UploadPartAsync(req.Bucket!, req.Key!, req.UploadId!, req.PartNumber, partStream, partLength, cancellationToken).ConfigureAwait(false);

        rt?.RecordObjectSize(partLength);
        var partResp = CreateEmptyResponse(200);
        partResp.Headers["ETag"] = partEtag;
        ObjectChecksum? partChecksum = storedPart == null ? requestPartChecksum : MultipartChecksumService.GetPartChecksum(storedPart) ?? requestPartChecksum;
        if (partChecksum != null)
            partResp.Headers["x-amz-checksum-" + partChecksum.Algorithm.ToLowerInvariant()] = partChecksum.Value;
        return partResp;
    }

    private async Task<S3ServerResponse> HandleObjectUploadPartCopyAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.CopySourceBucket) || string.IsNullOrEmpty(req.CopySourceKey) ||
            string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key) || string.IsNullOrEmpty(req.UploadId))
            throw new S3Exception(new Error(ErrorCode.InvalidRequest));
        if (req.PartNumber < 1 || req.PartNumber > 10000)
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Part number must be an integer between 1 and 10000."));
        
        // Evaluate copy-source conditional headers for UploadPartCopy
        if (req.CopySourceIfMatch != null || req.CopySourceIfNoneMatch != null || req.CopySourceIfModifiedSince != null || req.CopySourceIfUnmodifiedSince != null)
        {
            var srcMeta = await RequireStorageService(_Backend.GetObjectMetadataService, nameof(IS3StorageBackend.GetObjectMetadataService)).GetObjectMetadataAsync(req.CopySourceBucket!, req.CopySourceKey!, req.CopySourceVersionId, cancellationToken).ConfigureAwait(false);
            if (srcMeta != null)
                EvaluateCopySourceConditionalHeaders(req, srcMeta.ETag, srcMeta.LastModified);
        }

        var copyPartResult = SupportsMultipartChecksums
            ? await RequireMultipartChecksums().UploadChecksumPartCopyAsync(
            req.CopySourceBucket!, req.CopySourceKey!, req.Bucket!, req.Key!, req.UploadId!, req.PartNumber,
            req.CopySourceVersionId, req.CopySourceRangeStart, req.CopySourceRangeEnd, cancellationToken).ConfigureAwait(false)
            : await RequireStorageService(_Backend.UploadPartCopyService, nameof(IS3StorageBackend.UploadPartCopyService)).UploadPartCopyAsync(
            req.CopySourceBucket!, req.CopySourceKey!, req.Bucket!, req.Key!, req.UploadId!, req.PartNumber,
            req.CopySourceVersionId, req.CopySourceRangeStart, req.CopySourceRangeEnd, cancellationToken).ConfigureAwait(false);
        return CreateXmlResponse(200, copyPartResult);
    }

    private async Task<S3ServerResponse> HandleObjectCompleteMultipartUploadAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key) || string.IsNullOrEmpty(req.UploadId))
            throw new S3Exception(new Error(ErrorCode.InvalidRequest));
        string completeBody = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        var completeRequest = DeserializeXmlPayload<CompleteMultipartUpload>(completeBody);
        RejectUnsupportedPartChecksums(completeBody);
        if (!SupportsMultipartChecksums)
        {
            foreach (var part in completeRequest.Parts)
            {
                if (MultipartChecksumService.GetPartChecksum(part) != null)
                    throw new S3Exception(new Error(ErrorCode.NotImplemented, "Multipart completion checksums are not supported."));
            }
        }
        string? completeType = SingleChecksumHeader(req, "x-amz-checksum-type");
        ObjectChecksum? expectedChecksum = ReadCompletionChecksum(req);
        string? sizeHeader = SingleChecksumHeader(req, "x-amz-mp-object-size");
        long? objectSize = null;
        if (sizeHeader != null)
        {
            if (!SupportsMultipartChecksums)
                throw new S3Exception(new Error(ErrorCode.NotImplemented, "Multipart object size validation is not supported."));
            if (!long.TryParse(sizeHeader, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedSize) || parsedSize < 0)
                throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Invalid multipart object size."));
            objectSize = parsedSize;
        }
        
        // Evaluate conditional headers for CompleteMultipartUpload (If-Match, If-None-Match)
        // These apply to the final object being created. Check if an object with the same key already exists.
        if (req.IfMatch != null || req.IfNoneMatch != null || req.IfModifiedSince != null || req.IfUnmodifiedSince != null)
        {
            var existingMeta = await RequireStorageService(_Backend.GetObjectMetadataService, nameof(IS3StorageBackend.GetObjectMetadataService)).GetObjectMetadataAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false);
            if (existingMeta != null)
                EvaluateConditionalHeaders(req, existingMeta.ETag, existingMeta.LastModified, out _);
        }
        
        using IDisposable completeKeyLock = await _KeyLocks.AcquireAsync(req.Bucket!, req.Key!, cancellationToken).ConfigureAwait(false);
        var completeResult = SupportsMultipartChecksums
            ? await RequireMultipartChecksums().CompleteChecksumMultipartUploadAsync(req.Bucket!, req.Key!, req.UploadId!, completeRequest, expectedChecksum, completeType, objectSize, cancellationToken).ConfigureAwait(false)
            : await RequireStorageService(_Backend.CompleteMultipartUploadService, nameof(IS3StorageBackend.CompleteMultipartUploadService)).CompleteMultipartUploadAsync(req.Bucket!, req.Key!, req.UploadId!, completeRequest, cancellationToken).ConfigureAwait(false);
        // Backends with persisted upload options already applied the ACL captured at creation.
        if (_Backend.MultipartUploadOptions == null)
            await ApplyNewObjectAclAsync(req, req.Bucket!, req.Key!, completeResult.VersionId, cancellationToken).ConfigureAwait(false);
        var completeResponse = CreateXmlResponse(200, completeResult);
        if (!string.IsNullOrEmpty(completeResult.VersionId) && completeResult.VersionId != "null")
            completeResponse.Headers["x-amz-version-id"] = completeResult.VersionId!;
        return completeResponse;
    }

    private async Task<S3ServerResponse> HandleObjectAbortMultipartUploadAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key) || string.IsNullOrEmpty(req.UploadId))
            throw new S3Exception(new Error(ErrorCode.InvalidRequest));
        await RequireStorageService(_Backend.AbortMultipartUploadService, nameof(IS3StorageBackend.AbortMultipartUploadService)).AbortMultipartUploadAsync(req.Bucket!, req.Key!, req.UploadId!, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(204);
    }

    private async Task<S3ServerResponse> HandleObjectReadPartsAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key) || string.IsNullOrEmpty(req.UploadId))
            throw new S3Exception(new Error(ErrorCode.InvalidRequest));
        var partsResult = S3ListingPaginator.PaginateParts(
            await RequireStorageService(_Backend.ListPartsService, nameof(IS3StorageBackend.ListPartsService)).ListPartsAsync(req.Bucket!, req.Key!, req.UploadId!, cancellationToken).ConfigureAwait(false),
            req);
        return CreateXmlResponse(200, partsResult);
    }
}
