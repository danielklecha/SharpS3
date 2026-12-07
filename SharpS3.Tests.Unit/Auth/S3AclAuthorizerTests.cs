namespace SharpS3.Tests.Unit.Auth;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage.CallbackStorage;

[TestClass]
public class S3AclAuthorizerTests
{
    private static readonly S3Principal Reader = S3Principal.ForAccessKey("reader");

    private static AccessControlPolicy BucketPolicy(string ownerId, params Grant[] grants) =>
        new(new Owner(ownerId, "Owner"), new AccessControlList(new List<Grant>(grants)));

    [TestMethod]
    public async Task ObjectRead_NoSuchVersion_WithBucketReadPermission_ReturnsWithoutThrowing()
    {
        // Exercises line 232: the NoSuchVersion arm of the catch filter,
        // then the HasPermission == true path that returns without throwing.
        var backend = new CallbackStorageBackend
        {
            GetBucketAcl = (_, _) => Task.FromResult(
                BucketPolicy("other", new Grant(new CanonicalUser { ID = "reader" }, PermissionEnum.Read))),
            GetObjectAcl = (_, _, _, _) => throw new S3Exception(new Error(ErrorCode.NoSuchVersion))
        };
        var authorizer = new S3AclAuthorizer(backend);
        var request = new S3Request("GET", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>(), Stream.Null, new SharpS3Settings())
        {
            RequestType = S3RequestType.ObjectRead,
            Bucket = "bucket",
            Key = "key"
        };

        Func<Task> act = () => authorizer.AuthorizeAsync(request, Reader);
        await act.Should().NotThrowAsync();
    }

    [TestMethod]
    public async Task ObjectRead_NoSuchKey_WithoutBucketReadPermission_ThrowsAccessDenied()
    {
        // Exercises line 232: the NoSuchKey arm of the catch filter,
        // then the !HasPermission == true path that throws AccessDenied.
        var backend = new CallbackStorageBackend
        {
            GetBucketAcl = (_, _) => Task.FromResult(BucketPolicy("other")),
            GetObjectAcl = (_, _, _, _) => throw new S3Exception(new Error(ErrorCode.NoSuchKey))
        };
        var authorizer = new S3AclAuthorizer(backend);
        var request = new S3Request("GET", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>(), Stream.Null, new SharpS3Settings())
        {
            RequestType = S3RequestType.ObjectRead,
            Bucket = "bucket",
            Key = "key"
        };

        Func<Task> act = () => authorizer.AuthorizeAsync(request, Reader);
        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.AccessDenied);
    }

    [TestMethod]
    public async Task BucketRead_GetBucketAcl_NonNoSuchBucketError_Propagates()
    {
        // Exercises line 250: a non-NoSuchBucket S3Exception does not match the when filter,
        // so the exception propagates out of GetBucketPolicyAsync.
        var backend = new CallbackStorageBackend
        {
            GetBucketAcl = (_, _) => throw new S3Exception(new Error(ErrorCode.AccessDenied))
        };
        var authorizer = new S3AclAuthorizer(backend);
        var request = new S3Request("GET", "/bucket", new Dictionary<string, string>(),
            new Dictionary<string, string[]>(), Stream.Null, new SharpS3Settings())
        {
            RequestType = S3RequestType.BucketRead,
            Bucket = "bucket"
        };

        Func<Task> act = () => authorizer.AuthorizeAsync(request, Reader);
        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.AccessDenied);
    }
}
