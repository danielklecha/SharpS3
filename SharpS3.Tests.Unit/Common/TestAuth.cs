namespace SharpS3.Tests.Unit;

using System.Collections.Generic;
using System.Threading.Tasks;
using SharpS3.Auth;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;

/// <summary>
/// Helpers for tests that bypass signature validation.
/// </summary>
internal static class TestAuth
{
    /// <summary>
    /// Marks a request as authenticated for its <see cref="S3Request.AccessKey"/> (or a default test key).
    /// </summary>
    public static void Authenticate(S3Request request, string defaultAccessKey = "test-key")
    {
        string accessKey = string.IsNullOrEmpty(request.AccessKey) ? defaultAccessKey : request.AccessKey!;
        request.AccessKey = accessKey;
        request.IsSignatureValidated = true;
        request.Principal = S3Principal.ForAccessKey(accessKey);
    }

    /// <summary>
    /// Grants every authenticated principal full control of a bucket for tests not concerned with authorization.
    /// </summary>
    public static Task GrantAuthenticatedUsersAsync(IS3StorageBackend backend, string bucket, string owner = "owner-id") =>
        backend.SetBucketAclService!.SetBucketAclAsync(bucket, new AccessControlPolicy(
            new Owner(owner, owner),
            new AccessControlList(new List<Grant>
            {
                new(new Group { URI = S3AclAuthorizer.AuthenticatedUsersUri }, PermissionEnum.FullControl)
            })));
}
