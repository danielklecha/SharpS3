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
    private async Task<S3ServerResponse> HandleBucketExistsAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        bool exists = await RequireStorageService(_Backend.BucketExistsService, nameof(IS3StorageBackend.BucketExistsService)).BucketExistsAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        if (!exists)
            return CreateEmptyResponse(404);
        var existsResponse = CreateEmptyResponse(200);
        if (_Backend.GetBucketLocationService != null)
        {
            string region = (await _Backend.GetBucketLocationService.GetBucketLocationAsync(req.Bucket!, cancellationToken).ConfigureAwait(false))?.Text ?? string.Empty;
            existsResponse.Headers["x-amz-bucket-region"] = region.Length == 0 ? "us-east-1" : region;
        }
        return existsResponse;
    }

    private async Task<S3ServerResponse> HandleBucketWriteAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.InvalidBucketName));
        CreateBucketConfiguration? config = null;
        if ((req.BodyStream ?? Stream.Null).CanRead)
        {
            string body = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(body))
                config = DeserializeXmlPayload<CreateBucketConfiguration>(body);
        }
        ValidateLocationConstraint(config?.LocationConstraint);
        Owner? creator = PrincipalOwner(req);
        bool hasBucketAclHeaders = S3AclPolicyBuilder.HasAclHeaders(req);
        if (hasBucketAclHeaders && _Backend.SetBucketAclService == null)
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "The storage backend does not support ACLs."));
        // Validates ACL headers before anything is created.
        AccessControlPolicy? bucketPolicy = creator == null
            ? (hasBucketAclHeaders ? S3AclPolicyBuilder.FromHeaders(req, S3AclPolicyBuilder.CreateOwner("pending"), null, forBucket: true) : null)
            : S3AclPolicyBuilder.FromHeaders(req, creator, null, forBucket: true) ?? S3AclPolicyBuilder.CreatePrivate(creator);
        if (_Backend.BucketExistsService != null &&
            await _Backend.BucketExistsService.BucketExistsAsync(req.Bucket!, cancellationToken).ConfigureAwait(false))
        {
            string? existingOwner = (await GetBucketOwnerAsync(req.Bucket!, cancellationToken).ConfigureAwait(false))?.ID;
            throw new S3Exception(new Error(
                creator == null || string.Equals(existingOwner, creator.ID, StringComparison.Ordinal)
                    ? ErrorCode.BucketAlreadyOwnedByYou
                    : ErrorCode.BucketAlreadyExists));
        }
        if (req.HeaderExists("x-amz-bucket-object-lock-enabled"))
        {
            string? enabled = req.RetrieveHeaderValue("x-amz-bucket-object-lock-enabled");
            if (!bool.TryParse(enabled, out bool lockEnabled))
                throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Invalid Object Lock enabled value."));
            if (lockEnabled)
            {
                if (_Backend.ObjectLock is not { } lockBackend)
                    throw new S3Exception(new Error(ErrorCode.NotImplemented, "Object Lock is not supported by this backend."));
                await lockBackend.CreateLockedBucketAsync(req.Bucket!, config, cancellationToken).ConfigureAwait(false);
            }
            else
                await RequireStorageService(_Backend.CreateBucketService, nameof(IS3StorageBackend.CreateBucketService)).CreateBucketAsync(req.Bucket!, config, cancellationToken).ConfigureAwait(false);
        }
        else
            await RequireStorageService(_Backend.CreateBucketService, nameof(IS3StorageBackend.CreateBucketService)).CreateBucketAsync(req.Bucket!, config, cancellationToken).ConfigureAwait(false);
        if (creator == null && bucketPolicy != null)
        {
            Owner backendOwner = await GetBucketOwnerAsync(req.Bucket!, cancellationToken).ConfigureAwait(false)
                ?? S3AclPolicyBuilder.CreateOwner("owner");
            bucketPolicy = S3AclPolicyBuilder.FromHeaders(req, backendOwner, null, forBucket: true);
        }
        if (bucketPolicy != null && _Backend.SetBucketAclService != null)
            await _Backend.SetBucketAclService.SetBucketAclAsync(req.Bucket!, bucketPolicy, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(200, ("Location", "/" + req.Bucket));
    }

    private async Task<S3ServerResponse> HandleBucketReadObjectLockAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        if (_Backend.ObjectLock is not { } bucketLockReader)
            throw new S3Exception(new Error(ErrorCode.NotImplemented));
        return CreateXmlResponse(200, await bucketLockReader.GetObjectLockConfigurationAsync(req.Bucket!, cancellationToken).ConfigureAwait(false));
    }

    private async Task<S3ServerResponse> HandleBucketWriteObjectLockAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        if (_Backend.ObjectLock is not { } bucketLockWriter)
            throw new S3Exception(new Error(ErrorCode.NotImplemented));
        string lockBody = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        var lockConfiguration = DeserializeXmlPayload<ObjectLockConfiguration>(lockBody);
        await bucketLockWriter.SetObjectLockConfigurationAsync(req.Bucket!, lockConfiguration, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(200);
    }

    private async Task<S3ServerResponse> HandleBucketDeleteAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        await RequireStorageService(_Backend.DeleteBucketService, nameof(IS3StorageBackend.DeleteBucketService)).DeleteBucketAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(204);
    }

    private async Task<S3ServerResponse> HandleBucketReadAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        var objects = await RequireStorageService(_Backend.ListObjectsService, nameof(IS3StorageBackend.ListObjectsService)).ListObjectsAsync(req.Bucket!, req, cancellationToken).ConfigureAwait(false);
        bool isV2 = req.RetrieveQueryValue("list-type") == "2";
        bool urlEncodeListing = string.Equals(req.EncodingType, "url", StringComparison.OrdinalIgnoreCase);
        string xml = ResponseSerializationContext.Run(isV2 ? 2 : 1, isV2 && !req.FetchOwner, false, () => SerializationHelper.SerializeXml(objects, true, urlEncodeListing));
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        var bucketReadResp = new S3ServerResponse
        {
            StatusCode = 200,
            ContentType = "application/xml",
            BodyStream = new MemoryStream(bytes)
        };
        bucketReadResp.Headers["Content-Length"] = bytes.Length.ToString(CultureInfo.InvariantCulture);
        return bucketReadResp;
    }

    private async Task<S3ServerResponse> HandleBucketReadLocationAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        var location = await RequireStorageService(_Backend.GetBucketLocationService, nameof(IS3StorageBackend.GetBucketLocationService)).GetBucketLocationAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        // Amazon S3 reports buckets in us-east-1 with an empty LocationConstraint.
        if (string.Equals(location?.Text, "us-east-1", StringComparison.Ordinal))
            location = new LocationConstraint(string.Empty);
        return CreateXmlResponse(200, location);
    }

    private async Task<S3ServerResponse> HandleBucketReadVersionsAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        long versionEnumerationLimit = _Settings.OperationLimits?.MaxListObjectVersionsEntries ?? 0;
        ListVersionsResult versionResults;
        if (_Backend.ListingLimits is { } versionLimitedBackend)
        {
            versionResults = await versionLimitedBackend.ListObjectVersionsAsync(
                req.Bucket!,
                versionEnumerationLimit,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            versionResults = await RequireStorageService(_Backend.ListObjectVersionsService, nameof(IS3StorageBackend.ListObjectVersionsService)).ListObjectVersionsAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
            long versionCount = versionResults.Entries.Count > 0
                ? versionResults.Entries.Count
                : (long)versionResults.Versions.Count + versionResults.DeleteMarkers.Count;
            ListingEnumerationLimit.ThrowIfExceeded(versionCount, versionEnumerationLimit);
        }
        var versions = S3ListingPaginator.PaginateVersions(versionResults, req);
        bool urlEncodeListing = string.Equals(req.EncodingType, "url", StringComparison.OrdinalIgnoreCase);
        return CreateXmlResponse(200, versions, urlEncodeListing);
    }

    private async Task<S3ServerResponse> HandleBucketReadMultipartUploadsAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        long uploadEnumerationLimit = _Settings.OperationLimits?.MaxListMultipartUploadsEntries ?? 0;
        ListMultipartUploadsResult uploadResults;
        if (_Backend.ListingLimits is { } uploadLimitedBackend)
        {
            uploadResults = await uploadLimitedBackend.ListMultipartUploadsAsync(
                req.Bucket!,
                uploadEnumerationLimit,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            uploadResults = await RequireStorageService(_Backend.ListMultipartUploadsService, nameof(IS3StorageBackend.ListMultipartUploadsService)).ListMultipartUploadsAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
            ListingEnumerationLimit.ThrowIfExceeded(uploadResults.Uploads.Count, uploadEnumerationLimit);
        }
        var uploads = S3ListingPaginator.PaginateUploads(uploadResults, req);
        bool urlEncodeListing = string.Equals(req.EncodingType, "url", StringComparison.OrdinalIgnoreCase);
        return CreateXmlResponse(200, uploads, urlEncodeListing);
    }

    private async Task<S3ServerResponse> HandleBucketReadAclAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        var bAcl = await RequireStorageService(_Backend.GetBucketAclService, nameof(IS3StorageBackend.GetBucketAclService)).GetBucketAclAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        return CreateXmlResponse(200, bAcl);
    }

    private async Task<S3ServerResponse> HandleBucketWriteAclAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        string bAclBody = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        var currentBucketAcl = await RequireStorageService(_Backend.GetBucketAclService, nameof(IS3StorageBackend.GetBucketAclService)).GetBucketAclAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        Owner bucketAclOwner = currentBucketAcl.Owner ?? PrincipalOwner(req) ?? S3AclPolicyBuilder.CreateOwner("owner");
        AccessControlPolicy bAclPolicy = BuildAclWritePolicy(req, bAclBody, bucketAclOwner, bucketAclOwner.ID, forBucket: true);
        await RequireStorageService(_Backend.SetBucketAclService, nameof(IS3StorageBackend.SetBucketAclService)).SetBucketAclAsync(req.Bucket!, bAclPolicy, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(200);
    }

    private async Task<S3ServerResponse> HandleBucketDeleteAclAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        if (_Settings.EnableSignatures && _Backend.SetBucketAclService != null)
        {
            // Resetting to private keeps the current owner; dropping the ACL would hand the bucket to the backend default owner.
            Owner owner = await GetBucketOwnerAsync(req.Bucket!, cancellationToken).ConfigureAwait(false)
                ?? throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
            await _Backend.SetBucketAclService.SetBucketAclAsync(req.Bucket!, S3AclPolicyBuilder.CreatePrivate(owner), cancellationToken).ConfigureAwait(false);
            return CreateEmptyResponse(204);
        }
        await RequireStorageService(_Backend.DeleteBucketAclService, nameof(IS3StorageBackend.DeleteBucketAclService)).DeleteBucketAclAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(204);
    }

    private async Task<S3ServerResponse> HandleBucketReadTagsAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        var bTags = await RequireStorageService(_Backend.GetBucketTagsService, nameof(IS3StorageBackend.GetBucketTagsService)).GetBucketTagsAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        return CreateXmlResponse(200, bTags);
    }

    private async Task<S3ServerResponse> HandleBucketWriteTagsAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        string bTagsBody = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        var bTagging = DeserializeXmlPayload<Tagging>(bTagsBody);
        await RequireStorageService(_Backend.SetBucketTagsService, nameof(IS3StorageBackend.SetBucketTagsService)).SetBucketTagsAsync(req.Bucket!, bTagging, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(200);
    }

    private async Task<S3ServerResponse> HandleBucketDeleteTagsAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        await RequireStorageService(_Backend.DeleteBucketTagsService, nameof(IS3StorageBackend.DeleteBucketTagsService)).DeleteBucketTagsAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(204);
    }

    private async Task<S3ServerResponse> HandleBucketReadVersioningAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        var bVersioning = await RequireStorageService(_Backend.GetBucketVersioningService, nameof(IS3StorageBackend.GetBucketVersioningService)).GetBucketVersioningAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        return CreateXmlResponse(200, bVersioning);
    }

    private async Task<S3ServerResponse> HandleBucketWriteVersioningAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        string bVerBody = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        var bVerConfig = DeserializeXmlPayload<VersioningConfiguration>(bVerBody);
        if (bVerConfig.Status == VersioningStatusEnum.Enabled &&
            (_Backend.StorageCapabilities is not { } versionCapabilities ||
             (versionCapabilities.Capabilities & S3StorageCapabilities.Versioning) == 0))
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "The storage backend does not support versioning."));
        await RequireStorageService(_Backend.SetBucketVersioningService, nameof(IS3StorageBackend.SetBucketVersioningService)).SetBucketVersioningAsync(req.Bucket!, bVerConfig, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(200);
    }

    private async Task<S3ServerResponse> HandleBucketReadWebsiteAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        var bWebsite = await RequireStorageService(_Backend.GetBucketWebsiteService, nameof(IS3StorageBackend.GetBucketWebsiteService)).GetBucketWebsiteAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        return CreateXmlResponse(200, bWebsite);
    }

    private async Task<S3ServerResponse> HandleBucketWriteWebsiteAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        string bWebBody = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        var bWebConfig = DeserializeXmlPayload<WebsiteConfiguration>(bWebBody);
        await RequireStorageService(_Backend.SetBucketWebsiteService, nameof(IS3StorageBackend.SetBucketWebsiteService)).SetBucketWebsiteAsync(req.Bucket!, bWebConfig, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(200);
    }

    private async Task<S3ServerResponse> HandleBucketDeleteWebsiteAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        await RequireStorageService(_Backend.DeleteBucketWebsiteService, nameof(IS3StorageBackend.DeleteBucketWebsiteService)).DeleteBucketWebsiteAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(204);
    }

    private async Task<S3ServerResponse> HandleBucketReadLoggingAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        var bLogging = await RequireStorageService(_Backend.GetBucketLoggingService, nameof(IS3StorageBackend.GetBucketLoggingService)).GetBucketLoggingAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        return CreateXmlResponse(200, bLogging);
    }

    private async Task<S3ServerResponse> HandleBucketWriteLoggingAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        string bLogBody = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        var bLogStatus = DeserializeXmlPayload<BucketLoggingStatus>(bLogBody);
        await RequireStorageService(_Backend.SetBucketLoggingService, nameof(IS3StorageBackend.SetBucketLoggingService)).SetBucketLoggingAsync(req.Bucket!, bLogStatus, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(200);
    }

    private async Task<S3ServerResponse> HandleBucketReadPolicyAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        string policy = await RequireStorageService(_Backend.GetBucketPolicyService, nameof(IS3StorageBackend.GetBucketPolicyService)).GetBucketPolicyAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(policy))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucketPolicy));
        var response = CreateEmptyResponse(200);
        response.ContentType = "application/json";
        response.BodyStream = new MemoryStream(Encoding.UTF8.GetBytes(policy));
        response.Headers["Content-Length"] = response.BodyStream.Length.ToString(CultureInfo.InvariantCulture);
        return response;
    }

    private async Task<S3ServerResponse> HandleBucketWritePolicyAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        string policy = await ReadVerifiedBodyStringAsync(req, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(policy))
            throw new S3Exception(new Error(ErrorCode.MalformedXML, "The policy is empty."));
        await RequireStorageService(_Backend.PutBucketPolicyService, nameof(IS3StorageBackend.PutBucketPolicyService)).PutBucketPolicyAsync(req.Bucket!, policy, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(204);
    }

    private async Task<S3ServerResponse> HandleBucketDeletePolicyAsync(S3Request req, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(req.Bucket))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        await RequireStorageService(_Backend.DeleteBucketPolicyService, nameof(IS3StorageBackend.DeleteBucketPolicyService)).DeleteBucketPolicyAsync(req.Bucket!, cancellationToken).ConfigureAwait(false);
        return CreateEmptyResponse(204);
    }
}
