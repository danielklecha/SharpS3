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
    public async Task InternalDispatchAsync_BucketOperations_Coverage()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("bucketops", null);

        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var s3Server = new SharpS3Server(new SharpS3Settings { EnableSignatures = false });
        
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["host"] = new[] { "localhost" }
        };

        // BucketWriteAcl
        var reqWriteAcl = (S3Request)await s3Server.ReceiveRequestAsync(
            "PUT", "/bucketops", new Dictionary<string, string> { ["acl"] = "" },
            new Dictionary<string, string[]>(headers, StringComparer.OrdinalIgnoreCase) { ["x-amz-acl"] = new[] { "public-read" } },
            Stream.Null);
        reqWriteAcl.RequestType = S3RequestType.BucketWriteAcl;
        reqWriteAcl.Bucket = "bucketops";
        using (var resp = await dispatcher.DispatchAsync(reqWriteAcl))
        {
            resp.StatusCode.Should().Be(200);
        }

        // BucketDeleteAcl
        var reqDelAcl = (S3Request)await s3Server.ReceiveRequestAsync(
            "DELETE", "/bucketops", new Dictionary<string, string> { ["acl"] = "" }, headers, Stream.Null);
        reqDelAcl.RequestType = S3RequestType.BucketDeleteAcl;
        reqDelAcl.Bucket = "bucketops";
        using (var resp = await dispatcher.DispatchAsync(reqDelAcl))
        {
            resp.StatusCode.Should().Be(204);
        }

        // BucketReadTags
        var reqReadTags = (S3Request)await s3Server.ReceiveRequestAsync(
            "GET", "/bucketops", new Dictionary<string, string> { ["tagging"] = "" }, headers, Stream.Null);
        reqReadTags.RequestType = S3RequestType.BucketReadTags;
        reqReadTags.Bucket = "bucketops";
        // Tags don't exist, expect 404/NoSuchTagSet
        var actReadTags = async () => await dispatcher.DispatchAsync(reqReadTags);
        await actReadTags.Should().ThrowAsync<S3Exception>()
            .Where(e => e.Error.Code == ErrorCode.NoSuchTagSet);

        // BucketWriteTags - requires valid XML body
        var reqWriteTags = new S3Request(
            "PUT", "/bucketops",
            new Dictionary<string, string> { ["tagging"] = "" },
            headers,
            new MemoryStream(Encoding.UTF8.GetBytes("<Tagging><TagSet><Tag><Key>k</Key><Value>v</Value></Tag></TagSet></Tagging>")));
        reqWriteTags.RequestType = S3RequestType.BucketWriteTags;
        reqWriteTags.Bucket = "bucketops";
        using (var resp = await dispatcher.DispatchAsync(reqWriteTags))
        {
            resp.StatusCode.Should().Be(200);
        }

        // BucketDeleteTags
        var reqDelTags = (S3Request)await s3Server.ReceiveRequestAsync(
            "DELETE", "/bucketops", new Dictionary<string, string> { ["tagging"] = "" }, headers, Stream.Null);
        reqDelTags.RequestType = S3RequestType.BucketDeleteTags;
        reqDelTags.Bucket = "bucketops";
        using (var resp = await dispatcher.DispatchAsync(reqDelTags))
        {
            resp.StatusCode.Should().Be(204);
        }

        // BucketWriteVersioning - requires valid XML body
        var reqWriteVer = new S3Request(
            "PUT", "/bucketops",
            new Dictionary<string, string> { ["versioning"] = "" },
            headers,
            new MemoryStream(Encoding.UTF8.GetBytes("<VersioningConfiguration><Status>Enabled</Status></VersioningConfiguration>")));
        reqWriteVer.RequestType = S3RequestType.BucketWriteVersioning;
        reqWriteVer.Bucket = "bucketops";
        using (var resp = await dispatcher.DispatchAsync(reqWriteVer))
        {
            resp.StatusCode.Should().Be(200);
        }

        // BucketReadWebsite - no website config exists, expect 404/NoSuchWebsiteConfiguration
        var reqReadWeb = (S3Request)await s3Server.ReceiveRequestAsync(
            "GET", "/bucketops", new Dictionary<string, string> { ["website"] = "" }, headers, Stream.Null);
        reqReadWeb.RequestType = S3RequestType.BucketReadWebsite;
        reqReadWeb.Bucket = "bucketops";
        var actReadWeb = async () => await dispatcher.DispatchAsync(reqReadWeb);
        await actReadWeb.Should().ThrowAsync<S3Exception>()
            .Where(e => e.Error.Code == ErrorCode.NoSuchWebsiteConfiguration);

        // BucketWriteWebsite - requires valid XML body
        var reqWriteWeb = new S3Request(
            "PUT", "/bucketops",
            new Dictionary<string, string> { ["website"] = "" },
            headers,
            new MemoryStream(Encoding.UTF8.GetBytes("<WebsiteConfiguration><IndexDocument><Suffix>index.html</Suffix></IndexDocument></WebsiteConfiguration>")));
        reqWriteWeb.RequestType = S3RequestType.BucketWriteWebsite;
        reqWriteWeb.Bucket = "bucketops";
        using (var resp = await dispatcher.DispatchAsync(reqWriteWeb))
        {
            resp.StatusCode.Should().Be(200);
        }

        // BucketDeleteWebsite
        var reqDelWeb = (S3Request)await s3Server.ReceiveRequestAsync(
            "DELETE", "/bucketops", new Dictionary<string, string> { ["website"] = "" }, headers, Stream.Null);
        reqDelWeb.RequestType = S3RequestType.BucketDeleteWebsite;
        reqDelWeb.Bucket = "bucketops";
        using (var resp = await dispatcher.DispatchAsync(reqDelWeb))
        {
            resp.StatusCode.Should().Be(204);
        }

        // BucketReadLogging
        var reqReadLog = (S3Request)await s3Server.ReceiveRequestAsync(
            "GET", "/bucketops", new Dictionary<string, string> { ["logging"] = "" }, headers, Stream.Null);
        reqReadLog.RequestType = S3RequestType.BucketReadLogging;
        reqReadLog.Bucket = "bucketops";
        using (var resp = await dispatcher.DispatchAsync(reqReadLog))
        {
            resp.StatusCode.Should().Be(200);
        }

        // BucketWriteLogging - requires valid XML body
        var reqWriteLog = new S3Request(
            "PUT", "/bucketops",
            new Dictionary<string, string> { ["logging"] = "" },
            headers,
            new MemoryStream(Encoding.UTF8.GetBytes("<BucketLoggingStatus><LoggingEnabled><TargetBucket>logs</TargetBucket><TargetPrefix>log-</TargetPrefix></LoggingEnabled></BucketLoggingStatus>")));
        reqWriteLog.RequestType = S3RequestType.BucketWriteLogging;
        reqWriteLog.Bucket = "bucketops";
        using (var resp = await dispatcher.DispatchAsync(reqWriteLog))
        {
            resp.StatusCode.Should().Be(200);
        }
    }
}
