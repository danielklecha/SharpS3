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
    private async Task AuthorizeAsync(S3Request req, CancellationToken cancellationToken)
    {
        if (!_Settings.EnableSignatures || req.RequestType == S3RequestType.Options)
            return;
        if (req.Principal == null)
            throw new S3Exception(new Error(ErrorCode.AccessDenied));
        await _Authorizer.AuthorizeAsync(req, req.Principal, cancellationToken).ConfigureAwait(false);
    }

    private Owner? PrincipalOwner(S3Request req) =>
        _Settings.EnableSignatures && req.Principal is { IsAnonymous: false } principal
            ? S3AclPolicyBuilder.CreateOwner(principal.AccessKey!)
            : null;

    private async Task<Owner?> GetBucketOwnerAsync(string bucket, CancellationToken cancellationToken)
    {
        if (_Backend.GetBucketAclService == null)
            return null;
        try
        {
            return (await _Backend.GetBucketAclService.GetBucketAclAsync(bucket, cancellationToken).ConfigureAwait(false))?.Owner;
        }
        catch (S3Exception ex) when (ex.Error?.Code == ErrorCode.NoSuchBucket)
        {
            return null;
        }
    }

    private AccessControlPolicy BuildAclWritePolicy(S3Request req, string body, Owner currentOwner, string? bucketOwnerId, bool forBucket)
    {
        bool hasHeaders = S3AclPolicyBuilder.HasAclHeaders(req);
        if (!string.IsNullOrWhiteSpace(body))
        {
            if (hasHeaders)
                throw new S3Exception(new Error(ErrorCode.UnexpectedContent, "ACL headers and an ACL request body cannot both be specified."));
            // Without signature validation there is no verified identity, so ownership is not protected.
            return S3AclPolicyBuilder.NormalizeUploaded(
                DeserializeXmlPayload<AccessControlPolicy>(body), currentOwner, allowOwnerChange: !_Settings.EnableSignatures);
        }

        return S3AclPolicyBuilder.FromHeaders(req, currentOwner, bucketOwnerId, forBucket)
            ?? throw new S3Exception(new Error(ErrorCode.MissingSecurityHeader, "An ACL request body or ACL header is required."));
    }

    private void ValidateNewObjectAclHeaders(S3Request req)
    {
        if (!S3AclPolicyBuilder.HasAclHeaders(req))
            return;
        if (_Backend.SetObjectAclService == null)
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "The storage backend does not support ACLs."));
        S3AclPolicyBuilder.FromHeaders(req, S3AclPolicyBuilder.CreateOwner("pending"), null, forBucket: false);
    }

    /// <summary>
    /// Records the writer as owner of a newly written object and applies any canned or grant ACL headers.
    /// </summary>
    private async Task ApplyNewObjectAclAsync(S3Request req, string bucket, string key, string? versionId, CancellationToken cancellationToken)
    {
        Owner? owner = PrincipalOwner(req);
        bool hasHeaders = S3AclPolicyBuilder.HasAclHeaders(req);
        if ((owner == null && !hasHeaders) || _Backend.SetObjectAclService == null)
            return;

        Owner? bucketOwner = await GetBucketOwnerAsync(bucket, cancellationToken).ConfigureAwait(false);
        owner ??= bucketOwner ?? S3AclPolicyBuilder.CreateOwner("owner");
        AccessControlPolicy policy = S3AclPolicyBuilder.FromHeaders(req, owner, bucketOwner?.ID, forBucket: false)
            ?? S3AclPolicyBuilder.CreatePrivate(owner);
        await _Backend.SetObjectAclService.SetObjectAclAsync(bucket, key, policy, versionId, cancellationToken).ConfigureAwait(false);
    }
}
