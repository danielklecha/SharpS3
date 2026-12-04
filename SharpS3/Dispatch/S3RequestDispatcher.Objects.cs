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
    private async Task<S3ServerResponse> HandleObjectExistsAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        var headPart = await ResolvePartNumberAsync(req, cancellationToken).ConfigureAwait(false);
        var metadata = await RequireStorageService(_Backend.GetObjectMetadataService, nameof(IS3StorageBackend.GetObjectMetadataService)).GetObjectMetadataAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false);
        if (metadata == null) return CreateEmptyResponse(404);

        EvaluateConditionalHeaders(req, metadata.ETag, metadata.LastModified, out bool headNotModified);
        if (headNotModified)
        {
            var head304 = CreateEmptyResponse(304);
            if (!string.IsNullOrEmpty(metadata.ETag)) head304.Headers["ETag"] = metadata.ETag;
            head304.Headers["Last-Modified"] = metadata.LastModified.ToString("r", CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(metadata.VersionId)) head304.Headers["x-amz-version-id"] = metadata.VersionId!;
            return head304;
        }

        var headResp = CreateEmptyResponse(headPart.HasValue ? 206 : 200);
        headResp.ContentType = S3SystemMetadata.GetContentTypeOverride(metadata.Metadata) ?? metadata.ContentType ?? Constants.ContentTypeOctetStream;
        if (headPart is { } part && metadata.Size > 0)
        {
            headResp.Headers["Content-Length"] = (part.End - part.Start + 1).ToString(CultureInfo.InvariantCulture);
            headResp.Headers["Content-Range"] = $"bytes {part.Start}-{part.End}/{part.Total}";
        }
        else
        {
            headResp.Headers["Content-Length"] = metadata.Size.ToString(CultureInfo.InvariantCulture);
        }
        headResp.Headers["ETag"] = metadata.ETag;
        headResp.Headers["Last-Modified"] = metadata.LastModified.ToString("r", CultureInfo.InvariantCulture);
        headResp.Headers["Accept-Ranges"] = "bytes";
        AddChecksumHeader(req, headResp, metadata.Checksum);
        if (!string.IsNullOrEmpty(metadata.VersionId)) headResp.Headers["x-amz-version-id"] = metadata.VersionId!;
        if (metadata.LegalHold != null)
            headResp.Headers["x-amz-object-lock-legal-hold"] = metadata.LegalHold.Status;
        if (metadata.Retention?.RetainUntilDate is DateTime retainUntil)
        {
            headResp.Headers["x-amz-object-lock-mode"] = metadata.Retention.Mode == RetentionModeEnum.Compliance ? "COMPLIANCE" : "GOVERNANCE";
            headResp.Headers["x-amz-object-lock-retain-until-date"] = retainUntil.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }
        ApplyObjectResponseHeaders(req, headResp, S3SystemMetadata.ToResponseHeaders(metadata.Metadata), headPart?.Count);
        // HEAD has no body, so the content type is also exposed as an explicit header.
        headResp.Headers["Content-Type"] = headResp.ContentType!;
        return headResp;
    }

    private async Task<S3ServerResponse> HandleObjectReadAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        var readPart = await ResolvePartNumberAsync(req, cancellationToken).ConfigureAwait(false);
        if (readPart is { } requestedPart && requestedPart.Total > 0)
            return await CreateRangeResponseAsync(req, requestedPart.Start, requestedPart.End, requestedPart.Count, rt, cancellationToken).ConfigureAwait(false);

        var objPayload = await RequireStorageService(_Backend.GetObjectService, nameof(IS3StorageBackend.GetObjectService)).GetObjectAsync(req.Bucket!, req.Key!, null, null, req.VersionId, cancellationToken).ConfigureAwait(false);
        rt?.RecordObjectSize(objPayload.ContentLength);

        try
        {
            EvaluateConditionalHeaders(req, objPayload.ETag, objPayload.LastModified, out bool notModified);
            if (notModified)
            {
                objPayload.Dispose();
                var notModifiedResp = CreateEmptyResponse(304);
                if (!string.IsNullOrEmpty(objPayload.ETag)) notModifiedResp.Headers["ETag"] = objPayload.ETag!;
                notModifiedResp.Headers["Last-Modified"] = objPayload.LastModified.ToString("r", CultureInfo.InvariantCulture);
                return notModifiedResp;
            }

            var getResp = new S3ServerResponse
            {
                StatusCode = 200,
                ContentType = objPayload.ContentType,
                BodyStream = objPayload.Stream
            };
            getResp.Headers["Content-Length"] = objPayload.ContentLength.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(objPayload.ETag)) getResp.Headers["ETag"] = objPayload.ETag!;
            getResp.Headers["Last-Modified"] = objPayload.LastModified.ToString("r", CultureInfo.InvariantCulture);
            getResp.Headers["Accept-Ranges"] = "bytes";
            ApplyObjectResponseHeaders(req, getResp, objPayload.Headers, readPart?.Count);
            AddChecksumHeader(req, getResp, objPayload.Checksum);
            return getResp;
        }
        catch
        {
            objPayload.Dispose();
            throw;
        }
    }

    private async Task<S3ServerResponse> HandleObjectReadRangeAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        if (req.QuerystringExistsAny("partNumber", "partnumber", "PartNumber"))
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Cannot specify both Range header and partNumber query parameter."));
        long? resolvedRangeStart = req.RangeStart;
        long? resolvedRangeEnd = req.RangeEnd;
        if (req.RangeSuffixLength.HasValue)
        {
            if (req.RangeSuffixLength.Value <= 0)
                throw new S3Exception(new Error(ErrorCode.InvalidRange));
            ObjectMetadata? rangeMetadata = await RequireStorageService(_Backend.GetObjectMetadataService, nameof(IS3StorageBackend.GetObjectMetadataService)).GetObjectMetadataAsync(
                req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false);
            if (rangeMetadata == null)
                throw new S3Exception(new Error(ErrorCode.NoSuchKey));
            if (rangeMetadata.Size == 0)
                throw new S3Exception(new Error(ErrorCode.InvalidRange));

            long suffixLength = Math.Min(req.RangeSuffixLength.Value, rangeMetadata.Size);
            resolvedRangeStart = rangeMetadata.Size - suffixLength;
            resolvedRangeEnd = rangeMetadata.Size - 1;
        }
        return await CreateRangeResponseAsync(req, resolvedRangeStart, resolvedRangeEnd, null, rt, cancellationToken).ConfigureAwait(false);
    }

    private async Task<S3ServerResponse> HandleObjectWriteAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.InvalidRequest));
        ValidateNewObjectAclHeaders(req);

        bool conditionalPut = req.IfMatch != null || req.IfNoneMatch != null || req.IfModifiedSince != null || req.IfUnmodifiedSince != null;
        // Early check avoids consuming the body; the authoritative check repeats under the key lock.
        if (conditionalPut)
            await EvaluateWritePreconditionsAsync(req, cancellationToken).ConfigureAwait(false);

        long contentLength = req.DecodedContentLength ?? 0;
        bool hasExpectedContentLength = req.DecodedContentLength.HasValue;
        if (contentLength <= 0 && !req.Chunked)
        {
            if (req.Headers.TryGetValue("content-length", out var clVals) && clVals.Length > 0)
            {
                if (long.TryParse(clVals[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedContentLength))
                {
                    contentLength = parsedContentLength;
                    hasExpectedContentLength = true;
                }
            }
        }
        var userMetadata = BuildObjectMetadata(req);
        Tagging? putTagging = ParseTaggingHeader(req);
        EnsureTaggingSupported(putTagging);
        Stream putStream = req.BodyStream;
        using var preparedPut = await PreparePayloadAsync(
            req,
            contentLength,
            hasExpectedContentLength,
            _Settings.OperationLimits?.MaxPutObjectSize ?? long.MaxValue,
            cancellationToken,
            forceStaging: conditionalPut).ConfigureAwait(false);
        putStream = preparedPut.Stream;
        contentLength = preparedPut.ContentLength;

        var (putHold, putRetention) = ParseObjectLockHeaders(req);
        using IDisposable putKeyLock = await _KeyLocks.AcquireAsync(req.Bucket!, req.Key!, cancellationToken).ConfigureAwait(false);
        if (conditionalPut)
            await EvaluateWritePreconditionsAsync(req, cancellationToken).ConfigureAwait(false);
        string putEtag;
        string? putVersionId = null;
        if (preparedPut.ChecksumHeader != null && preparedPut.ChecksumValue != null &&
            _Backend.ChecksumPut is { } checksumBackend)
        {
            var checksum = new ObjectChecksum
            {
                Algorithm = preparedPut.ChecksumHeader.Substring("x-amz-checksum-".Length).ToUpperInvariant(),
                Value = preparedPut.ChecksumValue
            };
            var putResult = await checksumBackend.PutObjectWithChecksumAsync(req.Bucket!, req.Key!, putStream, contentLength, req.ContentType, userMetadata.Count > 0 ? userMetadata : null, checksum, putHold, putRetention, cancellationToken).ConfigureAwait(false);
            putEtag = putResult.ETag;
            putVersionId = putResult.VersionId;
        }
        else if (_Backend.ObjectLock is { } putLockBackend)
        {
            var putResult = await putLockBackend.PutLockedObjectAsync(req.Bucket!, req.Key!, putStream, contentLength, req.ContentType, userMetadata.Count > 0 ? userMetadata : null, putHold, putRetention, cancellationToken).ConfigureAwait(false);
            putEtag = putResult.ETag;
            putVersionId = putResult.VersionId;
        }
        else
            putEtag = await RequireStorageService(_Backend.PutObjectService, nameof(IS3StorageBackend.PutObjectService)).PutObjectAsync(req.Bucket!, req.Key!, putStream, contentLength, req.ContentType, userMetadata.Count > 0 ? userMetadata : null, null, null, null, null, null, cancellationToken).ConfigureAwait(false);

        await ApplyNewObjectAclAsync(req, req.Bucket!, req.Key!, putVersionId, cancellationToken).ConfigureAwait(false);
        if (putTagging != null)
            await _Backend.SetObjectTagsService!.SetObjectTagsAsync(req.Bucket!, req.Key!, putTagging, putVersionId, cancellationToken).ConfigureAwait(false);
        rt?.RecordObjectSize(contentLength);
        var putResp = CreateEmptyResponse(200);
        putResp.Headers["ETag"] = putEtag;
        if (preparedPut.ChecksumHeader != null && preparedPut.ChecksumValue != null)
            putResp.Headers[preparedPut.ChecksumHeader] = preparedPut.ChecksumValue;
        if (!string.IsNullOrEmpty(putVersionId) && putVersionId != "null")
            putResp.Headers["x-amz-version-id"] = putVersionId!;
        return putResp;
    }

    private async Task<S3ServerResponse> HandleObjectCopyAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.CopySourceBucket) || string.IsNullOrEmpty(req.CopySourceKey) ||
            string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.InvalidRequest));
        ValidateNewObjectAclHeaders(req);

        // Evaluate destination conditional headers for CopyObject (If-Match, If-None-Match, If-Modified-Since, If-Unmodified-Since)
        if (req.IfMatch != null || req.IfNoneMatch != null || req.IfModifiedSince != null || req.IfUnmodifiedSince != null)
        {
            var destMeta = await RequireStorageService(_Backend.GetObjectMetadataService, nameof(IS3StorageBackend.GetObjectMetadataService)).GetObjectMetadataAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false);
            if (destMeta != null)
                EvaluateConditionalHeaders(req, destMeta.ETag, destMeta.LastModified, out _);
        }

        if (req.CopySourceIfMatch != null || req.CopySourceIfNoneMatch != null || req.CopySourceIfModifiedSince != null || req.CopySourceIfUnmodifiedSince != null)
        {
            var srcMeta = await RequireStorageService(_Backend.GetObjectMetadataService, nameof(IS3StorageBackend.GetObjectMetadataService)).GetObjectMetadataAsync(req.CopySourceBucket!, req.CopySourceKey!, req.CopySourceVersionId, cancellationToken).ConfigureAwait(false);
            if (srcMeta != null)
            {
                EvaluateCopySourceConditionalHeaders(req, srcMeta.ETag, srcMeta.LastModified);
            }
        }

        string? metaDirective = req.RetrieveHeaderValue("x-amz-metadata-directive");
        Dictionary<string, string>? copyMetadata = null;
        bool replaceMetadata = false;
        if (!string.IsNullOrEmpty(metaDirective))
        {
            if (metaDirective!.Equals("REPLACE", StringComparison.OrdinalIgnoreCase))
            {
                replaceMetadata = true;
                copyMetadata = BuildObjectMetadata(req, includeContentTypeOverride: true);
            }
            else if (!metaDirective!.Equals("COPY", StringComparison.OrdinalIgnoreCase))
            {
                throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Unknown metadata directive."));
            }
        }

        string? taggingDirective = req.RetrieveHeaderValue("x-amz-tagging-directive");
        if (taggingDirective != null && taggingDirective != "COPY" && taggingDirective != "REPLACE")
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Unknown tagging directive."));
        bool replaceTags = taggingDirective == "REPLACE";
        Tagging? copyTagging = replaceTags ? ParseTaggingHeader(req) : null;
        EnsureTaggingSupported(copyTagging);

        if (string.Equals(req.CopySourceBucket, req.Bucket, StringComparison.Ordinal) &&
            string.Equals(req.CopySourceKey, req.Key, StringComparison.Ordinal) &&
            string.IsNullOrEmpty(req.CopySourceVersionId) &&
            !replaceMetadata && !replaceTags &&
            !req.HeaderExists("x-amz-storage-class") &&
            !req.HeaderExists("x-amz-website-redirect-location"))
        {
            throw new S3Exception(new Error(ErrorCode.InvalidRequest,
                "This copy request is illegal because it is trying to copy an object to itself without changing the object's metadata, storage class, website redirect location or encryption attributes."));
        }

        var (copyHold, copyRetention) = ParseObjectLockHeaders(req);
        var copyResult = (copyHold != null || copyRetention != null)
            ? await RequireObjectLock().CopyLockedObjectAsync(
                req.CopySourceBucket!, req.CopySourceKey!, req.Bucket!, req.Key!, copyMetadata,
                req.CopySourceVersionId, copyHold, copyRetention, cancellationToken).ConfigureAwait(false)
            : copyMetadata != null || _Backend.CopyObjectService == null
            ? await RequireStorageService(_Backend.CopyObjectWithMetadataService, nameof(IS3StorageBackend.CopyObjectWithMetadataService)).CopyObjectAsync(
            req.CopySourceBucket!, req.CopySourceKey!, req.Bucket!, req.Key!,
            copyMetadata,
            req.CopySourceVersionId,
            req.ServerSideEncryption,
            req.ServerSideEncryptionCustomerAlgorithm,
            req.ServerSideEncryptionCustomerKey,
            req.ServerSideEncryptionCustomerKeyMd5,
            req.ServerSideEncryptionAwsKmsKeyId,
            cancellationToken).ConfigureAwait(false)
            : await RequireStorageService(_Backend.CopyObjectService, nameof(IS3StorageBackend.CopyObjectService)).CopyObjectAsync(
            req.CopySourceBucket!, req.CopySourceKey!, req.Bucket!, req.Key!,
            req.CopySourceVersionId,
            req.ServerSideEncryption,
            req.ServerSideEncryptionCustomerAlgorithm,
            req.ServerSideEncryptionCustomerKey,
            req.ServerSideEncryptionCustomerKeyMd5,
            req.ServerSideEncryptionAwsKmsKeyId,
            cancellationToken).ConfigureAwait(false);
        await ApplyNewObjectAclAsync(req, req.Bucket!, req.Key!, copyResult.VersionId, cancellationToken).ConfigureAwait(false);
        await ApplyCopyTagsAsync(req, replaceTags, copyTagging, copyResult.VersionId, cancellationToken).ConfigureAwait(false);
        var copyResponse = CreateXmlResponse(200, copyResult);
        if (!string.IsNullOrEmpty(copyResult.VersionId) && copyResult.VersionId != "null")
            copyResponse.Headers["x-amz-version-id"] = copyResult.VersionId!;
        return copyResponse;
    }

    private async Task<S3ServerResponse> HandleObjectDeleteAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        // Evaluate conditional headers for DELETE (If-Match, If-Unmodified-Since)
        var existingMeta = await RequireStorageService(_Backend.GetObjectMetadataService, nameof(IS3StorageBackend.GetObjectMetadataService)).GetObjectMetadataAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false);
        if (existingMeta != null)
            EvaluateConditionalHeaders(req, existingMeta.ETag, existingMeta.LastModified, out _);
        await RequireStorageService(_Backend.DeleteObjectService, nameof(IS3StorageBackend.DeleteObjectService)).DeleteObjectAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(204);
    }

    private async Task<S3ServerResponse> HandleObjectDeleteMultipleAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        string deleteBody = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        var deleteRequest = DeserializeXmlPayload<DeleteMultiple>(deleteBody);
        if (deleteRequest.Objects != null && deleteRequest.Objects.Count > 1000)
            throw new S3Exception(new Error(ErrorCode.MalformedXML, "A multi-object delete request cannot contain more than 1000 objects."));
        if (deleteRequest.Objects != null)
        {
            foreach (var deleteObject in deleteRequest.Objects)
            {
                if (deleteObject == null || string.IsNullOrEmpty(deleteObject.Key))
                    throw new S3Exception(new Error(ErrorCode.MalformedXML));
            }
        }
        var deleteResult = await RequireStorageService(_Backend.DeleteMultipleObjectsService, nameof(IS3StorageBackend.DeleteMultipleObjectsService)).DeleteMultipleObjectsAsync(req.Bucket!, deleteRequest, cancellationToken).ConfigureAwait(false);
        rt?.RecordDeleteMultipleResult(deleteResult);
        bool urlEncodeListing = string.Equals(req.EncodingType, "url", StringComparison.OrdinalIgnoreCase);
        string delXml = ResponseSerializationContext.Run(1, false, deleteRequest.Quiet, () => SerializationHelper.SerializeXml(deleteResult, true, urlEncodeListing));
        byte[] delBytes = Encoding.UTF8.GetBytes(delXml);
        var delResp = new S3ServerResponse
        {
            StatusCode = 200,
            ContentType = "application/xml",
            BodyStream = new MemoryStream(delBytes)
        };
        delResp.Headers["Content-Length"] = delBytes.Length.ToString(CultureInfo.InvariantCulture);
        return delResp;
    }

    private async Task<S3ServerResponse> HandleObjectDeleteAclAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        if (_Settings.EnableSignatures && _Backend.SetObjectAclService != null && _Backend.GetObjectAclService != null)
        {
            // Resetting to private keeps the current owner; dropping the ACL would hand the object to the backend default owner.
            Owner owner = (await _Backend.GetObjectAclService.GetObjectAclAsync(
                    req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false)).Owner
                ?? PrincipalOwner(req)!;
            await _Backend.SetObjectAclService.SetObjectAclAsync(req.Bucket!, req.Key!, S3AclPolicyBuilder.CreatePrivate(owner), req.VersionId, cancellationToken).ConfigureAwait(false);
            return CreateEmptyResponse(204);
        }
        await RequireStorageService(_Backend.DeleteObjectAclService, nameof(IS3StorageBackend.DeleteObjectAclService)).DeleteObjectAclAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(204);
    }

    private async Task<S3ServerResponse> HandleObjectReadLegalHoldAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        var legalHold = _Backend.ObjectLock is { } lockReader
            ? await lockReader.GetLegalHoldAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false)
            : string.IsNullOrEmpty(req.VersionId)
                ? await RequireStorageService(_Backend.GetLegalHoldService, nameof(IS3StorageBackend.GetLegalHoldService)).GetLegalHoldAsync(req.Bucket!, req.Key!, cancellationToken).ConfigureAwait(false)
                : throw new S3Exception(new Error(ErrorCode.NotImplemented, "Version-specific legal holds are not supported."));
        return CreateXmlResponse(200, legalHold);
    }

    private async Task<S3ServerResponse> HandleObjectWriteLegalHoldAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        string lhBody = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        var lhPayload = DeserializeXmlPayload<LegalHold>(lhBody);
        if (_Backend.ObjectLock is { } lockWriter)
            await lockWriter.SetLegalHoldAsync(req.Bucket!, req.Key!, req.VersionId, lhPayload, cancellationToken).ConfigureAwait(false);
        else if (string.IsNullOrEmpty(req.VersionId))
            await RequireStorageService(_Backend.SetLegalHoldService, nameof(IS3StorageBackend.SetLegalHoldService)).SetLegalHoldAsync(req.Bucket!, req.Key!, lhPayload, cancellationToken).ConfigureAwait(false);
        else
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "Version-specific legal holds are not supported."));
        return CreateEmptyResponse(200);
    }

    private async Task<S3ServerResponse> HandleObjectReadRetentionAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        var retention = _Backend.ObjectLock is { } retentionReader
            ? await retentionReader.GetRetentionAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false)
            : string.IsNullOrEmpty(req.VersionId)
                ? await RequireStorageService(_Backend.GetRetentionService, nameof(IS3StorageBackend.GetRetentionService)).GetRetentionAsync(req.Bucket!, req.Key!, cancellationToken).ConfigureAwait(false)
                : throw new S3Exception(new Error(ErrorCode.NotImplemented, "Version-specific retention is not supported."));
        return CreateXmlResponse(200, retention);
    }

    private async Task<S3ServerResponse> HandleObjectWriteRetentionAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        string retBody = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        var retPayload = DeserializeXmlPayload<Retention>(retBody);
        if (_Backend.ObjectLock is { } retentionWriter)
            await retentionWriter.SetRetentionAsync(req.Bucket!, req.Key!, req.VersionId, retPayload, cancellationToken).ConfigureAwait(false);
        else if (string.IsNullOrEmpty(req.VersionId))
            await RequireStorageService(_Backend.SetRetentionService, nameof(IS3StorageBackend.SetRetentionService)).SetRetentionAsync(req.Bucket!, req.Key!, retPayload, cancellationToken).ConfigureAwait(false);
        else
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "Version-specific retention is not supported."));
        return CreateEmptyResponse(200);
    }

    private async Task<S3ServerResponse> HandleObjectRestoreAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        var restoreBackend = _Backend.ObjectRestore ??
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "Object restore is not supported by this backend."));
        string restoreBody = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        var restoreRequest = DeserializeXmlPayload<RestoreRequest>(restoreBody);
        var restoreResult = await restoreBackend.RestoreObjectAsync(req.Bucket!, req.Key!, restoreRequest, cancellationToken).ConfigureAwait(false);
        var restoreResp = CreateEmptyResponse(restoreResult.AlreadyRestored ? 200 : 202);
        if (!string.IsNullOrEmpty(restoreResult.RestoreOutputPath))
            restoreResp.Headers[Constants.HeaderRestoreOutputPath] = restoreResult.RestoreOutputPath;
        return restoreResp;
    }

    private async Task<S3ServerResponse> HandleObjectReadTagsAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        var tags = await RequireStorageService(_Backend.GetObjectTagsService, nameof(IS3StorageBackend.GetObjectTagsService)).GetObjectTagsAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false);
        return CreateXmlResponse(200, tags);
    }

    private async Task<S3ServerResponse> HandleObjectWriteTagsAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        string tagsBody = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        var tagging = DeserializeXmlPayload<Tagging>(tagsBody);
        await RequireStorageService(_Backend.SetObjectTagsService, nameof(IS3StorageBackend.SetObjectTagsService)).SetObjectTagsAsync(req.Bucket!, req.Key!, tagging, req.VersionId, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(200);
    }

    private async Task<S3ServerResponse> HandleObjectDeleteTagsAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        await RequireStorageService(_Backend.DeleteObjectTagsService, nameof(IS3StorageBackend.DeleteObjectTagsService)).DeleteObjectTagsAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(204);
    }

    private async Task<S3ServerResponse> HandleObjectReadAclAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        var acl = await RequireStorageService(_Backend.GetObjectAclService, nameof(IS3StorageBackend.GetObjectAclService)).GetObjectAclAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false);
        return CreateXmlResponse(200, acl);
    }

    private async Task<S3ServerResponse> HandleObjectWriteAclAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket) || string.IsNullOrEmpty(req.Key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        string aclBody = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        var currentObjectAcl = await RequireStorageService(_Backend.GetObjectAclService, nameof(IS3StorageBackend.GetObjectAclService)).GetObjectAclAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false);
        Owner objectAclOwner = currentObjectAcl.Owner ?? PrincipalOwner(req) ?? S3AclPolicyBuilder.CreateOwner("owner");
        string? aclBucketOwnerId = (await GetBucketOwnerAsync(req.Bucket!, cancellationToken).ConfigureAwait(false))?.ID;
        var policy = BuildAclWritePolicy(req, aclBody, objectAclOwner, aclBucketOwnerId, forBucket: false);
        await RequireStorageService(_Backend.SetObjectAclService, nameof(IS3StorageBackend.SetObjectAclService)).SetObjectAclAsync(req.Bucket!, req.Key!, policy, req.VersionId, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(200);
    }
}
