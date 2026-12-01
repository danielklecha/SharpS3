namespace SharpS3.Tests.Unit.Security;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Auth;
using SharpS3.Dispatch;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage.MemoryStorage;

/// <summary>
/// End-to-end regression tests for the security and specification audit findings.
/// </summary>
[TestClass]
public class AuditFixesTests
{
    private const string OwnerKey = "owner-key";
    private const string OwnerSecret = "owner-secret";
    private const string OtherKey = "other-key";
    private const string OtherSecret = "other-secret";

    private InMemoryStorageBackend _backend = null!;
    private SharpS3Settings _settings = null!;
    private SharpS3TestHttpHandler _handler = null!;

    [TestInitialize]
    public void Setup()
    {
        _backend = new InMemoryStorageBackend();
        _settings = new SharpS3Settings();
        _settings.Credentials[OwnerKey] = OwnerSecret;
        _settings.Credentials[OtherKey] = OtherSecret;
        _handler = new SharpS3TestHttpHandler(new SharpS3Server(_settings), new S3RequestDispatcher(_backend, _settings));
    }

    private SharpS3Client Client(string accessKey = OwnerKey, string secretKey = OwnerSecret) =>
        new(new SharpS3ClientOptions
        {
            Endpoint = new Uri("http://localhost"),
            AccessKey = accessKey,
            SecretKey = secretKey,
            ForcePathStyle = true
        }, new HttpClient(_handler, disposeHandler: false));

    private HttpClient Raw() => new(_handler, disposeHandler: false);

    private async Task SeedAsync(string bucket = "bucket", string key = "key.txt", string content = "secret")
    {
        using var client = Client();
        await client.CreateBucketAsync(bucket);
        await client.PutObjectAsync(bucket, key, content);
    }

    [TestMethod]
    public async Task AnonymousRequest_CannotImpersonateAccessKeyFromQuery()
    {
        await SeedAsync();
        _settings.IsAnonymousRequestAllowedAsync = _ => Task.FromResult(true);

        using var http = Raw();
        var legacy = await http.GetAsync($"http://localhost/bucket/key.txt?AWSAccessKeyId={OwnerKey}");
        legacy.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var sigV4 = await http.GetAsync(
            $"http://localhost/bucket/key.txt?X-Amz-Credential={OwnerKey}%2F20260101%2Fus-east-1%2Fs3%2Faws4_request");
        sigV4.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [TestMethod]
    [DataRow("DELETE", "/bucket?policy")]
    [DataRow("DELETE", "/bucket?cors")]
    [DataRow("DELETE", "/bucket?lifecycle")]
    [DataRow("DELETE", "/bucket?encryption")]
    public async Task UnsupportedBucketSubResource_DoesNotRunBaseOperation(string method, string path)
    {
        using var client = Client();
        await client.CreateBucketAsync("bucket");

        var response = await SendSignedAsync(new HttpMethod(method), path);

        response.StatusCode.Should().Be(HttpStatusCode.NotImplemented);
        (await client.BucketExistsAsync("bucket")).Should().BeTrue();
    }

    [TestMethod]
    public async Task PutWithUploadIdWithoutPartNumber_DoesNotOverwriteObject()
    {
        await SeedAsync(content: "original");

        var response = await SendSignedAsync(HttpMethod.Put, "/bucket/key.txt?uploadId=abc", "replacement");

        response.StatusCode.Should().Be(HttpStatusCode.NotImplemented);
        using var client = Client();
        using var get = await client.GetObjectAsync("bucket", "key.txt");
        (await get.ReadAsStringAsync()).Should().Be("original");
    }

    [TestMethod]
    [DataRow("acl", "AccessControlPolicy")]
    [DataRow("tagging", "Tagging")]
    public async Task RangeHeader_DoesNotOverrideSubResource(string subResource, string expectedRoot)
    {
        await SeedAsync();

        var response = await SendSignedAsync(HttpMethod.Get, "/bucket/key.txt?" + subResource,
            headers: new Dictionary<string, string> { ["Range"] = "bytes=0-1" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain(expectedRoot);
    }

    [TestMethod]
    public async Task PresignedRequest_RejectsUnsignedAmzHeaders()
    {
        await SeedAsync();
        using var client = Client();
        Uri url = client.GeneratePresignedUrl("bucket", "key.txt", HttpMethod.Get, TimeSpan.FromMinutes(5));

        using var http = Raw();
        using var plain = new HttpRequestMessage(HttpMethod.Get, url);
        plain.Headers.Host = "localhost";
        (await http.SendAsync(plain)).StatusCode.Should().Be(HttpStatusCode.OK);

        using var injected = new HttpRequestMessage(HttpMethod.Get, url);
        injected.Headers.Host = "localhost";
        injected.Headers.TryAddWithoutValidation("x-amz-copy-source", "/bucket/other");
        var response = await http.SendAsync(injected);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().Contain("not signed");
    }

    [TestMethod]
    public async Task OtherUser_CannotAccessPrivateBucketOrObject()
    {
        await SeedAsync();
        using var other = Client(OtherKey, OtherSecret);

        await FluentActions.Awaiting(() => other.GetObjectAsync("bucket", "key.txt")).Should().ThrowAsync<Exception>();
        (await SendSignedAsync(HttpMethod.Get, "/bucket/key.txt", accessKey: OtherKey, secretKey: OtherSecret))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendSignedAsync(HttpMethod.Get, "/bucket?list-type=2", accessKey: OtherKey, secretKey: OtherSecret))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendSignedAsync(HttpMethod.Delete, "/bucket/key.txt", accessKey: OtherKey, secretKey: OtherSecret))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendSignedAsync(HttpMethod.Get, "/bucket/missing.txt", accessKey: OtherKey, secretKey: OtherSecret))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "absence must not be revealed without list permission");

        (await other.ListBucketsAsync()).Buckets.BucketList.Should().BeEmpty();
        using var owner = Client();
        (await owner.ListBucketsAsync()).Buckets.BucketList.Should().ContainSingle(b => b.Name == "bucket");
    }

    [TestMethod]
    public async Task AclWrite_CannotTransferOwnershipOrWipeGrants()
    {
        await SeedAsync();
        using var owner = Client();

        var takeover = new AccessControlPolicy(new Owner(OtherKey, OtherKey), new AccessControlList());
        await FluentActions.Awaiting(() => owner.SetBucketAclAsync("bucket", takeover)).Should().ThrowAsync<Exception>();

        (await SendSignedAsync(HttpMethod.Put, "/bucket?acl")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await owner.GetBucketAclAsync("bucket")).Owner.ID.Should().Be(OwnerKey);
        (await owner.BucketExistsAsync("bucket")).Should().BeTrue("the owner must not be locked out");
    }

    [TestMethod]
    public async Task CannedAclHeaders_AreHonoured()
    {
        using var owner = Client();
        (await SendSignedAsync(HttpMethod.Put, "/bucket", headers: new Dictionary<string, string> { ["x-amz-acl"] = "private" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendSignedAsync(HttpMethod.Put, "/bucket/public.txt", "hello", new Dictionary<string, string> { ["x-amz-acl"] = "public-read" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendSignedAsync(HttpMethod.Put, "/bucket/bad.txt", "hello", new Dictionary<string, string> { ["x-amz-acl"] = "nonsense" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await owner.ObjectExistsAsync("bucket", "bad.txt")).Should().BeFalse();

        using var other = Client(OtherKey, OtherSecret);
        using var response = await other.GetObjectAsync("bucket", "public.txt");
        (await response.ReadAsStringAsync()).Should().Be("hello");
    }

    [TestMethod]
    public async Task BucketWriteGrant_AllowsWritesAndBucketOwnerKeepsControl()
    {
        await SeedAsync();
        (await SendSignedAsync(HttpMethod.Put, "/bucket?acl",
                headers: new Dictionary<string, string> { ["x-amz-grant-write"] = $"id=\"{OtherKey}\"" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        using var other = Client(OtherKey, OtherSecret);
        await other.PutObjectAsync("bucket", "from-other.txt", "data");
        (await other.GetObjectAclAsync("bucket", "from-other.txt")).Owner.ID.Should().Be(OtherKey);
        await other.DeleteObjectAsync("bucket", "key.txt");

        using var owner = Client();
        using var read = await owner.GetObjectAsync("bucket", "from-other.txt");
        (await read.ReadAsStringAsync()).Should().Be("data");
    }

    [TestMethod]
    public async Task CreateBucket_ExistingBucketReportsConflict()
    {
        await SeedAsync();

        var own = await SendSignedAsync(HttpMethod.Put, "/bucket");
        own.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await own.Content.ReadAsStringAsync()).Should().Contain("BucketAlreadyOwnedByYou");

        var foreign = await SendSignedAsync(HttpMethod.Put, "/bucket", accessKey: OtherKey, secretKey: OtherSecret);
        foreign.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await foreign.Content.ReadAsStringAsync()).Should().Contain("BucketAlreadyExists");
    }

    [TestMethod]
    public async Task ConcurrentCreateOnlyPuts_ExactlyOneSucceeds()
    {
        using var owner = Client();
        await owner.CreateBucketAsync("bucket");

        var attempts = new List<Task<HttpResponseMessage>>();
        for (int i = 0; i < 16; i++)
        {
            string body = "writer-" + i;
            attempts.Add(Task.Run(() => SendSignedAsync(HttpMethod.Put, "/bucket/once.txt", body,
                new Dictionary<string, string> { ["If-None-Match"] = "*" })));
        }

        HttpResponseMessage[] results = await Task.WhenAll(attempts);
        results.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        results.Count(r => r.StatusCode == HttpStatusCode.PreconditionFailed).Should().Be(15);
    }

    [TestMethod]
    public async Task ObjectAuthorizationAndRead_AreSerializedWithOverwrite()
    {
        await SeedAsync(content: "public");
        await _backend.SetObjectAclService!.SetObjectAclAsync(
            "bucket",
            "key.txt",
            new AccessControlPolicy(
                new Owner(OwnerKey, OwnerKey),
                new AccessControlList(new List<Grant>
                {
                    new Grant(new Grantee { ID = OtherKey, DisplayName = OtherKey }, PermissionEnum.Read)
                })));

        var authorizer = new BlockingAuthorizer(new S3AclAuthorizer(_backend));
        var dispatcher = new S3RequestDispatcher(_backend, _settings, authorizer);
        var get = new S3Request(
            "GET",
            "/bucket/key.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null,
            _settings)
        {
            AccessKey = OtherKey
        };
        TestAuth.Authenticate(get);

        Task<S3ServerResponse> readTask = dispatcher.DispatchAsync(get);
        await authorizer.AuthorizationEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var put = new S3Request(
            "PUT",
            "/bucket/key.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["content-length"] = new[] { "7" }
            },
            new MemoryStream(Encoding.UTF8.GetBytes("private")),
            _settings)
        {
            AccessKey = OwnerKey
        };
        TestAuth.Authenticate(put);
        Task<S3ServerResponse> putTask = dispatcher.DispatchAsync(put);

        await Task.Delay(50);
        putTask.IsCompleted.Should().BeFalse("the overwrite must not cross object authorization");
        authorizer.AuthorizationReleased.TrySetResult(true);
        using (var read = await readTask)
        {
            using var reader = new StreamReader(read.BodyStream!);
            (await reader.ReadToEndAsync()).Should().Be("public");
        }
        using (await putTask)
        {
        }

        using var client = Client();
        using var latest = await client.GetObjectAsync("bucket", "key.txt");
        (await latest.ReadAsStringAsync()).Should().Be("private");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MultipartUpload_PreservesObjectAttributes(bool fileSystem)
    {
        if (fileSystem) UseFileSystemBackend();
        using var owner = Client();
        await owner.CreateBucketAsync("bucket");

        var create = await SendSignedAsync(HttpMethod.Post, "/bucket/doc.bin?uploads", headers: new Dictionary<string, string>
        {
            ["Content-Type"] = "application/pdf",
            ["x-amz-meta-author"] = "alice",
            ["Cache-Control"] = "max-age=60",
            ["Content-Disposition"] = "attachment; filename=\"doc.pdf\"",
            ["x-amz-tagging"] = "team=blue",
            ["x-amz-acl"] = "public-read"
        });
        create.StatusCode.Should().Be(HttpStatusCode.OK);
        string uploadId = System.Text.RegularExpressions.Regex.Match(await create.Content.ReadAsStringAsync(), "<UploadId>([^<]+)</UploadId>").Groups[1].Value;

        string part1 = new string('a', 5 * 1024 * 1024);
        var p1 = await SendSignedAsync(HttpMethod.Put, $"/bucket/doc.bin?partNumber=1&uploadId={uploadId}", part1);
        var p2 = await SendSignedAsync(HttpMethod.Put, $"/bucket/doc.bin?partNumber=2&uploadId={uploadId}", "tail");
        string completeXml = "<CompleteMultipartUpload>" +
            $"<Part><PartNumber>1</PartNumber><ETag>{p1.Headers.ETag!.Tag}</ETag></Part>" +
            $"<Part><PartNumber>2</PartNumber><ETag>{p2.Headers.ETag!.Tag}</ETag></Part></CompleteMultipartUpload>";
        (await SendSignedAsync(HttpMethod.Post, $"/bucket/doc.bin?uploadId={uploadId}", completeXml)).StatusCode.Should().Be(HttpStatusCode.OK);

        var head = await SendSignedAsync(HttpMethod.Head, "/bucket/doc.bin");
        head.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        head.Headers.GetValues("x-amz-meta-author").Should().Equal("alice");
        head.Headers.CacheControl!.MaxAge.Should().Be(TimeSpan.FromSeconds(60));
        head.Content.Headers.ContentDisposition!.FileName!.Trim('"').Should().Be("doc.pdf");
        (await owner.GetObjectTagsAsync("bucket", "doc.bin")).Tags.Tags.Should().ContainSingle(t => t.Key == "team" && t.Value == "blue");

        using var other = Client(OtherKey, OtherSecret);
        (await other.ObjectExistsAsync("bucket", "doc.bin")).Should().BeTrue("the canned public-read ACL must survive completion");

        var part2 = await SendSignedAsync(HttpMethod.Get, "/bucket/doc.bin?partNumber=2");
        part2.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        (await part2.Content.ReadAsStringAsync()).Should().Be("tail");
        part2.Headers.GetValues("x-amz-mp-parts-count").Should().Equal("2");
        (await SendSignedAsync(HttpMethod.Get, "/bucket/doc.bin?partNumber=3")).StatusCode.Should().Be(HttpStatusCode.RequestedRangeNotSatisfiable);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PutObject_StoresStandardHeadersAndTags(bool fileSystem)
    {
        if (fileSystem) UseFileSystemBackend();
        using var owner = Client();
        await owner.CreateBucketAsync("bucket");

        (await SendSignedAsync(HttpMethod.Put, "/bucket/page.html", "<html/>", new Dictionary<string, string>
        {
            ["Content-Type"] = "text/html",
            ["Content-Language"] = "pl",
            ["Content-Encoding"] = "gzip",
            ["Expires"] = "Sun, 01 Dec 2030 16:00:00 GMT",
            ["x-amz-website-redirect-location"] = "/other.html",
            ["x-amz-storage-class"] = "STANDARD_IA",
            ["x-amz-tagging"] = "a=1&b=two%20words"
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        var get = await SendSignedAsync(HttpMethod.Get, "/bucket/page.html");
        get.Content.Headers.ContentLanguage.Should().Equal("pl");
        get.Content.Headers.ContentEncoding.Should().Equal("gzip");
        get.Content.Headers.Expires.Should().Be(new DateTimeOffset(2030, 12, 1, 16, 0, 0, TimeSpan.Zero));
        get.Headers.GetValues("x-amz-website-redirect-location").Should().Equal("/other.html");
        get.Headers.GetValues("x-amz-storage-class").Should().Equal("STANDARD_IA");
        (await owner.GetObjectTagsAsync("bucket", "page.html")).Tags.Tags.Should().Contain(t => t.Key == "b" && t.Value == "two words");

        var overridden = await SendSignedAsync(HttpMethod.Get, "/bucket/page.html?response-content-type=text%2Fplain&response-cache-control=no-cache");
        overridden.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        overridden.Headers.CacheControl!.NoCache.Should().BeTrue();

        (await SendSignedAsync(HttpMethod.Put, "/bucket/bad.txt", "x", new Dictionary<string, string> { ["x-amz-storage-class"] = "NOPE" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SendSignedAsync(HttpMethod.Put, "/bucket/big.txt", "x", new Dictionary<string, string> { ["x-amz-meta-big"] = new string('m', 2100) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [TestMethod]
    public async Task AnonymousRequest_CannotUseResponseOverrides()
    {
        await SeedAsync();
        (await SendSignedAsync(HttpMethod.Put, "/bucket/key.txt?acl", headers: new Dictionary<string, string> { ["x-amz-acl"] = "public-read" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        _settings.IsAnonymousRequestAllowedAsync = _ => Task.FromResult(true);

        using var http = Raw();
        using var plain = new HttpRequestMessage(HttpMethod.Get, "http://localhost/bucket/key.txt") { Headers = { Host = "localhost" } };
        (await http.SendAsync(plain)).StatusCode.Should().Be(HttpStatusCode.OK);
        using var overridden = new HttpRequestMessage(HttpMethod.Get, "http://localhost/bucket/key.txt?response-content-type=text%2Fhtml") { Headers = { Host = "localhost" } };
        (await http.SendAsync(overridden)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CopyObject_FollowsS3Directives(bool fileSystem)
    {
        if (fileSystem) UseFileSystemBackend();
        using var owner = Client();
        await owner.CreateBucketAsync("bucket");
        (await SendSignedAsync(HttpMethod.Put, "/bucket/src.txt", "data", new Dictionary<string, string>
        {
            ["Content-Type"] = "text/plain",
            ["x-amz-tagging"] = "k=v"
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await SendSignedAsync(HttpMethod.Put, "/bucket/src.txt", headers: new Dictionary<string, string> { ["x-amz-copy-source"] = "/bucket/src.txt" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "copying an object onto itself without changes is illegal");

        (await SendSignedAsync(HttpMethod.Put, "/bucket/copy.txt", headers: new Dictionary<string, string> { ["x-amz-copy-source"] = "/bucket/src.txt" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await owner.GetObjectTagsAsync("bucket", "copy.txt")).Tags.Tags.Should().ContainSingle(t => t.Key == "k");

        (await SendSignedAsync(HttpMethod.Put, "/bucket/src.txt", headers: new Dictionary<string, string>
        {
            ["x-amz-copy-source"] = "/bucket/src.txt",
            ["x-amz-metadata-directive"] = "REPLACE",
            ["Content-Type"] = "application/json",
            ["x-amz-meta-rev"] = "2"
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        var head = await SendSignedAsync(HttpMethod.Head, "/bucket/src.txt");
        head.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        head.Headers.GetValues("x-amz-meta-rev").Should().Equal("2");
        using var body = await owner.GetObjectAsync("bucket", "src.txt");
        (await body.ReadAsStringAsync()).Should().Be("data");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BucketLocation_FollowsS3Conventions(bool fileSystem)
    {
        if (fileSystem) UseFileSystemBackend();
        using var owner = Client();
        await owner.CreateBucketAsync("default-region");
        (await (await SendSignedAsync(HttpMethod.Get, "/default-region?location")).Content.ReadAsStringAsync())
            .Should().MatchRegex("<LocationConstraint[^>]*(/>|></LocationConstraint>)");

        const string config = "<CreateBucketConfiguration xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><LocationConstraint>eu-west-1</LocationConstraint></CreateBucketConfiguration>";
        (await SendSignedAsync(HttpMethod.Put, "/eu-bucket", config)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await owner.GetBucketLocationAsync("eu-bucket")).Text.Should().Be("eu-west-1");
        (await SendSignedAsync(HttpMethod.Head, "/eu-bucket")).Headers.GetValues("x-amz-bucket-region").Should().Equal("eu-west-1");

        const string invalid = "<CreateBucketConfiguration xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><LocationConstraint>us-east-1</LocationConstraint></CreateBucketConfiguration>";
        (await SendSignedAsync(HttpMethod.Put, "/bad-region", invalid)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [TestMethod]
    public async Task UnknownAccessKey_ReportsInvalidAccessKeyId()
    {
        var response = await SendSignedAsync(HttpMethod.Get, "/", accessKey: "nobody", secretKey: "whatever");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().Contain("InvalidAccessKeyId");
    }

    [TestMethod]
    public async Task PresignedPut_WithUnsignedPayload_IsAcceptedByDefault()
    {
        using var owner = Client();
        await owner.CreateBucketAsync("bucket");
        Uri url = owner.GeneratePresignedUrl("bucket", "upload.txt", HttpMethod.Put, TimeSpan.FromMinutes(5));

        using var http = Raw();
        using var put = new HttpRequestMessage(HttpMethod.Put, url) { Content = new StringContent("presigned") };
        put.Headers.Host = "localhost";
        var putResponse = await http.SendAsync(put);
        putResponse.StatusCode.Should().Be(HttpStatusCode.OK, await putResponse.Content.ReadAsStringAsync());
        using var read = await owner.GetObjectAsync("bucket", "upload.txt");
        (await read.ReadAsStringAsync()).Should().Be("presigned");
    }

    [TestMethod]
    public async Task RepeatedAuthenticationFailures_AreThrottled()
    {
        _settings.OperationLimits.MaxFailedAuthenticationsPerMinute = 2;
        for (int i = 0; i < 2; i++)
            (await SendSignedAsync(HttpMethod.Get, "/", secretKey: "wrong")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var throttled = await SendSignedAsync(HttpMethod.Get, "/", secretKey: "wrong");
        throttled.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await throttled.Content.ReadAsStringAsync()).Should().Contain("SlowDown");

        (await SendSignedAsync(HttpMethod.Get, "/", accessKey: OtherKey, secretKey: OtherSecret))
            .StatusCode.Should().Be(HttpStatusCode.OK, "other identities are unaffected");
    }

    [TestMethod]
    public async Task ConcurrencyLimit_CoversResponseBodyStreaming()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("bucket", null);
        await backend.PutObjectService!.PutObjectAsync("bucket", "key", new MemoryStream(new byte[] { 1, 2, 3 }), 3, null);
        var settings = new SharpS3Settings { EnableSignatures = false };
        settings.OperationLimits.MaxConcurrentRequests = 1;
        var dispatcher = new S3RequestDispatcher(backend, settings);
        S3Request Get() => new("GET", "/bucket/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null, settings);

        var first = await dispatcher.DispatchAsync(Get());
        Task<SharpS3.Protocol.S3ServerResponse> second = dispatcher.DispatchAsync(Get());
        (await Task.WhenAny(second, Task.Delay(200))).Should().NotBe(second, "the first body has not been consumed yet");

        first.Dispose();
        using var secondResponse = await second.WaitAsync(TimeSpan.FromSeconds(5));
        secondResponse.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task VerifiedPayloads_UseConfiguredStagingDirectory()
    {
        string staging = Path.Combine(Path.GetTempPath(), "SharpS3_Staging_" + Guid.NewGuid().ToString("N"));
        _tempRoots.Add(staging);
        _settings.PayloadStagingDirectory = staging;
        _settings.PayloadMemoryStagingThreshold = 0;
        using var owner = Client();
        await owner.CreateBucketAsync("bucket");

        await owner.PutObjectAsync("bucket", "staged.txt", "verified through disk staging");

        Directory.Exists(staging).Should().BeTrue();
        Directory.GetFiles(staging).Should().BeEmpty("staged files are deleted on close");
        using var read = await owner.GetObjectAsync("bucket", "staged.txt");
        (await read.ReadAsStringAsync()).Should().Be("verified through disk staging");
    }

    [TestMethod]
    public async Task ClientSuppliedRequestIds_AreNotEchoed()
    {
        await SeedAsync();
        var response = await SendSignedAsync(HttpMethod.Get, "/bucket/key.txt",
            headers: new Dictionary<string, string> { ["x-amz-request-id"] = "<script>injected</script>" });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("x-amz-request-id").Single().Should().NotContain("injected");
    }

    [TestMethod]
    public async Task CopySource_WithInvalidBucketName_IsRejected()
    {
        await SeedAsync();
        var response = await SendSignedAsync(HttpMethod.Put, "/bucket/copy.txt",
            headers: new Dictionary<string, string> { ["x-amz-copy-source"] = "/../etc/passwd" });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [TestMethod]
    public void ApplicationHostname_IsPathStyleByDefault()
    {
        var request = new S3Request("GET", "/bucket/key.txt", new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["host"] = new[] { "api.myapp.com" } }, Stream.Null, new SharpS3Settings());

        request.RequestStyle.Should().Be(S3RequestStyle.PathStyle);
        request.Bucket.Should().Be("bucket");
        request.Key.Should().Be("key.txt");
    }

    [TestMethod]
    public async Task MalformedChunkedBody_IsClientError()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("bucket", null);
        var settings = new SharpS3Settings { EnableSignatures = false };
        var dispatcher = new S3RequestDispatcher(backend, settings);
        var request = new S3Request("PUT", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["content-encoding"] = new[] { "aws-chunked" },
                ["x-amz-decoded-content-length"] = new[] { "5" }
            },
            new MemoryStream(Encoding.UTF8.GetBytes("zz;chunk-signature=x\r\nhello\r\n")), settings);

        var error = await FluentActions.Awaiting(() => dispatcher.DispatchAsync(request)).Should().ThrowAsync<SharpS3.Exceptions.S3Exception>();
        error.Which.HttpStatusCode.Should().Be(400);
    }

    [TestMethod]
    public async Task LoggingSettings_EmitDiagnosticsWithoutSecrets()
    {
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        _settings.Logger = lines.Enqueue;
        _settings.Logging.HttpRequests = true;
        _settings.Logging.S3Requests = true;
        _settings.Logging.SignatureV4Validation = true;

        await SeedAsync();
        await SendSignedAsync(HttpMethod.Get, "/bucket/key.txt", secretKey: "wrong-secret");

        lines.Should().Contain(l => l.Contains("[ObjectWrite]") && l.Contains("-> 200"));
        lines.Should().Contain(l => l.Contains("Parsed GET"));
        lines.Should().Contain(l => l.Contains("SignatureDoesNotMatch"));
        lines.Should().NotContain(l => l.Contains(OwnerSecret) || l.Contains("wrong-secret"));
    }

    [TestMethod]
    public async Task FileSystemListing_WithNestedPrefix_ReturnsOnlyMatchingKeys()
    {
        UseFileSystemBackend();
        using var owner = Client();
        await owner.CreateBucketAsync("bucket");
        foreach (string key in new[] { "docs/a.txt", "docs/sub/b.txt", "docs/sub/c.txt", "docsx/d.txt", "other/e.txt" })
            await owner.PutObjectAsync("bucket", key, "x");
        (await SendSignedAsync(HttpMethod.Put, "/bucket/docs/sub/", "")).StatusCode.Should().Be(HttpStatusCode.OK);

        var nested = await owner.ListObjectsV2Async("bucket", prefix: "docs/sub/");
        nested.Contents.Select(c => c.Key).Should().Equal("docs/sub/", "docs/sub/b.txt", "docs/sub/c.txt");

        var paged = await owner.ListObjectsV2Async("bucket", prefix: "docs/sub/", maxKeys: 2);
        paged.IsTruncated.Should().BeTrue();
        var rest = await owner.ListObjectsV2Async("bucket", prefix: "docs/sub/", continuationToken: paged.NextContinuationToken);
        rest.Contents.Select(c => c.Key).Should().Equal("docs/sub/c.txt");

        var grouped = await owner.ListObjectsV2Async("bucket", prefix: "docs", delimiter: "/");
        grouped.CommonPrefixes.Select(p => p.Prefix).Should().Equal("docs/", "docsx/");

        (await owner.ListObjectsV2Async("bucket", prefix: "missing/")).Contents.Should().BeEmpty();
    }

    [TestMethod]
    public async Task FileSystemBackend_ReportsKeyLayoutConflictsAsClientErrors()
    {
        UseFileSystemBackend();
        using var owner = Client();
        await owner.CreateBucketAsync("bucket");
        await owner.PutObjectAsync("bucket", "a", "file");
        await owner.PutObjectAsync("bucket", "dir/child", "child");

        var below = await SendSignedAsync(HttpMethod.Put, "/bucket/a/b", "x");
        below.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await below.Content.ReadAsStringAsync()).Should().Contain("cannot store key");
        (await SendSignedAsync(HttpMethod.Put, "/bucket/dir", "x")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await owner.PutObjectAsync("bucket", "report.s3meta.xml", "looks like a sidecar");
        (await owner.ListObjectsV2Async("bucket")).Contents.Select(c => c.Key).Should().Contain("report.s3meta.xml");
        using var sidecarLike = await owner.GetObjectAsync("bucket", "report.s3meta.xml");
        (await sidecarLike.ReadAsStringAsync()).Should().Be("looks like a sidecar");
    }

    [TestMethod]
    public async Task FileSystemBackend_DoesNotMixKeysDifferingOnlyByCase()
    {
        UseFileSystemBackend();
        using var owner = Client();
        await owner.CreateBucketAsync("bucket");
        await owner.PutObjectAsync("bucket", "Photo.jpg", "upper");

        bool caseInsensitive = File.Exists(Path.Combine(_tempRoots[^1], "data", "bucket", "PHOTO.JPG"));
        var lower = await SendSignedAsync(HttpMethod.Put, "/bucket/photo.jpg", "lower");
        if (caseInsensitive)
        {
            lower.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await SendSignedAsync(HttpMethod.Get, "/bucket/photo.jpg")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        else
        {
            lower.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var original = await owner.GetObjectAsync("bucket", "Photo.jpg");
        (await original.ReadAsStringAsync()).Should().Be("upper");
    }

    [TestMethod]
    public async Task InMemoryBackend_EnforcesCapacityAndIsolatesStoredAcls()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 10 };
        await backend.CreateBucketService!.CreateBucketAsync("bucket", null);
        await backend.PutObjectService!.PutObjectAsync("bucket", "a", new MemoryStream(new byte[8]), 8, null);
        var full = () => backend.PutObjectService!.PutObjectAsync("bucket", "b", new MemoryStream(new byte[4]), 4, null);
        (await full.Should().ThrowAsync<SharpS3.Exceptions.S3Exception>()).Which.Error!.Code.Should().Be(ErrorCode.ServiceUnavailable);
        await backend.DeleteObjectService!.DeleteObjectAsync("bucket", "a");
        await full();

        var acl = new AccessControlPolicy(new Owner("o", "o"), new AccessControlList());
        await backend.SetObjectAclService!.SetObjectAclAsync("bucket", "b", acl);
        acl.Acl.Grants.Add(new Grant(new Group { URI = SharpS3.Auth.S3AclAuthorizer.AllUsersUri }, PermissionEnum.FullControl));
        var stored = await backend.GetObjectAclService!.GetObjectAclAsync("bucket", "b");
        stored.Acl.Grants.Should().BeEmpty("mutating the caller's instance must not change stored state");
        stored.Acl.Grants.Add(new Grant(new Group { URI = SharpS3.Auth.S3AclAuthorizer.AllUsersUri }, PermissionEnum.FullControl));
        (await backend.GetObjectAclService!.GetObjectAclAsync("bucket", "b")).Acl.Grants.Should().BeEmpty();
    }

    [TestMethod]
    public async Task DeleteAcl_KeepsOwnerInControl()
    {
        await SeedAsync();
        (await SendSignedAsync(HttpMethod.Delete, "/bucket?acl")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SendSignedAsync(HttpMethod.Delete, "/bucket/key.txt?acl")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var owner = Client();
        (await owner.GetBucketAclAsync("bucket")).Owner.ID.Should().Be(OwnerKey);
        (await owner.GetObjectAclAsync("bucket", "key.txt")).Owner.ID.Should().Be(OwnerKey);
        using var read = await owner.GetObjectAsync("bucket", "key.txt");
        (await read.ReadAsStringAsync()).Should().Be("secret");
    }

    [TestMethod]
    public async Task FailedAuthenticationThrottling_CannotBlockAnonymousTrafficOrBeBypassed()
    {
        await SeedAsync();
        (await SendSignedAsync(HttpMethod.Put, "/bucket/key.txt?acl", headers: new Dictionary<string, string> { ["x-amz-acl"] = "public-read" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        _settings.OperationLimits.MaxFailedAuthenticationsPerMinute = 1;
        _settings.OperationLimits.MaxTrackedClients = 1;

        using var http = Raw();
        for (int i = 0; i < 3; i++)
        {
            using var denied = new HttpRequestMessage(HttpMethod.Get, "http://localhost/bucket/key.txt") { Headers = { Host = "localhost" } };
            (await http.SendAsync(denied)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        _settings.IsAnonymousRequestAllowedAsync = _ => Task.FromResult(true);
        using var publicRead = new HttpRequestMessage(HttpMethod.Get, "http://localhost/bucket/key.txt") { Headers = { Host = "localhost" } };
        (await http.SendAsync(publicRead)).StatusCode.Should().Be(HttpStatusCode.OK, "anonymous failures must not lock out anonymous access");

        (await SendSignedAsync(HttpMethod.Get, "/", accessKey: "guess-1", secretKey: "x")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendSignedAsync(HttpMethod.Get, "/", accessKey: "guess-2", secretKey: "x")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendSignedAsync(HttpMethod.Get, "/", accessKey: "guess-3", secretKey: "x"))
            .StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "untracked identities share an enforced overflow limit");
    }

    [TestMethod]
    public async Task InMemoryCopy_RespectsCapacity()
    {
        var backend = new InMemoryStorageBackend { MaxTotalBytes = 12 };
        await backend.CreateBucketService!.CreateBucketAsync("bucket", null);
        await backend.PutObjectService!.PutObjectAsync("bucket", "src", new MemoryStream(new byte[8]), 8, null);
        var copy = () => backend.CopyObjectService!.CopyObjectAsync("bucket", "src", "bucket", "dst");
        (await copy.Should().ThrowAsync<SharpS3.Exceptions.S3Exception>()).Which.Error!.Code.Should().Be(ErrorCode.ServiceUnavailable);
    }

    private void UseFileSystemBackend()
    {
        string root = Path.Combine(Path.GetTempPath(), "SharpS3_Audit_" + Guid.NewGuid().ToString("N"));
        _tempRoots.Add(root);
        var backend = new SharpS3.Storage.FileStorage.FileSystemStorageBackend(Path.Combine(root, "data"), Path.Combine(root, "staging"));
        _handler = new SharpS3TestHttpHandler(new SharpS3Server(_settings), new S3RequestDispatcher(backend, _settings));
    }

    private readonly List<string> _tempRoots = new();

    [TestCleanup]
    public void Cleanup()
    {
        foreach (string root in _tempRoots)
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Sends a request signed with the owner's credentials through SharpS3Client's raw signing pipeline.
    /// </summary>
    internal async Task<HttpResponseMessage> SendSignedAsync(
        HttpMethod method,
        string pathAndQuery,
        string? body = null,
        IDictionary<string, string>? headers = null,
        string accessKey = OwnerKey,
        string secretKey = OwnerSecret)
    {
        using var client = Client(accessKey, secretKey);
        using var request = new HttpRequestMessage(method, new Uri(new Uri("http://localhost"), pathAndQuery));
        if (body != null)
            request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        if (headers != null)
        {
            foreach (var header in headers)
            {
                if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value))
                {
                    request.Content ??= new ByteArrayContent(Array.Empty<byte>());
                    request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }
        }

        return await client.SendSignedRawAsync(request);
    }

    private sealed class BlockingAuthorizer : IS3Authorizer
    {
        private readonly IS3Authorizer _Inner;

        public BlockingAuthorizer(IS3Authorizer inner) => _Inner = inner;

        public TaskCompletionSource<bool> AuthorizationEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> AuthorizationReleased { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task AuthorizeAsync(
            S3Request request,
            S3Principal principal,
            CancellationToken cancellationToken = default)
        {
            await _Inner.AuthorizeAsync(request, principal, cancellationToken).ConfigureAwait(false);
            if (request.HttpMethod == "GET" && !AuthorizationEntered.Task.IsCompleted)
            {
                AuthorizationEntered.TrySetResult(true);
                await AuthorizationReleased.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        public Task<bool> IsBucketOwnerAsync(
            string bucket,
            S3Principal principal,
            CancellationToken cancellationToken = default) =>
            _Inner.IsBucketOwnerAsync(bucket, principal, cancellationToken);
    }
}
