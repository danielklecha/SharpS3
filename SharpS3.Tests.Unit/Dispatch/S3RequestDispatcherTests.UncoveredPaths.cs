namespace SharpS3.Tests.Unit;

using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Dispatch;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Serialization;
using SharpS3.Storage;
using SharpS3.Storage.CallbackStorage;
using SharpS3.Storage.MemoryStorage;

public partial class S3RequestDispatcherTests
{
    [TestMethod]
    public async Task PayloadVerification_HandlesOptionalHashesStagingAndLengthMismatches()
    {
        Action nullRequest = () => new PayloadVerification(null!, Stream.Null);
        nullRequest.Should().Throw<ArgumentNullException>();

        var plainRequest = CreatePayloadRequest(new Dictionary<string, string[]>());
        Action nullStream = () => new PayloadVerification(plainRequest, null!);
        nullStream.Should().Throw<ArgumentNullException>();

        using var plainStream = new MemoryStream(Encoding.UTF8.GetBytes("plain"));
        using (var plain = new PayloadVerification(plainRequest, plainStream))
        {
            plain.RequiresVerification.Should().BeFalse();
            plain.Verify();
            (await plain.StageVerifiedPayloadAsync(default, 100)).Should().BeSameAs(plainStream);
        }

        byte[] payload = Encoding.UTF8.GetBytes("verified payload");
        string sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        string md5 = Convert.ToBase64String(MD5.HashData(payload));
        var verifiedRequest = CreatePayloadRequest(new Dictionary<string, string[]>
        {
            ["x-amz-content-sha256"] = new[] { sha256 },
            ["content-md5"] = new[] { md5 }
        });

        using (var verification = new PayloadVerification(verifiedRequest, new MemoryStream(payload)))
        {
            verification.RequiresVerification.Should().BeTrue();
            Stream firstStage = await verification.StageVerifiedPayloadAsync(default, payload.Length);
            Stream secondStage = await verification.StageVerifiedPayloadAsync(default, payload.Length);
            secondStage.Should().BeSameAs(firstStage);
            using var result = new MemoryStream();
            await firstStage.CopyToAsync(result);
            result.ToArray().Should().Equal(payload);
        }

        using (var unknownLength = new PayloadVerification(verifiedRequest, new MemoryStream(payload)))
        {
            Stream staged = await unknownLength.StageVerifiedPayloadAsync(default, null);
            staged.Length.Should().Be(payload.Length);
        }

        using (var tooShort = new PayloadVerification(verifiedRequest, new MemoryStream(payload)))
        {
            var act = () => tooShort.StageVerifiedPayloadAsync(default, payload.Length + 1);
            (await act.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.IncompleteBody);
        }

        using (var tooLong = new PayloadVerification(verifiedRequest, new MemoryStream(payload)))
        {
            var act = () => tooLong.StageVerifiedPayloadAsync(default, payload.Length - 1);
            (await act.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);
        }
    }

    [TestMethod]
    public async Task DispatchAsync_RangeSuffix_ValidatesSuffixAndMissingObjects()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("suffix-bucket", null);
        byte[] content = Encoding.UTF8.GetBytes("0123456789");
        await backend.PutObjectService!.PutObjectAsync("suffix-bucket", "present", new MemoryStream(content), content.Length, "text/plain");
        await backend.PutObjectService!.PutObjectAsync("suffix-bucket", "empty", Stream.Null, 0, "text/plain");
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());

        var validRequest = CreateRangeRequest("suffix-bucket", "present", 3);
        using (var response = await dispatcher.DispatchAsync(validRequest))
        {
            using var result = new MemoryStream();
            await response.BodyStream.CopyToAsync(result);
            response.StatusCode.Should().Be(206);
            Encoding.UTF8.GetString(result.ToArray()).Should().Be("789");
        }

        var zeroSuffix = CreateRangeRequest("suffix-bucket", "present", 0);
        var zeroAct = () => dispatcher.DispatchAsync(zeroSuffix);
        (await zeroAct.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRange);

        var missing = CreateRangeRequest("suffix-bucket", "missing", 3);
        var missingAct = () => dispatcher.DispatchAsync(missing);
        (await missingAct.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchKey);

        var empty = CreateRangeRequest("suffix-bucket", "empty", 3);
        var emptyAct = () => dispatcher.DispatchAsync(empty);
        (await emptyAct.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRange);
    }

    [TestMethod]
    public async Task DispatchAsync_EnforcesDeclaredAndStreamingBodyLimits()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("limits-bucket", null);
        var settings = TestSharpS3Settings.Unsigned();
        settings.OperationLimits = new OperationLimitsSettings
        {
            MaxRequestBodySize = 4,
            MaxXmlPayloadSize = 100
        };
        var dispatcher = new S3RequestDispatcher(backend, settings);

        var negativeLength = CreateBucketExistsRequest(
            "limits-bucket",
            headers: new Dictionary<string, string[]> { ["content-length"] = new[] { "-1" } });
        negativeLength.DecodedContentLength = null;
        var negativeAct = () => dispatcher.DispatchAsync(negativeLength);
        (await negativeAct.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);

        var declaredTooLarge = CreateBucketExistsRequest(
            "limits-bucket",
            headers: new Dictionary<string, string[]> { ["content-length"] = new[] { "5" } });
        declaredTooLarge.DecodedContentLength = null;
        var declaredAct = () => dispatcher.DispatchAsync(declaredTooLarge);
        (await declaredAct.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);

        var invalidDeclaredLength = CreateBucketExistsRequest(
            "limits-bucket",
            headers: new Dictionary<string, string[]> { ["content-length"] = new[] { "invalid" } });
        invalidDeclaredLength.DecodedContentLength = null;
        using (var response = await dispatcher.DispatchAsync(invalidDeclaredLength))
        {
            response.StatusCode.Should().Be(200);
        }

        var emptyDeclaredLength = CreateBucketExistsRequest(
            "limits-bucket",
            headers: new Dictionary<string, string[]> { ["content-length"] = Array.Empty<string>() });
        emptyDeclaredLength.DecodedContentLength = null;
        using (var response = await dispatcher.DispatchAsync(emptyDeclaredLength))
        {
            response.StatusCode.Should().Be(200);
        }

        var streamingBody = new S3Request(
            "PUT",
            "/limits-bucket/object",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            new MemoryStream(Encoding.UTF8.GetBytes("body larger than limit")));
        streamingBody.RequestType = S3RequestType.ObjectWriteLegalHold;
        streamingBody.Bucket = "limits-bucket";
        streamingBody.Key = "object";
        streamingBody.DecodedContentLength = null;

        var streamingAct = () => dispatcher.DispatchAsync(streamingBody);
        (await streamingAct.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);
    }

    [TestMethod]
    public async Task DispatchAsync_RequestLimitLeases_ReleaseAfterRateLimitFailure()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("rate-limit-bucket", null);
        await TestAuth.GrantAuthenticatedUsersAsync(backend, "rate-limit-bucket");
        var limits = new OperationLimitsSettings
        {
            MaxConcurrentRequests = 1,
            MaxConcurrentRequestsPerClient = 1,
            MaxRequestsPerClientPerMinute = 1
        };
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            OperationLimits = limits
        };
        var dispatcher = new S3RequestDispatcher(backend, settings);

        using (var response = await dispatcher.DispatchAsync(CreateBucketExistsRequest("rate-limit-bucket", "client-a")))
        {
            response.StatusCode.Should().Be(200);
        }

        var rateLimited = () => dispatcher.DispatchAsync(CreateBucketExistsRequest("rate-limit-bucket", "client-a"));
        (await rateLimited.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SlowDown);

        limits.MaxRequestsPerClientPerMinute = null;
        using var afterFailure = await dispatcher.DispatchAsync(CreateBucketExistsRequest("rate-limit-bucket", "client-a"));
        afterFailure.StatusCode.Should().Be(200);

        var zeroGlobalLimits = new SharpS3Settings
        {
            EnableSignatures = false,
            OperationLimits = new OperationLimitsSettings { MaxConcurrentRequests = 0 }
        };
        var zeroGlobalDispatcher = new S3RequestDispatcher(backend, zeroGlobalLimits);
        var globalAct = () => zeroGlobalDispatcher.DispatchAsync(CreateBucketExistsRequest("rate-limit-bucket"));
        (await globalAct.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SlowDown);

        var signedLimits = new SharpS3Settings
        {
            EnableSignatures = true,
            OperationLimits = new OperationLimitsSettings { MaxConcurrentRequests = 1 }
        };
        var signedDispatcher = new S3RequestDispatcher(backend, signedLimits);
        var signedRequest = CreateBucketExistsRequest("rate-limit-bucket", "signed-client");
        TestAuth.Authenticate(signedRequest);
        using var signedResponse = await signedDispatcher.DispatchAsync(signedRequest);
        signedResponse.StatusCode.Should().Be(200);

        var noLimitsSignedDispatcher = new S3RequestDispatcher(
            backend,
            new SharpS3Settings { EnableSignatures = true });
        var noLimitsSignedRequest = CreateBucketExistsRequest("rate-limit-bucket", "signed-client");
        TestAuth.Authenticate(noLimitsSignedRequest);
        using var noLimitsResponse = await noLimitsSignedDispatcher.DispatchAsync(noLimitsSignedRequest);
        noLimitsResponse.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task DispatchAsync_RateLimit_ExpiresOldSlotsAndRejectsZeroLimits()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("expired-rate-bucket", null);
        var limits = new OperationLimitsSettings
        {
            MaxRequestsPerClientPerMinute = 2
        };
        var dispatcher = new S3RequestDispatcher(
            backend,
            new SharpS3Settings { EnableSignatures = false, OperationLimits = limits });

        using (var response = await dispatcher.DispatchAsync(CreateBucketExistsRequest("expired-rate-bucket", "rate-client")))
        {
            response.StatusCode.Should().Be(200);
        }

        // Seed an expired slot without waiting a minute for the limiter window to pass.
        var limiterField = typeof(S3RequestDispatcher).GetField("_RequestLimiter", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object limiter = limiterField.GetValue(dispatcher)!;
        object states = limiter.GetType().GetField("_States", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(limiter)!;
        object?[] lookupArguments = { "anonymous", null };
        states.GetType().GetMethod("TryGetValue")!.Invoke(states, lookupArguments);
        object rateState = lookupArguments[1]!;
        var timestamps = (Queue<DateTime>)rateState.GetType().GetProperty("Timestamps")!.GetValue(rateState)!;
        timestamps.Clear();
        timestamps.Enqueue(DateTime.UtcNow.AddMinutes(-2));

        using var afterExpiry = await dispatcher.DispatchAsync(CreateBucketExistsRequest("expired-rate-bucket", "rate-client"));
        afterExpiry.StatusCode.Should().Be(200);

        limits.MaxRequestsPerClientPerMinute = 0;
        var zeroRateAct = () => dispatcher.DispatchAsync(CreateBucketExistsRequest("expired-rate-bucket", "rate-client"));
        (await zeroRateAct.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SlowDown);

        limits.MaxRequestsPerClientPerMinute = null;
        limits.MaxConcurrentRequestsPerClient = 0;
        var zeroClientAct = () => dispatcher.DispatchAsync(CreateBucketExistsRequest("expired-rate-bucket", "rate-client"));
        (await zeroClientAct.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SlowDown);
    }

    [TestMethod]
    public async Task ClientLimitState_IsBoundedAndDoesNotTrustUnsignedAccessKeys()
    {
        const string bucket = "bounded-client-state";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        await TestAuth.GrantAuthenticatedUsersAsync(backend, bucket);

        var unsignedDispatcher = new S3RequestDispatcher(
            backend,
            new SharpS3Settings
            {
                EnableSignatures = false,
                OperationLimits = new OperationLimitsSettings
                {
                    MaxRequestsPerClientPerMinute = 10,
                    MaxTrackedClients = 1
                }
            });

        using (var response = await unsignedDispatcher.DispatchAsync(CreateBucketExistsRequest(bucket, "spoofed-a")))
            response.StatusCode.Should().Be(200);
        using (var response = await unsignedDispatcher.DispatchAsync(CreateBucketExistsRequest(bucket, "spoofed-b")))
            response.StatusCode.Should().Be(200);

        var signedDispatcher = new S3RequestDispatcher(
            backend,
            new SharpS3Settings
            {
                EnableSignatures = true,
                OperationLimits = new OperationLimitsSettings
                {
                    MaxConcurrentRequestsPerClient = 1,
                    MaxTrackedClients = 1
                }
            });
        var firstClientRequest = CreateBucketExistsRequest(bucket, "authenticated-a");
        TestAuth.Authenticate(firstClientRequest);
        using (var response = await signedDispatcher.DispatchAsync(firstClientRequest))
            response.StatusCode.Should().Be(200);

        var secondClientRequest = CreateBucketExistsRequest(bucket, "authenticated-b");
        TestAuth.Authenticate(secondClientRequest);
        var atCapacity = () => signedDispatcher.DispatchAsync(secondClientRequest);
        (await atCapacity.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SlowDown);

        var limiterField = typeof(S3RequestDispatcher).GetField("_RequestLimiter", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object limiter = limiterField.GetValue(signedDispatcher)!;
        object states = limiter.GetType().GetField("_States", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(limiter)!;
        object?[] lookupArguments = { "authenticated-a", null };
        states.GetType().GetMethod("TryGetValue")!.Invoke(states, lookupArguments);
        object state = lookupArguments[1]!;
        state.GetType().GetProperty("LastUsedUtc")!.SetValue(state, DateTime.UtcNow.AddMinutes(-2));

        using var afterEviction = await signedDispatcher.DispatchAsync(secondClientRequest);
        afterEviction.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task DispatchAsync_ClientConcurrencyLimit_RejectsConcurrentRequest()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("client-limit-bucket", null);
        var firstEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int handlerCalls = 0;
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            OperationLimits = new OperationLimitsSettings { MaxConcurrentRequestsPerClient = 1 },
            PreRequestHandler = async _ =>
            {
                if (Interlocked.Increment(ref handlerCalls) == 1)
                {
                    firstEntered.SetResult(true);
                    await releaseFirst.Task;
                }

                return null;
            }
        };
        var dispatcher = new S3RequestDispatcher(backend, settings);
        Task<S3ServerResponse>? firstRequest = null;

        try
        {
            firstRequest = dispatcher.DispatchAsync(CreateBucketExistsRequest("client-limit-bucket", "same-client"));
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var concurrent = () => dispatcher.DispatchAsync(CreateBucketExistsRequest("client-limit-bucket", "same-client"));
            (await concurrent.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.SlowDown);
        }
        finally
        {
            releaseFirst.TrySetResult(true);
        }

        using var response = await firstRequest!;
        response.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task DispatchAsync_GlobalConcurrencyWait_CanBeCanceled()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("global-limit-bucket", null);
        var firstEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            OperationLimits = new OperationLimitsSettings { MaxConcurrentRequests = 1 },
            PreRequestHandler = async _ =>
            {
                firstEntered.SetResult(true);
                await releaseFirst.Task;
                return null;
            }
        };
        var dispatcher = new S3RequestDispatcher(backend, settings);
        Task<S3ServerResponse>? firstRequest = null;

        try
        {
            firstRequest = dispatcher.DispatchAsync(CreateBucketExistsRequest("global-limit-bucket"));
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            var concurrent = () => dispatcher.DispatchAsync(
                CreateBucketExistsRequest("global-limit-bucket"),
                cancellation.Token);
            await concurrent.Should().ThrowAsync<OperationCanceledException>();
        }
        finally
        {
            releaseFirst.TrySetResult(true);
        }

        using var response = await firstRequest!;
        response.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task DispatchAsync_PreRequestShortCircuit_RecordsTelemetry()
    {
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(activityListener);
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument);
        meterListener.Start();

        var backend = new InMemoryStorageBackend();
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            ValidateSignaturesBeforePreRequestHandler = false,
            PreRequestHandler = _ => Task.FromResult<S3ServerResponse?>(new S3ServerResponse { StatusCode = 418 })
        };
        using var telemetry = new S3ServerTelemetry(new S3ServerTelemetrySettings(), () => settings, () => true);
        RequestTelemetry.Current = telemetry.BeginRequest();

        try
        {
            var dispatcher = new S3RequestDispatcher(backend, settings);
            var request = CreateBucketExistsRequest("telemetry-bucket");
            request.Telemetry = RequestTelemetry.Current;
            using var response = await dispatcher.DispatchAsync(request);
            response.StatusCode.Should().Be(418);
            RequestTelemetry.Current!.Handler.Should().Be(S3ServerTelemetryNames.HandlerPreRequest);
        }
        finally
        {
            RequestTelemetry.Current = null;
        }
    }

    [TestMethod]
    public async Task DispatchAsync_PreRequestReturnsNullBeforeSignatureValidation_FallsThrough()
    {
        const string bucket = "pre-request-null-bucket";
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
        int preRequestCalls = 0;
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            ValidateSignaturesBeforePreRequestHandler = false,
            PreRequestHandler = _ =>
            {
                preRequestCalls++;
                return Task.FromResult<S3ServerResponse?>(null);
            }
        };
        var dispatcher = new S3RequestDispatcher(backend, settings);

        using var response = await dispatcher.DispatchAsync(CreateBucketExistsRequest(bucket));

        response.StatusCode.Should().Be(200);
        preRequestCalls.Should().Be(1);
    }

    [TestMethod]
    public async Task DispatchAsync_DeleteMultiple_RejectsMoreThanOneThousandObjects()
    {
        var deleteRequest = new DeleteMultiple
        {
            Objects = Enumerable.Range(0, 1001)
                .Select(index => new SharpS3.Models.Object { Key = $"key-{index}" })
                .ToList()
        };
        var request = new S3Request(
            "POST",
            "/bucket?delete",
            new Dictionary<string, string> { ["delete"] = "" },
            new Dictionary<string, string[]>(),
            new MemoryStream(Encoding.UTF8.GetBytes(SerializationHelper.SerializeXml(deleteRequest, true))))
        {
            RequestType = S3RequestType.ObjectDeleteMultiple,
            Bucket = "bucket"
        };
        var dispatcher = new S3RequestDispatcher(new InMemoryStorageBackend(), TestSharpS3Settings.Unsigned());

        var act = () => dispatcher.DispatchAsync(request);
        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.MalformedXML);
    }

    [TestMethod]
    public async Task DispatchAsync_FailedPut_DoesNotDeleteObjectForBackendWithoutRollback()
    {
        int cleanupCalls = 0;
        int metadataCalls = 0;
        string objectValue = "existing";
        var backend = new CallbackStorageBackend
        {
            GetObjectMetadata = (_, _, _, _) =>
            {
                metadataCalls++;
                throw new IOException("metadata unavailable");
            },
            PutObject = (_, _, _, _, _, _, _, _, _, _, _, _) =>
            {
                objectValue = "concurrent write";
                return Task.FromException<string>(new IOException("put failed"));
            },
            DeleteObject = (_, _, _, _) =>
            {
                cleanupCalls++;
                objectValue = "deleted";
                return Task.FromException(new IOException("cleanup failed"));
            }
        };
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var request = new S3Request(
            "PUT",
            "/cleanup-bucket/object",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            new MemoryStream(new byte[] { 1, 2, 3 }));

        var act = () => dispatcher.DispatchAsync(request);
        await act.Should().ThrowAsync<IOException>().WithMessage("put failed");
        cleanupCalls.Should().Be(0);
        metadataCalls.Should().Be(0);
        objectValue.Should().Be("concurrent write");
    }

    [TestMethod]
    public async Task DispatchAsync_VerifiedPayloadDoesNotRequireMd5BasedBackendETag()
    {
        int writes = 0;
        var backend = new CallbackStorageBackend
        {
            PutObject = (_, _, _, _, _, _, _, _, _, _, _, _) =>
            {
                writes++;
                return Task.FromResult("\"custom-etag\"");
            },
            UploadPart = (_, _, _, _, _, _, _) =>
            {
                writes++;
                return Task.FromResult("\"custom-etag\"");
            }
        };
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        byte[] body = Encoding.UTF8.GetBytes("verified payload");
        var headers = new Dictionary<string, string[]>
        {
            ["content-md5"] = new[] { Convert.ToBase64String(MD5.HashData(body)) },
            ["content-length"] = new[] { body.Length.ToString() }
        };
        foreach (var query in new[]
        {
            new Dictionary<string, string>(),
            new Dictionary<string, string> { ["uploadId"] = "upload", ["partNumber"] = "1" }
        })
        {
            using var response = await dispatcher.DispatchAsync(new S3Request(
                "PUT", "/bucket/object", query, headers, new MemoryStream(body)));
            response.StatusCode.Should().Be(200);
            response.Headers["ETag"].Should().Be("\"custom-etag\"");
        }
        writes.Should().Be(2);
    }

    [TestMethod]
    public async Task DispatchAsync_RejectsUnsupportedObjectLockHeadersAndBucketConfiguration()
    {
        var backend = new CallbackStorageBackend();
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        foreach (string header in new[]
        {
            "x-amz-object-lock-mode",
            "x-amz-object-lock-retain-until-date",
            "x-amz-object-lock-legal-hold",
            "x-amz-bucket-object-lock-enabled",
            "x-amz-bypass-governance-retention"
        })
        {
            var request = new S3Request(
                "PUT", "/bucket/object", new Dictionary<string, string>(),
                new Dictionary<string, string[]> { [header] = new[] { "value" } }, Stream.Null);
            (await new Func<Task>(() => dispatcher.DispatchAsync(request)).Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
        }

        foreach (string method in new[] { "GET", "PUT", "DELETE" })
        {
            var request = new S3Request(
                method, "/bucket", new Dictionary<string, string> { ["object-lock"] = "" },
                new Dictionary<string, string[]>(), Stream.Null);
            (await new Func<Task>(() => dispatcher.DispatchAsync(request)).Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
        }
    }

    [TestMethod]
    public async Task DispatchAsync_FailedPutAndVerifiedPart_DoNotInvokeUnscopedRollback()
    {
        int cleanupCalls = 0;
        var backend = new CallbackStorageBackend
        {
            GetObjectMetadata = (_, key, _, _) =>
                Task.FromResult<ObjectMetadata?>(key == "existing"
                    ? new ObjectMetadata("existing", DateTime.UtcNow, "\"etag\"", 1, new Owner("owner", "owner"))
                    : null),
            PutObject = (_, _, _, _, _, _, _, _, _, _, _, _) =>
                Task.FromException<string>(new IOException("put failed")),
            UploadPart = (_, _, _, _, _, _, _) =>
                Task.FromException<string>(new IOException("part failed")),
            DeleteObject = (_, _, _, _) => { cleanupCalls++; return Task.CompletedTask; },
            AbortMultipartUpload = (_, _, _, _) => { cleanupCalls++; return Task.CompletedTask; }
        };
        var settings = TestSharpS3Settings.Unsigned();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument);
        meterListener.Start();
        using var telemetry = new S3ServerTelemetry(new S3ServerTelemetrySettings(), () => settings, () => true);
        RequestTelemetry.Current = telemetry.BeginRequest();
        RequestTelemetry.Current.Should().NotBeNull();

        try
        {
            var dispatcher = new S3RequestDispatcher(backend, settings);
            byte[] body = { 1, 2, 3 };

            var newPut = new S3Request(
                "PUT", "/bucket/new", new Dictionary<string, string>(),
                new Dictionary<string, string[]>(), new MemoryStream(body));
            newPut.Telemetry = RequestTelemetry.Current;
            var newPutAction = async () => await dispatcher.DispatchAsync(newPut);
            await newPutAction.Should().ThrowAsync<IOException>().WithMessage("put failed");
            cleanupCalls.Should().Be(0);

            var existingPut = new S3Request(
                "PUT", "/bucket/existing", new Dictionary<string, string>(),
                new Dictionary<string, string[]>(), new MemoryStream(body));
            existingPut.Telemetry = telemetry.BeginRequest();
            var existingPutAction = async () => await dispatcher.DispatchAsync(existingPut);
            await existingPutAction.Should().ThrowAsync<IOException>().WithMessage("put failed");
            cleanupCalls.Should().Be(0);

            byte[] partBody = Encoding.UTF8.GetBytes("verified part");
            string contentMd5 = Convert.ToBase64String(MD5.HashData(partBody));
            var partRequest = new S3Request(
                "PUT",
                "/bucket/object",
                new Dictionary<string, string> { ["uploadId"] = "upload", ["partNumber"] = "1" },
                new Dictionary<string, string[]>
                {
                    ["content-md5"] = new[] { contentMd5 },
                    ["content-length"] = new[] { partBody.Length.ToString() }
                },
                new MemoryStream(partBody));
            partRequest.Telemetry = telemetry.BeginRequest();
            var partAction = async () => await dispatcher.DispatchAsync(partRequest);
            await partAction.Should().ThrowAsync<IOException>().WithMessage("part failed");
            cleanupCalls.Should().Be(0);

            RequestTelemetry.Current = null;
            var unobservedPartRequest = new S3Request(
                "PUT",
                "/bucket/object",
                new Dictionary<string, string> { ["uploadId"] = "upload", ["partNumber"] = "2" },
                new Dictionary<string, string[]>
                {
                    ["content-md5"] = new[] { contentMd5 },
                    ["content-length"] = new[] { partBody.Length.ToString() }
                },
                new MemoryStream(partBody));
            var unobservedPartAction = async () => await dispatcher.DispatchAsync(unobservedPartRequest);
            await unobservedPartAction.Should().ThrowAsync<IOException>().WithMessage("part failed");
            cleanupCalls.Should().Be(0);
        }
        finally
        {
            RequestTelemetry.Current = null;
        }
    }

    [TestMethod]
    public async Task DispatchAsync_FailedPartWithoutRollbackSkipsCleanupUnlessVerified()
    {
        int uploadCalls = 0;
        var backend = new CallbackStorageBackend
        {
            UploadPart = (_, _, _, _, _, _, _) =>
            {
                uploadCalls++;
                return Task.FromException<string>(new IOException("part failed"));
            }
        };
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());

        var unverifiedRequest = CreateUploadPartRequest("upload", new byte[] { 1, 2, 3 });
        var unverifiedAction = async () => await dispatcher.DispatchAsync(unverifiedRequest);
        await unverifiedAction.Should().ThrowAsync<IOException>();
        uploadCalls.Should().Be(1);

        byte[] body = Encoding.UTF8.GetBytes("verified part");
        var verifiedRequest = new S3Request(
            "PUT",
            "/bucket/object",
            new Dictionary<string, string> { ["uploadId"] = "upload", ["partNumber"] = "2" },
            new Dictionary<string, string[]>
            {
                ["content-md5"] = new[] { Convert.ToBase64String(MD5.HashData(body)) },
                ["content-length"] = new[] { body.Length.ToString() }
            },
            new MemoryStream(body));
        var verifiedAction = async () => await dispatcher.DispatchAsync(verifiedRequest);
        await verifiedAction.Should().ThrowAsync<IOException>();
        uploadCalls.Should().Be(2);
    }

    [TestMethod]
    public async Task DispatchAsync_FailedVerifiedPartDoesNotRunUnscopedRollback()
    {
        int cleanupCalls = 0;
        var backend = new CallbackStorageBackend
        {
            UploadPart = (_, _, _, _, _, _, _) => Task.FromException<string>(new IOException("part failed")),
            AbortMultipartUpload = (_, _, _, _) => { cleanupCalls++; return Task.CompletedTask; }
        };
        byte[] body = Encoding.UTF8.GetBytes("verified part");
        var request = CreateUploadPartRequest("upload", body);
        request.ContentMd5 = Convert.ToBase64String(MD5.HashData(body));

        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        Func<Task> upload = () => dispatcher.DispatchAsync(request);
        await upload.Should().ThrowAsync<IOException>().WithMessage("part failed");
        cleanupCalls.Should().Be(0);
    }

    [TestMethod]
    public async Task DispatchAsync_NullLimitsAndRestoreOutputPath()
    {
        var memoryBackend = new InMemoryStorageBackend();
        await memoryBackend.CreateBucketService!.CreateBucketAsync("limits-null-bucket", null);
        await TestAuth.GrantAuthenticatedUsersAsync(memoryBackend, "limits-null-bucket");
        var noLimitsSettings = new SharpS3Settings
        {
            EnableSignatures = true,
            OperationLimits = null!
        };
        var noLimitsDispatcher = new S3RequestDispatcher(memoryBackend, noLimitsSettings);
        var noLimitsRequest = CreateBucketExistsRequest("limits-null-bucket");
        TestAuth.Authenticate(noLimitsRequest);
        using var bucketResponse = await noLimitsDispatcher.DispatchAsync(noLimitsRequest);
        bucketResponse.StatusCode.Should().Be(200);

        var restoreBackend = new CallbackStorageBackend
        {
            RestoreObject = (_, _, _, _) => Task.FromResult(new RestoreObjectResult
            {
                AlreadyRestored = false,
                RestoreOutputPath = "s3://restore-output/result"
            })
        };
        var restoreRequest = new S3Request(
            "POST",
            "/restore-bucket/object",
            new Dictionary<string, string> { ["restore"] = "" },
            new Dictionary<string, string[]>(),
            new MemoryStream(Encoding.UTF8.GetBytes("<RestoreRequest />")))
        {
            RequestType = S3RequestType.ObjectRestore,
            Bucket = "restore-bucket",
            Key = "object"
        };
        using var restoreResponse = await new S3RequestDispatcher(
            restoreBackend,
            TestSharpS3Settings.Unsigned()).DispatchAsync(restoreRequest);
        restoreResponse.StatusCode.Should().Be(202);
        restoreResponse.Headers[Constants.HeaderRestoreOutputPath]
            .Should().Be("s3://restore-output/result");
    }

    [TestMethod]
    public async Task DispatchAsync_UploadPart_UsesTheSmallerConfiguredBodyLimit()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("part-limit-bucket", null);
        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("part-limit-bucket", "object");

        var tooSmallDispatcher = new S3RequestDispatcher(
            backend,
            new SharpS3Settings
            {
                EnableSignatures = false,
                OperationLimits = new OperationLimitsSettings
                {
                    MaxUploadPartSize = 10,
                    MaxRequestBodySize = 2
                }
            });
        var tooLargeRequest = CreateUploadPartRequest(upload.UploadId, new byte[] { 1, 2, 3 });
        var tooLargeAct = () => tooSmallDispatcher.DispatchAsync(tooLargeRequest);
        (await tooLargeAct.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);

        var largerRequestLimitDispatcher = new S3RequestDispatcher(
            backend,
            new SharpS3Settings
            {
                EnableSignatures = false,
                OperationLimits = new OperationLimitsSettings
                {
                    MaxUploadPartSize = 4,
                    MaxRequestBodySize = 10
                }
            });
        using var validResponse = await largerRequestLimitDispatcher.DispatchAsync(
            CreateUploadPartRequest(upload.UploadId, new byte[] { 4, 5, 6 }));
        validResponse.StatusCode.Should().Be(200);
    }

    private static S3Request CreatePayloadRequest(IReadOnlyDictionary<string, string[]> headers) =>
        new("PUT", "/bucket/key", new Dictionary<string, string>(), headers, Stream.Null);

    private static S3Request CreateUploadPartRequest(string uploadId, byte[] payload)
    {
        var request = new S3Request(
            "PUT",
            "/part-limit-bucket/object",
            new Dictionary<string, string> { ["uploadId"] = uploadId, ["partNumber"] = "1" },
            new Dictionary<string, string[]>(),
            new MemoryStream(payload))
        {
            RequestType = S3RequestType.ObjectUploadPart,
            Bucket = "part-limit-bucket",
            Key = "object",
            UploadId = uploadId,
            PartNumber = 1,
            DecodedContentLength = payload.Length
        };
        return request;
    }

    private static S3Request CreateRangeRequest(string bucket, string key, long suffixLength)
    {
        var request = new S3Request("GET", $"/{bucket}/{key}", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null)
        {
            RequestType = S3RequestType.ObjectReadRange,
            Bucket = bucket,
            Key = key,
            RangeSuffixLength = suffixLength
        };
        return request;
    }

    private static S3Request CreateBucketExistsRequest(
        string bucket,
        string? accessKey = null,
        IReadOnlyDictionary<string, string[]>? headers = null)
    {
        var request = new S3Request(
            "HEAD",
            $"/{bucket}",
            new Dictionary<string, string>(),
            headers ?? new Dictionary<string, string[]>(),
            Stream.Null)
        {
            RequestType = S3RequestType.BucketExists,
            Bucket = bucket,
            AccessKey = accessKey
        };
        return request;
    }

}
