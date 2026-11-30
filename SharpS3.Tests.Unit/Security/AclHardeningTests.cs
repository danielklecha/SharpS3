namespace SharpS3.Tests.Unit.Security;

using System;
using System.Collections.Generic;
using System.IO;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;

[TestClass]
public sealed class AclHardeningTests
{
    [TestMethod]
    [DataRow("aws-exec-read")]
    [DataRow("log-delivery-write")]
    public void UnsupportedCannedAcls_AreRejectedExplicitly(string cannedAcl)
    {
        var request = new S3Request(
            "PUT", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { cannedAcl } }, Stream.Null);

        Action build = () => S3AclPolicyBuilder.FromHeaders(
            request, new Owner("owner", "owner"), "owner", forBucket: false);
        build.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public void UnsupportedLogDeliveryGrant_IsRejectedExplicitly()
    {
        var request = new S3Request(
            "PUT", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-grant-write"] = new[] { $"uri=\"{S3AclAuthorizer.LogDeliveryUri}\"" }
            },
            Stream.Null);

        Action build = () => S3AclPolicyBuilder.FromHeaders(
            request, new Owner("owner", "owner"), "owner", forBucket: false);
        build.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.NotImplemented);
    }
}
