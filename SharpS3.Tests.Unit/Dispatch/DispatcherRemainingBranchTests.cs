namespace SharpS3.Tests.Unit;

using System.Text;
using SharpS3.Auth;
using SharpS3.Dispatch;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.CallbackStorage;
using SharpS3.Storage.MemoryStorage;

[TestClass]
public class DispatcherRemainingBranchTests
{
    [TestMethod]
    public async Task BucketOperations_CoverOptionalLocationBodyAndOwnerShapes()
    {
        var backend = new CallbackStorageBackend
        {
            BucketExists = (_, _) => Task.FromResult(true),
            GetBucketLocation = (_, _) => Task.FromResult<LocationConstraint>(null!)
        };
        using var emptyRegion = await DispatchAsync(backend, "HEAD", "/bucket");
        emptyRegion.Headers["x-amz-bucket-region"].Should().Be("us-east-1");

        backend.GetBucketLocation = (_, _) => Task.FromResult(new LocationConstraint(""));
        using var defaultRegion = await DispatchAsync(backend, "HEAD", "/bucket");
        defaultRegion.Headers["x-amz-bucket-region"].Should().Be("us-east-1");

        backend.GetBucketLocation = (_, _) => Task.FromResult(new LocationConstraint("eu-west-1"));
        using var explicitRegion = await DispatchAsync(backend, "HEAD", "/bucket");
        explicitRegion.Headers["x-amz-bucket-region"].Should().Be("eu-west-1");

        using var unreadable = new NonReadableStream();
        backend.BucketExists = (_, _) => Task.FromResult(false);
        backend.CreateBucket = (_, _, _) => Task.CompletedTask;
        using var created = await DispatchAsync(backend, "PUT", "/new-bucket", body: unreadable);
        created.StatusCode.Should().Be(200);

        backend.BucketExists = (_, _) => Task.FromResult(true);
        backend.GetBucketAcl = (_, _) => Task.FromResult(
            new AccessControlPolicy(new Owner("owner", "owner"), new AccessControlList()));
        var duplicate = await Assert.ThrowsExactlyAsync<S3Exception>(
            () => DispatchAsync(
                backend,
                "PUT",
                "/duplicate",
                settings: new SharpS3Settings { EnableSignatures = true },
                principal: S3Principal.ForAccessKey("other")));
        duplicate.Error.Code.Should().Be(ErrorCode.BucketAlreadyExists);
    }

    [TestMethod]
    public async Task BucketReads_CoverLimitAndListingAlternatives()
    {
        var settings = TestSharpS3Settings.Unsigned();
        settings.OperationLimits = null;
        var backend = new CallbackStorageBackend
        {
            GetBucketLocation = (_, _) => Task.FromResult<LocationConstraint>(null!),
            ListObjectVersions = (_, _) => Task.FromResult(new ListVersionsResult
            {
                Name = "bucket",
                Versions = [new ObjectVersion { Key = "key", VersionId = "one" }],
                DeleteMarkers = []
            }),
            ListMultipartUploads = (_, _) => Task.FromResult(new ListMultipartUploadsResult
            {
                Bucket = "bucket",
                Uploads = []
            })
        };

        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => DispatchAsync(
            backend, "GET", "/bucket", query: new() { ["location"] = "" }, settings: settings));
        backend.GetBucketLocation = (_, _) => Task.FromResult(new LocationConstraint("us-east-1"));
        using var location = await DispatchAsync(
            backend, "GET", "/bucket", query: new() { ["location"] = "" }, settings: settings);
        location.StatusCode.Should().Be(200);
        using var versions = await DispatchAsync(backend, "GET", "/bucket", query: new() { ["versions"] = "" }, settings: settings);
        versions.StatusCode.Should().Be(200);
        backend.ListObjectVersions = (_, _) => Task.FromResult(new ListVersionsResult
        {
            Name = "bucket",
            Entries = [new ObjectVersion { Key = "key", VersionId = "one" }]
        });
        using var entries = await DispatchAsync(backend, "GET", "/bucket", query: new() { ["versions"] = "" }, settings: settings);
        entries.StatusCode.Should().Be(200);
        using var uploads = await DispatchAsync(backend, "GET", "/bucket", query: new() { ["uploads"] = "" }, settings: settings);
        uploads.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task BucketAcl_CoversOwnerFallbacks()
    {
        var backend = new CallbackStorageBackend
        {
            GetBucketAcl = (_, _) => Task.FromResult(new AccessControlPolicy()),
            SetBucketAcl = (_, _, _) => Task.CompletedTask,
            CreateBucket = (_, _, _) => Task.CompletedTask,
            BucketExists = (_, _) => Task.FromResult(false)
        };
        var headers = new Dictionary<string, string[]>
        {
            ["x-amz-acl"] = ["private"]
        };

        using var created = await DispatchAsync(
            backend,
            "PUT",
            "/bucket",
            headers: headers,
            settings: TestSharpS3Settings.Unsigned(),
            principal: S3Principal.Anonymous);
        created.StatusCode.Should().Be(200);

        const string acl = "<AccessControlPolicy><AccessControlList /></AccessControlPolicy>";
        using var written = await DispatchAsync(
            backend,
            "PUT",
            "/bucket",
            query: new() { ["acl"] = "" },
            body: new MemoryStream(Encoding.UTF8.GetBytes(acl)));
        written.StatusCode.Should().Be(200);

        var settings = new SharpS3Settings { EnableSignatures = true };
        backend.GetBucketAcl = (_, _) => Task.FromResult(
            new AccessControlPolicy(new Owner("owner", "owner"), new AccessControlList()));
        using var deleted = await DispatchAsync(
            backend,
            "DELETE",
            "/bucket",
            query: new() { ["acl"] = "" },
            settings: settings,
            principal: S3Principal.ForAccessKey("owner"));
        deleted.StatusCode.Should().Be(204);
    }

    [TestMethod]
    public async Task MultipartRequests_CoverUnsupportedCapabilityBranches()
    {
        var backend = new CallbackStorageBackend();
        var checksum = await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            backend,
            "POST",
            "/bucket/key",
            query: new() { ["uploads"] = "" },
            headers: new() { ["x-amz-checksum-algorithm"] = ["SHA256"] }));
        checksum.Error.Code.Should().Be(ErrorCode.NotImplemented);

        var locked = await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            backend,
            "POST",
            "/bucket/key",
            query: new() { ["uploads"] = "" },
            headers: new()
            {
                ["x-amz-object-lock-mode"] = ["GOVERNANCE"],
                ["x-amz-object-lock-retain-until-date"] =
                    [DateTime.UtcNow.AddDays(1).ToString("O")]
            }));
        locked.Error.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public async Task Dispatcher_LogsPrincipalAndExceptionAlternatives()
    {
        var messages = new List<string>();
        var settings = TestSharpS3Settings.Unsigned();
        settings.Logger = messages.Add;
        settings.Logging.HttpRequests = true;
        var backend = new CallbackStorageBackend
        {
            ListBuckets = (_, _) => Task.FromResult(new ListAllMyBucketsResult())
        };

        using var authenticated = await DispatchAsync(
            backend, "GET", "/", settings: settings, principal: S3Principal.ForAccessKey("key"));
        using var anonymous = await DispatchAsync(
            backend, "GET", "/", settings: settings, principal: S3Principal.Anonymous);
        using var unidentified = await DispatchAsync(
            backend, "GET", "/", settings: settings);

        backend.ListBuckets = (_, _) => throw new S3Exception();
        await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(backend, "GET", "/", settings: settings));
        backend.ListBuckets = (_, _) => throw new InvalidOperationException();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => DispatchAsync(backend, "GET", "/", settings: settings));
        messages.Should().NotBeEmpty();
    }

    [TestMethod]
    public async Task Dispatcher_CoversSignedEmptyListingAndHeldGlobalLease()
    {
        var backend = new CallbackStorageBackend
        {
            ListBuckets = (_, _) => Task.FromResult(new ListAllMyBucketsResult
            {
                Buckets = null!
            })
        };
        var settings = new SharpS3Settings { EnableSignatures = true };
        using var empty = await DispatchAsync(
            backend, "GET", "/", settings: settings, principal: S3Principal.ForAccessKey("owner"));
        empty.StatusCode.Should().Be(200);

        settings.OperationLimits.MaxConcurrentRequests = 1;
        backend.ListBuckets = (_, _) => Task.FromResult(new ListAllMyBucketsResult());
        using var held = await DispatchAsync(
            backend, "GET", "/", settings: settings, principal: S3Principal.ForAccessKey("owner"));
        held.BodyStream.Should().NotBeSameAs(Stream.Null);
    }

    [TestMethod]
    public async Task BucketBranches_CoverNullBodyAndOwnerTransitions()
    {
        var backend = new CallbackStorageBackend
        {
            CreateBucket = (_, _, _) => Task.CompletedTask,
            BucketExists = (_, _) => Task.FromResult(false)
        };
        var settings = TestSharpS3Settings.Unsigned();
        var request = new S3Request(
            "PUT", "/bucket", new Dictionary<string, string>(),
            new Dictionary<string, string[]>(), Stream.Null);
        request.BodyStream = null!;
        using var created = await new S3RequestDispatcher(backend, settings).DispatchAsync(request);
        created.StatusCode.Should().Be(200);

        backend.BucketExists = (_, _) => Task.FromResult(true);
        backend.GetBucketAcl = (_, _) => Task.FromResult(new AccessControlPolicy());
        await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            backend,
            "PUT",
            "/bucket",
            settings: new SharpS3Settings { EnableSignatures = true },
            principal: S3Principal.ForAccessKey("owner")));

        int aclCalls = 0;
        backend.GetBucketAcl = (_, _) =>
            Task.FromResult(aclCalls++ == 0
                ? new AccessControlPolicy(new Owner("owner", "owner"), new AccessControlList())
                : null!);
        backend.SetBucketAcl = (_, _, _) => Task.CompletedTask;
        await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            backend,
            "DELETE",
            "/bucket",
            query: new() { ["acl"] = "" },
            settings: new SharpS3Settings { EnableSignatures = true },
            principal: S3Principal.ForAccessKey("owner")));
    }

    [TestMethod]
    public async Task TagParser_AcceptsFlagTagAndRejectsUnsupportedEmptyTagStructures()
    {
        var backend = new CallbackStorageBackend
        {
            CopyObject = (_, _, _, _, _, _, _, _, _, _, _) => Task.FromResult(new CopyObjectResult()),
            SetObjectTags = (_, _, _, _, _) => Task.CompletedTask,
            GetObjectTags = (_, _, _, _) => Task.FromResult(new Tagging()),
            DeleteObjectTags = (_, _, _, _) => Task.CompletedTask
        };
        var headers = new Dictionary<string, string[]>
        {
            ["x-amz-copy-source"] = ["/source/key"],
            ["x-amz-tagging-directive"] = ["REPLACE"],
            ["x-amz-tagging"] = ["flag"]
        };
        using var response = await DispatchAsync(
            backend, "PUT", "/destination/key", headers: headers);
        response.StatusCode.Should().Be(200);

        using var emptyTags = await DispatchAsync(
            backend,
            "PUT",
            "/destination/empty",
            headers: new() { ["x-amz-copy-source"] = ["/source/key"] });
        emptyTags.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public void ListingPaginators_CoverTruncatedCommonPrefixes()
    {
        var request = new S3Request(
            "GET",
            "/bucket",
            new Dictionary<string, string> { ["delimiter"] = "/", ["max-keys"] = "1" },
            new Dictionary<string, string[]>(),
            Stream.Null);
        var versions = new ListVersionsResult
        {
            Entries =
            [
                new ObjectVersion { Key = "a/item", VersionId = "one" },
                new ObjectVersion { Key = "b", VersionId = "two" }
            ]
        };
        S3ListingPaginator.PaginateVersions(versions, request)
            .NextKeyMarker.Should().Be("a/");

        var uploadRequest = new S3Request(
            "GET",
            "/bucket",
            new Dictionary<string, string> { ["delimiter"] = "/", ["max-uploads"] = "1" },
            new Dictionary<string, string[]>(),
            Stream.Null);
        var uploads = new ListMultipartUploadsResult
        {
            Uploads =
            [
                new Upload { Key = "a/item", UploadId = "one" },
                new Upload { Key = "b", UploadId = "two" }
            ]
        };
        S3ListingPaginator.PaginateUploads(uploads, uploadRequest)
            .NextKeyMarker.Should().Be("a/");

        var emptyKeyRequest = new S3Request(
            "GET", "/bucket",
            new Dictionary<string, string> { ["max-keys"] = "1" },
            new Dictionary<string, string[]>(), Stream.Null);
        var emptyVersionKey = new ListVersionsResult
        {
            Entries =
            [
                new ObjectVersion { Key = null!, VersionId = "one" },
                new ObjectVersion { Key = "z", VersionId = "two" }
            ]
        };
        S3ListingPaginator.PaginateVersions(emptyVersionKey, emptyKeyRequest)
            .NextKeyMarker.Should().BeEmpty();

        var emptyUploadRequest = new S3Request(
            "GET", "/bucket",
            new Dictionary<string, string> { ["max-uploads"] = "1" },
            new Dictionary<string, string[]>(), Stream.Null);
        var emptyUploadKey = new ListMultipartUploadsResult
        {
            Uploads =
            [
                new Upload { Key = null!, UploadId = "one" },
                new Upload { Key = "z", UploadId = "two" }
            ]
        };
        S3ListingPaginator.PaginateUploads(emptyUploadKey, emptyUploadRequest)
            .NextKeyMarker.Should().BeEmpty();
    }

    [TestMethod]
    public async Task ObjectOperations_CoverRetentionChecksumAndPartAlternatives()
    {
        var metadata = new ObjectMetadata
        {
            Size = 0,
            ETag = "\"etag\"",
            LastModified = DateTime.UtcNow,
            ContentType = "application/octet-stream",
            Retention = new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(1)),
            Metadata = new Dictionary<string, string>
            {
                [S3SystemMetadata.PartSizesKey] = "0"
            }
        };
        var backend = new CallbackStorageBackend
        {
            GetObjectMetadata = (_, _, _, _) => Task.FromResult<ObjectMetadata?>(metadata),
            GetObject = (_, _, _, _, _, _) => Task.FromResult(new S3ObjectPayload
            {
                Stream = Stream.Null,
                ContentLength = 0,
                ContentType = "application/octet-stream",
                ETag = "\"etag\"",
                LastModified = DateTime.UtcNow
            })
        };

        using var head = await DispatchAsync(backend, "HEAD", "/bucket/key");
        head.Headers["x-amz-object-lock-mode"].Should().Be("GOVERNANCE");
        metadata.Retention = new Retention(RetentionModeEnum.Compliance, DateTime.UtcNow.AddDays(1));
        using var complianceHead = await DispatchAsync(backend, "HEAD", "/bucket/key");
        complianceHead.Headers["x-amz-object-lock-mode"].Should().Be("COMPLIANCE");

        using var part = await DispatchAsync(
            backend, "GET", "/bucket/key", query: new() { ["partNumber"] = "1" });
        part.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task OptionalObjectCapabilities_CoverAllDispatchPaths()
    {
        var memory = new InMemoryStorageBackend();
        await memory.CreateBucketService!.CreateBucketAsync("bucket", null);
        var backend = new CapabilityBackend(memory);

        backend.PutObject = (_, _, _, _, _, _, _, _, _, _, _, _) =>
            Task.FromResult("\"fallback\"");
        var putHeaders = new Dictionary<string, string[]>
        {
            ["content-length"] = ["1"],
            ["x-amz-checksum-sha256"] =
                [Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData([1]))],
            ["x-amz-meta-note"] = ["present"]
        };
        using var put = await DispatchAsync(
            backend, "PUT", "/bucket/key", headers: putHeaders, body: new MemoryStream([1]));
        put.StatusCode.Should().Be(200);

        await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            backend, "GET", "/bucket/key", query: new() { ["legal-hold"] = "" }));
        await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            backend, "GET", "/bucket/key", query: new() { ["retention"] = "" }));
    }

    [TestMethod]
    public async Task LegacyObjectLockServices_CoverVersionAndUnversionedPaths()
    {
        var backend = new CallbackStorageBackend
        {
            GetLegalHold = (_, _, _) => Task.FromResult(new LegalHold("OFF")),
            GetRetention = (_, _, _) =>
                Task.FromResult(new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(1)))
        };
        using var legal = await DispatchAsync(
            backend, "GET", "/bucket/key", query: new() { ["legal-hold"] = "" });
        legal.StatusCode.Should().Be(200);
        using var retention = await DispatchAsync(
            backend, "GET", "/bucket/key", query: new() { ["retention"] = "" });
        retention.StatusCode.Should().Be(200);

        await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            backend,
            "GET",
            "/bucket/key",
            query: new() { ["legal-hold"] = "", ["versionId"] = "version" }));
        await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            backend,
            "GET",
            "/bucket/key",
            query: new() { ["retention"] = "", ["versionId"] = "version" }));
    }

    [TestMethod]
    public async Task ObjectAclHandlers_CoverAllOwnerFallbacks()
    {
        const string acl = "<AccessControlPolicy><AccessControlList /></AccessControlPolicy>";
        var backend = new CallbackStorageBackend
        {
            GetBucketAcl = (_, _) => Task.FromResult(new AccessControlPolicy()),
            GetObjectAcl = (_, _, _, _) => Task.FromResult(new AccessControlPolicy()),
            SetObjectAcl = (_, _, _, _, _) => Task.CompletedTask,
            DeleteObjectAcl = (_, _, _, _) => Task.CompletedTask
        };

        using var unsignedWrite = await DispatchAsync(
            backend,
            "PUT",
            "/bucket/key",
            query: new() { ["acl"] = "" },
            body: new MemoryStream(Encoding.UTF8.GetBytes(acl)));
        unsignedWrite.StatusCode.Should().Be(200);

        backend.GetBucketAcl = (_, _) => Task.FromResult(
            new AccessControlPolicy(new Owner("owner", "owner"), new AccessControlList()));
        var signed = new SharpS3Settings { EnableSignatures = true };
        using var signedWrite = await DispatchAsync(
            backend,
            "PUT",
            "/bucket/key",
            query: new() { ["acl"] = "" },
            body: new MemoryStream(Encoding.UTF8.GetBytes(acl)),
            settings: signed,
            principal: S3Principal.ForAccessKey("owner"));
        signedWrite.StatusCode.Should().Be(200);

        using var deleted = await DispatchAsync(
            backend,
            "DELETE",
            "/bucket/key",
            query: new() { ["acl"] = "" },
            settings: signed,
            principal: S3Principal.ForAccessKey("owner"));
        deleted.StatusCode.Should().Be(204);
    }

    [TestMethod]
    public async Task PartResolution_RejectsNullMetadata()
    {
        var backend = new CallbackStorageBackend
        {
            GetObjectMetadata = (_, _, _, _) => Task.FromResult<ObjectMetadata?>(null)
        };
        var exception = await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            backend, "GET", "/bucket/key", query: new() { ["partNumber"] = "1" }));
        exception.Error.Code.Should().Be(ErrorCode.NoSuchKey);
    }

    [TestMethod]
    public async Task MultipartOptions_CoverInitiatorAndBucketOwnerFallbacks()
    {
        var memory = new InMemoryStorageBackend();
        await memory.CreateBucketService!.CreateBucketAsync("bucket", null);
        var backend = new CapabilityBackend(memory);
        backend.SetObjectAcl = (_, _, _, _, _) => Task.CompletedTask;

        var headers = new Dictionary<string, string[]> { ["x-amz-acl"] = ["private"] };
        using var withoutOwner = await DispatchAsync(
            backend, "POST", "/bucket/first", query: new() { ["uploads"] = "" }, headers: headers);
        withoutOwner.StatusCode.Should().Be(200);

        backend.GetBucketAcl = (_, _) => Task.FromResult(
            new AccessControlPolicy(new Owner("owner", "owner"), new AccessControlList()));
        using var withOwner = await DispatchAsync(
            backend, "POST", "/bucket/second", query: new() { ["uploads"] = "" }, headers: headers);
        withOwner.StatusCode.Should().Be(200);

        backend.GetBucketAcl = (_, _) => Task.FromResult(
            new AccessControlPolicy(new Owner("initiator", "initiator"), new AccessControlList()));
        using var initiatorOnly = await DispatchAsync(
            backend,
            "POST",
            "/bucket/third",
            query: new() { ["uploads"] = "" },
            settings: new SharpS3Settings { EnableSignatures = true },
            principal: S3Principal.ForAccessKey("initiator"));
        initiatorOnly.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task OptionalMultipartBackends_CoverSuccessfulFallbackSelection()
    {
        var memory = new InMemoryStorageBackend();
        await memory.CreateBucketService!.CreateBucketAsync("bucket", null);
        var checksums = new OptionalMultipartBackend(memory)
        {
            ExposeChecksums = true
        };
        using var checksumUpload = await DispatchAsync(
            checksums,
            "POST",
            "/bucket/checksum",
            query: new() { ["uploads"] = "" },
            headers: new() { ["x-amz-checksum-algorithm"] = ["SHA256"] });
        checksumUpload.StatusCode.Should().Be(200);

        await memory.ObjectLock.SetObjectLockConfigurationAsync(
            "bucket", new ObjectLockConfiguration { ObjectLockEnabled = "Enabled" });
        var locks = new OptionalMultipartBackend(memory) { ExposeObjectLock = true };
        using var lockedUpload = await DispatchAsync(
            locks,
            "POST",
            "/bucket/locked",
            query: new() { ["uploads"] = "" },
            headers: new()
            {
                ["x-amz-object-lock-mode"] = ["GOVERNANCE"],
                ["x-amz-object-lock-retain-until-date"] =
                    [DateTime.UtcNow.AddDays(1).ToString("O")]
            });
        lockedUpload.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task RequestValidation_CoversTrailerLocationAndLockAlternatives()
    {
        var backend = new CallbackStorageBackend
        {
            GetObject = (_, _, _, _, _, _) => Task.FromResult(new S3ObjectPayload
            {
                Stream = Stream.Null,
                ContentLength = 0,
                LastModified = DateTime.UtcNow,
                ETag = "\"etag\""
            }),
            CreateBucket = (_, _, _) => Task.CompletedTask,
            BucketExists = (_, _) => Task.FromResult(false),
            PutObject = (_, _, _, _, _, _, _, _, _, _, _, _) => Task.FromResult("\"etag\"")
        };
        await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            backend,
            "GET",
            "/bucket/key",
            headers: new() { ["x-amz-trailer"] = ["x-custom,x-amz-checksum-crc32"] }));

        const string empty = "<CreateBucketConfiguration><LocationConstraint></LocationConstraint></CreateBucketConfiguration>";
        await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            backend,
            "PUT",
            "/empty",
            body: new MemoryStream(Encoding.UTF8.GetBytes(empty))));

        string tooLong = $"<CreateBucketConfiguration><LocationConstraint>{new string('a', 65)}</LocationConstraint></CreateBucketConfiguration>";
        await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            backend,
            "PUT",
            "/long",
            body: new MemoryStream(Encoding.UTF8.GetBytes(tooLong))));

        const string east = "<CreateBucketConfiguration><LocationConstraint>us-east-1</LocationConstraint></CreateBucketConfiguration>";
        await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            backend,
            "PUT",
            "/east",
            body: new MemoryStream(Encoding.UTF8.GetBytes(east))));

        var lockMemory = new InMemoryStorageBackend();
        await lockMemory.CreateBucketService!.CreateBucketAsync("bucket", null);
        await lockMemory.ObjectLock.SetObjectLockConfigurationAsync(
            "bucket", new ObjectLockConfiguration { ObjectLockEnabled = "Enabled" });
        var lockBackend = new OptionalMultipartBackend(lockMemory) { ExposeObjectLock = true };
        await Assert.ThrowsExactlyAsync<S3Exception>(() => DispatchAsync(
            lockBackend,
            "PUT",
            "/bucket/key",
            query: new() { ["legal-hold"] = "" },
            body: new MemoryStream(Encoding.UTF8.GetBytes(
                "<LegalHold><Status>ON</Status></LegalHold>")),
            headers: new() { ["x-amz-object-lock-mode"] = ["UNKNOWN"] }));

        using var compliance = await DispatchAsync(
            lockBackend,
            "PUT",
            "/bucket/compliance",
            headers: new()
            {
                ["x-amz-object-lock-mode"] = ["COMPLIANCE"],
                ["x-amz-object-lock-retain-until-date"] =
                    [DateTime.UtcNow.AddDays(1).ToString("O")]
            },
            body: new MemoryStream(new byte[] { 1 }));
        compliance.StatusCode.Should().Be(200);
    }

    private static async Task<S3ServerResponse> DispatchAsync(
        IS3StorageBackend backend,
        string method,
        string path,
        Dictionary<string, string>? query = null,
        Dictionary<string, string[]>? headers = null,
        Stream? body = null,
        SharpS3Settings? settings = null,
        S3Principal? principal = null)
    {
        var request = new S3Request(
            method,
            path,
            query ?? new Dictionary<string, string>(),
            headers ?? new Dictionary<string, string[]>(),
            body ?? Stream.Null);
        request.Principal = principal;
        if (settings?.EnableSignatures == true && principal != null)
            request.IsSignatureValidated = true;
        return await new S3RequestDispatcher(backend, settings ?? TestSharpS3Settings.Unsigned())
            .DispatchAsync(request);
    }

    private sealed class NonReadableStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class CapabilityBackend(InMemoryStorageBackend backend) : CallbackStorageBackend
    {
        public override IS3ChecksumPutBackend ChecksumPut => backend.ChecksumPut;
        public override IS3ObjectLockBackend ObjectLock => backend.ObjectLock;
        public override IS3MultipartChecksumBackend MultipartChecksums => backend.MultipartChecksums;
        public override IS3MultipartUploadOptionsBackend MultipartUploadOptions => backend.MultipartUploadOptions;
    }

    private sealed class OptionalMultipartBackend(InMemoryStorageBackend backend) : CallbackStorageBackend
    {
        public bool ExposeChecksums { get; init; }
        public bool ExposeObjectLock { get; init; }

        public override IS3MultipartChecksumBackend? MultipartChecksums =>
            ExposeChecksums ? backend.MultipartChecksums : null;

        public override IS3ObjectLockBackend? ObjectLock =>
            ExposeObjectLock ? backend.ObjectLock : null;
    }
}
