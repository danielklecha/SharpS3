namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Auth;
using SharpS3.Dispatch;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.CallbackStorage;
using SharpS3.Storage.MemoryStorage;
using SharpS3.Streams;

[TestClass]
public sealed class ScopedCoverageGapBehaviorTests
{
    [TestMethod]
    public void AuthenticationLimiter_EvictsExpiredStateDuringSweep()
    {
        var settings = new SharpS3Settings
        {
            OperationLimits = new OperationLimitsSettings
            {
                MaxFailedAuthenticationsPerMinute = 5,
                MaxTrackedClients = 1
            }
        };
        var limiter = AuthenticationFailureLimiter.For(settings)!;
        limiter.RecordFailure("expired", settings);

        var failures = (Dictionary<string, Queue<DateTime>>)typeof(AuthenticationFailureLimiter)
            .GetField("_Failures", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(limiter)!;
        failures["expired"].Clear();
        failures["expired"].Enqueue(DateTime.UtcNow.AddMinutes(-2));

        limiter.RecordFailure("replacement", settings);

        failures.Keys.Should().ContainSingle().Which.Should().Be("replacement");
    }

    [TestMethod]
    public async Task AclAuthorizer_HandlesUnknownGroupsAndMissingObjectPolicies()
    {
        var principal = S3Principal.ForAccessKey("reader");
        var policy = new AccessControlPolicy(
            new Owner("owner", "Owner"),
            new AccessControlList([
                new Grant(new Group { URI = "http://example.invalid/group" }, PermissionEnum.Read),
                new Grant(new CanonicalUser { ID = principal.AccessKey }, PermissionEnum.Read)
            ]));
        S3AclAuthorizer.HasPermission(policy, PermissionEnum.Read, principal).Should().BeTrue();
        var deniedPolicy = new AccessControlPolicy(
            new Owner("owner", "Owner"),
            new AccessControlList([new Grant(new Group { URI = "http://example.invalid/group" }, PermissionEnum.Read)]));
        S3AclAuthorizer.HasPermission(deniedPolicy, PermissionEnum.Read, principal).Should().BeFalse();

        var missingBucketBackend = new CallbackStorageBackend
        {
            GetBucketAcl = (_, _) => Task.FromResult<AccessControlPolicy>(null!)
        };
        var authorizer = new S3AclAuthorizer(missingBucketBackend);
        var read = Request(S3RequestType.ObjectRead);
        await authorizer.AuthorizeAsync(read, principal);

        var missingObjectBackend = new CallbackStorageBackend
        {
            GetBucketAcl = (_, _) => Task.FromResult(policy),
            GetObjectAcl = (_, _, _, _) => throw new S3Exception(new Error(ErrorCode.NoSuchKey))
        };
        var missingObjectAuthorizer = new S3AclAuthorizer(missingObjectBackend);
        await missingObjectAuthorizer.AuthorizeAsync(Request(S3RequestType.ObjectRead), principal);
    }

    [TestMethod]
    public void AclPolicyBuilder_RejectsUploadedCanonicalGranteeWithoutId()
    {
        var uploaded = new AccessControlPolicy(
            new Owner("owner", "Owner"),
            new AccessControlList([new Grant(new CanonicalUser(), PermissionEnum.Read)]));

        Action normalize = () => S3AclPolicyBuilder.NormalizeUploaded(
            uploaded, new Owner("owner", "Owner"));

        normalize.Should().Throw<S3Exception>()
            .Which.Error.Code.Should().Be(ErrorCode.MalformedACLError);
    }

    [TestMethod]
    public async Task AwsChunkedDecodingStream_RejectsMalformedCrLfAndTrailingBytes()
    {
        byte[] buffer = new byte[1];
        foreach (string encoded in new[] { "1\r\nA\r", "1\r\nAXX" })
        {
            using var stream = new AwsChunkedDecodingStream(new MemoryStream(Encoding.UTF8.GetBytes(encoded)));
            Func<Task> read = async () => await stream.ReadAsync(buffer, 0, 1);
            await read.Should().ThrowAsync<Exception>();
        }

        using (var extra = new AwsChunkedDecodingStream(
            new MemoryStream(Encoding.UTF8.GetBytes("0\r\n\r\nextra"))))
        {
            Func<Task> read = async () => await extra.ReadAsync(buffer, 0, 1);
            await read.Should().ThrowAsync<InvalidDataException>();
        }

        using var syncMalformed = new AwsChunkedDecodingStream(
            new MemoryStream(Encoding.UTF8.GetBytes("1\r\nAXX")));
        Action syncRead = () => syncMalformed.Read(buffer, 0, 1);
        syncRead.Should().Throw<InvalidDataException>();
    }

    [TestMethod]
    public void LeaseReleasingStream_PassesThroughMemoryAsyncRead()
    {
        using var stream = new LeaseReleasingStream(
            new MemoryStream([1, 2, 3]), new List<IDisposable>());
        Memory<byte> buffer = new byte[3];

        stream.ReadAsync(buffer).GetAwaiter().GetResult().Should().Be(3);
        buffer.ToArray().Should().Equal(1, 2, 3);
    }

    [TestMethod]
    public void RequestTelemetry_SwallowsCompletionAndActivityStopFailures()
    {
        var disabledSettings = new SharpS3Settings();
        disabledSettings.Telemetry.Enable = false;
        using var disabled = new S3ServerTelemetry(disabledSettings.Telemetry, () => disabledSettings, () => false);
        var telemetry = new RequestTelemetry(disabled, false);
        typeof(RequestTelemetry).GetField("_Telemetry", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(telemetry, null);

        Action completion = () => telemetry.Complete(200);
        completion.Should().NotThrow();
        telemetry.IsCompleted.Should().BeTrue();

        string sourceName = "throwing-stop-" + Guid.NewGuid().ToString("N");
        var tracedSettings = new SharpS3Settings();
        tracedSettings.Telemetry.ActivitySourceName = sourceName;
        tracedSettings.Telemetry.EnableMetrics = false;
        using ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name == sourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _ => throw new InvalidOperationException("listener failure")
        };
        ActivitySource.AddActivityListener(listener);
        using var traced = new S3ServerTelemetry(tracedSettings.Telemetry, () => tracedSettings, () => false);
        var tracedRequest = new RequestTelemetry(traced, true);

        Action tracedCompletion = () => tracedRequest.Complete(200);
        tracedCompletion.Should().NotThrow();
    }

    [TestMethod]
    public async Task Dispatcher_ExposesDependenciesAndRejectsUnauthenticatedSignedRequest()
    {
        var backend = new InMemoryStorageBackend();
        var authorizer = new AllowAllAuthorizer();
        var dispatcher = new S3RequestDispatcher(backend, new SharpS3Settings(), authorizer);

        dispatcher.Authorizer.Should().BeSameAs(authorizer);
        S3Request request = Request(S3RequestType.ServiceExists);
        request.IsSignatureValidated = true;
        Func<Task> dispatch = () => dispatcher.DispatchAsync(request);
        await dispatch.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.AccessDenied);
    }

    [TestMethod]
    public async Task Dispatcher_RecordsThrownPreAndAuthenticatedCallbackFailures()
    {
        foreach (bool deferredSignature in new[] { true, false })
        {
            string sourceName = "callback-failure-" + Guid.NewGuid().ToString("N");
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == sourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData
            };
            ActivitySource.AddActivityListener(listener);
            var settings = new SharpS3Settings
            {
                EnableSignatures = false,
                ValidateSignaturesBeforePreRequestHandler = !deferredSignature
            };
            settings.Telemetry.ActivitySourceName = sourceName;
            settings.Telemetry.EnableMetrics = false;
            if (deferredSignature)
                settings.PreRequestHandler = _ => throw new InvalidOperationException("pre failure");
            else
                settings.AuthenticatedRequestHandler = _ => throw new InvalidOperationException("auth failure");
            using var server = new SharpS3Server(settings);
            IS3Request request = await server.ReceiveGetRequestAsync("/");
            var dispatcher = new S3RequestDispatcher(new InMemoryStorageBackend(), settings);

            Func<Task> dispatch = () => dispatcher.DispatchAsync(request);
            await dispatch.Should().ThrowAsync<InvalidOperationException>();
        }
    }

    [TestMethod]
    public async Task Dispatcher_ReturnsUnsupportedDefaultHandlerResponse()
    {
        var expected = new S3ServerResponse { StatusCode = 299 };
        var dispatcher = new S3RequestDispatcher(
            new InMemoryStorageBackend(),
            new SharpS3Settings
            {
                EnableSignatures = false,
                DefaultRequestHandler = _ => Task.FromResult<S3ServerResponse?>(expected)
            });

        using S3ServerResponse response = await dispatcher.DispatchAsync(Request(S3RequestType.Unsupported));
        response.Should().BeSameAs(expected);
    }

    [TestMethod]
    public async Task Dispatcher_ValidatesAclWriteAndObjectAclCapabilities()
    {
        var memory = new InMemoryStorageBackend();
        await memory.CreateBucketService!.CreateBucketAsync("bucket", null);
        var aclBody = Request(
            S3RequestType.BucketWriteAcl,
            headers: new Dictionary<string, string[]> { ["x-amz-acl"] = ["private"] },
            body: "<AccessControlPolicy/>");
        Func<Task> conflictingAcl = () => new S3RequestDispatcher(
            memory, new SharpS3Settings { EnableSignatures = false }).DispatchAsync(aclBody);
        await conflictingAcl.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.UnexpectedContent);

        var callbacks = new CallbackStorageBackend
        {
            PutObject = (_, _, _, _, _, _, _, _, _, _, _, _) => Task.FromResult("\"etag\"")
        };
        var objectAcl = Request(
            S3RequestType.ObjectWrite,
            headers: new Dictionary<string, string[]> { ["x-amz-acl"] = ["private"] });
        Func<Task> unsupportedAcl = () => new S3RequestDispatcher(
            callbacks, new SharpS3Settings { EnableSignatures = false }).DispatchAsync(objectAcl);
        await unsupportedAcl.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.NotImplemented);
    }

    [TestMethod]
    public async Task Dispatcher_HandlesMissingBucketOwnerForNewObjectAcl()
    {
        foreach (bool exposeBucketAcl in new[] { false, true })
        {
            var backend = new CallbackStorageBackend
            {
                PutObject = (_, _, _, _, _, _, _, _, _, _, _, _) => Task.FromResult("\"etag\""),
                SetObjectAcl = (_, _, _, _, _) => Task.CompletedTask
            };
            if (exposeBucketAcl)
                backend.GetBucketAcl = (_, _) => throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
            var dispatcher = new S3RequestDispatcher(
                backend, new SharpS3Settings { EnableSignatures = false });
            var request = Request(
                S3RequestType.ObjectWrite,
                headers: new Dictionary<string, string[]> { ["x-amz-acl"] = ["private"] });

            using S3ServerResponse response = await dispatcher.DispatchAsync(request);
            response.StatusCode.Should().Be(200);
        }
    }

    [TestMethod]
    public async Task Dispatcher_RejectsBucketCreationCapabilityAndObjectLockInputs()
    {
        var aclBackend = new CallbackStorageBackend
        {
            CreateBucket = (_, _, _) => Task.CompletedTask
        };
        var aclRequest = Request(
            S3RequestType.BucketWrite,
            headers: new Dictionary<string, string[]> { ["x-amz-acl"] = ["private"] });
        Func<Task> unsupportedAcl = () => Dispatcher(aclBackend).DispatchAsync(aclRequest);
        await unsupportedAcl.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.NotImplemented);

        foreach (string value in new[] { "invalid", "true" })
        {
            var request = Request(
                S3RequestType.BucketWrite,
                headers: new Dictionary<string, string[]>
                {
                    ["x-amz-bucket-object-lock-enabled"] = [value]
                });
            var changingBackend = new ChangingObjectLockBackend();
            Func<Task> invalidLock = () => Dispatcher(changingBackend).DispatchAsync(request);
            S3Exception exception = (await invalidLock.Should().ThrowAsync<S3Exception>()).Which;
            exception.Error.Code.Should().Be(value == "invalid"
                ? ErrorCode.InvalidArgument
                : ErrorCode.NotImplemented);
        }

        var unlockedRequest = Request(
            S3RequestType.BucketWrite,
            headers: new Dictionary<string, string[]>
            {
                ["x-amz-bucket-object-lock-enabled"] = ["false"]
            });
        unlockedRequest.Bucket = "unlocked";
        using S3ServerResponse unlocked = await Dispatcher(new InMemoryStorageBackend())
            .DispatchAsync(unlockedRequest);
        unlocked.StatusCode.Should().Be(200);

        var fallbackRequest = Request(
            S3RequestType.BucketWrite,
            headers: new Dictionary<string, string[]>
            {
                ["x-amz-acl"] = ["private"]
            });
        AccessControlPolicy? savedPolicy = null;
        var fallbackBackend = new CallbackStorageBackend
        {
            CreateBucket = (_, _, _) => Task.CompletedTask,
            GetBucketAcl = (_, _) => Task.FromResult(new AccessControlPolicy(
                new Owner("backend-owner", "Owner"), new AccessControlList([]))),
            SetBucketAcl = (_, policy, _) =>
            {
                savedPolicy = policy;
                return Task.CompletedTask;
            }
        };
        using S3ServerResponse fallback = await Dispatcher(fallbackBackend).DispatchAsync(fallbackRequest);
        fallback.StatusCode.Should().Be(200);
        savedPolicy!.Owner.ID.Should().Be("backend-owner");
    }

    [TestMethod]
    public async Task Dispatcher_RejectsMissingBucketControlResources()
    {
        var operations = new[]
        {
            S3RequestType.BucketReadObjectLock,
            S3RequestType.BucketWriteObjectLock,
            S3RequestType.BucketWriteLogging,
            S3RequestType.BucketReadPolicy,
            S3RequestType.BucketWritePolicy,
            S3RequestType.BucketDeletePolicy
        };
        var dispatcher = Dispatcher(new InMemoryStorageBackend());

        foreach (S3RequestType operation in operations)
        {
            S3Request request = Request(operation);
            request.Bucket = null;
            Func<Task> dispatch = () => dispatcher.DispatchAsync(request);
            await dispatch.Should().ThrowAsync<S3Exception>()
                .Where(exception => exception.Error.Code == ErrorCode.NoSuchBucket);
        }

        Func<Task> emptyPolicy = () => dispatcher.DispatchAsync(
            Request(S3RequestType.BucketWritePolicy, body: "   "));
        await emptyPolicy.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.MalformedXML);
    }

    [TestMethod]
    public async Task Dispatcher_EnforcesFallbackListingEnumerationLimits()
    {
        var backend = new CallbackStorageBackend
        {
            ListObjectVersions = (_, _) => Task.FromResult(new ListVersionsResult
            {
                Entries = [new ObjectVersion(), new ObjectVersion()],
                Versions = [new ObjectVersion(), new ObjectVersion()]
            }),
            ListMultipartUploads = (_, _) => Task.FromResult(new ListMultipartUploadsResult
            {
                Uploads = [new Upload(), new Upload()]
            })
        };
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

        foreach (S3RequestType operation in new[]
        {
            S3RequestType.BucketReadVersions,
            S3RequestType.BucketReadMultipartUploads
        })
        {
            Func<Task> dispatch = () => dispatcher.DispatchAsync(Request(operation));
            await dispatch.Should().ThrowAsync<S3Exception>()
                .Where(exception => exception.Error.Code == ErrorCode.SlowDown);
        }
    }

    [TestMethod]
    public async Task Dispatcher_RejectsUnsupportedChecksumAndTrailerShapes()
    {
        var dispatcher = Dispatcher(new InMemoryStorageBackend());
        var cases = new[]
        {
            (S3RequestType.ObjectRead, new Dictionary<string, string[]>
            {
                ["x-amz-trailer"] = ["x-amz-checksum-crc32, x-amz-meta-example"]
            }, ErrorCode.NotImplemented),
            (S3RequestType.ObjectRead, new Dictionary<string, string[]>
            {
                ["x-amz-checksum-mode"] = ["disabled"]
            }, ErrorCode.InvalidArgument),
            (S3RequestType.ObjectCompleteMultipartUpload, new Dictionary<string, string[]>
            {
                ["x-amz-checksum-crc32"] = [" "]
            }, ErrorCode.InvalidArgument),
            (S3RequestType.ObjectCompleteMultipartUpload, new Dictionary<string, string[]>
            {
                ["x-amz-checksum-crc32"] = ["a"],
                ["x-amz-checksum-sha256"] = ["b"]
            }, ErrorCode.InvalidRequest)
        };

        foreach ((S3RequestType operation, Dictionary<string, string[]> headers, ErrorCode code) in cases)
        {
            S3Request request = Request(operation, headers: headers, body:
                operation == S3RequestType.ObjectCompleteMultipartUpload
                    ? "<CompleteMultipartUpload><Part><PartNumber>1</PartNumber></Part></CompleteMultipartUpload>"
                    : string.Empty);
            request.UploadId = "upload";
            Func<Task> dispatch = () => dispatcher.DispatchAsync(request);
            await dispatch.Should().ThrowAsync<S3Exception>()
                .Where(exception => exception.Error.Code == code);
        }
    }

    [TestMethod]
    public async Task Dispatcher_RejectsInvalidObjectLockAndDeletePayloads()
    {
        var backend = new InMemoryStorageBackend();
        var dispatcher = Dispatcher(backend);
        var invalidHold = Request(
            S3RequestType.ObjectWrite,
            headers: new Dictionary<string, string[]> { ["x-amz-object-lock-legal-hold"] = ["invalid"] },
            body: "");
        invalidHold.Headers.Should().ContainKey("x-amz-object-lock-legal-hold");
        Func<Task> parseHold = () => dispatcher.DispatchAsync(Request(
            S3RequestType.ObjectWrite,
            headers: new Dictionary<string, string[]>(
                invalidHold.Headers, StringComparer.OrdinalIgnoreCase),
            body: string.Empty));
        await parseHold.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.InvalidArgument);

        var invalidRetention = Request(
            S3RequestType.ObjectWrite,
            headers: new Dictionary<string, string[]>
            {
                ["x-amz-object-lock-mode"] = ["GOVERNANCE"]
            },
            body: "");
        Func<Task> parseRetention = () => dispatcher.DispatchAsync(invalidRetention);
        await parseRetention.Should().ThrowAsync<S3Exception>();

        var invalidDelete = Request(
            S3RequestType.ObjectDeleteMultiple,
            body: "<Delete><Object><Key></Key></Object></Delete>");
        Func<Task> delete = () => dispatcher.DispatchAsync(invalidDelete);
        await delete.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.MalformedXML);
    }

    [TestMethod]
    public async Task Dispatcher_UsesFallbackVersionlessLockServices()
    {
        bool holdSet = false;
        bool retentionSet = false;
        var backend = new CallbackStorageBackend
        {
            SetLegalHold = (_, _, _, _) =>
            {
                holdSet = true;
                return Task.CompletedTask;
            },
            SetRetention = (_, _, _, _) =>
            {
                retentionSet = true;
                return Task.CompletedTask;
            }
        };
        var dispatcher = Dispatcher(backend);

        using S3ServerResponse hold = await dispatcher.DispatchAsync(Request(
            S3RequestType.ObjectWriteLegalHold,
            body: "<LegalHold><Status>ON</Status></LegalHold>"));
        using S3ServerResponse retention = await dispatcher.DispatchAsync(Request(
            S3RequestType.ObjectWriteRetention,
            body: "<Retention><Mode>GOVERNANCE</Mode><RetainUntilDate>2030-01-01T00:00:00Z</RetainUntilDate></Retention>"));
        holdSet.Should().BeTrue();
        retentionSet.Should().BeTrue();

        foreach ((S3RequestType operation, string body) in new[]
        {
            (S3RequestType.ObjectWriteLegalHold, "<LegalHold><Status>ON</Status></LegalHold>"),
            (S3RequestType.ObjectWriteRetention, "<Retention><Mode>GOVERNANCE</Mode><RetainUntilDate>2030-01-01T00:00:00Z</RetainUntilDate></Retention>")
        })
        {
            S3Request versioned = Request(operation, body: body);
            versioned.VersionId = "version";
            Func<Task> dispatch = () => dispatcher.DispatchAsync(versioned);
            await dispatch.Should().ThrowAsync<S3Exception>()
                .Where(exception => exception.Error.Code == ErrorCode.NotImplemented);
        }
    }

    [TestMethod]
    public async Task Dispatcher_RejectsPartNumberAndObjectTaggingConflicts()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("bucket", null);
        await backend.PutObjectService!.PutObjectAsync(
            "bucket", "key", new MemoryStream([1]), 1, "application/octet-stream");
        var dispatcher = Dispatcher(backend);

        foreach ((S3RequestType operation, long partNumber) in new[]
        {
            (S3RequestType.ObjectRead, 0L),
            (S3RequestType.ObjectExists, 10001L)
        })
        {
            S3Request request = Request(
                operation,
                query: new Dictionary<string, string> { ["partNumber"] = partNumber.ToString() });
            request.PartNumber = (int)partNumber;
            Func<Task> dispatch = () => dispatcher.DispatchAsync(request);
            await dispatch.Should().ThrowAsync<S3Exception>()
                .Where(exception => exception.Error.Code == ErrorCode.InvalidArgument);
        }

        S3Request conflicting = Request(
            S3RequestType.ObjectRead,
            headers: new Dictionary<string, string[]> { ["range"] = ["bytes=0-0"] },
            query: new Dictionary<string, string> { ["partNumber"] = "1" });
        conflicting.PartNumber = 1;
        Func<Task> conflict = () => dispatcher.DispatchAsync(conflicting);
        await conflict.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.InvalidRequest);

        var copy = Request(
            S3RequestType.ObjectCopy,
            headers: new Dictionary<string, string[]> { ["x-amz-tagging-directive"] = ["UNKNOWN"] });
        copy.CopySourceBucket = "bucket";
        copy.CopySourceKey = "key";
        Func<Task> tagging = () => dispatcher.DispatchAsync(copy);
        await tagging.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.InvalidArgument);
    }

    [TestMethod]
    public async Task Dispatcher_CoversRemainingTagMetadataAndRangeBranches()
    {
        var supported = new InMemoryStorageBackend();
        await supported.CreateBucketService!.CreateBucketAsync("bucket", null);
        await supported.PutObjectService!.PutObjectAsync(
            "bucket", "key", new MemoryStream([1, 2, 3]), 3, "application/octet-stream");
        var dispatcher = Dispatcher(supported);

        foreach (string tagging in new[]
        {
            "=missing-key",
            string.Join("&", Enumerable.Range(0, 11).Select(index => $"k{index}=v"))
        })
        {
            Func<Task> write = () => dispatcher.DispatchAsync(Request(
                S3RequestType.ObjectWrite,
                headers: new Dictionary<string, string[]> { ["x-amz-tagging"] = [tagging] }));
            await write.Should().ThrowAsync<S3Exception>()
                .Where(exception => exception.Error.Code == ErrorCode.InvalidArgument);
        }

        var unsupportedBackend = new CallbackStorageBackend
        {
            PutObject = (_, _, _, _, _, _, _, _, _, _, _, _) => Task.FromResult("\"etag\"")
        };
        Func<Task> unsupported = () => Dispatcher(unsupportedBackend).DispatchAsync(Request(
            S3RequestType.ObjectWrite,
            headers: new Dictionary<string, string[]> { ["x-amz-tagging"] = ["valid=value"] }));
        await unsupported.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.NotImplemented);

        S3Request headPart = Request(
            S3RequestType.ObjectExists,
            query: new Dictionary<string, string> { ["partNumber"] = "1" });
        headPart.PartNumber = 1;
        using S3ServerResponse head = await dispatcher.DispatchAsync(headPart);
        head.Headers["Content-Length"].Should().Be("3");
        head.Headers["Content-Range"].Should().Be("bytes 0-2/3");

        S3Request rangeWithPart = Request(
            S3RequestType.ObjectReadRange,
            headers: new Dictionary<string, string[]> { ["range"] = ["bytes=0-0"] },
            query: new Dictionary<string, string> { ["partNumber"] = "1" });
        rangeWithPart.PartNumber = 1;
        rangeWithPart.RangeStart = 0;
        rangeWithPart.RangeEnd = 0;
        Func<Task> conflict = () => dispatcher.DispatchAsync(rangeWithPart);
        await conflict.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.InvalidRequest);
    }

    [TestMethod]
    public async Task Dispatcher_CoversFallbackMultipartBranches()
    {
        var backend = new CallbackStorageBackend
        {
            CreateMultipartUpload = (_, _, _) =>
                Task.FromResult(new InitiateMultipartUploadResult("bucket", "key", "upload")),
            CompleteMultipartUpload = (_, _, _, request, _) =>
                Task.FromResult(new CompleteMultipartUploadResult
                {
                    ETag = "\"etag\"",
                    VersionId = "version"
                }),
            GetObjectMetadata = (_, _, _, _) => Task.FromResult<ObjectMetadata?>(new ObjectMetadata(
                "key", DateTime.UtcNow.AddMinutes(-1), "\"old\"", 1, new Owner("owner", "Owner"))),
            SetObjectAcl = (_, _, _, _, _) => Task.CompletedTask
        };
        var dispatcher = Dispatcher(backend);

        Func<Task> missingAlgorithm = () => Dispatcher(new InMemoryStorageBackend()).DispatchAsync(Request(
            S3RequestType.ObjectCreateMultipartUpload,
            headers: new Dictionary<string, string[]>
            {
                ["x-amz-checksum-type"] = ["COMPOSITE"]
            }));
        await missingAlgorithm.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.InvalidRequest);

        Func<Task> unsupportedTagging = () => dispatcher.DispatchAsync(Request(
            S3RequestType.ObjectCreateMultipartUpload,
            headers: new Dictionary<string, string[]> { ["x-amz-tagging"] = ["a=b"] }));
        await unsupportedTagging.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.NotImplemented);

        using S3ServerResponse initiated = await dispatcher.DispatchAsync(
            Request(S3RequestType.ObjectCreateMultipartUpload));
        initiated.StatusCode.Should().Be(200);

        var complete = Request(
            S3RequestType.ObjectCompleteMultipartUpload,
            headers: new Dictionary<string, string[]>
            {
                ["if-match"] = ["\"old\""],
                ["x-amz-mp-object-size"] = ["1"]
            },
            body: "<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>etag</ETag></Part></CompleteMultipartUpload>");
        complete.UploadId = "upload";
        Func<Task> unsupportedSize = () => dispatcher.DispatchAsync(complete);
        await unsupportedSize.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.NotImplemented);

        S3Request unsupportedPartChecksum = Request(
            S3RequestType.ObjectCompleteMultipartUpload,
            body: "<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>etag</ETag><ChecksumSHA256>AA==</ChecksumSHA256></Part></CompleteMultipartUpload>");
        unsupportedPartChecksum.UploadId = "upload";
        Func<Task> checksum = () => dispatcher.DispatchAsync(unsupportedPartChecksum);
        await checksum.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.NotImplemented);

        S3Request invalidSize = Request(
            S3RequestType.ObjectCompleteMultipartUpload,
            headers: new Dictionary<string, string[]>
            {
                ["x-amz-mp-object-size"] = ["-1"]
            },
            body: "<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>etag</ETag></Part></CompleteMultipartUpload>");
        invalidSize.UploadId = "upload";
        Func<Task> rejectSize = () => Dispatcher(new InMemoryStorageBackend()).DispatchAsync(invalidSize);
        await rejectSize.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.InvalidArgument);

        var ordinaryComplete = Request(
            S3RequestType.ObjectCompleteMultipartUpload,
            headers: new Dictionary<string, string[]> { ["if-match"] = ["\"old\""] },
            body: "<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>etag</ETag></Part></CompleteMultipartUpload>");
        ordinaryComplete.UploadId = "upload";
        using S3ServerResponse completed = await dispatcher.DispatchAsync(ordinaryComplete);
        completed.Headers["x-amz-version-id"].Should().Be("version");
    }

    [TestMethod]
    public async Task Dispatcher_EnforcesUploadPartCopyConditionAndCopyTagFallback()
    {
        var metadata = new ObjectMetadata(
            "key", DateTime.UtcNow.AddMinutes(-1), "\"old\"", 1, new Owner("owner", "Owner"));
        var backend = new CallbackStorageBackend
        {
            GetObjectMetadata = (_, _, _, _) => Task.FromResult<ObjectMetadata?>(metadata),
            UploadPartCopy = (_, _, _, _, _, _, _, _, _, _) =>
                Task.FromResult(new CopyPartResult()),
            CopyObject = (_, _, _, _, _, _, _, _, _, _, _) =>
                Task.FromResult(new CopyObjectResult { ETag = "\"etag\"" }),
            GetObjectTags = (_, _, _, _) => throw new S3Exception(new Error(ErrorCode.NoSuchTagSet)),
            SetObjectTags = (_, _, _, _, _) => Task.CompletedTask,
            DeleteObjectTags = (_, _, _, _) => Task.CompletedTask
        };
        var dispatcher = Dispatcher(backend);
        var copyPart = Request(S3RequestType.ObjectUploadPartCopy);
        copyPart.CopySourceBucket = "source";
        copyPart.CopySourceKey = "source-key";
        copyPart.PartNumber = 1;
        copyPart.UploadId = "upload";
        using S3ServerResponse copyPartResponse = await dispatcher.DispatchAsync(copyPart);
        copyPartResponse.StatusCode.Should().Be(200);

        var conditionalCopyPart = Request(
            S3RequestType.ObjectUploadPartCopy,
            headers: new Dictionary<string, string[]> { ["x-amz-copy-source-if-match"] = ["\"old\""] });
        conditionalCopyPart.CopySourceBucket = "source";
        conditionalCopyPart.CopySourceKey = "source-key";
        conditionalCopyPart.PartNumber = 1;
        conditionalCopyPart.UploadId = "upload";
        using S3ServerResponse conditional = await dispatcher.DispatchAsync(conditionalCopyPart);
        conditional.StatusCode.Should().Be(200);

        var copy = Request(S3RequestType.ObjectCopy);
        copy.CopySourceBucket = "source";
        copy.CopySourceKey = "source-key";
        using S3ServerResponse copied = await dispatcher.DispatchAsync(copy);
        copied.StatusCode.Should().Be(200);

        var conditionalCopy = Request(
            S3RequestType.ObjectCopy,
            headers: new Dictionary<string, string[]> { ["if-match"] = ["\"old\""] });
        conditionalCopy.CopySourceBucket = "source";
        conditionalCopy.CopySourceKey = "source-key";
        using S3ServerResponse conditionallyCopied = await dispatcher.DispatchAsync(conditionalCopy);
        conditionallyCopied.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public void PayloadAndUploadChecksum_ReportDefensiveContractPaths()
    {
        var request = Request(S3RequestType.ObjectWrite);
        var verification = new PayloadVerification(request, Stream.Null);
        Type preparedType = typeof(S3RequestDispatcher).GetNestedType(
            "PreparedPayload", BindingFlags.NonPublic)!;
        object prepared = Activator.CreateInstance(
            preparedType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            null,
            [Stream.Null, 0L, verification, false],
            null)!;
        preparedType.GetProperty("RequiresVerification",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(prepared).Should().Be(false);
        preparedType.GetProperty("IsStaged",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(prepared).Should().Be(false);
        ((IDisposable)prepared).Dispose();

        var wrongLength = Request(
            S3RequestType.ObjectWrite,
            headers: new Dictionary<string, string[]>
            {
                ["x-amz-checksum-crc32"] = [Convert.ToBase64String([1])]
            });
        Action create = () => UploadChecksum.Create(wrongLength, Stream.Null);
        create.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.BadDigest);

        using var chunked = new AwsChunkedDecodingStream(
            new MemoryStream(Encoding.UTF8.GetBytes("1\r\nA")));
        var trailerRequest = Request(
            S3RequestType.ObjectWrite,
            headers: new Dictionary<string, string[]>
            {
                ["x-amz-trailer"] = ["x-amz-checksum-crc32"]
            },
            body: chunked);
        using UploadChecksum checksum = UploadChecksum.Create(trailerRequest, chunked)!;
        Action validate = () => UploadChecksum.ValidateTrailers(trailerRequest, checksum);
        validate.Should().Throw<S3Exception>()
            .Which.Error.Code.Should().Be(ErrorCode.IncompleteBody);
    }

    [TestMethod]
    public async Task Dispatcher_RejectsSeekableAndStreamingBodiesBeyondXmlLimit()
    {
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            OperationLimits = new OperationLimitsSettings
            {
                MaxXmlPayloadSize = 2,
                MaxRequestBodySize = 100
            }
        };
        var backend = new CallbackStorageBackend
        {
            SetBucketTags = (_, _, _) => Task.CompletedTask
        };
        var dispatcher = new S3RequestDispatcher(backend, settings);

        Func<Task> seekable = () => dispatcher.DispatchAsync(Request(
            S3RequestType.BucketWriteTags,
            body: "<Tagging/>"));
        await seekable.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.EntityTooLarge);

        using var nonSeekable = new NonSeekableReadStream(Encoding.UTF8.GetBytes("1234"));
        S3Request streaming = Request(
            S3RequestType.BucketWriteTags, null, nonSeekable);
        streaming.DecodedContentLength = null;
        Func<Task> streamingRead = () => dispatcher.DispatchAsync(streaming);
        await streamingRead.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.EntityTooLarge);
    }

    [TestMethod]
    public async Task PayloadReader_EnforcesLimitsForSeekableAndStreamingSources()
    {
        MethodInfo method = typeof(S3RequestDispatcher).GetMethod(
            "ReadBodyStringAsync",
            BindingFlags.NonPublic | BindingFlags.Static,
            binder: null,
            types: [typeof(Stream), typeof(long), typeof(CancellationToken)],
            modifiers: null)!;

        async Task ReadWithLimit(Stream stream)
        {
            await ((Task<string>)method.Invoke(null, [stream, 2L, CancellationToken.None])!);
        }

        using var seekable = new MemoryStream([1, 2, 3]);
        Func<Task> seekableRead = () => ReadWithLimit(seekable);
        await seekableRead.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.EntityTooLarge);

        using var streaming = new NonSeekableReadStream([1, 2, 3]);
        Func<Task> streamingRead = () => ReadWithLimit(streaming);
        await streamingRead.Should().ThrowAsync<S3Exception>()
            .Where(exception => exception.Error.Code == ErrorCode.EntityTooLarge);
    }

    private static S3RequestDispatcher Dispatcher(IS3StorageBackend backend) =>
        new(backend, new SharpS3Settings { EnableSignatures = false });

    private static S3Request Request(
        S3RequestType type,
        Dictionary<string, string[]>? headers = null,
        string body = "",
        Dictionary<string, string>? query = null)
    {
        var request = new S3Request(
            "GET",
            "/bucket/key",
            query ?? new Dictionary<string, string>(),
            headers ?? new Dictionary<string, string[]>(),
            string.IsNullOrEmpty(body) ? Stream.Null : new MemoryStream(Encoding.UTF8.GetBytes(body)),
            new SharpS3Settings { EnableSignatures = false });
        request.RequestType = type;
        request.Bucket = "bucket";
        request.Key = "key";
        return request;
    }

    private static S3Request Request(
        S3RequestType type,
        Dictionary<string, string[]>? headers,
        Stream body)
    {
        var request = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>(),
            headers ?? new Dictionary<string, string[]>(),
            body,
            new SharpS3Settings { EnableSignatures = false });
        request.RequestType = type;
        request.Bucket = "bucket";
        request.Key = "key";
        return request;
    }

    private sealed class AllowAllAuthorizer : IS3Authorizer
    {
        public Task AuthorizeAsync(S3Request request, S3Principal principal, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<bool> IsBucketOwnerAsync(string bucket, S3Principal principal, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class ChangingObjectLockBackend : S3StorageBackendBase,
        IS3CreateBucketService
    {
        private int _ObjectLockReads;

        public override IS3ObjectLockBackend? ObjectLock =>
            Interlocked.Increment(ref _ObjectLockReads) == 1
                ? new InMemoryStorageBackend().ObjectLock
                : null;

        public override IS3CreateBucketService? CreateBucketService => this;

        public Task CreateBucketAsync(
            string bucket,
            CreateBucketConfiguration? configuration = null,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class NonSeekableReadStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            _inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
