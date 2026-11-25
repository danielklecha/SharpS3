namespace SharpS3.Tests.Unit.Auth;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;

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
    public void ValidateV2Signature_NullArguments_ThrowsArgumentNullException()
    {
        var req = new S3Request("GET", "/bkt/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);

        Action act1 = () => S3RequestAuthenticator.ValidateV2Signature(null!, "secret");
        act1.Should().Throw<ArgumentNullException>();

        Action act2 = () => S3RequestAuthenticator.ValidateV2Signature(req, null!);
        act2.Should().Throw<ArgumentNullException>();
    }

    [TestMethod]
    public void BuildSignatureUrl_NullRequest_ThrowsArgumentNullException()
    {
        Action act = () => S3RequestAuthenticator.BuildSignatureUrl(null!);
        act.Should().Throw<ArgumentNullException>();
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
        ex.Which.Error!.Code.Should().Be(ErrorCode.AccessDenied);
    }

    [TestMethod]
    public async Task ValidateSignatureAsync_SignatureV2Disabled_ThrowsSignatureDoesNotMatch()
    {
        var settings = new SharpS3Settings
        {
            EnableSignatureV2 = false
        };
        settings.Credentials["my-key"] = "my-secret";

        var req = new S3Request("GET", "/bkt/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null)
        {
            Authorization = "AWS my-key:sig",
            AccessKey = "my-key",
            Signature = "sig",
            SignatureVersion = S3SignatureVersion.Version2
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
    public void ValidateV2Signature_PublicOverload_DelegatesCorrectly()
    {
        var req = new S3Request("GET", "/bkt/key", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null)
        {
            AccessKey = "test-key",
            Signature = "sig",
            SignatureVersion = S3SignatureVersion.Version2
        };

        Action act = () => S3RequestAuthenticator.ValidateV2Signature(req, "test-secret");
        act.Should().Throw<S3Exception>();

        // Success case
        string amzDate = "Tue, 27 Mar 2007 19:36:42 +0000";
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "x-amz-date", new[] { amzDate } }
        };
        var query = new Dictionary<string, string>();
        string sig = AwsSignatureV2.CalculateHeaderSignature("GET", "/bkt/key", "bkt", S3RequestStyle.PathStyle, headers, query, "valid-secret");
        headers["authorization"] = new[] { $"AWS valid-key:{sig}" };
        var validReq = new S3Request("GET", "/bkt/key", query, headers, Stream.Null);
        Action actSuccess = () => S3RequestAuthenticator.ValidateV2Signature(validReq, "valid-secret");
        actSuccess.Should().NotThrow();
    }
}
