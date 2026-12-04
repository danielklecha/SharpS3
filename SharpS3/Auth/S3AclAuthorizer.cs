namespace SharpS3.Auth;

using System;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;

/// <summary>
/// Default <see cref="IS3Authorizer"/> that evaluates S3 access control lists stored by the backend.
/// </summary>
/// <remarks>
/// Rules follow Amazon S3 ACL semantics:
/// <list type="bullet">
/// <item>Object creation, overwrite, deletion and multipart operations require bucket WRITE.</item>
/// <item>Object reads require object READ; the bucket owner has implicit full control over objects in its bucket.</item>
/// <item>Reading a missing object requires bucket READ, otherwise AccessDenied hides its absence.</item>
/// <item>Bucket deletion and bucket configuration writes are restricted to the bucket owner.</item>
/// <item>Owners and grantees are matched by canonical ID, which SharpS3 equates with the access key.</item>
/// </list>
/// </remarks>
public sealed class S3AclAuthorizer : IS3Authorizer
{
    /// <summary>URI of the AllUsers group.</summary>
    public const string AllUsersUri = "http://acs.amazonaws.com/groups/global/AllUsers";

    /// <summary>URI of the AuthenticatedUsers group.</summary>
    public const string AuthenticatedUsersUri = "http://acs.amazonaws.com/groups/global/AuthenticatedUsers";

    /// <summary>URI of the LogDelivery group.</summary>
    public const string LogDeliveryUri = "http://acs.amazonaws.com/groups/s3/LogDelivery";

    private readonly IS3StorageBackend _Backend;

    /// <summary>
    /// Initializes a new authorizer reading ACLs from the backend.
    /// </summary>
    /// <param name="backend">Storage backend.</param>
    public S3AclAuthorizer(IS3StorageBackend backend)
    {
        _Backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    /// <inheritdoc />
    public async Task AuthorizeAsync(S3Request request, S3Principal principal, CancellationToken cancellationToken = default)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        if (principal == null) throw new ArgumentNullException(nameof(principal));

        switch (request.RequestType)
        {
            case S3RequestType.ListBuckets:
            case S3RequestType.BucketWrite:
                if (principal.IsAnonymous) throw AccessDenied();
                break;

            case S3RequestType.BucketExists:
            case S3RequestType.BucketRead:
            case S3RequestType.BucketReadLocation:
            case S3RequestType.BucketReadVersions:
            case S3RequestType.BucketReadMultipartUploads:
                await RequireBucketAsync(request.Bucket, PermissionEnum.Read, principal, cancellationToken).ConfigureAwait(false);
                break;
            case S3RequestType.BucketReadAcl:
                await RequireBucketAsync(request.Bucket, PermissionEnum.ReadAcp, principal, cancellationToken).ConfigureAwait(false);
                break;
            case S3RequestType.BucketWriteAcl:
            case S3RequestType.BucketDeleteAcl:
                await RequireBucketAsync(request.Bucket, PermissionEnum.WriteAcp, principal, cancellationToken).ConfigureAwait(false);
                break;
            case S3RequestType.BucketReadTags:
            case S3RequestType.BucketReadVersioning:
            case S3RequestType.BucketReadWebsite:
            case S3RequestType.BucketReadLogging:
            case S3RequestType.BucketReadObjectLock:
            case S3RequestType.BucketReadPolicy:
                await RequireBucketAsync(request.Bucket, PermissionEnum.FullControl, principal, cancellationToken).ConfigureAwait(false);
                break;
            case S3RequestType.BucketDelete:
            case S3RequestType.BucketWriteTags:
            case S3RequestType.BucketDeleteTags:
            case S3RequestType.BucketWriteVersioning:
            case S3RequestType.BucketWriteWebsite:
            case S3RequestType.BucketDeleteWebsite:
            case S3RequestType.BucketWriteLogging:
            case S3RequestType.BucketWriteObjectLock:
            case S3RequestType.BucketWritePolicy:
            case S3RequestType.BucketDeletePolicy:
                await RequireBucketOwnerAsync(request.Bucket, principal, cancellationToken).ConfigureAwait(false);
                break;

            case S3RequestType.ObjectWrite:
            case S3RequestType.ObjectDelete:
            case S3RequestType.ObjectDeleteMultiple:
            case S3RequestType.ObjectRestore:
            case S3RequestType.ObjectCreateMultipartUpload:
            case S3RequestType.ObjectUploadPart:
            case S3RequestType.ObjectCompleteMultipartUpload:
            case S3RequestType.ObjectAbortMultipartUpload:
            case S3RequestType.ObjectReadParts:
                await RequireBucketAsync(request.Bucket, PermissionEnum.Write, principal, cancellationToken).ConfigureAwait(false);
                break;
            case S3RequestType.ObjectCopy:
            case S3RequestType.ObjectUploadPartCopy:
                await RequireObjectAsync(request.CopySourceBucket, request.CopySourceKey, request.CopySourceVersionId, PermissionEnum.Read, principal, cancellationToken).ConfigureAwait(false);
                await RequireBucketAsync(request.Bucket, PermissionEnum.Write, principal, cancellationToken).ConfigureAwait(false);
                break;

            case S3RequestType.ObjectExists:
            case S3RequestType.ObjectRead:
            case S3RequestType.ObjectReadRange:
            case S3RequestType.ObjectReadTags:
            case S3RequestType.ObjectReadLegalHold:
            case S3RequestType.ObjectReadRetention:
            case S3RequestType.ObjectSelectContent:
                await RequireObjectAsync(request.Bucket, request.Key, request.VersionId, PermissionEnum.Read, principal, cancellationToken).ConfigureAwait(false);
                break;
            case S3RequestType.ObjectReadAcl:
                await RequireObjectAsync(request.Bucket, request.Key, request.VersionId, PermissionEnum.ReadAcp, principal, cancellationToken).ConfigureAwait(false);
                break;
            case S3RequestType.ObjectWriteAcl:
            case S3RequestType.ObjectDeleteAcl:
            case S3RequestType.ObjectWriteTags:
            case S3RequestType.ObjectDeleteTags:
            case S3RequestType.ObjectWriteLegalHold:
            case S3RequestType.ObjectWriteRetention:
                await RequireObjectAsync(request.Bucket, request.Key, request.VersionId, PermissionEnum.WriteAcp, principal, cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    /// <inheritdoc />
    public async Task<bool> IsBucketOwnerAsync(string bucket, S3Principal principal, CancellationToken cancellationToken = default)
    {
        if (principal == null || principal.IsAnonymous) return false;
        AccessControlPolicy? policy = await GetBucketPolicyAsync(bucket, cancellationToken).ConfigureAwait(false);
        return IsOwner(policy, principal);
    }

    /// <summary>
    /// Evaluates whether the principal holds the required permission under the supplied policy.
    /// Owners always hold every permission.
    /// </summary>
    /// <param name="policy">Access control policy.</param>
    /// <param name="required">Required permission. FULL_CONTROL requires the owner or a FULL_CONTROL grant.</param>
    /// <param name="principal">Requesting principal.</param>
    /// <returns>True when access is granted.</returns>
    public static bool HasPermission(AccessControlPolicy? policy, PermissionEnum required, S3Principal principal)
    {
        if (policy == null || principal == null) return false;
        if (IsOwner(policy, principal)) return true;
        if (policy.Acl?.Grants == null) return false;

        foreach (Grant grant in policy.Acl.Grants)
        {
            if (grant?.Grantee == null || !Matches(grant.Grantee, principal))
                continue;
            if (grant.Permission == PermissionEnum.FullControl || grant.Permission == required)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Returns whether the principal is the owner recorded in the policy.
    /// </summary>
    /// <param name="policy">Access control policy.</param>
    /// <param name="principal">Requesting principal.</param>
    /// <returns>True when the principal owns the resource.</returns>
    public static bool IsOwner(AccessControlPolicy? policy, S3Principal principal) =>
        policy?.Owner != null &&
        principal != null &&
        !principal.IsAnonymous &&
        !string.IsNullOrEmpty(policy.Owner.ID) &&
        string.Equals(policy.Owner.ID, principal.AccessKey, StringComparison.Ordinal);

    private static bool Matches(Grantee grantee, S3Principal principal)
    {
        if (!string.IsNullOrEmpty(grantee.URI))
        {
            if (string.Equals(grantee.URI, AllUsersUri, StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(grantee.URI, AuthenticatedUsersUri, StringComparison.OrdinalIgnoreCase))
                return !principal.IsAnonymous;
            return false;
        }

        return !principal.IsAnonymous &&
            !string.IsNullOrEmpty(grantee.ID) &&
            string.Equals(grantee.ID, principal.AccessKey, StringComparison.Ordinal);
    }

    private async Task RequireBucketAsync(string? bucket, PermissionEnum required, S3Principal principal, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(bucket))
            return;
        AccessControlPolicy? policy = await GetBucketPolicyAsync(bucket!, cancellationToken).ConfigureAwait(false);
        if (policy == null)
            return; // Missing bucket: let the backend report NoSuchBucket.
        if (!HasPermission(policy, required, principal))
            throw AccessDenied();
    }

    private async Task RequireBucketOwnerAsync(string? bucket, S3Principal principal, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(bucket))
            return;
        AccessControlPolicy? policy = await GetBucketPolicyAsync(bucket!, cancellationToken).ConfigureAwait(false);
        if (policy != null && !IsOwner(policy, principal))
            throw AccessDenied();
    }

    private async Task RequireObjectAsync(string? bucket, string? key, string? versionId, PermissionEnum required, S3Principal principal, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(bucket) || string.IsNullOrEmpty(key))
            return;

        AccessControlPolicy? bucketPolicy = await GetBucketPolicyAsync(bucket!, cancellationToken).ConfigureAwait(false);
        if (bucketPolicy == null)
            return;
        if (IsOwner(bucketPolicy, principal))
            return;

        AccessControlPolicy? objectPolicy;
        try
        {
            objectPolicy = await RequireService(_Backend.GetObjectAclService).GetObjectAclAsync(bucket!, key!, versionId, cancellationToken).ConfigureAwait(false);
        }
        catch (S3Exception ex) when (ex.Error?.Code == ErrorCode.NoSuchKey || ex.Error?.Code == ErrorCode.NoSuchVersion)
        {
            // Without list permission S3 reports AccessDenied rather than revealing that the key is absent.
            if (!HasPermission(bucketPolicy, PermissionEnum.Read, principal))
                throw AccessDenied();
            return;
        }

        if (!HasPermission(objectPolicy, required, principal))
            throw AccessDenied();
    }

    private async Task<AccessControlPolicy?> GetBucketPolicyAsync(string bucket, CancellationToken cancellationToken)
    {
        try
        {
            return await RequireService(_Backend.GetBucketAclService).GetBucketAclAsync(bucket, cancellationToken).ConfigureAwait(false);
        }
        catch (S3Exception ex) when (ex.Error?.Code == ErrorCode.NoSuchBucket)
        {
            return null;
        }
    }

    private static T RequireService<T>(T? service) where T : class =>
        service ?? throw new S3Exception(new Error(ErrorCode.NotImplemented,
            "The storage backend does not support ACLs, which are required for authorization."));

    private static S3Exception AccessDenied() => new(new Error(ErrorCode.AccessDenied));
}
