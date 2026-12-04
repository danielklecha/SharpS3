namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Exceptions;
using SharpS3.Models;

public partial class SharpS3ClientTests
{
    

    private static (SharpS3Client client, MockHttpMessageHandler mockHandler) CreateMockClient(
        string endpoint = "http://localhost:8000",
        bool forcePathStyle = true,
        string? accessKey = "test-access-key",
        string? secretKey = "test-secret-key")
    {
        var mockHandler = new MockHttpMessageHandler();
        var httpClient = new HttpClient(mockHandler);
        var options = new SharpS3ClientOptions
        {
            Endpoint = new Uri(endpoint),
            ForcePathStyle = forcePathStyle,
            AccessKey = accessKey,
            SecretKey = secretKey
        };
        var client = new SharpS3Client(options, httpClient);
        return (client, mockHandler);
    }

    private static async Task ShouldThrowAsync<TException>(Func<Task> action) where TException : Exception
    {
        await action.Should().ThrowAsync<TException>();
    }

    [TestMethod]
    public async Task SharpS3Client_RemainingArgumentGuards_AreEnforced()
    {
        var (client, _) = CreateMockClient();

        await ShouldThrowAsync<ArgumentNullException>(() => client.GetObjectAclAsync(null!, "key"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetObjectAclAsync("bucket", null!));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetObjectAclAsync(null!, "key", null, new AccessControlPolicy()));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetObjectAclAsync("bucket", null!, null, new AccessControlPolicy()));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetObjectAclAsync("bucket", "key", null, null!));
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetBucketObjectLockConfigurationAsync(" "));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketObjectLockConfigurationAsync(" ", new ObjectLockConfiguration()));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketObjectLockConfigurationAsync("bucket", null!));
        await ShouldThrowAsync<ArgumentNullException>(() => client.PutBucketPolicyAsync(" ", "policy"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetObjectLegalHoldAsync("bucket", "key", " ", new LegalHold("ON")));
    }

    [TestMethod]
    public async Task SharpS3Client_CustomEncodingAndRawNonDefaultPort_AreSupported()
    {
        var handler = new MockHttpMessageHandler();
        var options = new SharpS3ClientOptions
        {
            Endpoint = new Uri("http://localhost:8765"),
            ForcePathStyle = false,
            AccessKey = "access",
            SecretKey = "secret",
            KeyEncodingService = new RecordingKeyEncodingService()
        };
        using var client = new SharpS3Client(options, new HttpClient(handler));
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost:8765/prefix");

        await client.HeadObjectAsync("bucket", "key");
        await client.SendSignedRawAsync(request);
        using var missingUri = new HttpRequestMessage();
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.SendSignedRawAsync(missingUri));

        request.Headers.Host.Should().Be("localhost:8765");
        ((RecordingKeyEncodingService)options.KeyEncodingService).Calls.Should().BeGreaterThan(0);
    }

    private sealed class RecordingKeyEncodingService : IKeyEncodingService
    {
        internal int Calls { get; private set; }

        public string DecodeKeyFromTransport(string transportPath) => transportPath;

        public string EncodeKeyForWire(string key)
        {
            Calls++;
            return Uri.EscapeDataString(key);
        }

        public string DecodeCopySourceKey(string transportDecodedKey) => transportDecodedKey;

        public string CanonicalizeKeyForSigning(string internalKey) => internalKey;
    }

    [TestMethod]
    public async Task SharpS3Client_ArgumentValidation_GuardClauses()
    {
        var (client, _) = CreateMockClient();

        // GetBucketTagsAsync
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetBucketTagsAsync(null!));
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetBucketTagsAsync(""));
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetBucketTagsAsync("   "));

        // SetBucketTagsAsync
        var dummyTags = new Tagging { Tags = new TagSet { Tags = new List<Tag>() } };
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketTagsAsync(null!, dummyTags));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketTagsAsync("", dummyTags));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketTagsAsync("   ", dummyTags));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketTagsAsync("b", null!));

        // DeleteBucketTagsAsync
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteBucketTagsAsync(null!));
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteBucketTagsAsync(""));
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteBucketTagsAsync("   "));

        // GetBucketVersioningAsync
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetBucketVersioningAsync(null!));
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetBucketVersioningAsync(""));
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetBucketVersioningAsync("   "));

        // SetBucketVersioningAsync
        var dummyVer = new VersioningConfiguration { Status = VersioningStatusEnum.Enabled };
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketVersioningAsync(null!, dummyVer));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketVersioningAsync("", dummyVer));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketVersioningAsync("   ", dummyVer));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketVersioningAsync("b", null!));

        // GetBucketWebsiteAsync
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetBucketWebsiteAsync(null!));
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetBucketWebsiteAsync(""));
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetBucketWebsiteAsync("   "));

        // SetBucketWebsiteAsync
        var dummyWeb = new WebsiteConfiguration();
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketWebsiteAsync(null!, dummyWeb));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketWebsiteAsync("", dummyWeb));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketWebsiteAsync("   ", dummyWeb));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetBucketWebsiteAsync("b", null!));

        // DeleteBucketWebsiteAsync
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteBucketWebsiteAsync(null!));
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteBucketWebsiteAsync(""));
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteBucketWebsiteAsync("   "));

        // HeadObjectAsync
        await ShouldThrowAsync<ArgumentNullException>(() => client.HeadObjectAsync(null!, "key"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.HeadObjectAsync("", "key"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.HeadObjectAsync("   ", "key"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.HeadObjectAsync("b", null!));
        await ShouldThrowAsync<ArgumentNullException>(() => client.HeadObjectAsync("b", ""));
        await ShouldThrowAsync<ArgumentNullException>(() => client.HeadObjectAsync("b", "   "));

        // DeleteObjectsAsync
        var dummyDel = new DeleteMultiple();
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteObjectsAsync(null!, dummyDel));
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteObjectsAsync("", dummyDel));
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteObjectsAsync("   ", dummyDel));
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteObjectsAsync("b", null!));

        // CopyObjectAsync
        await ShouldThrowAsync<ArgumentNullException>(() => client.CopyObjectAsync(null!, "sk", "db", "dk"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.CopyObjectAsync("", "sk", "db", "dk"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.CopyObjectAsync("sb", null!, "db", "dk"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.CopyObjectAsync("sb", "", "db", "dk"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.CopyObjectAsync("sb", "sk", null!, "dk"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.CopyObjectAsync("sb", "sk", "", "dk"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.CopyObjectAsync("sb", "sk", "db", null!));
        await ShouldThrowAsync<ArgumentNullException>(() => client.CopyObjectAsync("sb", "sk", "db", ""));

        // ListObjectsV2Async
        await ShouldThrowAsync<ArgumentNullException>(() => client.ListObjectsV2Async(null!));
        await ShouldThrowAsync<ArgumentNullException>(() => client.ListObjectsV2Async(""));
        await ShouldThrowAsync<ArgumentNullException>(() => client.ListObjectsV2Async("   "));

        // GetObjectTagsAsync
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetObjectTagsAsync(null!, "key"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetObjectTagsAsync("", "key"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetObjectTagsAsync("   ", "key"));
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetObjectTagsAsync("b", null!));
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetObjectTagsAsync("b", ""));
        await ShouldThrowAsync<ArgumentNullException>(() => client.GetObjectTagsAsync("b", "   "));

        // SetObjectTagsAsync
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetObjectTagsAsync(null!, "key", null, dummyTags));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetObjectTagsAsync("", "key", null, dummyTags));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetObjectTagsAsync("b", null!, null, dummyTags));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetObjectTagsAsync("b", "", null, dummyTags));
        await ShouldThrowAsync<ArgumentNullException>(() => client.SetObjectTagsAsync("b", "key", null, null!));

        // DeleteObjectTagsAsync
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteObjectTagsAsync(null!, "key", null));
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteObjectTagsAsync("", "key", null));
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteObjectTagsAsync("   ", "key", null));
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteObjectTagsAsync("b", null!, null));
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteObjectTagsAsync("b", "", null));
        await ShouldThrowAsync<ArgumentNullException>(() => client.DeleteObjectTagsAsync("b", "   ", null));

        // UploadPartAsync (Stream overload null content)
        await ShouldThrowAsync<ArgumentNullException>(() => client.UploadPartAsync("b", "k", "upload-1", 1, (Stream)null!, 0));
    }

    [TestMethod]
    public async Task SharpS3Client_Metadata_WithPrefix_And_InitiateMultipart()
    {
        var (client, mock) = CreateMockClient();

        var meta = new Dictionary<string, string>
        {
            { "x-amz-meta-existing", "val1" },
            { "X-AMZ-META-UPPER", "val2" },
            { "plain-key", "val3" }
        };

        // PutObject with prefixed and unprefixed metadata
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK);
        await client.PutObjectAsync("test-bucket", "test-key", "hello world", metadata: meta);

        mock.LastRequest.Should().NotBeNull();
        mock.LastRequest!.Headers.Contains("x-amz-meta-existing").Should().BeTrue();
        mock.LastRequest!.Headers.Contains("X-AMZ-META-UPPER").Should().BeTrue();
        mock.LastRequest!.Headers.Contains("x-amz-meta-plain-key").Should().BeTrue();

        // InitiateMultipartUpload with prefixed metadata
        string initXml = "<InitiateMultipartUploadResult><Bucket>test-bucket</Bucket><Key>test-key</Key><UploadId>up123</UploadId></InitiateMultipartUploadResult>";
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(initXml, Encoding.UTF8, "application/xml") };
        var initResult = await client.InitiateMultipartUploadAsync("test-bucket", "test-key", metadata: meta);

        initResult.UploadId.Should().Be("up123");
        mock.LastRequest!.Headers.Contains("x-amz-meta-existing").Should().BeTrue();
        mock.LastRequest!.Headers.Contains("X-AMZ-META-UPPER").Should().BeTrue();
        mock.LastRequest!.Headers.Contains("x-amz-meta-plain-key").Should().BeTrue();
    }

    [TestMethod]
    public async Task SharpS3Client_ListObjectsV2_WithDelimiter()
    {
        var (client, mock) = CreateMockClient();

        string listXml = "<ListBucketResult><Name>test-bucket</Name><Delimiter>/</Delimiter></ListBucketResult>";
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(listXml, Encoding.UTF8, "application/xml") };

        var result = await client.ListObjectsV2Async("test-bucket", delimiter: "/");
        result.Should().NotBeNull();
        mock.LastRequest.Should().NotBeNull();
        mock.LastRequest!.RequestUri!.Query.Should().Contain("delimiter=%2F");
    }

    [TestMethod]
    public async Task SharpS3Client_DefaultPort_HostHeader()
    {
        // 1. Standard HTTP (port 80 default)
        var (clientHttp, mockHttp) = CreateMockClient(endpoint: "http://s3.example.com");
        mockHttp.Handler = req => new HttpResponseMessage(HttpStatusCode.OK);
        await clientHttp.CreateBucketAsync("my-bucket");

        mockHttp.LastRequest.Should().NotBeNull();
        mockHttp.LastRequest!.Headers.Host.Should().Be("s3.example.com");

        // Presigned URL on default port
        var presignedUriHttp = clientHttp.GeneratePresignedUrl("my-bucket", "my-key", HttpMethod.Get, TimeSpan.FromMinutes(10));
        presignedUriHttp.ToString().Should().NotContain(":80");
        presignedUriHttp.Host.Should().Be("s3.example.com");

        // 2. Standard HTTPS (port 443 default)
        var (clientHttps, mockHttps) = CreateMockClient(endpoint: "https://s3.amazonaws.com");
        mockHttps.Handler = req => new HttpResponseMessage(HttpStatusCode.OK);
        await clientHttps.CreateBucketAsync("my-bucket");

        mockHttps.LastRequest.Should().NotBeNull();
        mockHttps.LastRequest!.Headers.Host.Should().Be("s3.amazonaws.com");

        var presignedUriHttps = clientHttps.GeneratePresignedUrl("my-bucket", "my-key", HttpMethod.Get, TimeSpan.FromMinutes(10));
        presignedUriHttps.ToString().Should().NotContain(":443");
        presignedUriHttps.Host.Should().Be("s3.amazonaws.com");
    }

    [TestMethod]
    public async Task SharpS3Client_Endpoint_WithBasePath()
    {
        // Endpoint with subpath /s3-api
        var (client, mock) = CreateMockClient(endpoint: "http://localhost:8000/s3-api");
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK);

        // Path-style request
        await client.CreateBucketAsync("my-bucket");
        mock.LastRequest.Should().NotBeNull();
        mock.LastRequest!.RequestUri!.AbsolutePath.Should().Be("/s3-api/my-bucket");

        // Presigned URL with basePath
        var presignedUri = client.GeneratePresignedUrl("my-bucket", "folder/file.txt", HttpMethod.Get, TimeSpan.FromMinutes(5));
        presignedUri.AbsolutePath.Should().Be("/s3-api/my-bucket/folder/file.txt");
    }


    #region Relocated-SharpS3Client-Tests

    [TestMethod]
    public async Task SharpS3Client_StreamOwnership_PutObject_And_UploadPart()
    {
        var (client, mock) = CreateMockClient();
        mock.Handler = req =>
        {
            var res = new HttpResponseMessage(HttpStatusCode.OK);
            res.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"etag123\"");
            return res;
        };

        // PutObject
        var memStream = new MemoryStream(Encoding.UTF8.GetBytes("hello stream ownership"));
        await client.PutObjectAsync("mybucket", "test.txt", memStream, memStream.Length, "text/plain");
        memStream.CanRead.Should().BeTrue("PutObjectAsync should not dispose the caller's stream");

        // UploadPart
        memStream.Position = 0;
        await client.UploadPartAsync("mybucket", "test.txt", "uploadId1", 1, memStream, memStream.Length);
        memStream.CanRead.Should().BeTrue("UploadPartAsync should not dispose the caller's stream");

        memStream.Dispose();
    }

    [TestMethod]
    public async Task SharpS3Client_DownloadFile_CleansUpOnFailure()
    {
        var (client, mock) = CreateMockClient();
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        string tempFile = Path.Combine(Path.GetTempPath(), "test-download-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Func<Task> action = async () => await client.DownloadFileAsync("mybucket", "test.txt", tempFile);
            await action.Should().ThrowAsync<SharpS3ClientException>();
            File.Exists(tempFile).Should().BeFalse("DownloadFileAsync should delete incomplete target file on failure");
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [TestMethod]
    public async Task SharpS3Client_Governance_Operations()
    {
        var (client, mock) = CreateMockClient();

        // 1. GetObjectLegalHold
        mock.Handler = req =>
        {
            req.RequestUri!.Query.Should().Contain("legal-hold");
            string xml = "<LegalHold><Status>ON</Status></LegalHold>";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xml, Encoding.UTF8, "application/xml") };
        };
        var legalHold = await client.GetObjectLegalHoldAsync("mybucket", "mykey");
        legalHold.Status.Should().Be("ON");

        // 2. SetObjectLegalHold
        mock.Handler = req =>
        {
            req.RequestUri!.Query.Should().Contain("legal-hold");
            req.Method.Should().Be(HttpMethod.Put);
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        await client.SetObjectLegalHoldAsync("mybucket", "mykey", new LegalHold { Status = "OFF" });

        // 3. GetObjectRetention
        mock.Handler = req =>
        {
            req.RequestUri!.Query.Should().Contain("retention");
            string xml = "<Retention><Mode>GOVERNANCE</Mode><RetainUntilDate>2030-01-01T00:00:00Z</RetainUntilDate></Retention>";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xml, Encoding.UTF8, "application/xml") };
        };
        var retention = await client.GetObjectRetentionAsync("mybucket", "mykey");
        retention.Mode.Should().Be(RetentionModeEnum.Governance);

        // 4. SetObjectRetention
        mock.Handler = req =>
        {
            req.RequestUri!.Query.Should().Contain("retention");
            req.Method.Should().Be(HttpMethod.Put);
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        await client.SetObjectRetentionAsync("mybucket", "mykey", new Retention { Mode = RetentionModeEnum.Compliance });
    }

    [TestMethod]
    public async Task SharpS3Client_MultipartOperations_CopyParts_ListParts_ListUploads()
    {
        var (client, mock) = CreateMockClient();

        // 1. UploadPartCopy
        mock.Handler = req =>
        {
            req.Method.Should().Be(HttpMethod.Put);
            req.RequestUri!.Query.Should().Contain("partNumber=1");
            req.RequestUri!.Query.Should().Contain("uploadId=u123");
            req.Headers.GetValues("x-amz-copy-source").Should().Contain("/source-bucket/source-key");
            req.Headers.GetValues("x-amz-copy-source-range").Should().Contain("bytes=0-100");

            string xml = "<CopyPartResult><ETag>\"etag-copy\"</ETag><LastModified>2026-01-01T00:00:00Z</LastModified></CopyPartResult>";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xml, Encoding.UTF8, "application/xml") };
        };

        var copyRes = await client.UploadPartCopyAsync(
            "source-bucket", "source-key",
            "dest-bucket", "dest-key",
            "u123", 1,
            sourceRange: new ByteRange(0, 100));
        copyRes.ETag.Should().Be("\"etag-copy\"");

        // 2. ListParts
        mock.Handler = req =>
        {
            req.Method.Should().Be(HttpMethod.Get);
            req.RequestUri!.Query.Should().Contain("uploadId=u123");
            string xml = "<ListPartsResult><Bucket>dest-bucket</Bucket><Key>dest-key</Key><UploadId>u123</UploadId></ListPartsResult>";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xml, Encoding.UTF8, "application/xml") };
        };
        var parts = await client.ListPartsAsync("dest-bucket", "dest-key", "u123", maxParts: 10, partNumberMarker: 0);
        parts.UploadId.Should().Be("u123");

        // 3. ListMultipartUploads
        mock.Handler = req =>
        {
            req.Method.Should().Be(HttpMethod.Get);
            req.RequestUri!.Query.Should().Contain("uploads");
            string xml = "<ListMultipartUploadsResult><Bucket>dest-bucket</Bucket></ListMultipartUploadsResult>";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xml, Encoding.UTF8, "application/xml") };
        };
        var uploads = await client.ListMultipartUploadsAsync("dest-bucket", prefix: "prefix/", delimiter: "/");
        uploads.Bucket.Should().Be("dest-bucket");
    }

    #endregion


    #region Relocated-CoverageCompletion-Client-Tests

    [TestMethod]
    public async Task SharpS3Client_EdgeCases()
    {
        // 1. Virtual-hosted style endpoint
        var handler = new MockHttpMessageHandler();
        handler.RegisterHandler((req, ct) =>
        {
            // Verify virtual host
            req.RequestUri!.Host.Should().StartWith("mybucket.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        var options = new SharpS3ClientOptions
        {
            Endpoint = new Uri("http://localhost:8080"),
            ForcePathStyle = false
        };
        using var client = new SharpS3Client(options, handler.CreateClient());
        var exists = await client.BucketExistsAsync("mybucket");
        exists.Should().BeTrue();

        // Presigned URL virtual host
        var presigned = client.GeneratePresignedUrl("mybucket", "mykey", HttpMethod.Get, TimeSpan.FromHours(1));
        presigned.Host.Should().StartWith("mybucket.");

        // HeadObjectAsync with unquoted ETag (covers GetHeaderValue)
        handler.RegisterHandler((req, ct) =>
        {
            var msg = new HttpResponseMessage(HttpStatusCode.OK);
            msg.Headers.TryAddWithoutValidation("ETag", "unquoted-etag-val");
            return Task.FromResult(msg);
        });
        var metaUnquoted = await client.HeadObjectAsync("mybucket", "mykey");
        metaUnquoted.Should().NotBeNull();
        metaUnquoted!.ETag.Should().Be("unquoted-etag-val");

        // 2. UploadPartAsync without ETag header in response
        var handlerNoEtag = new MockHttpMessageHandler();
        handlerNoEtag.RegisterHandler((req, ct) =>
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var clientNoEtag = new SharpS3Client(options, handlerNoEtag.CreateClient());
        var partRes = await clientNoEtag.UploadPartAsync("mybucket", "obj.bin", "upload1", 1, new MemoryStream(new byte[] { 1 }), 1);
        partRes.ETag.Should().Be(string.Empty);
    }

    [TestMethod]
    public async Task SharpS3Client_EnsureSuccessAsync_And_GetHeaderValue_Coverage()
    {
        // 1. EnsureSuccessAsync with success status code (should return without throwing)
        using (var okResponse = new HttpResponseMessage(HttpStatusCode.OK))
        {
            await SharpS3Client.EnsureSuccessAsync(okResponse);
        }

        // 2. EnsureSuccessAsync with null Content
        using (var nullContentResponse = new HttpResponseMessage(HttpStatusCode.NotFound) { Content = null })
        {
            var actNullContent = () => SharpS3Client.EnsureSuccessAsync(nullContentResponse);
            var ex = await actNullContent.Should().ThrowAsync<SharpS3ClientException>();
            ex.Which.StatusCode.Should().Be(HttpStatusCode.NotFound);
            ex.Which.ErrorCode.Should().BeNull();
        }

        // 3. EnsureSuccessAsync with whitespace Content
        using (var whitespaceResponse = new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("   \t\r\n   ", Encoding.UTF8, "text/plain")
        })
        {
            var actWhitespace = () => SharpS3Client.EnsureSuccessAsync(whitespaceResponse);
            var ex = await actWhitespace.Should().ThrowAsync<SharpS3ClientException>();
            ex.Which.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            ex.Which.ErrorCode.Should().BeNull();
        }

        // 4. EnsureSuccessAsync with valid XML Error
        string errorXml = "<Error><Code>InvalidBucketName</Code><Message>The specified bucket is not valid.</Message><Resource>/test</Resource><RequestId>123</RequestId></Error>";
        using (var xmlResponse = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(errorXml, Encoding.UTF8, "application/xml")
        })
        {
            var actXml = () => SharpS3Client.EnsureSuccessAsync(xmlResponse);
            var ex = await actXml.Should().ThrowAsync<SharpS3ClientException>();
            ex.Which.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            ex.Which.ErrorCode.Should().Be("InvalidBucketName");
            ex.Which.S3ErrorMessage.Should().Be("The specified bucket is not valid.");
            ex.Which.Resource.Should().Be("/test");
            ex.Which.RequestId.Should().Be("123");
        }

        // 5. EnsureSuccessAsync with invalid XML / non-error text
        using (var textResponse = new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("Gateway Timeout from upstream proxy", Encoding.UTF8, "text/plain")
        })
        {
            var actText = () => SharpS3Client.EnsureSuccessAsync(textResponse);
            var ex = await actText.Should().ThrowAsync<SharpS3ClientException>();
            ex.Which.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            ex.Which.ErrorCode.Should().BeNull();
            ex.Which.Message.Should().Contain("Gateway Timeout");
        }

        // 6. GetHeaderValue: header not found
        using var dummyMsg = new HttpResponseMessage();
        SharpS3Client.GetHeaderValue(dummyMsg.Headers, "NonExistentHeader").Should().BeNull();

        // 7. GetHeaderValue: single value
        dummyMsg.Headers.TryAddWithoutValidation("X-Custom-Test", "value1");
        SharpS3Client.GetHeaderValue(dummyMsg.Headers, "X-Custom-Test").Should().Be("value1");

        // 8. GetHeaderValue: multiple values
        dummyMsg.Headers.TryAddWithoutValidation("X-Multi-Test", new[] { "first-val", "second-val" });
        SharpS3Client.GetHeaderValue(dummyMsg.Headers, "X-Multi-Test").Should().Be("first-val");

        // 9. GetHeaderValue: empty values collection
        using var emptyMsg = new HttpRequestMessage();
        emptyMsg.Headers.TryAddWithoutValidation("X-Empty-Test", Array.Empty<string>());
        SharpS3Client.GetHeaderValue(emptyMsg.Headers, "X-Empty-Test").Should().BeNull();
    }

    #region DownloadFileAsync Validation Coverage Tests

    [TestMethod]
    public async Task SharpS3Client_DownloadFileAsync_NullOrWhitespaceDestinationPath_ThrowsArgumentNullException()
    {
        var (client, mock) = CreateMockClient();

        mock.RegisterHandler((req, ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new MemoryStream(new byte[] { 1, 2, 3 }))
        }));

        // null destinationFilePath
        await ShouldThrowAsync<ArgumentNullException>(() => client.DownloadFileAsync("bucket", "key", null!));

        // empty destinationFilePath
        await ShouldThrowAsync<ArgumentNullException>(() => client.DownloadFileAsync("bucket", "key", ""));

        // whitespace destinationFilePath
        await ShouldThrowAsync<ArgumentNullException>(() => client.DownloadFileAsync("bucket", "key", "   "));
    }

    [TestMethod]
    public async Task SharpS3Client_DownloadFileAsync_PathTraversal_ThrowsArgumentException()
    {
        var (client, mock) = CreateMockClient();

        mock.RegisterHandler((req, ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new MemoryStream(new byte[] { 1, 2, 3 }))
        }));

        // Path with .. traversal
        await ShouldThrowAsync<ArgumentException>(() => client.DownloadFileAsync("bucket", "key", @"C:\temp\..\file.txt"));

        // Path with .. in middle
        await ShouldThrowAsync<ArgumentException>(() => client.DownloadFileAsync("bucket", "key", @"C:\temp\..\..\file.txt"));
    }

    [TestMethod]
    public async Task SharpS3Client_DownloadFileAsync_InvalidPathChars_ThrowsArgumentException()
    {
        var (client, mock) = CreateMockClient();

        mock.RegisterHandler((req, ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new MemoryStream(new byte[] { 1, 2, 3 }))
        }));

        // Test various invalid path characters
        foreach (char invalidChar in Path.GetInvalidPathChars())
        {
            string path = $"C:\\temp\\file{invalidChar}name.txt";
            await ShouldThrowAsync<ArgumentException>(() => client.DownloadFileAsync("bucket", "key", path));
        }
    }

    #endregion

    #endregion
}
