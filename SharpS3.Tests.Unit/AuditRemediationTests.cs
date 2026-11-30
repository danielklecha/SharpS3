namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Dispatch;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.CallbackStorage;
using SharpS3.Storage.FileStorage;
using SharpS3.Storage.MemoryStorage;

[TestClass]
public sealed class AuditRemediationTests
{
    [TestMethod]
    public async Task DefaultServer_FailsClosedForUnsignedRequests()
    {
        var server = new SharpS3Server();
        await Assert.ThrowsExactlyAsync<S3Exception>(
            () => server.ReceiveGetRequestAsync("/audit-bucket/key"));
        new SharpS3Settings().EnableSignatures.Should().BeTrue();
    }

    [TestMethod]
    public async Task SignatureValidation_RequiresPayloadHashForBodyRequests()
    {
        var settings = new SharpS3Settings { EnableSignatures = true };
        settings.Credentials["key"] = "secret";
        string timestamp = DateTime.UtcNow.ToString(
            Constants.AmazonTimestampFormatCompact,
            System.Globalization.CultureInfo.InvariantCulture);
        var headers = new Dictionary<string, string[]>
        {
            ["host"] = new[] { "localhost" },
            ["x-amz-date"] = new[] { timestamp },
            ["authorization"] = new[]
            {
                $"AWS4-HMAC-SHA256 Credential=key/{DateTime.UtcNow:yyyyMMdd}/us-east-1/s3/aws4_request,SignedHeaders=host;x-amz-date,Signature=invalid"
            }
        };
        var request = new S3Request(
            "PUT",
            "/audit-bucket/key",
            new Dictionary<string, string>(),
            headers,
            Stream.Null,
            settings);

        var exception = await Assert.ThrowsExactlyAsync<S3Exception>(
            () => SharpS3Server.ValidateSignatureAsync(request, settings, null, default));
        exception.Error!.Message.Should().Contain("x-amz-content-sha256");
    }

    [TestMethod]
    public async Task PresignedBodyRequest_RequiresPayloadHash_WhenUnsignedPresignedPayloadsDisabled()
    {
        var settings = new SharpS3Settings { EnableSignatures = true, AllowUnsignedPresignedPayloads = false };
        settings.Credentials["key"] = "secret";
        string timestamp = DateTime.UtcNow.ToString(
            Constants.AmazonTimestampFormatCompact,
            System.Globalization.CultureInfo.InvariantCulture);
        var query = new Dictionary<string, string>
        {
            ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
            ["X-Amz-Credential"] = $"key/{DateTime.UtcNow:yyyyMMdd}/us-east-1/s3/aws4_request",
            ["X-Amz-Date"] = timestamp,
            ["X-Amz-Expires"] = "300",
            ["X-Amz-SignedHeaders"] = "host",
            ["X-Amz-Signature"] = new string('0', 64)
        };
        var request = new S3Request(
            "PUT",
            "/audit-bucket/key",
            query,
            new Dictionary<string, string[]> { ["host"] = new[] { "localhost" } },
            Stream.Null,
            settings);

        var exception = await Assert.ThrowsExactlyAsync<S3Exception>(
            () => SharpS3Server.ValidateSignatureAsync(request, settings, null, default));
        exception.Error!.Message.Should().Contain("Presigned body-bearing requests");
    }

    [TestMethod]
    public async Task Client_SignsUploadedPayloadHash()
    {
        string? capturedHash = null;
        var handler = new MockHttpMessageHandler(request =>
        {
            capturedHash = request.Headers.GetValues("x-amz-content-sha256").Single();
            request.Headers.GetValues("Authorization").Single().Should().StartWith("AWS4-HMAC-SHA256 ");
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new SharpS3Client(
            new SharpS3ClientOptions
            {
                Endpoint = new Uri("http://localhost"),
                AccessKey = "key",
                SecretKey = "secret"
            },
            new HttpClient(handler));

        await client.PutObjectAsync(
            "audit-bucket",
            "audit.txt",
            new MemoryStream(Encoding.UTF8.GetBytes("payload")),
            Encoding.UTF8.GetByteCount("payload"));

        capturedHash.Should().NotBe("UNSIGNED-PAYLOAD");
        capturedHash.Should().Be(
            SharpS3.Auth.AwsSignatureV4.Sha256Hex(Encoding.UTF8.GetBytes("payload")));
    }

    [TestMethod]
    public async Task Dispatcher_RejectsShortOrOversizedDeclaredBody()
    {
        var backend = new CallbackStorageBackend
        {
            PutObject = async (_, _, stream, length, _, _, _, _, _, _, _, token) =>
            {
                byte[] data = new byte[length];
                int total = 0;
                while (total < data.Length)
                {
                    int read = await stream.ReadAsync(data, total, data.Length - total, token);
                    if (read == 0) break;
                    total += read;
                }
                int extra = await stream.ReadAsync(new byte[1], 0, 1, token);
                extra.Should().Be(0);
                return "\"etag\"";
            }
        };
        var dispatcher = new S3RequestDispatcher(
            backend,
            new SharpS3Settings
            {
                EnableSignatures = false,
                OperationLimits = new OperationLimitsSettings { MaxRequestBodySize = 10 }
            });

        var shortRequest = new S3Request(
            "PUT",
            "/audit-bucket/short",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["content-length"] = new[] { "4" } },
            new MemoryStream(new byte[3]));

        var shortException = await Assert.ThrowsExactlyAsync<S3Exception>(
            () => dispatcher.DispatchAsync(shortRequest));
        shortException.Error!.Code.Should().Be(ErrorCode.IncompleteBody);

        var oversizedRequest = new S3Request(
            "PUT",
            "/audit-bucket/large",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["content-length"] = new[] { "11" } },
            new MemoryStream(new byte[11]));

        var largeException = await Assert.ThrowsExactlyAsync<S3Exception>(
            () => dispatcher.DispatchAsync(oversizedRequest));
        largeException.Error!.Code.Should().Be(ErrorCode.EntityTooLarge);
    }

    [TestMethod]
    public async Task SuffixRange_ReturnsRequestedTail()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("audit-bucket", null);
        await backend.PutObjectService!.PutObjectAsync(
            "audit-bucket",
            "range.txt",
            new MemoryStream(Encoding.UTF8.GetBytes("0123456789")),
            10,
            "text/plain");
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var request = new S3Request(
            "GET",
            "/audit-bucket/range.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["range"] = new[] { "bytes=-3" } },
            Stream.Null);

        using S3ServerResponse response = await dispatcher.DispatchAsync(request);
        using var reader = new StreamReader(response.BodyStream!);

        response.StatusCode.Should().Be(206);
        (await reader.ReadToEndAsync()).Should().Be("789");
        response.Headers["Content-Range"].Should().Be("bytes 7-9/10");
    }

    [TestMethod]
    public async Task FileSystemBackend_HidesStagingFilesAndSupportsSafeSpecialKeys()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "SharpS3-Audit-" + Guid.NewGuid().ToString("N"));
        try
        {
            string uploadsDirectory = Path.Combine(root, "staging");
            var backend = new FileSystemStorageBackend(Path.Combine(root, "storage"), uploadsDirectory);
            await backend.CreateBucketService!.CreateBucketAsync("audit-bucket", null);
            string[] keys =
            {
                ".s3bucket.xml",
                "file:stream",
                @"folder\name.txt",
                "../safe-as-s3-key",
                "/leading-slash"
            };
            foreach (string key in keys)
            {
                await backend.PutObjectService!.PutObjectAsync(
                    "audit-bucket",
                    key,
                    new MemoryStream(Encoding.UTF8.GetBytes(key)),
                    Encoding.UTF8.GetByteCount(key),
                    "text/plain");
            }

            File.WriteAllText(Path.Combine(uploadsDirectory, "visible.object.tmp"), "secret");
            File.WriteAllText(Path.Combine(uploadsDirectory, "visible.multipart.tmp"), "secret");
            var listing = await backend.ListObjectsService!.ListObjectsAsync(
                "audit-bucket",
                new S3Request(
                    "GET",
                    "/audit-bucket",
                    new Dictionary<string, string>(),
                    new Dictionary<string, string[]>(),
                    Stream.Null));

            listing.Contents.Select(item => item.Key).Should().BeEquivalentTo(keys);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public async Task MultipartCompletion_RequiresS3MinimumPartSizeAndETag()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("audit-bucket", null);
        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("audit-bucket", "multipart.bin");
        string first = await backend.UploadPartService!.UploadPartAsync(
            "audit-bucket",
            "multipart.bin",
            upload.UploadId,
            1,
            new MemoryStream(new byte[1]),
            1);

        var completion = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new() { PartNumber = 1, ETag = first },
                new() { PartNumber = 2, ETag = "\"missing\"" }
            }
        };

        var missingPartException = await Assert.ThrowsExactlyAsync<S3Exception>(
            () => backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
                "audit-bucket", "multipart.bin", upload.UploadId, completion));
        missingPartException.Error!.Code.Should().Be(ErrorCode.InvalidPart);

        string second = await backend.UploadPartService!.UploadPartAsync(
            "audit-bucket",
            "multipart.bin",
            upload.UploadId,
            2,
            Stream.Null,
            0);
        completion.Parts[1].ETag = second;
        var tooSmallException = await Assert.ThrowsExactlyAsync<S3Exception>(
            () => backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
                "audit-bucket", "multipart.bin", upload.UploadId, completion));
        tooSmallException.Error!.Code.Should().Be(ErrorCode.EntityTooSmall);
    }

    [TestMethod]
    public async Task BuiltInBackends_RejectUnsupportedEncryptionAndRestore()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("audit-bucket", null);

        var encryptionException = await Assert.ThrowsExactlyAsync<S3Exception>(
            () => backend.PutObjectService!.PutObjectAsync(
                "audit-bucket",
                "encrypted.txt",
                Stream.Null,
                0,
                "text/plain",
                serverSideEncryption: "AES256"));
        encryptionException.Error!.Code.Should().Be(ErrorCode.NotImplemented);

        backend.ObjectRestore.Should().BeNull();
    }

    [TestMethod]
    public async Task Dispatcher_RejectsSseHeadersBeforeCustomHandlersAndBackend()
    {
        int handlerCalls = 0;
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            PreRequestHandler = _ =>
            {
                handlerCalls++;
                return Task.FromResult<S3ServerResponse?>(null);
            }
        };
        var dispatcher = new S3RequestDispatcher(new CallbackStorageBackend(), settings);
        string[] encryptionHeaders =
        {
            "X-Amz-Server-Side-Encryption",
            "x-amz-server-side-encryption-customer-algorithm",
            "x-amz-server-side-encryption-customer-key",
            "x-amz-server-side-encryption-customer-key-md5",
            "x-amz-server-side-encryption-aws-kms-key-id",
            "x-amz-server-side-encryption-context",
            "x-amz-server-side-encryption-bucket-key-enabled",
            "x-amz-copy-source-server-side-encryption-customer-algorithm",
            "x-amz-copy-source-server-side-encryption-customer-key",
            "x-amz-copy-source-server-side-encryption-customer-key-md5"
        };
        var operations = new[]
        {
            (Method: "PUT", Query: new Dictionary<string, string>(), Copy: false, Type: S3RequestType.ObjectWrite),
            (Method: "PUT", Query: new Dictionary<string, string>(), Copy: true, Type: S3RequestType.ObjectCopy),
            (Method: "POST", Query: new Dictionary<string, string> { ["uploads"] = "" }, Copy: false, Type: S3RequestType.ObjectCreateMultipartUpload),
            (Method: "PUT", Query: new Dictionary<string, string> { ["uploadId"] = "upload", ["partNumber"] = "1" }, Copy: false, Type: S3RequestType.ObjectUploadPart),
            (Method: "PUT", Query: new Dictionary<string, string> { ["uploadId"] = "upload", ["partNumber"] = "1" }, Copy: true, Type: S3RequestType.ObjectUploadPartCopy),
            (Method: "GET", Query: new Dictionary<string, string>(), Copy: false, Type: S3RequestType.ObjectRead)
        };

        foreach (var operation in operations)
        {
            foreach (string encryptionHeader in encryptionHeaders)
            {
                var headers = new Dictionary<string, string[]> { [encryptionHeader] = new[] { "" } };
                if (operation.Copy)
                    headers["x-amz-copy-source"] = new[] { "/audit-bucket/source" };
                var request = new S3Request(operation.Method, "/audit-bucket/target", operation.Query, headers, Stream.Null, settings);
                request.RequestType.Should().Be(operation.Type);
                var exception = await Assert.ThrowsExactlyAsync<S3Exception>(() => dispatcher.DispatchAsync(request));
                exception.Error!.Code.Should().Be(ErrorCode.NotImplemented);
                exception.Error.Message.Should().Be("Server-side encryption request headers are not supported.");
            }
        }

        handlerCalls.Should().Be(0);

        var emptyValues = new S3Request(
            "PUT", "/audit-bucket/target", new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["x-amz-server-side-encryption"] = Array.Empty<string>() },
            Stream.Null, settings);
        var emptyException = await Assert.ThrowsExactlyAsync<S3Exception>(() => dispatcher.DispatchAsync(emptyValues));
        emptyException.Error!.Message.Should().Be("Server-side encryption request headers are not supported.");
        handlerCalls.Should().Be(0);
    }

    [TestMethod]
    public async Task Dispatcher_RejectsSseWithoutMutatingBuiltInBackends()
    {
        await VerifyEncryptionHeadersDoNotMutateAsync(new InMemoryStorageBackend());

        string root = Path.Combine(Path.GetTempPath(), "SharpS3-Sse-" + Guid.NewGuid().ToString("N"));
        try
        {
            var backend = new FileSystemStorageBackend(Path.Combine(root, "storage"), Path.Combine(root, "staging"));
            await VerifyEncryptionHeadersDoNotMutateAsync(backend);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    private static async Task VerifyEncryptionHeadersDoNotMutateAsync(IS3StorageBackend backend)
    {
        const string bucket = "sse-bucket";
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.PutObjectService!.PutObjectAsync(bucket, "source", new MemoryStream(new byte[] { 1 }), 1, "text/plain");
        await backend.PutObjectService!.PutObjectAsync(bucket, "target", new MemoryStream(new byte[] { 2 }), 1, "text/plain");
        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "multipart");
        string originalPart = await backend.UploadPartService!.UploadPartAsync(bucket, "multipart", upload.UploadId, 1, new MemoryStream(new byte[] { 3 }), 1);
        var dispatcher = new S3RequestDispatcher(backend, new SharpS3Settings { EnableSignatures = false });

        var operations = new[]
        {
            (Method: "PUT", Path: $"/{bucket}/target", Query: new Dictionary<string, string>(), Header: "x-amz-server-side-encryption", Copy: false, Type: S3RequestType.ObjectWrite),
            (Method: "PUT", Path: $"/{bucket}/target", Query: new Dictionary<string, string>(), Header: "x-amz-copy-source-server-side-encryption-customer-key", Copy: true, Type: S3RequestType.ObjectCopy),
            (Method: "POST", Path: $"/{bucket}/new-upload", Query: new Dictionary<string, string> { ["uploads"] = "" }, Header: "x-amz-server-side-encryption", Copy: false, Type: S3RequestType.ObjectCreateMultipartUpload),
            (Method: "PUT", Path: $"/{bucket}/multipart", Query: new Dictionary<string, string> { ["uploadId"] = upload.UploadId, ["partNumber"] = "1" }, Header: "x-amz-server-side-encryption-customer-key", Copy: false, Type: S3RequestType.ObjectUploadPart),
            (Method: "PUT", Path: $"/{bucket}/multipart", Query: new Dictionary<string, string> { ["uploadId"] = upload.UploadId, ["partNumber"] = "1" }, Header: "x-amz-copy-source-server-side-encryption-customer-key", Copy: true, Type: S3RequestType.ObjectUploadPartCopy)
        };
        foreach (var operation in operations)
        {
            var headers = new Dictionary<string, string[]>
            {
                [operation.Header] = new[] { "AES256" },
                ["content-length"] = new[] { "1" }
            };
            if (operation.Copy)
                headers["x-amz-copy-source"] = new[] { $"/{bucket}/source" };
            var request = new S3Request(operation.Method, operation.Path, operation.Query, headers, new MemoryStream(new byte[] { 9 }));
            request.RequestType.Should().Be(operation.Type);
            var exception = await Assert.ThrowsExactlyAsync<S3Exception>(() => dispatcher.DispatchAsync(request));
            exception.Error!.Code.Should().Be(ErrorCode.NotImplemented);
        }

        using (var target = await backend.GetObjectService!.GetObjectAsync(bucket, "target"))
            target.Stream.ReadByte().Should().Be(2);
        (await backend.ListMultipartUploadsService!.ListMultipartUploadsAsync(bucket)).Uploads.Should().ContainSingle()
            .Which.UploadId.Should().Be(upload.UploadId);
        (await backend.ListPartsService!.ListPartsAsync(bucket, "multipart", upload.UploadId)).Parts.Should().ContainSingle()
            .Which.ETag.Should().Be(originalPart);

        var plainPut = new S3Request(
            "PUT", $"/{bucket}/plain", new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["content-length"] = new[] { "1" },
                ["x-amz-meta-server-side-encryption"] = new[] { "user metadata" }
            },
            new MemoryStream(new byte[] { 4 }));
        using (var response = await dispatcher.DispatchAsync(plainPut))
        {
            response.StatusCode.Should().Be(200);
            response.Headers.Keys.Should().NotContain(k => k.StartsWith("x-amz-server-side-encryption", StringComparison.OrdinalIgnoreCase));
        }

        var plainCopy = new S3Request(
            "PUT", $"/{bucket}/plain-copy", new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["x-amz-copy-source"] = new[] { $"/{bucket}/source" } },
            Stream.Null);
        using (var response = await dispatcher.DispatchAsync(plainCopy))
            response.StatusCode.Should().Be(200);
        using (var copy = await backend.GetObjectService!.GetObjectAsync(bucket, "plain-copy"))
            copy.Stream.ReadByte().Should().Be(1);

        var plainPart = new S3Request(
            "PUT", $"/{bucket}/multipart",
            new Dictionary<string, string> { ["uploadId"] = upload.UploadId, ["partNumber"] = "2" },
            new Dictionary<string, string[]> { ["content-length"] = new[] { "1" } },
            new MemoryStream(new byte[] { 5 }));
        using (var response = await dispatcher.DispatchAsync(plainPart))
            response.StatusCode.Should().Be(200);

        var plainPartCopy = new S3Request(
            "PUT", $"/{bucket}/multipart",
            new Dictionary<string, string> { ["uploadId"] = upload.UploadId, ["partNumber"] = "3" },
            new Dictionary<string, string[]> { ["x-amz-copy-source"] = new[] { $"/{bucket}/source" } },
            Stream.Null);
        using (var response = await dispatcher.DispatchAsync(plainPartCopy))
            response.StatusCode.Should().Be(200);
        (await backend.ListPartsService!.ListPartsAsync(bucket, "multipart", upload.UploadId)).Parts.Should().HaveCount(3);

        var plainInitiation = new S3Request(
            "POST", $"/{bucket}/plain-upload", new Dictionary<string, string> { ["uploads"] = "" },
            new Dictionary<string, string[]>(), Stream.Null);
        using (var response = await dispatcher.DispatchAsync(plainInitiation))
            response.StatusCode.Should().Be(200);
        (await backend.ListMultipartUploadsService!.ListMultipartUploadsAsync(bucket)).Uploads.Should().HaveCount(2);
        foreach (string method in new[] { "GET", "HEAD" })
        {
            var request = new S3Request(method, $"/{bucket}/plain", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
            using var response = await dispatcher.DispatchAsync(request);
            response.StatusCode.Should().Be(200);
            response.Headers.Keys.Should().NotContain(k => k.StartsWith("x-amz-server-side-encryption", StringComparison.OrdinalIgnoreCase));
        }
    }

    [TestMethod]
    public async Task OperationLimits_RejectExcessListingConcurrencyAndRate()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("audit-bucket", null);
        await backend.PutObjectService!.PutObjectAsync(
            "audit-bucket", "one.txt", Stream.Null, 0, "text/plain");
        await backend.PutObjectService!.PutObjectAsync(
            "audit-bucket", "two.txt", Stream.Null, 0, "text/plain");

        var listingSettings = new SharpS3Settings
        {
            EnableSignatures = false,
            OperationLimits = new OperationLimitsSettings
            {
                MaxListObjectsEntries = 1
            }
        };
        var listingRequest = new S3Request(
            "GET",
            "/audit-bucket",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null,
            listingSettings);
        var listingAct = async () => await backend.ListObjectsService!.ListObjectsAsync(
            "audit-bucket", listingRequest);
        (await listingAct.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.SlowDown);

        var concurrencyDispatcher = new S3RequestDispatcher(
            backend,
            new SharpS3Settings
            {
                EnableSignatures = false,
                OperationLimits = new OperationLimitsSettings
                {
                    MaxConcurrentRequests = 0
                }
            });
        var concurrencyRequest = new S3Request(
            "HEAD",
            "/audit-bucket",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null);
        var concurrencyAct = async () =>
            await concurrencyDispatcher.DispatchAsync(concurrencyRequest);
        (await concurrencyAct.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.SlowDown);

        var rateDispatcher = new S3RequestDispatcher(
            backend,
            new SharpS3Settings
            {
                EnableSignatures = false,
                OperationLimits = new OperationLimitsSettings
                {
                    MaxRequestsPerClientPerMinute = 1
                }
            });
        using (await rateDispatcher.DispatchAsync(
                   new S3Request(
                       "HEAD",
                       "/audit-bucket",
                       new Dictionary<string, string>(),
                       new Dictionary<string, string[]>(),
                       Stream.Null)))
        {
        }
        var rateAct = async () => await rateDispatcher.DispatchAsync(
            new S3Request(
                "HEAD",
                "/audit-bucket",
                new Dictionary<string, string>(),
                new Dictionary<string, string[]>(),
                Stream.Null));
        (await rateAct.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.SlowDown);
    }

    [TestMethod]
    public async Task Dispatcher_AppliesVersionAndMultipartEnumerationLimits()
    {
        const string bucket = "dispatch-listing-bounds";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync(
            bucket,
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        await backend.PutObjectService!.PutObjectAsync(bucket, "first", Stream.Null, 0, "text/plain");
        await backend.PutObjectService!.PutObjectAsync(bucket, "second", Stream.Null, 0, "text/plain");
        await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "first-upload");
        await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(bucket, "second-upload");

        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            OperationLimits = new OperationLimitsSettings
            {
                MaxListObjectVersionsEntries = 1,
                MaxListMultipartUploadsEntries = 1
            }
        };
        var dispatcher = new S3RequestDispatcher(backend, settings);

        var versionRequest = new S3Request(
            "GET",
            $"/{bucket}",
            new Dictionary<string, string> { ["versions"] = "" },
            new Dictionary<string, string[]>(),
            Stream.Null,
            settings);
        (await Assert.ThrowsExactlyAsync<S3Exception>(() => dispatcher.DispatchAsync(versionRequest)))
            .Error!.Code.Should().Be(ErrorCode.SlowDown);

        var uploadRequest = new S3Request(
            "GET",
            $"/{bucket}",
            new Dictionary<string, string> { ["uploads"] = "" },
            new Dictionary<string, string[]>(),
            Stream.Null,
            settings);
        (await Assert.ThrowsExactlyAsync<S3Exception>(() => dispatcher.DispatchAsync(uploadRequest)))
            .Error!.Code.Should().Be(ErrorCode.SlowDown);
    }
}
