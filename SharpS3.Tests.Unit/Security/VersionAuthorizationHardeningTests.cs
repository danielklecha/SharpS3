namespace SharpS3.Tests.Unit.Security;

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Auth;
using SharpS3.Dispatch;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage.MemoryStorage;

[TestClass]
public sealed class VersionAuthorizationHardeningTests
{
    [TestMethod]
    public async Task VersionReadAuthorization_UsesAclFromRequestedVersion()
    {
        const string bucket = "version-acl-bucket";
        const string key = "protected.txt";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(
            bucket, new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.SetBucketAclService!.SetBucketAclAsync(bucket, CreatePolicy(publicRead: false));

        var settings = new SharpS3Settings { EnableSignatures = true };
        var dispatcher = new S3RequestDispatcher(backend, settings);
        var first = await PutAsync(backend, bucket, key, "private-old");
        await backend.SetObjectAclService!.SetObjectAclAsync(
            bucket, key, CreatePolicy(publicRead: false), first.VersionId);
        var second = await PutAsync(backend, bucket, key, "public-new");
        await backend.SetObjectAclService.SetObjectAclAsync(
            bucket, key, CreatePolicy(publicRead: true), second.VersionId);

        var oldDenied = () => DispatchReadAsync(dispatcher, bucket, key, first.VersionId);
        (await oldDenied.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.AccessDenied);
        using (S3ServerResponse response = await DispatchReadAsync(dispatcher, bucket, key, second.VersionId))
        {
            response.StatusCode.Should().Be(200);
            (await new StreamReader(response.BodyStream!).ReadToEndAsync()).Should().Be("public-new");
        }

        await backend.SetObjectAclService.SetObjectAclAsync(
            bucket, key, CreatePolicy(publicRead: true), first.VersionId);
        await backend.SetObjectAclService.SetObjectAclAsync(
            bucket, key, CreatePolicy(publicRead: false), second.VersionId);

        using (S3ServerResponse response = await DispatchReadAsync(dispatcher, bucket, key, first.VersionId))
        {
            response.StatusCode.Should().Be(200);
            (await new StreamReader(response.BodyStream!).ReadToEndAsync()).Should().Be("private-old");
        }
        var newDenied = () => DispatchReadAsync(dispatcher, bucket, key, second.VersionId);
        (await newDenied.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.AccessDenied);
    }

    private static Task<(string ETag, string VersionId)> PutAsync(
        InMemoryStorageBackend backend, string bucket, string key, string content)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        return backend.ObjectLock.PutLockedObjectAsync(
            bucket, key, new MemoryStream(bytes), bytes.Length, "text/plain", null, null, null);
    }

    private static async Task<S3ServerResponse> DispatchReadAsync(
        S3RequestDispatcher dispatcher, string bucket, string key, string versionId)
    {
        var request = new S3Request(
            "GET",
            $"/{bucket}/{key}",
            new Dictionary<string, string> { ["versionId"] = versionId },
            new Dictionary<string, string[]>(),
            Stream.Null,
            dispatcher.Settings);
        TestAuth.Authenticate(request, "other-key");
        return await dispatcher.DispatchAsync(request);
    }

    private static AccessControlPolicy CreatePolicy(bool publicRead)
    {
        var grants = new List<Grant>
        {
            new(new CanonicalUser { ID = "owner-key" }, PermissionEnum.FullControl)
        };
        if (publicRead)
            grants.Add(new Grant(new Group { URI = S3AclAuthorizer.AllUsersUri }, PermissionEnum.Read));
        return new AccessControlPolicy(new Owner("owner-key", "owner-key"), new AccessControlList(grants));
    }
}
