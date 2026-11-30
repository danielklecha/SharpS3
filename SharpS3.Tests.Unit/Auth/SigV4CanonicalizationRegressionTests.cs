namespace SharpS3.Tests.Unit;

using System.Collections.Generic;
using System.IO;
using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Auth;
using SharpS3.Protocol;

[TestClass]
public sealed class SigV4CanonicalizationRegressionTests
{
    [TestMethod]
    public void BuildSignatureUrl_EncodesParameterNamesAndPreservesCaseDistinctKeys()
    {
        var request = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["a&b"] = "x=y",
                ["Param"] = "one",
                ["param"] = "two"
            },
            new Dictionary<string, string[]>(),
            Stream.Null);

        S3RequestAuthenticator.BuildSignatureUrl(request)
            .Should().Be("http://localhost/bucket/key?a%26b=x%3Dy&Param=one&param=two");
    }

    [TestMethod]
    public void CanonicalQueryString_EncodesLiteralPlusAndReservedParameterNames()
    {
        AwsSignatureV4.BuildCanonicalQueryString(
                "http://localhost/path?a%26b=x%3Dy&prefix=a%2Bb")
            .Should().Be("a%26b=x%3Dy&prefix=a%2Bb");
    }
}
