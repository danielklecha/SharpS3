namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Dispatch;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.MemoryStorage;

public partial class S3RequestDispatcherTests
{
    [TestMethod]
    public async Task DispatchAsync_ExceptionHandling_Coverage()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("exc-bucket", null);
        await backend.PutObjectService!.PutObjectAsync("exc-bucket", "test.txt", new MemoryStream(new byte[] { 1, 2, 3 }), 3, "text/plain");

        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var s3Server = new SharpS3Server(new SharpS3Settings { EnableSignatures = false });

        var reqMissing = (S3Request)await s3Server.ReceiveRequestAsync(
            "GET", "/exc-bucket/missing.txt", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        reqMissing.RequestType = S3RequestType.ObjectRead;
        reqMissing.Bucket = "exc-bucket";
        reqMissing.Key = "missing.txt";

        var actMissing = async () => await dispatcher.DispatchAsync(reqMissing);
        await actMissing.Should().ThrowAsync<Exception>();
    }

    [TestMethod]
    public async Task DispatchAsync_MaxRequestBodySize_Enforcement_Coverage()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("bodysizebucket", null);

        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            OperationLimits = new OperationLimitsSettings
            {
                MaxRequestBodySize = 100
            }
        };

        var dispatcher = new S3RequestDispatcher(backend, settings);
        var s3Server = new SharpS3Server(new SharpS3Settings { EnableSignatures = false });

        var reqLarge = new S3Request(
            "PUT",
            "/bodysizebucket/large.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["content-length"] = new[] { "200" } },
            new MemoryStream(new byte[200]));
        reqLarge.RequestType = S3RequestType.ObjectWrite;
        reqLarge.Bucket = "bodysizebucket";
        reqLarge.Key = "large.txt";
        reqLarge.DecodedContentLength = 200;

        var actLarge = async () => await dispatcher.DispatchAsync(reqLarge);
        (await actLarge.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.EntityTooLarge);

        var reqSmall = new S3Request(
            "PUT",
            "/bodysizebucket/small.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["content-length"] = new[] { "50" } },
            new MemoryStream(new byte[50]));
        reqSmall.RequestType = S3RequestType.ObjectWrite;
        reqSmall.Bucket = "bodysizebucket";
        reqSmall.Key = "small.txt";
        reqSmall.DecodedContentLength = 50;

        var respSmall = await dispatcher.DispatchAsync(reqSmall);
        respSmall.StatusCode.Should().Be(200);
        respSmall.Dispose();
    }

    [TestMethod]
    public async Task DispatchAsync_ClientConnectionSlot_GetOrAdd_Coverage()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("slot-bucket", null);

        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            OperationLimits = new OperationLimitsSettings
            {
                MaxConcurrentRequestsPerClient = 5
            }
        };

        var dispatcher = new S3RequestDispatcher(backend, settings);
        var s3Server = new SharpS3Server(new SharpS3Settings { EnableSignatures = false });

        for (int i = 0; i < 3; i++)
        {
            var req = (S3Request)await s3Server.ReceiveRequestAsync(
                "HEAD", "/slot-bucket", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
            req.RequestType = S3RequestType.BucketExists;
            req.Bucket = "slot-bucket";
            req.AccessKey = "same-client";

            using (var resp = await dispatcher.DispatchAsync(req))
            {
                resp.StatusCode.Should().Be(200);
            }
        }
    }

    [TestMethod]
    public async Task DispatchAsync_RateLimiting_Timestamps_GetOrAdd_Coverage()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("rate-bucket", null);

        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            OperationLimits = new OperationLimitsSettings
            {
                MaxRequestsPerClientPerMinute = 10
            }
        };

        var dispatcher = new S3RequestDispatcher(backend, settings);
        var s3Server = new SharpS3Server(new SharpS3Settings { EnableSignatures = false });

        for (int i = 0; i < 3; i++)
        {
            var req = (S3Request)await s3Server.ReceiveRequestAsync(
                "HEAD", "/rate-bucket", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
            req.RequestType = S3RequestType.BucketExists;
            req.Bucket = "rate-bucket";
            req.AccessKey = "rate-client";

            using (var resp = await dispatcher.DispatchAsync(req))
            {
                resp.StatusCode.Should().Be(200);
            }
        }
    }
}
