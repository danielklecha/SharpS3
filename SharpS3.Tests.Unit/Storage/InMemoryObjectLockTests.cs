namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Dispatch;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage.MemoryStorage;

[TestClass]
public class InMemoryObjectLockTests
{
    [TestMethod]
    public async Task VersionProtectionSurvivesOverwriteDeleteMarkersAndBulkDelete()
    {
        var backend = new InMemoryStorageBackend();
        await backend.ObjectLock.CreateLockedBucketAsync("locked-bucket", null);
        var first = await backend.ObjectLock.PutLockedObjectAsync("locked-bucket", "key", Stream.Null, 0, null, null,
            new LegalHold("ON"), null);
        var second = await backend.ObjectLock.PutLockedObjectAsync("locked-bucket", "key", Stream.Null, 0, null, null, null,
            new Retention(RetentionModeEnum.Compliance, DateTime.UtcNow.AddDays(5)));
        first.VersionId.Should().NotBe(second.VersionId);
        (await backend.ObjectLock.GetLegalHoldAsync("locked-bucket", "key", first.VersionId)).Status.Should().Be("ON");
        (await backend.ObjectLock.GetLegalHoldAsync("locked-bucket", "key", second.VersionId)).Status.Should().Be("OFF");

        var deleteFirst = () => backend.DeleteObjectService!.DeleteObjectAsync("locked-bucket", "key", first.VersionId);
        var deleteSecond = () => backend.DeleteObjectService!.DeleteObjectAsync("locked-bucket", "key", second.VersionId);
        (await deleteFirst.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
        (await deleteSecond.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.AccessDenied);

        await backend.DeleteObjectService!.DeleteObjectAsync("locked-bucket", "key");
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("locked-bucket", "key")).Should().BeNull();
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("locked-bucket", "key", first.VersionId)).Should().NotBeNull();
        var result = await backend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("locked-bucket", new DeleteMultiple
        {
            Objects = new List<SharpS3.Models.Object>
            {
                new() { Key = "key", VersionId = first.VersionId },
                new() { Key = "key", VersionId = second.VersionId }
            }
        });
        result.Errors.Should().HaveCount(2).And.OnlyContain(error => error.Code == ErrorCode.AccessDenied);
        result.DeletedObjects.Should().BeEmpty();

        await backend.ObjectLock.SetLegalHoldAsync("locked-bucket", "key", first.VersionId, new LegalHold("OFF"));
        await backend.DeleteObjectService!.DeleteObjectAsync("locked-bucket", "key", first.VersionId);
        var shorter = () => backend.ObjectLock.SetRetentionAsync("locked-bucket", "key", second.VersionId,
            new Retention(RetentionModeEnum.Compliance, DateTime.UtcNow.AddDays(1)));
        (await shorter.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
        var weaken = () => backend.ObjectLock.SetRetentionAsync("locked-bucket", "key", second.VersionId,
            new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(10)));
        (await weaken.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
        await backend.ObjectLock.SetRetentionAsync("locked-bucket", "key", second.VersionId,
            new Retention(RetentionModeEnum.Compliance, DateTime.UtcNow.AddDays(10)));
        (await deleteSecond.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.AccessDenied);

        var suspend = () => backend.SetBucketVersioningService!.SetBucketVersioningAsync("locked-bucket", new VersioningConfiguration
        {
            Status = VersioningStatusEnum.Suspended
        });
        (await suspend.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.InvalidBucketState);
    }

    [TestMethod]
    public async Task DefaultRetentionAppliesToPutCopyAndMultipartAndCannotBeMutatedExternally()
    {
        var backend = new InMemoryStorageBackend();
        await backend.ObjectLock.CreateLockedBucketAsync("defaults-bucket", null);
        var config = new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule { DefaultRetention = new DefaultRetention { Mode = RetentionModeEnum.Governance, Days = 2 } }
        };
        await backend.ObjectLock.SetObjectLockConfigurationAsync("defaults-bucket", config);
        config.Rule.DefaultRetention.Days = 0;
        var put = await backend.ObjectLock.PutLockedObjectAsync("defaults-bucket", "source", Stream.Null, 0, null, null, null, null);
        var copy = await backend.CopyObjectService!.CopyObjectAsync("defaults-bucket", "source", "defaults-bucket", "copy");
        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("defaults-bucket", "multipart");
        var etag = await backend.UploadPartService!.UploadPartAsync("defaults-bucket", "multipart", upload.UploadId, 1, Stream.Null, 0);
        var completed = await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("defaults-bucket", "multipart", upload.UploadId,
            new CompleteMultipartUpload { Parts = new List<Part> { new() { PartNumber = 1, ETag = etag } } });

        foreach (var item in new[] { (Key: "source", Version: put.VersionId), (Key: "copy", Version: copy.VersionId), (Key: "multipart", Version: completed.VersionId) })
        {
            var retention = await backend.ObjectLock.GetRetentionAsync("defaults-bucket", item.Key, item.Version);
            retention.Mode.Should().Be(RetentionModeEnum.Governance);
            retention.RetainUntilDate.Should().BeAfter(DateTime.UtcNow.AddDays(1));
            retention.RetainUntilDate = DateTime.UtcNow.AddDays(-1);
            var delete = () => backend.DeleteObjectService!.DeleteObjectAsync("defaults-bucket", item.Key, item.Version);
            (await delete.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
        }
    }

    [TestMethod]
    public async Task InvalidOrMutableLockInputsCannotSilentlyRemoveProtection()
    {
        var backend = new InMemoryStorageBackend();
        await backend.ObjectLock.CreateLockedBucketAsync("lock-inputs", null);
        var hold = new LegalHold("ON");
        var retention = new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(1));
        var put = await backend.ObjectLock.PutLockedObjectAsync("lock-inputs", "key", Stream.Null, 0, null, null, hold, retention);
        hold.Status = "OFF";
        retention.Mode = RetentionModeEnum.None;
        retention.RetainUntilDate = DateTime.UtcNow.AddDays(-1);
        var delete = () => backend.DeleteObjectService!.DeleteObjectAsync("lock-inputs", "key", put.VersionId);
        (await delete.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.AccessDenied);

        var invalid = () => backend.ObjectLock.PutLockedObjectAsync("lock-inputs", "invalid", Stream.Null, 0, null, null,
            null, new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(-1)));
        (await invalid.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("lock-inputs", "invalid")).Should().BeNull();
        await backend.DeleteObjectService!.DeleteObjectAsync("lock-inputs", "invalid");

        var disabled = () => backend.ObjectLock.SetObjectLockConfigurationAsync("lock-inputs",
            new ObjectLockConfiguration { ObjectLockEnabled = "Disabled" });
        (await disabled.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
        (await delete.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
    }

    [TestMethod]
    public async Task DispatcherSupportsLockConfigurationHeadersAndVersionSpecificOperations()
    {
        var backend = new InMemoryStorageBackend();
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        using (var response = await dispatcher.DispatchAsync(Request("PUT", "/lock-bucket", headers:
            new Dictionary<string, string[]> { ["x-amz-bucket-object-lock-enabled"] = new[] { "true" } })))
            response.StatusCode.Should().Be(200);
        string configuration = "<ObjectLockConfiguration><ObjectLockEnabled>Enabled</ObjectLockEnabled><Rule><DefaultRetention><Mode>GOVERNANCE</Mode><Days>3</Days></DefaultRetention></Rule></ObjectLockConfiguration>";
        using (var response = await dispatcher.DispatchAsync(Request("PUT", "/lock-bucket",
            new Dictionary<string, string> { ["object-lock"] = "" }, body: configuration)))
            response.StatusCode.Should().Be(200);
        using (var response = await dispatcher.DispatchAsync(Request("GET", "/lock-bucket",
            new Dictionary<string, string> { ["object-lock"] = "" })))
        {
            using var reader = new StreamReader(response.BodyStream);
            (await reader.ReadToEndAsync()).Should().Contain("<Days>3</Days>");
        }

        string version;
        using (var response = await dispatcher.DispatchAsync(Request("PUT", "/lock-bucket/object",
            headers: new Dictionary<string, string[]> { ["x-amz-object-lock-legal-hold"] = new[] { "ON" } })))
            version = response.Headers["x-amz-version-id"];
        var query = new Dictionary<string, string> { ["legal-hold"] = "", ["versionId"] = version };
        using (var response = await dispatcher.DispatchAsync(Request("GET", "/lock-bucket/object", query)))
        {
            using var reader = new StreamReader(response.BodyStream);
            (await reader.ReadToEndAsync()).Should().Contain("<Status>ON</Status>");
        }
        var delete = () => dispatcher.DispatchAsync(Request("DELETE", "/lock-bucket/object",
            new Dictionary<string, string> { ["versionId"] = version }));
        (await delete.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
        var bypass = () => dispatcher.DispatchAsync(Request("DELETE", "/lock-bucket/object",
            new Dictionary<string, string> { ["versionId"] = version },
            new Dictionary<string, string[]> { ["x-amz-bypass-governance-retention"] = new[] { "true" } }));
        (await bypass.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NotImplemented);

        foreach (string method in new[] { "GET", "HEAD" })
        {
            using var response = await dispatcher.DispatchAsync(Request(method, "/lock-bucket/object",
                new Dictionary<string, string> { ["versionId"] = version }));
            response.Headers["x-amz-object-lock-legal-hold"].Should().Be("ON");
            response.Headers["x-amz-object-lock-mode"].Should().Be("GOVERNANCE");
        }

        var eventHold = () => dispatcher.DispatchAsync(Request("PUT", "/lock-bucket/object",
            new Dictionary<string, string> { ["retention"] = "", ["versionId"] = version },
            body: "<Retention><Mode>GOVERNANCE</Mode><RetainUntilDate>2099-01-01T00:00:00Z</RetainUntilDate><EventHold>ON</EventHold></Retention>"));
        (await eventHold.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
        var defaultEventHold = () => dispatcher.DispatchAsync(Request("PUT", "/lock-bucket",
            new Dictionary<string, string> { ["object-lock"] = "" },
            body: "<ObjectLockConfiguration><ObjectLockEnabled>Enabled</ObjectLockEnabled><Rule><DefaultRetention><Mode>GOVERNANCE</Mode><Days>3</Days><DefaultEventHold><Days>1</Days></DefaultEventHold></DefaultRetention></Rule></ObjectLockConfiguration>"));
        (await defaultEventHold.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public async Task ExplicitLockHeadersProtectCopiedAndMultipartVersions()
    {
        var backend = new InMemoryStorageBackend();
        await backend.ObjectLock.CreateLockedBucketAsync("headers-bucket", null);
        await backend.PutObjectService!.PutObjectAsync("headers-bucket", "source", Stream.Null, 0, null);
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var copyHeaders = new Dictionary<string, string[]>
        {
            ["x-amz-copy-source"] = new[] { "/headers-bucket/source" },
            ["x-amz-object-lock-mode"] = new[] { "COMPLIANCE" },
            ["x-amz-object-lock-retain-until-date"] = new[] { DateTime.UtcNow.AddDays(1).ToString("O") }
        };
        string copyVersion;
        using (var response = await dispatcher.DispatchAsync(Request("PUT", "/headers-bucket/copy", headers: copyHeaders)))
            copyVersion = response.Headers["x-amz-version-id"];
        (await backend.ObjectLock.GetRetentionAsync("headers-bucket", "copy", copyVersion)).Mode.Should().Be(RetentionModeEnum.Compliance);

        var init = () => dispatcher.DispatchAsync(Request("POST", "/headers-bucket/multipart",
            new Dictionary<string, string> { ["uploads"] = "" },
            new Dictionary<string, string[]> { ["x-amz-object-lock-legal-hold"] = new[] { "ON" } }));
        string uploadId;
        using (var response = await init())
        {
            using var reader = new StreamReader(response.BodyStream);
            uploadId = SharpS3.Serialization.SerializationHelper.DeserializeXml<InitiateMultipartUploadResult>(await reader.ReadToEndAsync()).UploadId;
        }
        string etag = await backend.UploadPartService!.UploadPartAsync("headers-bucket", "multipart", uploadId, 1, Stream.Null, 0);
        var completed = await backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("headers-bucket", "multipart", uploadId,
            new CompleteMultipartUpload { Parts = new List<Part> { new() { PartNumber = 1, ETag = etag } } });
        (await backend.ObjectLock.GetLegalHoldAsync("headers-bucket", "multipart", completed.VersionId)).Status.Should().Be("ON");
        foreach (var item in new[] { (Key: "copy", Version: copyVersion), (Key: "multipart", Version: completed.VersionId) })
        {
            var delete = () => backend.DeleteObjectService!.DeleteObjectAsync("headers-bucket", item.Key, item.Version);
            (await delete.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
        }
    }

    private static S3Request Request(string method, string path, Dictionary<string, string>? query = null,
        Dictionary<string, string[]>? headers = null, string? body = null) =>
        new(method, path, query ?? new Dictionary<string, string>(), headers ?? new Dictionary<string, string[]>(),
            body == null ? Stream.Null : new MemoryStream(Encoding.UTF8.GetBytes(body)));
}
