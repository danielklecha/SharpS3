namespace SharpS3.Tests.Unit;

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
public class AwsSignatureV2Tests
{
    [TestMethod]
    public void HeaderAuthentication_SigV2_IsRejected()
    {
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["authorization"] = new[] { "AWS AKIAIOSFODNN7EXAMPLE:signature" }
        };

        Action act = () => _ = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>(),
            headers,
            Stream.Null);

        act.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);
    }

    [TestMethod]
    public async Task QueryAuthentication_LegacySigV2_IsRejected()
    {
        var settings = new SharpS3Settings();
        settings.Credentials["legacy-key"] = "legacy-secret";
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["AWSAccessKeyId"] = "legacy-key",
            ["Expires"] = "2000000000",
            ["Signature"] = "legacy-signature"
        };
        var request = new S3Request("GET", "/bucket/key", query, new Dictionary<string, string[]>(), Stream.Null);

        Func<Task> act = async () => await S3RequestAuthenticator.ValidateSignatureAsync(request, settings);

        request.SignatureVersion.Should().Be(S3SignatureVersion.Unknown);
        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);
    }
}
