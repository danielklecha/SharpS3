using SharpS3.Serialization;
using SharpS3.Dispatch;
using SharpS3.Storage;
namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Streams;

public partial class SharpS3ServerTests
{
    private const string TestAccessKey = "AKIAIOSFODNN7EXAMPLE";
    private const string TestSecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";

    [TestMethod]
    public async Task SharpS3Server_ReceiveRequestAsync_WithActiveActivityListener_ExercisesAllTelemetryStages()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == S3ServerTelemetryNames.DefaultSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);

        var settings = new SharpS3Settings
        {
            EnableSignatures = true,
            Credentials = { { TestAccessKey, TestSecretKey } }
        };
        var server = new SharpS3Server(settings);

        // 1. Valid request exercises rt?.StartStage(StageParse) and rt?.Describe(request)
        string timestamp = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact);
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["host"] = new[] { "localhost" },
            ["x-amz-date"] = new[] { timestamp },
            ["x-amz-content-sha256"] = new[] { "UNSIGNED-PAYLOAD" }
        };

        var sigCalc = new AwsSignatureV4(
            timestamp,
            "GET",
            "http://localhost/mybucket/mykey",
            TestAccessKey,
            TestSecretKey,
            "us-east-1",
            "s3",
            headers,
            new[] { "host", "x-amz-content-sha256", "x-amz-date" },
            null,
            AwsPayloadHashMode.Unsigned);

        headers["authorization"] = new[] { sigCalc.AuthorizationHeader };

        var req = await server.ReceiveRequestAsync("GET", "/mybucket/mykey", headers: headers);
        req.Should().NotBeNull();

        // 2. Request validation error exercises rt?.MarkException(...) with non-null rt
        var invalidHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["x-amz-copy-source"] = new[] { "/src/k" },
            ["x-amz-copy-source-range"] = new[] { "bytes=100-50" } // invalid range (start > end)
        };
        var actInvalid = async () => await server.ReceiveRequestAsync("PUT", "/dest/k", headers: invalidHeaders);
        await actInvalid.Should().ThrowAsync<S3Exception>();

        // 3. Signature validation failure exercises rt?.StartStage(StageSignatureValidation) with non-null rt
        headers["authorization"] = new[] { sigCalc.AuthorizationHeader.Replace(sigCalc.Signature, "badbadbadbadbadbadbadbadbadbadbadbadbadbadbadbadbadbadbadbadbadb") };
        var actBadSig = async () => await server.ReceiveRequestAsync("GET", "/mybucket/mykey", headers: headers);
        (await actBadSig.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);
    }

    [TestMethod]
    public async Task SharpS3Server_ValidateSignatureAsync_NonNullTelemetry_CoversAllOutcomes()
    {
        var settings = new SharpS3Settings
        {
            EnableSignatures = true,
            Credentials = { { TestAccessKey, TestSecretKey } }
        };

        using var telemetry = new S3ServerTelemetry(new S3ServerTelemetrySettings(), () => settings, () => true);
        var rt = new RequestTelemetry(telemetry, false);

        // 1. Missing access key -> rt?.MarkSignatureOutcome(OutcomeUnknownKey)
        var reqNoKey = new S3Request("GET", "/b/k", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null, settings)
        {
            Signature = "somedummysig",
            AccessKey = null
        };
        var actNoKey = async () => await SharpS3Server.ValidateSignatureAsync(reqNoKey, settings, rt, default);
        (await actNoKey.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
        rt.SignatureOutcome.Should().Be(S3ServerTelemetryNames.OutcomeUnknownKey);

        // 2. Unknown secret key -> rt?.MarkSignatureOutcome(OutcomeUnknownKey)
        var reqUnknownKey = new S3Request("GET", "/b/k", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null, settings)
        {
            Signature = "somedummysig",
            AccessKey = "nonexistent_key"
        };
        var actUnknownKey = async () => await SharpS3Server.ValidateSignatureAsync(reqUnknownKey, settings, rt, default);
        (await actUnknownKey.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
        rt.SignatureOutcome.Should().Be(S3ServerTelemetryNames.OutcomeUnknownKey);

        // 3. SigV2 disabled -> rt?.MarkSignatureOutcome(OutcomeUnsupported)
        var reqV2Disabled = new S3Request("GET", "/b/k", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null, settings)
        {
            SignatureVersion = S3SignatureVersion.Version2,
            AccessKey = TestAccessKey,
            Signature = "somedummysig"
        };
        settings.EnableSignatureV2 = false;
        var actV2Disabled = async () => await SharpS3Server.ValidateSignatureAsync(reqV2Disabled, settings, rt, default);
        (await actV2Disabled.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);
        rt.SignatureOutcome.Should().Be(S3ServerTelemetryNames.OutcomeUnsupported);

        // 4. SigV4 Mismatch -> rt?.MarkSignatureOutcome(OutcomeMismatch)
        string timestamp = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact);
        var headersMismatch = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["host"] = new[] { "localhost" },
            ["x-amz-date"] = new[] { timestamp }
        };
        var reqV4Mismatch = new S3Request("GET", "/b/k", new Dictionary<string, string>(), headersMismatch, Stream.Null, settings)
        {
            SignatureVersion = S3SignatureVersion.Version4,
            AccessKey = TestAccessKey,
            Date = timestamp,
            Signature = "badbadbadbadbadbadbadbadbadbadbadbadbadbadbadbadbadbadbadbadbadb"
        };
        var actV4Mismatch = async () => await SharpS3Server.ValidateSignatureAsync(reqV4Mismatch, settings, rt, default);
        (await actV4Mismatch.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);
        rt.SignatureOutcome.Should().Be(S3ServerTelemetryNames.OutcomeMismatch);

        // 5. SigV4 Success -> rt?.MarkSignatureOutcome(OutcomeSuccess)
        var headersMatch = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["host"] = new[] { "localhost" },
            ["x-amz-date"] = new[] { timestamp },
            ["x-amz-content-sha256"] = new[] { "UNSIGNED-PAYLOAD" }
        };
        var sigV4Calc = new AwsSignatureV4(
            timestamp,
            "GET",
            "http://localhost/b/k",
            TestAccessKey,
            TestSecretKey,
            "us-east-1",
            "s3",
            headersMatch,
            new[] { "host", "x-amz-content-sha256", "x-amz-date" },
            null,
            AwsPayloadHashMode.Unsigned);
        headersMatch["authorization"] = new[] { sigV4Calc.AuthorizationHeader };

        var reqV4Match = new S3Request("GET", "/b/k", new Dictionary<string, string>(), headersMatch, Stream.Null, settings);
        await SharpS3Server.ValidateSignatureAsync(reqV4Match, settings, rt, default);
        rt.SignatureOutcome.Should().Be(S3ServerTelemetryNames.OutcomeSuccess);

        // 6. SigV2 Success & Mismatch -> rt?.MarkSignatureOutcome(OutcomeSuccess / OutcomeMismatch)
        settings.EnableSignatureV2 = true;
        var headersV2Valid = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["date"] = new[] { "Sun, 06 Nov 1994 08:49:37 GMT" }
        };
        string correctSig = AwsSignatureV2.CalculateHeaderSignature(
            "GET",
            "/b/k",
            "b",
            S3RequestStyle.PathStyle,
            headersV2Valid,
            new Dictionary<string, string>(),
            TestSecretKey);

        headersV2Valid["authorization"] = new[] { $"AWS {TestAccessKey}:{correctSig}" };
        var reqV2Success = new S3Request("GET", "/b/k", new Dictionary<string, string>(), headersV2Valid, Stream.Null, settings);
        await SharpS3Server.ValidateSignatureAsync(reqV2Success, settings, rt, default);
        rt.SignatureOutcome.Should().Be(S3ServerTelemetryNames.OutcomeSuccess);

        headersV2Valid["authorization"] = new[] { $"AWS {TestAccessKey}:invalidsig" };
        var reqV2Mismatch = new S3Request("GET", "/b/k", new Dictionary<string, string>(), headersV2Valid, Stream.Null, settings);
        var actV2Mismatch = async () => await SharpS3Server.ValidateSignatureAsync(reqV2Mismatch, settings, rt, default);
        await actV2Mismatch.Should().ThrowAsync<S3Exception>();
        rt.SignatureOutcome.Should().Be(S3ServerTelemetryNames.OutcomeMismatch);
    }

    [TestMethod]
    public async Task SharpS3Server_ValidateV4Signature_Fallbacks_And_PathNormalization()
    {
        var settings = new SharpS3Settings
        {
            EnableSignatures = true,
            Credentials = { { TestAccessKey, TestSecretKey } }
        };

        // 1. request.Date == null -> exercises DateTime.UtcNow fallback (line 286)
        // 2. request.Region == null -> exercises ?? "us-east-1" fallback (line 289)
        // 3. request.Host == null && request.Hostname == null -> exercises ?? "localhost" fallback (line 339)
        // 4. path without leading slash -> exercises if (!path.StartsWith("/")) path = "/" + path (line 341)
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var reqFallbacks = new S3Request("GET", "b/k", new Dictionary<string, string>(), headers, Stream.Null, settings)
        {
            SignatureVersion = S3SignatureVersion.Version4,
            AccessKey = TestAccessKey,
            Date = null,
            Region = null,
            Host = null,
            Hostname = null,
            Signature = "mismatched-sig"
        };

        var actFallback = async () => await SharpS3Server.ValidateSignatureAsync(reqFallbacks, settings, null, default);
        (await actFallback.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);

        // 5. Short timestamp (< 8 chars) and Region == null on Chunked stream (lines 312, 313)
        string shortTimestamp = "2026"; // Length is 4 < 8 -> exercises `: timestamp` on line 312
        var chunkHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["host"] = new[] { "localhost" },
            ["x-amz-date"] = new[] { shortTimestamp },
            ["x-amz-content-sha256"] = new[] { "STREAMING-AWS4-HMAC-SHA256-PAYLOAD" }
        };

        var sigChunk = new AwsSignatureV4(
            shortTimestamp,
            "PUT",
            "http://localhost/b/k",
            TestAccessKey,
            TestSecretKey,
            "us-east-1",
            "s3",
            chunkHeaders,
            new[] { "host", "x-amz-content-sha256", "x-amz-date" },
            null,
            AwsPayloadHashMode.StreamingSigned);

        chunkHeaders["authorization"] = new[] { sigChunk.AuthorizationHeader };
        using var bodyStream = new MemoryStream(Encoding.UTF8.GetBytes("0\r\n\r\n"));
        var reqChunked = new S3Request("PUT", "/b/k", new Dictionary<string, string>(), chunkHeaders, bodyStream, settings)
        {
            Date = shortTimestamp,
            Region = null // Exercises ?? "us-east-1" on line 313
        };

        await SharpS3Server.ValidateSignatureAsync(reqChunked, settings, null, default);
        reqChunked.BodyStream.Should().BeOfType<AwsChunkedDecodingStream>();
        ((AwsChunkedDecodingStream)reqChunked.BodyStream).Signer.Should().NotBeNull();
    }


    #region Relocated-CoverageCompletion-Server-Tests

    [TestMethod]
    public async Task SharpS3Server_And_Dispatcher_EdgeCases()
    {
        var settings = new SharpS3Settings
        {
            EnableSignatures = true,
            Credentials = { { "TESTKEY", "TESTSECRET" } }
        };
        var server = new SharpS3Server(settings);
        server.Settings.Should().BeSameAs(settings);

        // ReceiveRequestAsync with null method -> throws ArgumentNullException, caught by telemetry parse stage
        var actNullMethod = () => server.ReceiveRequestAsync(null!, "/bucket/key");
        await actNullMethod.Should().ThrowAsync<ArgumentNullException>();

        // ReceiveRequestAsync with EnableSignatures and invalid signature -> fails in signature validation stage
        var invalidSigHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "Authorization", new[] { "AWS4-HMAC-SHA256 Credential=TESTKEY/20261117/us-east-1/s3/aws4_request, SignedHeaders=host, Signature=bad" } },
            { "Host", new[] { "localhost" } },
            { "x-amz-date", new[] { DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact) } }
        };
        var actInvalidSig = () => server.ReceiveRequestAsync("GET", "/bucket/key", headers: invalidSigHeaders);
        await actInvalidSig.Should().ThrowAsync<S3Exception>().Where(e => e.Error != null && e.Error.Code == ErrorCode.SignatureDoesNotMatch);

        // SharpS3Server.ValidateSignatureAsync with S3SignatureVersion.None when EnableSignatures is true -> AccessDenied
        var noSigReq = new S3Request("GET", "/bucket/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null, settings);
        var actNoSig = () => SharpS3Server.ValidateSignatureAsync(noSigReq, settings, null, CancellationToken.None);
        await actNoSig.Should().ThrowAsync<S3Exception>().Where(e => e.Error != null && e.Error.Code == ErrorCode.AccessDenied);

        // S3RequestDispatcher properties
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketAsync("bucket", null);
        await backend.PutObjectAsync("bucket", "key", new MemoryStream(new byte[] { 1 }), 1, "text/plain");
        var dispatcher = new S3RequestDispatcher(backend, settings);
        dispatcher.Backend.Should().BeSameAs(backend);
        dispatcher.Settings.Should().BeSameAs(settings);

        // DispatchAsync with EnableSignatures = true and signature not yet validated (failure path)
        var reqForDispatch = new S3Request("GET", "/bucket/key", new Dictionary<string, string>(), invalidSigHeaders, Stream.Null, settings);
        reqForDispatch.IsSignatureValidated = false;
        using var serverTelemetry = new S3ServerTelemetry(new S3ServerTelemetrySettings(), () => settings, () => true);
        var rtSigFail = serverTelemetry.BeginRequest();
        RequestTelemetry.Current = rtSigFail;
        try
        {
            var actDispatchSigFail = () => dispatcher.DispatchAsync(reqForDispatch);
            await actDispatchSigFail.Should().ThrowAsync<S3Exception>().Where(e => e.Error != null && e.Error.Code == ErrorCode.SignatureDoesNotMatch);
        }
        finally
        {
            RequestTelemetry.Current = null;
        }

        // DispatchAsync with EnableSignatures = true and valid signature (success path -> IsSignatureValidated = true)
        string validDate = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact);
        var validHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "Host", new[] { "localhost" } },
            { "x-amz-date", new[] { validDate } },
            { "x-amz-content-sha256", new[] { "UNSIGNED-PAYLOAD" } }
        };
        var validSigV4 = new AwsSignatureV4(
            validDate,
            "GET",
            "http://localhost/bucket/key",
            "TESTKEY",
            "TESTSECRET",
            "us-east-1",
            "s3",
            validHeaders,
            new[] { "host", "x-amz-content-sha256", "x-amz-date" },
            null,
            AwsPayloadHashMode.Unsigned);
        validHeaders["Authorization"] = new[] { $"AWS4-HMAC-SHA256 Credential=TESTKEY/{validSigV4.DateStamp}/us-east-1/s3/aws4_request, SignedHeaders=host;x-amz-content-sha256;x-amz-date, Signature={validSigV4.Signature}" };

        var validReq = new S3Request("GET", "/bucket/key", new Dictionary<string, string>(), validHeaders, Stream.Null, settings);
        validReq.IsSignatureValidated = false;
        var validResp = await dispatcher.DispatchAsync(validReq);
        validResp.StatusCode.Should().Be(200);
        validReq.IsSignatureValidated.Should().BeTrue();

        // DispatchAsync with ValidateSignaturesBeforePreRequestHandler = true and PreRequestHandler returning response
        var settingsPreHook = new SharpS3Settings
        {
            ValidateSignaturesBeforePreRequestHandler = true,
            EnableSignatures = false,
            PreRequestHandler = req => Task.FromResult<S3ServerResponse?>(new S3ServerResponse { StatusCode = 418 })
        };
        var dispPreHook = new S3RequestDispatcher(backend, settingsPreHook);
        var reqPre = new S3Request("GET", "/bucket/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null, settingsPreHook);
        var preResp = await dispPreHook.DispatchAsync(reqPre);
        preResp.StatusCode.Should().Be(418);

        // PreRequestHandler returning null (falls through)
        settingsPreHook.PreRequestHandler = req => Task.FromResult<S3ServerResponse?>(null);
        var preNullResp = await dispPreHook.DispatchAsync(reqPre);
        preNullResp.Should().NotBeNull();

        // DispatchAsync with AuthenticatedRequestHandler returning response
        var settingsAuthHook = new SharpS3Settings
        {
            EnableSignatures = false,
            AuthenticatedRequestHandler = req => Task.FromResult<S3ServerResponse?>(new S3ServerResponse { StatusCode = 402 })
        };
        var dispAuthHook = new S3RequestDispatcher(backend, settingsAuthHook);
        var reqAuth = new S3Request("GET", "/bucket/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null, settingsAuthHook);
        var authResp = await dispAuthHook.DispatchAsync(reqAuth);
        authResp.StatusCode.Should().Be(402);

        // AuthenticatedRequestHandler returning null (falls through)
        settingsAuthHook.AuthenticatedRequestHandler = req => Task.FromResult<S3ServerResponse?>(null);
        var authNullResp = await dispAuthHook.DispatchAsync(reqAuth);
        authNullResp.Should().NotBeNull();

        // BuildSignatureUrl with query parameters via ReceiveRequestAsync
        var qHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "Authorization", new[] { "AWS4-HMAC-SHA256 Credential=TESTKEY/20261117/us-east-1/s3/aws4_request, SignedHeaders=host, Signature=bad" } },
            { "Host", new[] { "localhost" } },
            { "x-amz-date", new[] { DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact) } }
        };
        var qParams = new Dictionary<string, string> { { "a", "1" }, { "b", "" }, { "c", "foo bar" } };
        var actQSig = () => server.ReceiveRequestAsync("GET", "/bucket/key", queryParameters: qParams, headers: qHeaders);
        await actQSig.Should().ThrowAsync<S3Exception>();

        // RestoreObject with RestoreOutputPath returned
        var mockBackend = new CallbackStorageBackend
        {
            RestoreObject = (b, k, r, ct) => Task.FromResult(new RestoreObjectResult { AlreadyRestored = true, RestoreOutputPath = "restored/path" })
        };
        var dispRestore = new S3RequestDispatcher(mockBackend, new SharpS3Settings());
        var restoreXml = SerializationHelper.SerializeXml(new RestoreRequest { Days = 1 });
        var reqRestore = new S3Request("POST", "/b/k?restore", new Dictionary<string, string> { { "restore", "" } }, new Dictionary<string, string[]>(), new MemoryStream(Encoding.UTF8.GetBytes(restoreXml)));
        reqRestore.Bucket = "b";
        reqRestore.Key = "k";
        reqRestore.RequestType = S3RequestType.ObjectRestore;
        var respRestore = await dispRestore.DispatchAsync(reqRestore);
        respRestore.Headers.Should().ContainKey(Constants.HeaderRestoreOutputPath);
    }

    #endregion
}
