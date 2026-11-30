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
    public async Task InternalDispatchAsync_AllRequestTypes_Coverage()
    {
        // This test covers InternalDispatchAsync state machine (d__13) remaining branches
        // Lines 701-704 - various request types
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("excbucket", null);
        await backend.PutObjectService!.PutObjectAsync("excbucket", "test.txt", new MemoryStream(new byte[] { 1, 2, 3 }), 3, "text/plain");

        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var s3Server = new SharpS3Server(new SharpS3Settings { EnableSignatures = false });

        // BucketReadLocation
        var reqLoc = (S3Request)await s3Server.ReceiveRequestAsync(
            "GET", "/excbucket", new Dictionary<string, string> { ["location"] = "" }, new Dictionary<string, string[]>(), Stream.Null);
        reqLoc.RequestType = S3RequestType.BucketReadLocation;
        reqLoc.Bucket = "excbucket";
        using (var respLoc = await dispatcher.DispatchAsync(reqLoc))
        {
            respLoc.StatusCode.Should().Be(200);
        }

        // BucketReadMultipartUploads
        var reqMp = (S3Request)await s3Server.ReceiveRequestAsync(
            "GET", "/excbucket", new Dictionary<string, string> { ["uploads"] = "" }, new Dictionary<string, string[]>(), Stream.Null);
        reqMp.RequestType = S3RequestType.BucketReadMultipartUploads;
        reqMp.Bucket = "excbucket";
        using (var respMp = await dispatcher.DispatchAsync(reqMp))
        {
            respMp.StatusCode.Should().Be(200);
        }

        // BucketReadAcl
        var reqAcl = (S3Request)await s3Server.ReceiveRequestAsync(
            "GET", "/excbucket", new Dictionary<string, string> { ["acl"] = "" }, new Dictionary<string, string[]>(), Stream.Null);
        reqAcl.RequestType = S3RequestType.BucketReadAcl;
        reqAcl.Bucket = "excbucket";
        using (var respAcl = await dispatcher.DispatchAsync(reqAcl))
        {
            respAcl.StatusCode.Should().Be(200);
        }

        // BucketReadVersioning
        var reqVer = (S3Request)await s3Server.ReceiveRequestAsync(
            "GET", "/excbucket", new Dictionary<string, string> { ["versioning"] = "" }, new Dictionary<string, string[]>(), Stream.Null);
        reqVer.RequestType = S3RequestType.BucketReadVersioning;
        reqVer.Bucket = "excbucket";
        using (var respVer = await dispatcher.DispatchAsync(reqVer))
        {
            respVer.StatusCode.Should().Be(200);
        }

        // ObjectReadRange (with valid range)
        var reqRange = (S3Request)await s3Server.ReceiveRequestAsync(
            "GET", "/excbucket/test.txt", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        reqRange.RequestType = S3RequestType.ObjectReadRange;
        reqRange.Bucket = "excbucket";
        reqRange.Key = "test.txt";
        reqRange.RangeStart = 0;
        reqRange.RangeEnd = 1;
        using (var respRange = await dispatcher.DispatchAsync(reqRange))
        {
            respRange.StatusCode.Should().Be(206);
        }

        // ObjectUploadPart (multipart upload)
        var initMp = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("excbucket", "upload.txt");
        var reqPart = new S3Request(
            "PUT",
            "/excbucket/upload.txt",
            new Dictionary<string, string> { ["partNumber"] = "1", ["uploadId"] = initMp.UploadId },
            new Dictionary<string, string[]>(),
            new MemoryStream(new byte[] { 1, 2, 3 }));
        reqPart.RequestType = S3RequestType.ObjectUploadPart;
        reqPart.Bucket = "excbucket";
        reqPart.Key = "upload.txt";
        reqPart.UploadId = initMp.UploadId;
        reqPart.PartNumber = 1;
        reqPart.DecodedContentLength = 3;
        string partEtag;
        using (var respPart = await dispatcher.DispatchAsync(reqPart))
        {
            respPart.StatusCode.Should().Be(200);
            partEtag = respPart.Headers["ETag"];
        }

        // CompleteMultipartUpload
        var reqComplete = new S3Request(
            "POST",
            "/excbucket/upload.txt",
            new Dictionary<string, string> { ["uploadId"] = initMp.UploadId },
            new Dictionary<string, string[]>(),
            new MemoryStream(Encoding.UTF8.GetBytes(
                $"<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>{partEtag}</ETag></Part></CompleteMultipartUpload>")));
        reqComplete.RequestType = S3RequestType.ObjectCompleteMultipartUpload;
        reqComplete.Bucket = "excbucket";
        reqComplete.Key = "upload.txt";
        reqComplete.UploadId = initMp.UploadId;
        using (var respComplete = await dispatcher.DispatchAsync(reqComplete))
        {
            respComplete.StatusCode.Should().Be(200);
        }

        // AbortMultipartUpload
        var initMp2 = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("excbucket", "abort.txt");
        var reqAbort = (S3Request)await s3Server.ReceiveRequestAsync(
            "DELETE", "/excbucket/abort.txt", new Dictionary<string, string> { ["uploadId"] = initMp2.UploadId }, new Dictionary<string, string[]>(), Stream.Null);
        reqAbort.RequestType = S3RequestType.ObjectAbortMultipartUpload;
        reqAbort.Bucket = "excbucket";
        reqAbort.Key = "abort.txt";
        reqAbort.UploadId = initMp2.UploadId;
        using (var respAbort = await dispatcher.DispatchAsync(reqAbort))
        {
            respAbort.StatusCode.Should().Be(204);
        }
    }
}
