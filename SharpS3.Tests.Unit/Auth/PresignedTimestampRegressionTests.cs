namespace SharpS3.Tests.Unit.Auth;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;

[TestClass]
public sealed class PresignedTimestampRegressionTests
{
    [TestMethod]
    public void PresignedRequest_RejectsTimestampBeyondFutureClockSkew()
    {
        S3Request request = CreatePresignedRequest(DateTime.MaxValue);
        Action validate = () => S3RequestAuthenticator.ValidateV4Signature(request, "secret", new SharpS3Settings());

        validate.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.RequestTimeTooSkewed);
    }

    [TestMethod]
    public void PresignedRequest_AllowsTimestampWithinFutureClockSkew()
    {
        S3Request request = CreatePresignedRequest(DateTime.UtcNow.AddMinutes(2));
        Action validate = () => S3RequestAuthenticator.ValidateV4Signature(request, "secret", new SharpS3Settings());

        // The all-zero signature is deliberately invalid. Reaching signature comparison proves
        // that the small future clock difference was accepted.
        validate.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);
    }

    private static S3Request CreatePresignedRequest(DateTime timestamp)
    {
        string compactTimestamp = timestamp.ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture);
        string scopeDate = timestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>
            {
                ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
                ["X-Amz-Credential"] = $"key/{scopeDate}/us-east-1/s3/aws4_request",
                ["X-Amz-Date"] = compactTimestamp,
                ["X-Amz-Expires"] = "300",
                ["X-Amz-SignedHeaders"] = "host",
                ["X-Amz-Signature"] = new string('0', 64)
            },
            new Dictionary<string, string[]> { ["host"] = new[] { "localhost" } },
            Stream.Null);
    }
}
