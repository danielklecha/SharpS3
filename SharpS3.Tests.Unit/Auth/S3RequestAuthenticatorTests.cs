namespace SharpS3.Tests.Unit.Auth;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Streams;

[TestClass]
public class S3RequestAuthenticatorTests
{
    [TestMethod]
    public async Task ValidateSignatureAsync_NullArguments_ThrowsArgumentNullException()
    {
        var settings = new SharpS3Settings();
        var req = new S3Request("GET", "/bkt/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);

        Func<Task> act1 = async () => await S3RequestAuthenticator.ValidateSignatureAsync(null!, settings);
        await act1.Should().ThrowAsync<ArgumentNullException>();

        Func<Task> act2 = async () => await S3RequestAuthenticator.ValidateSignatureAsync(req, null!);
        await act2.Should().ThrowAsync<ArgumentNullException>();
    }

    [TestMethod]
    public void ValidateV4Signature_NullArguments_ThrowsArgumentNullException()
    {
        var settings = new SharpS3Settings();
        var req = new S3Request("GET", "/bkt/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);

        Action act1 = () => S3RequestAuthenticator.ValidateV4Signature(null!, "secret", settings);
        act1.Should().Throw<ArgumentNullException>();

        Action act2 = () => S3RequestAuthenticator.ValidateV4Signature(req, null!, settings);
        act2.Should().Throw<ArgumentNullException>();

        Action act3 = () => S3RequestAuthenticator.ValidateV4Signature(req, "secret", null!);
        act3.Should().Throw<ArgumentNullException>();
    }

    [TestMethod]
    public void BuildSignatureUrl_NullRequest_ThrowsArgumentNullException()
    {
        Action act = () => S3RequestAuthenticator.BuildSignatureUrl(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [TestMethod]
    public void BuildSignatureUrl_UsesFallbacksAndOmitsSignatureQuery()
    {
        var req = new S3Request(
            "GET",
            "bucket/key",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["flag"] = "",
                ["prefix"] = "two words",
                ["X-Amz-Signature"] = "not-in-canonical-url"
            },
            new Dictionary<string, string[]>(),
            Stream.Null)
        {
            Host = null,
            Hostname = null
        };

        S3RequestAuthenticator.BuildSignatureUrl(req)
            .Should().Be("http://localhost/bucket/key?flag=&prefix=two%20words");

        req.Hostname = "bucket.example.com";
        S3RequestAuthenticator.BuildSignatureUrl(req)
            .Should().StartWith("http://bucket.example.com/");
    }

    [TestMethod]
    public void TryParseSigV4Timestamp_AcceptsHttpDateAndRejectsInvalidDate()
    {
        S3RequestAuthenticator.TryParseSigV4Timestamp("Fri, 27 Nov 2026 13:00:00 GMT", out var parsed)
            .Should().BeTrue();
        parsed.Should().Be(new DateTime(2026, 11, 27, 13, 0, 0, DateTimeKind.Utc));
        S3RequestAuthenticator.TryParseSigV4Timestamp("not a timestamp", out _).Should().BeFalse();
    }

    [TestMethod]
    public void BuildSignatureUrl_TreatsNullQueryValueAsEmpty()
    {
        var request = new S3Request("GET", "/bucket/key",
            new Dictionary<string, string> { ["flag"] = null! },
            new Dictionary<string, string[]>(), Stream.Null);

        S3RequestAuthenticator.BuildSignatureUrl(request).Should().EndWith("?flag=");
    }

    [TestMethod]
    public async Task ValidateSignatureAsync_AnonymousAllowed_Succeeds()
    {
        var settings = new SharpS3Settings
        {
            IsAnonymousRequestAllowedAsync = r => Task.FromResult(true)
        };
        var req = new S3Request("GET", "/bkt/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);

        Func<Task> act = async () => await S3RequestAuthenticator.ValidateSignatureAsync(req, settings);
        await act.Should().NotThrowAsync();
    }

    [TestMethod]
    public async Task ValidateSignatureAsync_RecordsAnonymousAndUnsignedTelemetryOutcomes()
    {
        var settings = new SharpS3Settings
        {
            IsAnonymousRequestAllowedAsync = _ => Task.FromResult(true)
        };
        using var telemetry = new S3ServerTelemetry(new S3ServerTelemetrySettings(), () => settings, () => true);
        var requestTelemetry = new RequestTelemetry(telemetry, false);
        var anonymousRequest = new S3Request(
            "GET", "/bucket/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);

        await S3RequestAuthenticator.ValidateSignatureAsync(anonymousRequest, settings, requestTelemetry);
        requestTelemetry.SignatureOutcome.Should().Be(S3ServerTelemetryNames.OutcomeAnonymous);

        settings.IsAnonymousRequestAllowedAsync = _ => Task.FromResult(false);
        Func<Task> deniedAct = () => S3RequestAuthenticator.ValidateSignatureAsync(
            anonymousRequest, settings, requestTelemetry);
        (await deniedAct.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.AccessDenied);
        requestTelemetry.SignatureOutcome.Should().Be(S3ServerTelemetryNames.OutcomeUnsigned);
    }

    [TestMethod]
    public async Task ValidateSignatureAsync_RejectsUnsignedUnknownAndMissingCredentials()
    {
        var emptySettings = new SharpS3Settings();
        var unsignedRequest = new S3Request(
            "GET", "/bucket/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        Func<Task> unsignedAct = () => S3RequestAuthenticator.ValidateSignatureAsync(unsignedRequest, emptySettings);
        (await unsignedAct.Should().ThrowAsync<S3Exception>()).Which.Error!.Code.Should().Be(ErrorCode.AccessDenied);

        var unknownKeyRequest = new S3Request(
            "GET", "/bucket/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null)
        {
            Signature = "signature"
        };
        Func<Task> unknownKeyAct = () => S3RequestAuthenticator.ValidateSignatureAsync(unknownKeyRequest, emptySettings);
        (await unknownKeyAct.Should().ThrowAsync<S3Exception>()).Which.Error!.Code.Should().Be(ErrorCode.AccessDenied);

        var emptySecretSettings = new SharpS3Settings
        {
            GetSecretKeyAsync = _ => Task.FromResult<string?>(null)
        };
        var emptySecretRequest = new S3Request(
            "GET", "/bucket/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null)
        {
            AccessKey = "unknown",
            Signature = "signature"
        };
        Func<Task> emptySecretAct = () => S3RequestAuthenticator.ValidateSignatureAsync(emptySecretRequest, emptySecretSettings);
        (await emptySecretAct.Should().ThrowAsync<S3Exception>()).Which.Error!.Code.Should().Be(ErrorCode.InvalidAccessKeyId);

        var dynamicCredentials = new SharpS3Settings
        {
            GetSecretKeyAsync = accessKey => Task.FromResult(accessKey == "dynamic-key" ? "secret" : null)
        };
        var unsupportedVersionRequest = new S3Request(
            "GET", "/bucket/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null)
        {
            Authorization = "Custom dynamic-key",
            AccessKey = "dynamic-key",
            Signature = "signature",
            SignatureVersion = (S3SignatureVersion)99
        };
        Func<Task> unsupportedVersionAct = () => S3RequestAuthenticator.ValidateSignatureAsync(unsupportedVersionRequest, dynamicCredentials);
        (await unsupportedVersionAct.Should().ThrowAsync<S3Exception>()).Which.Error!.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);
    }

    [TestMethod]
    public async Task ValidateSignatureAsync_UnsupportedSignatureVersion_ThrowsAccessDenied()
    {
        var settings = new SharpS3Settings();
        settings.Credentials["my-key"] = "my-secret";

        var req = new S3Request("GET", "/bkt/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null)
        {
            Authorization = "CustomScheme my-key",
            AccessKey = "my-key",
            Signature = "dummy"
        };
        req.SignatureVersion = (S3SignatureVersion)99;

        Func<Task> act = async () => await S3RequestAuthenticator.ValidateSignatureAsync(req, settings);
        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error!.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);
    }

    [TestMethod]
    public async Task ValidateSignatureAsync_SignatureV2Request_ThrowsSignatureDoesNotMatch()
    {
        var settings = new SharpS3Settings();
        settings.Credentials["my-key"] = "my-secret";

        var req = new S3Request("GET", "/bkt/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null)
        {
            Authorization = "AWS my-key:sig",
            AccessKey = "my-key",
            Signature = "sig"
        };

        Func<Task> act = async () => await S3RequestAuthenticator.ValidateSignatureAsync(req, settings);
        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error!.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);
    }

    [TestMethod]
    public void ValidateV4Signature_PublicOverload_DelegatesCorrectly()
    {
        var settings = new SharpS3Settings();
        var req = new S3Request("GET", "/bkt/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null)
        {
            AccessKey = "test-key",
            Signature = "0000000000000000000000000000000000000000000000000000000000000000"
        };

        Action act = () => S3RequestAuthenticator.ValidateV4Signature(req, "test-secret", settings);
        act.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);

        // Success case
        string timestamp = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact);
        var nvc = new System.Collections.Specialized.NameValueCollection
        {
            { "host", "localhost" },
            { "x-amz-date", timestamp },
            { "x-amz-content-sha256", "UNSIGNED-PAYLOAD" }
        };
        using var clientSig = new AwsSignatureV4(timestamp, "GET", "http://localhost/bkt/key", "valid-key", "valid-secret", "us-east-1", "s3", nvc, precomputedPayloadHash: "UNSIGNED-PAYLOAD");
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["host"] = new[] { "localhost" },
            ["x-amz-date"] = new[] { timestamp },
            ["x-amz-content-sha256"] = new[] { "UNSIGNED-PAYLOAD" },
            ["authorization"] = new[] { clientSig.AuthorizationHeader }
        };
        var validReq = new S3Request("GET", "/bkt/key", new Dictionary<string, string>(), headers, Stream.Null, settings);
        Action actSuccess = () => S3RequestAuthenticator.ValidateV4Signature(validReq, "valid-secret", settings);
        actSuccess.Should().NotThrow();
    }

    [TestMethod]
    public void ValidateV4Signature_RejectsMalformedPresignTimestampAndExpiration()
    {
        var settings = new SharpS3Settings();
        string timestamp = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture);

        var missingPresignFields = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["X-Amz-Credential"] = "key/" + timestamp.Substring(0, 8) + "/us-east-1/s3/aws4_request"
            },
            new Dictionary<string, string[]>(),
            Stream.Null);
        Action missingPresignAct = () => S3RequestAuthenticator.ValidateV4Signature(missingPresignFields, "secret", settings);
        missingPresignAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);

        var missingDate = CreateDeclaredRequest("GET");
        missingDate.Date = null;
        Action missingDateAct = () => S3RequestAuthenticator.ValidateV4Signature(missingDate, "secret", settings);
        missingDateAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);

        var malformedDate = CreateDeclaredRequest("GET");
        malformedDate.Date = "not-a-date";
        Action malformedDateAct = () => S3RequestAuthenticator.ValidateV4Signature(malformedDate, "secret", settings);
        malformedDateAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);

        var invalidExpiration = new S3Request(
            "GET", "/bucket/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null)
        {
            Date = timestamp,
            Expires = "invalid"
        };
        Action invalidExpirationAct = () => S3RequestAuthenticator.ValidateV4Signature(invalidExpiration, "secret", settings);
        invalidExpirationAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AccessDenied);

        invalidExpiration.Expires = "604801";
        Action excessiveExpirationAct = () => S3RequestAuthenticator.ValidateV4Signature(invalidExpiration, "secret", settings);
        excessiveExpirationAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AccessDenied);

        invalidExpiration.Date = DateTime.UtcNow.AddMinutes(-2).ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture);
        invalidExpiration.Expires = "0";
        Action expiredAct = () => S3RequestAuthenticator.ValidateV4Signature(invalidExpiration, "secret", settings);
        expiredAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AccessDenied);

        invalidExpiration.Expires = "-1";
        Action negativeExpirationAct = () => S3RequestAuthenticator.ValidateV4Signature(invalidExpiration, "secret", settings);
        negativeExpirationAct.Should().Throw<S3Exception>()
            .Which.Error!.Message.Should().Contain("Invalid expiration");

        var isoTimestamp = CreateDeclaredRequest("GET");
        isoTimestamp.Date = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        Action isoTimestampAct = () => S3RequestAuthenticator.ValidateV4Signature(isoTimestamp, "secret", settings);
        isoTimestampAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);
    }

    [TestMethod]
    public void ValidateV4Signature_RejectsInvalidScopeHeadersAndUnsignedBodies()
    {
        var settings = new SharpS3Settings();

        var invalidScope = CreateDeclaredRequest("GET");
        invalidScope.CredentialScopeService = "ec2";
        Action scopeAct = () => S3RequestAuthenticator.ValidateV4Signature(invalidScope, "secret", settings);
        scopeAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);

        foreach (Action<S3Request> invalidateScope in new Action<S3Request>[]
        {
            request => request.CredentialScopeDate = null,
            request => request.Region = null,
            request => request.CredentialScopeTerminator = "invalid",
            request => request.CredentialScopeDate = "20000101"
        })
        {
            var request = CreateDeclaredRequest("GET");
            invalidateScope(request);
            Action act = () => S3RequestAuthenticator.ValidateV4Signature(request, "secret", settings);
            act.Should().Throw<S3Exception>()
                .Which.Error!.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);
        }

        var invalidAlgorithm = CreateDeclaredRequest("GET");
        invalidAlgorithm.SigningAlgorithm = "AWS4-HMAC-SHA1";
        Action algorithmAct = () => S3RequestAuthenticator.ValidateV4Signature(invalidAlgorithm, "secret", settings);
        algorithmAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);

        var unsignedHost = CreateDeclaredRequest("GET");
        unsignedHost.SignedHeaders.Clear();
        Action hostAct = () => S3RequestAuthenticator.ValidateV4Signature(unsignedHost, "secret", settings);
        hostAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);

        var bodyWithoutHash = CreateDeclaredRequest("PUT");
        Action missingHashAct = () => S3RequestAuthenticator.ValidateV4Signature(bodyWithoutHash, "secret", settings);
        missingHashAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);

        var unsignedBody = CreateDeclaredRequest("PUT");
        unsignedBody.ContentSha256 = "UNSIGNED-PAYLOAD";
        Action unsignedBodyAct = () => S3RequestAuthenticator.ValidateV4Signature(unsignedBody, "secret", settings);
        unsignedBodyAct.Should().Throw<S3Exception>()
            .Which.Error!.Message.Should().Contain("Authenticated body-bearing requests");

        var unsignedPresignedBody = new S3Request(
            "PUT",
            "/bucket/key",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
                ["X-Amz-Credential"] = "key/" + DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "/us-east-1/s3/aws4_request",
                ["X-Amz-Date"] = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture),
                ["X-Amz-Expires"] = "60",
                ["X-Amz-SignedHeaders"] = "host"
            },
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["host"] = new[] { "localhost" }
            },
            Stream.Null);
        unsignedPresignedBody.ContentSha256 = "UNSIGNED-PAYLOAD";
        settings.AllowUnsignedPresignedPayloads = false;
        Action unsignedPresignedAct = () => S3RequestAuthenticator.ValidateV4Signature(unsignedPresignedBody, "secret", settings);
        unsignedPresignedAct.Should().Throw<S3Exception>()
            .Which.Error!.Message.Should().Contain("Presigned body-bearing requests");

        unsignedPresignedBody.ContentSha256 = "STREAMING-UNSIGNED-PAYLOAD-TRAILER";
        Action streamingPresignedAct = () => S3RequestAuthenticator.ValidateV4Signature(unsignedPresignedBody, "secret", settings);
        streamingPresignedAct.Should().Throw<S3Exception>()
            .Which.Error!.Message.Should().Contain("Presigned body-bearing requests");

        var allowUnsignedSettings = new SharpS3Settings { AllowUnsignedPayloads = true };
        Action allowedPresignedAct = () => S3RequestAuthenticator.ValidateV4Signature(
            unsignedPresignedBody, "secret", allowUnsignedSettings);
        allowedPresignedAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);
    }

    [TestMethod]
    public void ValidateV4Signature_ExercisesHostAndPresignedRequirementAlternatives()
    {
        var settings = new SharpS3Settings();

        var missingHost = CreateDeclaredRequest("GET");
        missingHost.Host = null;
        Action missingHostAct = () => S3RequestAuthenticator.ValidateV4Signature(missingHost, "secret", settings);
        missingHostAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);

        var nullSignedHeaders = CreateDeclaredRequest("GET");
        nullSignedHeaders.SignedHeaders = null!;
        Action nullSignedHeadersAct = () => S3RequestAuthenticator.ValidateV4Signature(nullSignedHeaders, "secret", settings);
        nullSignedHeadersAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);

        var unspecifiedAlgorithm = CreateDeclaredRequest("GET");
        unspecifiedAlgorithm.SigningAlgorithm = null;
        Action unspecifiedAlgorithmAct = () => S3RequestAuthenticator.ValidateV4Signature(unspecifiedAlgorithm, "secret", settings);
        unspecifiedAlgorithmAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);

        string date = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture);
        S3Request PresignedRequest(string algorithm, bool includeExpires)
        {
            var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["X-Amz-Algorithm"] = algorithm,
                ["X-Amz-Credential"] = $"key/{date.Substring(0, 8)}/us-east-1/s3/aws4_request",
                ["X-Amz-Date"] = date,
                ["X-Amz-SignedHeaders"] = "host"
            };
            if (includeExpires)
                query["X-Amz-Expires"] = "60";
            return new S3Request(
                "GET",
                "/bucket/key",
                query,
                new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["host"] = new[] { "localhost" }
                },
                Stream.Null);
        }

        Action missingExpiresAct = () => S3RequestAuthenticator.ValidateV4Signature(
            PresignedRequest("AWS4-HMAC-SHA256", includeExpires: false), "secret", settings);
        missingExpiresAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);

        Action wrongAlgorithmAct = () => S3RequestAuthenticator.ValidateV4Signature(
            PresignedRequest("AWS4-HMAC-SHA1", includeExpires: true), "secret", settings);
        wrongAlgorithmAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);
    }

    [TestMethod]
    public void ValidateV4Signature_EnforcesBodyRulesAcrossMethodsAndPayloadPolicy()
    {
        var settings = new SharpS3Settings();
        foreach (string method in new[] { "POST", "PATCH" })
        {
            var missingHash = CreateDeclaredRequest(method);
            Action act = () => S3RequestAuthenticator.ValidateV4Signature(missingHash, "secret", settings);
            act.Should().Throw<S3Exception>()
                .Which.Error!.Message.Should().Contain("require x-amz-content-sha256");
        }

        var unsignedStreamingBody = CreateDeclaredRequest("PUT");
        unsignedStreamingBody.ContentSha256 = "STREAMING-UNSIGNED-PAYLOAD-TRAILER";
        Action unsignedStreamingAct = () => S3RequestAuthenticator.ValidateV4Signature(unsignedStreamingBody, "secret", settings);
        unsignedStreamingAct.Should().Throw<S3Exception>()
            .Which.Error!.Message.Should().Contain("must sign or cryptographically hash");

        var permissiveSettings = new SharpS3Settings { AllowUnsignedPayloads = true };
        var allowedUnsignedBody = CreateDeclaredRequest("PUT");
        allowedUnsignedBody.ContentSha256 = "UNSIGNED-PAYLOAD";
        Action allowedUnsignedAct = () => S3RequestAuthenticator.ValidateV4Signature(allowedUnsignedBody, "secret", permissiveSettings);
        allowedUnsignedAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);
    }

    [TestMethod]
    public void ValidateV4Signature_RecordsTelemetryForValidationFailures()
    {
        var settings = new SharpS3Settings();
        using var telemetry = new S3ServerTelemetry(new S3ServerTelemetrySettings(), () => settings, () => true);
        var requestTelemetry = new RequestTelemetry(telemetry, false);

        void AssertFailure(S3Request request, ErrorCode expectedCode)
        {
            Action act = () => S3RequestAuthenticator.ValidateV4Signature(request, "secret", settings, requestTelemetry);
            act.Should().Throw<S3Exception>()
                .Which.Error!.Code.Should().Be(expectedCode);
        }

        var malformedPresign = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["X-Amz-Credential"] = "key/20261126/us-east-1/s3/aws4_request"
            },
            new Dictionary<string, string[]>(),
            Stream.Null);
        AssertFailure(malformedPresign, ErrorCode.AuthorizationHeaderMalformed);

        var missingTimestamp = CreateDeclaredRequest("GET");
        missingTimestamp.Date = null;
        AssertFailure(missingTimestamp, ErrorCode.AuthorizationHeaderMalformed);

        var invalidTimestamp = CreateDeclaredRequest("GET");
        invalidTimestamp.Date = "invalid";
        AssertFailure(invalidTimestamp, ErrorCode.AuthorizationHeaderMalformed);

        var invalidExpiration = new S3Request(
            "GET", "/bucket/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null)
        {
            Date = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture),
            Expires = "invalid"
        };
        AssertFailure(invalidExpiration, ErrorCode.AccessDenied);

        var expiredRequest = new S3Request(
            "GET", "/bucket/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null)
        {
            Date = DateTime.UtcNow.AddMinutes(-1).ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture),
            Expires = "0"
        };
        AssertFailure(expiredRequest, ErrorCode.AccessDenied);

        var skewedRequest = CreateDeclaredRequest("GET");
        DateTime oldTimestamp = DateTime.UtcNow.AddDays(-2);
        skewedRequest.Date = oldTimestamp.ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture);
        skewedRequest.CredentialScopeDate = oldTimestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        Action skewAct = () => S3RequestAuthenticator.ValidateV4Signature(skewedRequest, "secret", settings, requestTelemetry);
        skewAct.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.RequestTimeTooSkewed);

        var invalidScope = CreateDeclaredRequest("GET");
        invalidScope.CredentialScopeTerminator = "invalid";
        AssertFailure(invalidScope, ErrorCode.AuthorizationHeaderMalformed);

        var invalidAlgorithm = CreateDeclaredRequest("GET");
        invalidAlgorithm.SigningAlgorithm = "AWS4-HMAC-SHA1";
        AssertFailure(invalidAlgorithm, ErrorCode.AuthorizationHeaderMalformed);

        var missingHost = CreateDeclaredRequest("GET");
        missingHost.SignedHeaders.Clear();
        AssertFailure(missingHost, ErrorCode.AuthorizationHeaderMalformed);

        var missingBodyHash = CreateDeclaredRequest("PUT");
        AssertFailure(missingBodyHash, ErrorCode.SignatureDoesNotMatch);

        var unsignedBody = CreateDeclaredRequest("PUT");
        unsignedBody.ContentSha256 = "UNSIGNED-PAYLOAD";
        AssertFailure(unsignedBody, ErrorCode.SignatureDoesNotMatch);

        string timestamp = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture);
        var unsignedPresignedBody = new S3Request(
            "PUT",
            "/bucket/key",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
                ["X-Amz-Credential"] = $"key/{timestamp.Substring(0, 8)}/us-east-1/s3/aws4_request",
                ["X-Amz-Date"] = timestamp,
                ["X-Amz-Expires"] = "60",
                ["X-Amz-SignedHeaders"] = "host"
            },
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["host"] = new[] { "localhost" }
            },
            Stream.Null)
        {
            ContentSha256 = "STREAMING-UNSIGNED-PAYLOAD-TRAILER"
        };
        AssertFailure(unsignedPresignedBody, ErrorCode.SignatureDoesNotMatch);

        AssertFailure(CreateDeclaredRequest("GET"), ErrorCode.SignatureDoesNotMatch);
    }

    [TestMethod]
    public void ValidateV4Signature_RecognizesStreamingAndUnsignedPayloadHashMarkers()
    {
        var settings = new SharpS3Settings();
        foreach (string payloadHash in new[]
        {
            "STREAMING-AWS4-HMAC-SHA256-PAYLOAD",
            "STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER",
            "STREAMING-UNSIGNED-PAYLOAD-TRAILER",
            "UNSIGNED-PAYLOAD",
            new string('a', 64)
        })
        {
            var request = new S3Request(
                "GET",
                "/bucket/key",
                new Dictionary<string, string>(),
                new Dictionary<string, string[]>(),
                Stream.Null)
            {
                AccessKey = "key",
                Signature = "not-a-valid-signature",
                ContentSha256 = payloadHash
            };
            Action act = () => S3RequestAuthenticator.ValidateV4Signature(request, "secret", settings);
            act.Should().Throw<S3Exception>()
                .Which.Error!.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);
        }
    }

    [TestMethod]
    public void ValidateV4Signature_AttachesSignerToAuthenticatedChunkedBody()
    {
        const string secret = "secret";
        const string accessKey = "key";
        var settings = new SharpS3Settings();
        using var telemetry = new S3ServerTelemetry(new S3ServerTelemetrySettings(), () => settings, () => true);
        var requestTelemetry = new RequestTelemetry(telemetry, false);
        var streamingModes = new[]
        {
            ("STREAMING-AWS4-HMAC-SHA256-PAYLOAD", AwsPayloadHashMode.StreamingSigned, true),
            ("STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER", AwsPayloadHashMode.StreamingSignedTrailer, true),
            ("STREAMING-AWS4-HMAC-SHA256-PAYLOAD", AwsPayloadHashMode.StreamingSigned, false)
        };

        foreach (var (payloadHash, payloadMode, declaredCredential) in streamingModes)
        {
            string timestamp = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture);
            var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-date"] = new[] { timestamp },
                ["x-amz-content-sha256"] = new[] { payloadHash }
            };
            var signedHeaders = new List<string> { "host", "x-amz-content-sha256", "x-amz-date" };
            using var signature = new AwsSignatureV4(
                timestamp,
                "PUT",
                "http://localhost/bucket/key",
                accessKey,
                secret,
                "us-east-1",
                "s3",
                headers,
                signedHeaders,
                payloadHashMode: payloadMode,
                requireHostHeader: true);

            var request = new S3Request(
                "PUT",
                "/bucket/key",
                new Dictionary<string, string>(),
                headers,
                new AwsChunkedDecodingStream(Stream.Null))
            {
                Authorization = declaredCredential ? signature.AuthorizationHeader : null,
                AccessKey = accessKey,
                Signature = signature.Signature,
                Date = timestamp,
                CredentialScopeDate = declaredCredential ? timestamp.Substring(0, 8) : null,
                Region = declaredCredential ? "us-east-1" : null,
                CredentialScopeService = declaredCredential ? "s3" : null,
                CredentialScopeTerminator = declaredCredential ? "aws4_request" : null,
                SigningAlgorithm = "AWS4-HMAC-SHA256",
                SignedHeaders = signedHeaders,
                ContentSha256 = payloadHash,
                Chunked = true
            };

            S3RequestAuthenticator.ValidateV4Signature(request, secret, settings, requestTelemetry);

            ((AwsChunkedDecodingStream)request.BodyStream).Signer.Should().NotBeNull();
        }
    }

    private static S3Request CreateDeclaredRequest(string method)
    {
        string timestamp = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture);
        return new S3Request(
            method,
            "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["host"] = new[] { "localhost" }
            },
            Stream.Null)
        {
            Authorization = "AWS4-HMAC-SHA256",
            AccessKey = "key",
            Signature = new string('0', 64),
            Date = timestamp,
            CredentialScopeDate = timestamp.Substring(0, 8),
            Region = "us-east-1",
            CredentialScopeService = "s3",
            CredentialScopeTerminator = "aws4_request",
            SigningAlgorithm = "AWS4-HMAC-SHA256",
            SignedHeaders = new List<string> { "host" }
        };
    }
}
