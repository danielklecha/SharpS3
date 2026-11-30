namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Auth;
using SharpS3.Models;

[TestClass]
public partial class AwsSignatureV4Tests
{
    private const string AccessKey = "AKIAIOSFODNN7EXAMPLE";
    private const string SecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";

    private const string ValidTimestamp = "20261119T145226Z";
    private const string ValidMethod = "GET";
    private const string ValidUrl = "http://s3.amazonaws.com/testbucket/testkey";
    private const string ValidAccessKey = "AKIAIOSFODNN7EXAMPLE";
    private const string ValidSecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";

    private class NonSeekableStream : MemoryStream
    {
        public NonSeekableStream(byte[] buffer) : base(buffer) { }
        public override bool CanSeek => false;
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }

    private class NullValuesNameValueCollection : NameValueCollection
    {
        public NullValuesNameValueCollection()
        {
            Add("dummy", "value");
        }

        public override string[]? GetValues(string? name) => null;
    }

    #region Constructor Parameter Validation (Lines 125-132)

    [TestMethod]
    public void Constructor_NullTimestamp_ThrowsArgumentNullException()
    {
        Action act = () => new AwsSignatureV4(
            null,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            new Dictionary<string, string>());

        act.Should().Throw<ArgumentNullException>().WithParameterName("timestamp");
    }

    [TestMethod]
    public void Constructor_TimestampLengthLessThan8_UsesFullTimestampAsDateStamp()
    {
        using var sig = new AwsSignatureV4(
            "short",
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            new Dictionary<string, string>());

        sig.DateStamp.Should().Be("short");
        sig.Scope.Should().Be("short/us-east-1/s3/aws4_request");
    }

    [TestMethod]
    public void Constructor_TimestampLengthGreaterOrEqualTo8_TruncatesDateStampTo8Chars()
    {
        using var sig = new AwsSignatureV4(
            "20261119T145226Z",
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            new Dictionary<string, string>());

        sig.DateStamp.Should().Be("20261119");
        sig.Scope.Should().Be("20261119/us-east-1/s3/aws4_request");
    }

    [TestMethod]
    public void Constructor_NullHttpMethod_ThrowsArgumentNullException()
    {
        Action act = () => new AwsSignatureV4(
            ValidTimestamp,
            null,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            new Dictionary<string, string>());

        act.Should().Throw<ArgumentNullException>().WithParameterName("httpMethod");
    }

    [TestMethod]
    public void Constructor_NullFullUrl_ThrowsArgumentNullException()
    {
        Action act = () => new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            null,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            new Dictionary<string, string>());

        act.Should().Throw<ArgumentNullException>().WithParameterName("fullUrl");
    }

    [TestMethod]
    public void Constructor_NullAccessKey_ThrowsArgumentNullException()
    {
        Action act = () => new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            null,
            ValidSecretKey,
            "us-east-1",
            "s3",
            new Dictionary<string, string>());

        act.Should().Throw<ArgumentNullException>().WithParameterName("accessKey");
    }

    [TestMethod]
    public void Constructor_NullSecretKey_ThrowsArgumentNullException()
    {
        Action act = () => new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            null,
            "us-east-1",
            "s3",
            new Dictionary<string, string>());

        act.Should().Throw<ArgumentNullException>().WithParameterName("secretKey");
    }

    [TestMethod]
    public void Constructor_NullRegionAndService_DefaultsToUsEast1AndS3()
    {
        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            null,
            null,
            new Dictionary<string, string>());

        sig.Region.Should().Be("us-east-1");
        sig.Service.Should().Be("s3");
        sig.Scope.Should().Be("20261119/us-east-1/s3/aws4_request");
    }

    [TestMethod]
    public void Constructor_CustomRegionAndService_UsesSpecifiedValues()
    {
        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "eu-central-1",
            "dynamodb",
            new Dictionary<string, string>());

        sig.Region.Should().Be("eu-central-1");
        sig.Service.Should().Be("dynamodb");
        sig.Scope.Should().Be("20261119/eu-central-1/dynamodb/aws4_request");
    }

    #endregion

    #region BuildCanonicalUri (Line 188)

    [TestMethod]
    public void BuildCanonicalUri_HostOnlyWithoutTrailingSlash_ReturnsSingleSlash()
    {
        // Covers line 188 where path is empty after extracting from scheme
        AwsSignatureV4.BuildCanonicalUri("http://example.com").Should().Be("/");
        AwsSignatureV4.BuildCanonicalUri("https://s3.amazonaws.com").Should().Be("/");
    }

    [TestMethod]
    public void BuildCanonicalUri_HostWithQueryOnly_ReturnsSingleSlash()
    {
        // Covers line 188 when url has scheme and query but empty path
        AwsSignatureV4.BuildCanonicalUri("http://example.com?foo=bar").Should().Be("/");
    }

    [TestMethod]
    public void BuildCanonicalUri_QueryOnlyWithoutSchemeOrPath_ReturnsSingleSlash()
    {
        // Covers line 188 when url is "?foo=bar" and path before '?' is empty
        AwsSignatureV4.BuildCanonicalUri("?foo=bar").Should().Be("/");
        AwsSignatureV4.BuildCanonicalUri("?").Should().Be("/");
    }

    [TestMethod]
    public void BuildCanonicalUri_NullOrEmptyUrl_ReturnsSingleSlash()
    {
        AwsSignatureV4.BuildCanonicalUri("").Should().Be("/");
        AwsSignatureV4.BuildCanonicalUri(null!).Should().Be("/");
    }

    [TestMethod]
    public void BuildCanonicalUri_RelativePathWithoutLeadingSlash_PrependsSlash()
    {
        AwsSignatureV4.BuildCanonicalUri("mybucket/mykey").Should().Be("/mybucket/mykey");
    }

    [TestMethod]
    public void BuildCanonicalUri_WithPathAndQuery_StripsQueryAndPreservesPath()
    {
        AwsSignatureV4.BuildCanonicalUri("http://example.com/mybucket/mykey?versionId=123").Should().Be("/mybucket/mykey");
        AwsSignatureV4.BuildCanonicalUri("/mybucket/mykey?foo=bar").Should().Be("/mybucket/mykey");
    }

    [TestMethod]
    public void BuildCanonicalUri_EscapesSpecialCharactersExceptSlash()
    {
        AwsSignatureV4.BuildCanonicalUri("http://example.com/my bucket/special@key").Should().Be("/my%20bucket/special%40key");
    }

    #endregion

    #region BuildCanonicalQueryString (Lines 203, 211, 239)

    [TestMethod]
    public void BuildCanonicalQueryString_UrlEndingWithQuestionMark_ReturnsEmptyString()
    {
        // Covers line 203 where query string after '?' is empty
        AwsSignatureV4.BuildCanonicalQueryString("http://example.com/path?").Should().Be(string.Empty);
        AwsSignatureV4.BuildCanonicalQueryString("/path?").Should().Be(string.Empty);
        AwsSignatureV4.BuildCanonicalQueryString("?").Should().Be(string.Empty);
    }

    [TestMethod]
    public void BuildCanonicalQueryString_UrlWithoutQueryString_ReturnsEmptyString()
    {
        AwsSignatureV4.BuildCanonicalQueryString("http://example.com/path").Should().Be(string.Empty);
        AwsSignatureV4.BuildCanonicalQueryString("/path").Should().Be(string.Empty);
        AwsSignatureV4.BuildCanonicalQueryString("").Should().Be(string.Empty);
        AwsSignatureV4.BuildCanonicalQueryString(null!).Should().Be(string.Empty);
    }

    [TestMethod]
    public void BuildCanonicalQueryString_ConsecutiveOrTrailingAmpersands_SkipsEmptyParts()
    {
        // Covers line 211 (continue when part is empty)
        AwsSignatureV4.BuildCanonicalQueryString("http://example.com/test?&&a=1&&b=2&")
            .Should().Be("a=1&b=2");

        AwsSignatureV4.BuildCanonicalQueryString("http://example.com/test?&")
            .Should().Be(string.Empty);
    }

    [TestMethod]
    public void BuildCanonicalQueryString_DuplicateKeys_SortsByValue()
    {
        // Covers line 239 (cmp == 0 branch comparing values for identical keys)
        AwsSignatureV4.BuildCanonicalQueryString("http://example.com/test?tag=zebra&tag=apple")
            .Should().Be("tag=apple&tag=zebra");

        AwsSignatureV4.BuildCanonicalQueryString("http://example.com/test?b=2&a=2&a=1&b=1")
            .Should().Be("a=1&a=2&b=1&b=2");
    }

    [TestMethod]
    public void BuildCanonicalQueryString_ValuelessParameters_AppendsEqualsSign()
    {
        AwsSignatureV4.BuildCanonicalQueryString("http://example.com/test?acl&lifecycle")
            .Should().Be("acl=&lifecycle=");
    }

    [TestMethod]
    public void BuildCanonicalQueryString_TreatsPlusAsLiteralAndReencodes()
    {
        AwsSignatureV4.BuildCanonicalQueryString("http://example.com/test?prefix=foo+bar&title=hello%20world")
            .Should().Be("prefix=foo%2Bbar&title=hello%20world");
    }

    #endregion

    #region BuildCanonicalHeaders (Lines 294, 314)

    [TestMethod]
    public void BuildCanonicalHeaders_HeadersWithNullOrEmptyKey_SkipsHeader()
    {
        // Covers line 294 (continue when string.IsNullOrEmpty(h.Key))
        var headers = new List<KeyValuePair<string, string>>
        {
            new(string.Empty, "empty-key-value"),
            new(null!, "null-key-value"),
            new("x-custom-header", "valid-value")
        };

        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            headers);

        sig.CanonicalHeaders.Should().Be("x-custom-header:valid-value\n");
        sig.SignedHeaders.Should().Be("x-custom-header");
    }

    [TestMethod]
    public void BuildCanonicalHeaders_HeaderWithNullValue_HandlesAsEmptyString()
    {
        // Covers line 314 (h.Value ?? string.Empty when h.Value is null)
        var headers = new List<KeyValuePair<string, string>>
        {
            new("x-null-header", null!)
        };

        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            headers);

        sig.CanonicalHeaders.Should().Be("x-null-header:\n");
        sig.SignedHeaders.Should().Be("x-null-header");
    }

    [TestMethod]
    public void BuildCanonicalHeaders_HeaderWithMultipleSpaces_NormalizesToSingleSpace()
    {
        var headers = new List<KeyValuePair<string, string>>
        {
            new("x-spaces", "  value    with   multiple     spaces  ")
        };

        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            headers);

        sig.CanonicalHeaders.Should().Be("x-spaces:value with multiple spaces\n");
    }

    [TestMethod]
    public void BuildCanonicalHeaders_DuplicateHeaderKeys_CombinesWithComma()
    {
        var headers = new List<KeyValuePair<string, string>>
        {
            new("x-dup", "first"),
            new("x-dup", "second")
        };

        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            headers);

        sig.CanonicalHeaders.Should().Be("x-dup:first,second\n");
        sig.SignedHeaders.Should().Be("x-dup");
    }

    [TestMethod]
    public void BuildCanonicalHeaders_SignedHeadersFilter_OnlyIncludesSpecifiedHeaders()
    {
        var headers = new List<KeyValuePair<string, string>>
        {
            new("host", "example.com"),
            new("x-amz-date", ValidTimestamp),
            new("x-ignored", "not-signed")
        };

        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            headers,
            signedHeaders: new[] { "host", "x-amz-date" });

        sig.CanonicalHeaders.Should().Contain("host:example.com\n");
        sig.CanonicalHeaders.Should().Contain($"x-amz-date:{ValidTimestamp}\n");
        sig.CanonicalHeaders.Should().NotContain("x-ignored");
        sig.SignedHeaders.Should().Be("host;x-amz-date");
    }

    [TestMethod]
    public void BuildCanonicalHeaders_NullHeaders_HandlesGracefully()
    {
        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            headers: (IEnumerable<KeyValuePair<string, string>>?)null);

        sig.CanonicalHeaders.Should().Be(string.Empty);
        sig.SignedHeaders.Should().Be(string.Empty);
    }

    #endregion

    #region ComputePayloadHash (Line 368)

    [TestMethod]
    public void ComputePayloadHash_SeekableStream_RestoresPosition()
    {
        byte[] data = Encoding.UTF8.GetBytes("test seekable stream content");
        using var ms = new MemoryStream(data)
        {
            Position = 5
        };

        string hash = AwsSignatureV4.ComputePayloadHash(ms, AwsPayloadHashMode.Signed);
        hash.Should().NotBeNullOrEmpty();
        ms.Position.Should().Be(5);
    }

    [TestMethod]
    public void ComputePayloadHash_NonSeekableStream_ComputesHashWithoutRestoringPosition()
    {
        // Covers line 368 where stream.CanSeek is false
        byte[] data = Encoding.UTF8.GetBytes("test non-seekable stream content");
        using var stream = new NonSeekableStream(data);

        string hash = AwsSignatureV4.ComputePayloadHash(stream, AwsPayloadHashMode.Signed);
        hash.Should().NotBeNullOrEmpty();
    }

    #endregion

    #region FlattenHeaders (Lines 381, 385)

    [TestMethod]
    public void FlattenHeaders_NullHeadersCollection_YieldsEmpty()
    {
        // Covers line 381 (yield break when headers == null)
        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            headers: (IEnumerable<KeyValuePair<string, string[]>>?)null);

        sig.CanonicalHeaders.Should().Be(string.Empty);
        sig.SignedHeaders.Should().Be(string.Empty);
    }

    [TestMethod]
    public void FlattenHeaders_HeaderWithNullValueArray_SkipsHeader()
    {
        // Covers line 385 (continue when kvp.Value == null)
        var headers = new List<KeyValuePair<string, string[]>>
        {
            new("x-null-array", null!),
            new("x-valid", new[] { "val1", "val2" })
        };

        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            headers: headers);

        sig.CanonicalHeaders.Should().Be("x-valid:val1,val2\n");
        sig.SignedHeaders.Should().Be("x-valid");
    }

    #endregion

    #region ConvertHeaders (Lines 396, 400)

    [TestMethod]
    public void ConvertHeaders_NullNameValueCollection_YieldsEmpty()
    {
        // Covers line 395 (yield break when nvc == null)
        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            headers: (NameValueCollection?)null);

        sig.CanonicalHeaders.Should().Be(string.Empty);
        sig.SignedHeaders.Should().Be(string.Empty);
    }

    [TestMethod]
    public void ConvertHeaders_NameValueCollectionWithNullKey_SkipsNullKey()
    {
        // Covers line 396 and line 398 (continue when key == null)
        var nvc = new NameValueCollection
        {
            { null, "val-with-null-key" },
            { "x-custom", "valid-custom-value" }
        };

        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            headers: nvc);

        sig.CanonicalHeaders.Should().Be("x-custom:valid-custom-value\n");
        sig.SignedHeaders.Should().Be("x-custom");
    }

    [TestMethod]
    public void ConvertHeaders_NameValueCollectionWithNullValues_SkipsGracefully()
    {
        // Covers line 400 (when GetValues returns null)
        var nvc = new NullValuesNameValueCollection();

        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            headers: nvc);

        sig.CanonicalHeaders.Should().Be(string.Empty);
        sig.SignedHeaders.Should().Be(string.Empty);
    }

    [TestMethod]
    public void ConvertHeaders_NameValueCollectionWithMultipleValuesPerKey_FlattensCorrectly()
    {
        var nvc = new NameValueCollection
        {
            { "x-multi", "v1" },
            { "x-multi", "v2" }
        };

        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            headers: nvc);

        sig.CanonicalHeaders.Should().Be("x-multi:v1,v2\n");
        sig.SignedHeaders.Should().Be("x-multi");
    }

    #endregion

    #region Static Helpers and General Functionality

    [TestMethod]
    public void UriEncode_NullOrEmpty_ReturnsEmptyString()
    {
        AwsSignatureV4.UriEncode("").Should().Be(string.Empty);
        AwsSignatureV4.UriEncode(null!).Should().Be(string.Empty);
    }

    [TestMethod]
    public void UriEncode_UnreservedCharacters_Preserved()
    {
        string unreserved = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_.~";
        AwsSignatureV4.UriEncode(unreserved).Should().Be(unreserved);
    }

    [TestMethod]
    public void UriEncode_SlashEncoding_ControlledByFlag()
    {
        AwsSignatureV4.UriEncode("a/b", encodeSlash: true).Should().Be("a%2Fb");
        AwsSignatureV4.UriEncode("a/b", encodeSlash: false).Should().Be("a/b");
    }

    [TestMethod]
    public void DeriveSigningKey_ProducesValidHmacKey()
    {
        byte[] key = AwsSignatureV4.DeriveSigningKey(ValidSecretKey, "20261119", "us-east-1", "s3");
        key.Should().NotBeNull();
        key.Length.Should().Be(32);
    }

    [TestMethod]
    public void AuthorizationHeader_ConstructedProperly()
    {
        using var sig = new AwsSignatureV4(
            ValidTimestamp,
            "GET",
            "http://s3.amazonaws.com/testbucket/testkey",
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            new Dictionary<string, string>
            {
                { "host", "s3.amazonaws.com" },
                { "x-amz-date", ValidTimestamp }
            },
            new[] { "host", "x-amz-date" });

        sig.AuthorizationHeader.Should().StartWith("AWS4-HMAC-SHA256 Credential=");
        sig.AuthorizationHeader.Should().Contain("SignedHeaders=host;x-amz-date");
        sig.AuthorizationHeader.Should().Contain($"Signature={sig.Signature}");
    }

    [TestMethod]
    public void Dispose_CanBeCalledWithoutException()
    {
        var sig = new AwsSignatureV4(
            ValidTimestamp,
            ValidMethod,
            ValidUrl,
            ValidAccessKey,
            ValidSecretKey,
            "us-east-1",
            "s3",
            new Dictionary<string, string>());

        Action act = () => sig.Dispose();
        act.Should().NotThrow();
    }

    [TestMethod]
    public void AwsSignatureV4_BuildCanonicalUri_PreservesEncodedSlashes()
    {
        string url = "http://localhost:8000/my-bucket/folder%2Fsubfolder%2Ffile.txt";
        string canonicalUri = AwsSignatureV4.BuildCanonicalUri(url);

        canonicalUri.Should().Be("/my-bucket/folder%2Fsubfolder%2Ffile.txt");
    }

    [TestMethod]
    public void GeneratePresignedUrl_VirtualHosted_EmptyKey_ProducesValidCanonicalUri()
    {
        var options = new SharpS3ClientOptions
        {
            Endpoint = new Uri("http://s3.amazonaws.com"),
            AccessKey = "AKIAIOSFODNN7EXAMPLE",
            SecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
            Region = "us-east-1",
            ForcePathStyle = false
        };

        using var client = new SharpS3Client(options);
        var uri = client.GeneratePresignedUrl("mybucket", string.Empty, HttpMethod.Get, TimeSpan.FromHours(1));

        uri.ToString().Should().Contain("mybucket.s3.amazonaws.com");
        uri.ToString().Should().Contain("X-Amz-Signature=");
    }

    #endregion

    #region Security-Remediation-Auth-Tests

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query)) return dict;
        string trimmed = query.TrimStart('?');
        foreach (var part in trimmed.Split('&'))
        {
            if (string.IsNullOrEmpty(part)) continue;
            int eq = part.IndexOf('=');
            if (eq >= 0)
            {
                dict[Uri.UnescapeDataString(part.Substring(0, eq))] = Uri.UnescapeDataString(part.Substring(eq + 1));
            }
            else
            {
                dict[Uri.UnescapeDataString(part)] = string.Empty;
            }
        }
        return dict;
    }

    [TestMethod]
    public void ConstantTimeHelper_FixedTimeEquals_ValidatesCorrectly()
    {
        byte[] a = Encoding.UTF8.GetBytes("abcdef123456");
        byte[] b = Encoding.UTF8.GetBytes("abcdef123456");
        byte[] c = Encoding.UTF8.GetBytes("abcdef123457");
        byte[] d = Encoding.UTF8.GetBytes("short");

        ConstantTimeHelper.FixedTimeEquals(a, b).Should().BeTrue();
        ConstantTimeHelper.FixedTimeEquals(a, c).Should().BeFalse();
        ConstantTimeHelper.FixedTimeEquals(a, d).Should().BeFalse();
        ConstantTimeHelper.FixedTimeEquals(null, null).Should().BeTrue();
        ConstantTimeHelper.FixedTimeEquals(a, null).Should().BeFalse();
        ConstantTimeHelper.FixedTimeEquals(null, b).Should().BeFalse();
    }

    [TestMethod]
    public void ConstantTimeHelper_FixedTimeEqualsHex_HandlesCaseAndMismatch()
    {
        string hex1 = "4A7B8C9D0E";
        string hex2 = "4a7b8c9d0e";
        string hex3 = "4a7b8c9d0f";
        string hex4 = "4a7b";

        ConstantTimeHelper.FixedTimeEqualsHex(hex1, hex2).Should().BeTrue();
        ConstantTimeHelper.FixedTimeEqualsHex(hex1, hex3).Should().BeFalse();
        ConstantTimeHelper.FixedTimeEqualsHex(hex1, hex4).Should().BeFalse();
        ConstantTimeHelper.FixedTimeEqualsHex(null, null).Should().BeTrue();
        ConstantTimeHelper.FixedTimeEqualsHex(hex1, null).Should().BeFalse();
        ConstantTimeHelper.FixedTimeEqualsHex("0a", "\u0130a").Should().BeFalse();
        ConstantTimeHelper.FixedTimeEqualsHex("0a", "\u0010a").Should().BeFalse();
        ConstantTimeHelper.FixedTimeEqualsHex("gg", "gg").Should().BeFalse();
    }

    [TestMethod]
    public void ConstantTimeHelper_FixedTimeEqualsStringMethods_HandleEqualityAndEdgeCases()
    {
        ConstantTimeHelper.FixedTimeEqualsString("same", "same").Should().BeTrue();
        ConstantTimeHelper.FixedTimeEqualsString("same", "Same").Should().BeFalse();
        ConstantTimeHelper.FixedTimeEqualsString("same", "different").Should().BeFalse();
        ConstantTimeHelper.FixedTimeEqualsString(null, null).Should().BeTrue();
        ConstantTimeHelper.FixedTimeEqualsString("value", null).Should().BeFalse();

        ConstantTimeHelper.FixedTimeEqualsStringOrdinalIgnoreCase("s3Bucket", "S3bUcKeT").Should().BeTrue();
        ConstantTimeHelper.FixedTimeEqualsStringOrdinalIgnoreCase("same", "sane").Should().BeFalse();
        ConstantTimeHelper.FixedTimeEqualsStringOrdinalIgnoreCase("same", "short").Should().BeFalse();
        ConstantTimeHelper.FixedTimeEqualsStringOrdinalIgnoreCase(null, null).Should().BeTrue();
        ConstantTimeHelper.FixedTimeEqualsStringOrdinalIgnoreCase("value", null).Should().BeFalse();
        ConstantTimeHelper.FixedTimeEqualsStringOrdinalIgnoreCase("@", "`").Should().BeFalse();
        ConstantTimeHelper.FixedTimeEqualsStringOrdinalIgnoreCase("a", "\u0161").Should().BeFalse();
    }

    [TestMethod]
    public async Task ValidateV4Signature_ValidPresignedUrl_Succeeds()
    {
        var settings = new SharpS3Settings { EnableSignatures = true };
        settings.Credentials["TESTKEY"] = "TESTSECRET";

        var clientOptions = new SharpS3ClientOptions
        {
            Endpoint = new Uri("http://localhost"),
            AccessKey = "TESTKEY",
            SecretKey = "TESTSECRET"
        };
        var client = new SharpS3Client(clientOptions);

        var presignedUri = client.GeneratePresignedUrl("mybucket", "report.pdf", HttpMethod.Get, TimeSpan.FromMinutes(10));

        var req = new S3Request(
            "GET",
            presignedUri.AbsolutePath,
            ParseQuery(presignedUri.Query),
            new Dictionary<string, string[]> { ["host"] = new[] { presignedUri.Host } },
            Stream.Null,
            settings);

        req.SignatureVersion.Should().Be(S3SignatureVersion.Version4);
        req.AccessKey.Should().Be("TESTKEY");

        Func<Task> act = async () => await SharpS3Server.ValidateSignatureAsync(req, settings, null, default);
        await act.Should().NotThrowAsync();

        string signature = req.Signature!;
        req.Signature = ((char)(signature[0] + 0x100)) + signature.Substring(1);
        Action malformed = () => S3RequestAuthenticator.ValidateV4Signature(req, "TESTSECRET", settings);
        malformed.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);
    }

    [TestMethod]
    public async Task ValidateV4Signature_ExpiredPresignedUrl_ThrowsAccessDenied()
    {
        var settings = new SharpS3Settings { EnableSignatures = true };
        settings.Credentials["TESTKEY"] = "TESTSECRET";

        // Query parameters with an expired timestamp (1 hour ago, 60-second expiration)
        string pastDate = DateTime.UtcNow.AddHours(-1).ToString(Constants.AmazonTimestampFormatCompact);
        var qParams = new Dictionary<string, string>
        {
            ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
            ["X-Amz-Credential"] = "TESTKEY/20261121/us-east-1/s3/aws4_request",
            ["X-Amz-Date"] = pastDate,
            ["X-Amz-Expires"] = "60",
            ["X-Amz-SignedHeaders"] = "host",
            ["X-Amz-Signature"] = "dummy"
        };

        var req = new S3Request("GET", "/mybucket/report.pdf", qParams, new Dictionary<string, string[]> { ["host"] = new[] { "localhost" } }, Stream.Null, settings);

        Func<Task> act = async () => await SharpS3Server.ValidateSignatureAsync(req, settings, null, default);
        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
        ex.Which.Error.Message.Should().Contain("expired");
    }

    [TestMethod]
    public async Task ValidateV4Signature_ClockSkew_WhenEnabled_RejectsOldHeaderRequests()
    {
        var settings = new SharpS3Settings
        {
            EnableSignatures = true,
            ValidateTimestampSkew = true,
            MaxClockSkew = TimeSpan.FromMinutes(15)
        };
        settings.Credentials["TESTKEY"] = "TESTSECRET";

        // Request with timestamp 30 minutes in the past
        string oldTimestamp = DateTime.UtcNow.AddMinutes(-30).ToString(Constants.AmazonTimestampFormatCompact);
        var headers = new Dictionary<string, string[]>
        {
            ["host"] = new[] { "localhost" },
            ["x-amz-date"] = new[] { oldTimestamp },
            ["authorization"] = new[] { $"AWS4-HMAC-SHA256 Credential=TESTKEY/20261121/us-east-1/s3/aws4_request, SignedHeaders=host;x-amz-date, Signature=dummy" }
        };

        var req = new S3Request("GET", "/mybucket/test.txt", new Dictionary<string, string>(), headers, Stream.Null, settings);

        Func<Task> act = async () => await SharpS3Server.ValidateSignatureAsync(req, settings, null, default);
        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.RequestTimeTooSkewed);
    }

    [TestMethod]
    public async Task ValidateV4Signature_Expires_InvalidFormatOrNegative_ThrowsAccessDenied()
    {
        var settings = new SharpS3Settings { EnableSignatures = true };
        settings.Credentials["TESTKEY"] = "TESTSECRET";

        // 1. Non-integer expires value
        var qParamsNonInt = new Dictionary<string, string>
        {
            ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
            ["X-Amz-Credential"] = "TESTKEY/20261121/us-east-1/s3/aws4_request",
            ["X-Amz-Date"] = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact),
            ["X-Amz-Expires"] = "not_a_number",
            ["X-Amz-SignedHeaders"] = "host",
            ["X-Amz-Signature"] = "dummy"
        };
        var reqNonInt = new S3Request("GET", "/bucket/file.txt", qParamsNonInt, new Dictionary<string, string[]> { ["host"] = new[] { "localhost" } }, Stream.Null, settings);
        Func<Task> act1 = async () => await SharpS3Server.ValidateSignatureAsync(reqNonInt, settings, null, default);
        (await act1.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.AccessDenied);

        // 2. Negative expires value
        var qParamsNegative = new Dictionary<string, string>
        {
            ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
            ["X-Amz-Credential"] = "TESTKEY/20261121/us-east-1/s3/aws4_request",
            ["X-Amz-Date"] = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact),
            ["X-Amz-Expires"] = "-60",
            ["X-Amz-SignedHeaders"] = "host",
            ["X-Amz-Signature"] = "dummy"
        };
        var reqNegative = new S3Request("GET", "/bucket/file.txt", qParamsNegative, new Dictionary<string, string[]> { ["host"] = new[] { "localhost" } }, Stream.Null, settings);
        Func<Task> act2 = async () => await SharpS3Server.ValidateSignatureAsync(reqNegative, settings, null, default);
        (await act2.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
    }

    [TestMethod]
    public async Task ValidateV4Signature_TimestampParsingAndSkew_Branches()
    {
        var settings = new SharpS3Settings
        {
            EnableSignatures = true,
            ValidateTimestampSkew = true,
            MaxClockSkew = TimeSpan.FromMinutes(10)
        };
        settings.Credentials["TESTKEY"] = "TESTSECRET";

        // Invalid timestamp format (cannot parse)
        var headersInvalidDate = new Dictionary<string, string[]>
        {
            ["host"] = new[] { "localhost" },
            ["authorization"] = new[] { "AWS4-HMAC-SHA256 Credential=TESTKEY/20261121/us-east-1/s3/aws4_request,SignedHeaders=host,Signature=0123456789abcdef" },
            ["x-amz-date"] = new[] { "invalid-timestamp" }
        };
        var reqInvalidDate = new S3Request("GET", "/bucket/file.txt", new Dictionary<string, string>(), headersInvalidDate, Stream.Null, settings);
        Func<Task> actInvalid = async () => await SharpS3Server.ValidateSignatureAsync(reqInvalidDate, settings, null, default);
        (await actInvalid.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);

        // Standard ISO8601 format that TryParse parses successfully
        string validIsoDate = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        var headersIsoDate = new Dictionary<string, string[]>
        {
            ["host"] = new[] { "localhost" },
            ["authorization"] = new[] { $"AWS4-HMAC-SHA256 Credential=TESTKEY/{DateTime.UtcNow:yyyyMMdd}/us-east-1/s3/aws4_request,SignedHeaders=host,Signature=0123456789abcdef" },
            ["x-amz-date"] = new[] { validIsoDate }
        };
        var reqIsoDate = new S3Request("GET", "/bucket/file.txt", new Dictionary<string, string>(), headersIsoDate, Stream.Null, settings);
        Func<Task> actIso = async () => await SharpS3Server.ValidateSignatureAsync(reqIsoDate, settings, null, default);
        (await actIso.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.AuthorizationHeaderMalformed);
    }

    [TestMethod]
    public void AwsSignatureV4_BuildCanonicalQueryString_SkipsSignature()
    {
        string fullUrl = "http://localhost/mybucket/mykey?beta=2&X-Amz-Signature=abcdef0123456789&alpha=1";
        string canonical = AwsSignatureV4.BuildCanonicalQueryString(fullUrl);
        canonical.Should().Be("alpha=1&beta=2");
    }

    [TestMethod]
    public async Task ValidateV4Signature_WithTelemetryListener_CoversTelemetryMismatchBranches()
    {
        using var activityListener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = s => s.Name == S3ServerTelemetryNames.DefaultSourceName,
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref System.Diagnostics.ActivityCreationOptions<string> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded
        };
        System.Diagnostics.ActivitySource.AddActivityListener(activityListener);

        var settings = new SharpS3Settings { EnableSignatures = true, ValidateTimestampSkew = true };
        settings.Credentials["TESTKEY"] = "TESTSECRET";
        var server = new SharpS3Server(settings);

        // 1. Invalid expiration with telemetry active
        var queryInvalidExp = new Dictionary<string, string>
        {
            ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
            ["X-Amz-Credential"] = "TESTKEY/20260101/us-east-1/s3/aws4_request",
            ["X-Amz-Date"] = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact),
            ["X-Amz-Expires"] = "-1",
            ["X-Amz-SignedHeaders"] = "host",
            ["X-Amz-Signature"] = "bad"
        };
        var headers1 = new Dictionary<string, string[]> { ["host"] = new[] { "127.0.0.1:9000" } };

        Func<Task> act1 = async () => await server.ReceiveRequestAsync("GET", "/validbucket/k", queryParameters: queryInvalidExp, headers: headers1);
        var ex1 = await act1.Should().ThrowAsync<S3Exception>();
        ex1.Which.Error.Code.Should().Be(ErrorCode.AccessDenied);

        // 2. Request has expired with telemetry active
        var queryExpired = new Dictionary<string, string>
        {
            ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
            ["X-Amz-Credential"] = "TESTKEY/20260101/us-east-1/s3/aws4_request",
            ["X-Amz-Date"] = DateTime.UtcNow.AddSeconds(-120).ToString(Constants.AmazonTimestampFormatCompact),
            ["X-Amz-Expires"] = "60",
            ["X-Amz-SignedHeaders"] = "host",
            ["X-Amz-Signature"] = "bad"
        };
        var headers2 = new Dictionary<string, string[]> { ["host"] = new[] { "127.0.0.1:9000" } };

        Func<Task> act2 = async () => await server.ReceiveRequestAsync("GET", "/validbucket/k", queryParameters: queryExpired, headers: headers2);
        var ex2 = await act2.Should().ThrowAsync<S3Exception>();
        ex2.Which.Error.Code.Should().Be(ErrorCode.AccessDenied);

        // 3. RequestTimeTooSkewed with telemetry active
        var headers3 = new Dictionary<string, string[]>
        {
            ["host"] = new[] { "127.0.0.1:9000" },
            ["authorization"] = new[] { "AWS4-HMAC-SHA256 Credential=TESTKEY/20260101/us-east-1/s3/aws4_request, SignedHeaders=host, Signature=bad" },
            ["x-amz-date"] = new[] { DateTime.UtcNow.AddMinutes(-60).ToString(Constants.AmazonTimestampFormatCompact) }
        };

        Func<Task> act3 = async () => await server.ReceiveRequestAsync("GET", "/validbucket/k", headers: headers3);
        var ex3 = await act3.Should().ThrowAsync<S3Exception>();
        ex3.Which.Error.Code.Should().Be(ErrorCode.RequestTimeTooSkewed);
    }

    [TestMethod]
    public async Task ValidateTimestampSkew_DefaultIsTrue_RejectsOldHeaderRequests()
    {
        var settings = new SharpS3Settings { EnableSignatures = true };
        settings.ValidateTimestampSkew.Should().BeTrue();
        settings.Credentials["TESTKEY"] = "TESTSECRET";

        // Request with timestamp 30 minutes in the past
        string oldTimestamp = DateTime.UtcNow.AddMinutes(-30).ToString(Constants.AmazonTimestampFormatCompact);
        var headers = new Dictionary<string, string[]>
        {
            ["host"] = new[] { "localhost" },
            ["x-amz-date"] = new[] { oldTimestamp },
            ["authorization"] = new[] { $"AWS4-HMAC-SHA256 Credential=TESTKEY/20261121/us-east-1/s3/aws4_request, SignedHeaders=host;x-amz-date, Signature=dummy" }
        };

        var req = new S3Request("GET", "/mybucket/test.txt", new Dictionary<string, string>(), headers, Stream.Null, settings);

        Func<Task> act = async () => await SharpS3Server.ValidateSignatureAsync(req, settings, null, default);
        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.RequestTimeTooSkewed);
    }

    #endregion



    #region Relocated-AwsSignatureV4-Tests

    [TestMethod]
    public void AwsSignatureV4_CanonicalUri_Headers_And_PayloadHash()
    {
        // 1. BuildCanonicalUri variations
        AwsSignatureV4.BuildCanonicalUri("").Should().Be("/");
        AwsSignatureV4.BuildCanonicalUri("http://example.com").Should().Be("/");
        AwsSignatureV4.BuildCanonicalUri("http://example.com/test/path?foo=bar").Should().Be("/test/path");
        AwsSignatureV4.BuildCanonicalUri("test/path").Should().Be("/test/path");
        AwsSignatureV4.BuildCanonicalUri("/test/path").Should().Be("/test/path");

        // 2. BuildCanonicalQueryString variations
        AwsSignatureV4.BuildCanonicalQueryString("").Should().Be(string.Empty);
        AwsSignatureV4.BuildCanonicalQueryString("http://example.com").Should().Be(string.Empty);
        AwsSignatureV4.BuildCanonicalQueryString("http://example.com?").Should().Be(string.Empty);
        AwsSignatureV4.BuildCanonicalQueryString("http://example.com?a=1&b=2").Should().Be("a=1&b=2");

        // 3. AwsSignatureV4 constructor with HeaderIgnoreList (signedHeaders is null)
        var headers = new Dictionary<string, string[]>
        {
            ["host"] = new[] { "s3.amazonaws.com" },
            ["user-agent"] = new[] { "aws-sdk-net" },
            ["connection"] = new[] { "keep-alive" },
            ["expect"] = new[] { "100-continue" },
            ["authorization"] = new[] { "AWS4-HMAC-SHA256 ..." },
            ["custom-header"] = new[] { "value" }
        };

        using var sig = new AwsSignatureV4(
            timestamp: "20260101T000000Z",
            httpMethod: "GET",
            fullUrl: "http://s3.amazonaws.com/test",
            accessKey: "key",
            secretKey: "secret",
            region: "us-east-1",
            service: "s3",
            headers: headers,
            signedHeaders: null
        );

        sig.CanonicalHeaders.Should().Contain("custom-header:value\n");
        sig.CanonicalHeaders.Should().Contain("host:s3.amazonaws.com\n");
        sig.CanonicalHeaders.Should().NotContain("user-agent:");
        sig.CanonicalHeaders.Should().NotContain("connection:");
        sig.CanonicalHeaders.Should().NotContain("expect:");
        sig.SignedHeaders.Should().Be("custom-header;host");

        // 4. ComputePayloadHash modes
        AwsSignatureV4.ComputePayloadHash(null, AwsPayloadHashMode.Unsigned).Should().Be("UNSIGNED-PAYLOAD");
        AwsSignatureV4.ComputePayloadHash(null, AwsPayloadHashMode.IsStreaming).Should().Be("STREAMING-UNSIGNED-PAYLOAD-TRAILER");
        AwsSignatureV4.ComputePayloadHash(null, AwsPayloadHashMode.StreamingSigned).Should().Be("STREAMING-AWS4-HMAC-SHA256-PAYLOAD");
        AwsSignatureV4.ComputePayloadHash(null, AwsPayloadHashMode.StreamingSignedTrailer).Should().Be("STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER");

        // Signed mode body variants
        AwsSignatureV4.ComputePayloadHash(null, AwsPayloadHashMode.Signed).Should().Be(AwsSignatureV4.EmptySha256);
        AwsSignatureV4.ComputePayloadHash(Array.Empty<byte>(), AwsPayloadHashMode.Signed).Should().Be(AwsSignatureV4.EmptySha256);
        AwsSignatureV4.ComputePayloadHash("", AwsPayloadHashMode.Signed).Should().Be(AwsSignatureV4.EmptySha256);
        AwsSignatureV4.ComputePayloadHash("hello", AwsPayloadHashMode.Signed).Should().NotBe(AwsSignatureV4.EmptySha256);

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes("hello"));
        AwsSignatureV4.ComputePayloadHash(ms, AwsPayloadHashMode.Signed).Should().NotBe(AwsSignatureV4.EmptySha256);
        ms.Position.Should().Be(0); // Position restored

        // Unsupported body type throws ArgumentException
        Action actBadBody = () => AwsSignatureV4.ComputePayloadHash(12345, AwsPayloadHashMode.Signed);
        actBadBody.Should().Throw<ArgumentException>();

        // Invalid mode throws ArgumentOutOfRangeException
        Action actBadMode = () => AwsSignatureV4.ComputePayloadHash(null, (AwsPayloadHashMode)9999);
        actBadMode.Should().Throw<ArgumentOutOfRangeException>();
    }

    [TestMethod]
    public void AwsSignatureV4_RequireHostHeader_ThrowsWhenHostMissing()
    {
        var headers = new Dictionary<string, string>
        {
            ["custom"] = "value"
        };

        Action act = () => new AwsSignatureV4(
            "20261119T145226Z",
            "GET",
            "http://s3.amazonaws.com/test",
            AccessKey,
            SecretKey,
            "us-east-1",
            "s3",
            headers,
            requireHostHeader: true);

        act.Should().Throw<ArgumentException>().WithParameterName("headers");
    }

    [TestMethod]
    public void AwsSignatureV4_RequireHostHeader_PassesWhenHostPresent()
    {
        var headers = new Dictionary<string, string>
        {
            ["host"] = "s3.amazonaws.com"
        };

        using var sig = new AwsSignatureV4(
            "20261119T145226Z",
            "GET",
            "http://s3.amazonaws.com/test",
            AccessKey,
            SecretKey,
            "us-east-1",
            "s3",
            headers,
            requireHostHeader: true);

        sig.SignedHeaders.Should().Contain("host");
    }

    [TestMethod]
    public void AwsSignatureV4_RequireHostHeader_PassesWhenHostInSignedHeadersOnly()
    {
        var headers = new Dictionary<string, string>
        {
            ["custom"] = "value"
        };

        using var sig = new AwsSignatureV4(
            "20261119T145226Z",
            "GET",
            "http://s3.amazonaws.com/test",
            AccessKey,
            SecretKey,
            "us-east-1",
            "s3",
            headers,
            signedHeaders: new[] { "custom", "host" },
            requireHostHeader: true);

        sig.Should().NotBeNull();
    }

    [TestMethod]
    public void AwsSignatureV4_RequireHostHeader_ThrowsWhenHostMissingFromSignedHeaders()
    {
        var headers = new Dictionary<string, string>
        {
            ["custom"] = "value"
        };

        Action act = () => new AwsSignatureV4(
            "20261119T145226Z",
            "GET",
            "http://s3.amazonaws.com/test",
            AccessKey,
            SecretKey,
            "us-east-1",
            "s3",
            headers,
            signedHeaders: new[] { "custom", "x-amz-date" },
            requireHostHeader: true);

        act.Should().Throw<ArgumentException>().WithParameterName("headers");
    }

    [TestMethod]
    public void AwsSignatureV4_RequireHostHeader_ThrowsWhenHeadersNullAndSignedHeadersNull()
    {
        Action act = () => new AwsSignatureV4(
            "20261119T145226Z",
            "GET",
            "http://s3.amazonaws.com/test",
            AccessKey,
            SecretKey,
            "us-east-1",
            "s3",
            headers: (IEnumerable<KeyValuePair<string, string>>?)null,
            signedHeaders: null,
            requireHostHeader: true);

        act.Should().Throw<ArgumentException>().WithParameterName("headers");
    }

    [TestMethod]
    public void AwsSignatureV4_RequireHostHeader_ThrowsWhenHeadersNullAndSignedHeadersWithoutHost()
    {
        Action act = () => new AwsSignatureV4(
            "20261119T145226Z",
            "GET",
            "http://s3.amazonaws.com/test",
            AccessKey,
            SecretKey,
            "us-east-1",
            "s3",
            headers: (IEnumerable<KeyValuePair<string, string>>?)null,
            signedHeaders: new[] { "x-amz-date" },
            requireHostHeader: true);

        act.Should().Throw<ArgumentException>().WithParameterName("headers");
    }

    [TestMethod]
    public void AwsSignatureV4_RequireHostHeader_PassesWhenHeadersNullAndHostInSignedHeaders()
    {
        using var sig = new AwsSignatureV4(
            "20261119T145226Z",
            "GET",
            "http://s3.amazonaws.com/test",
            AccessKey,
            SecretKey,
            "us-east-1",
            "s3",
            headers: (IEnumerable<KeyValuePair<string, string>>?)null,
            signedHeaders: new[] { "host" },
            requireHostHeader: true);

        sig.Should().NotBeNull();
    }

    [TestMethod]
    public void AwsSignatureV4_RequireHostHeader_Overload_NameValueCollection()
    {
        var nvcWithoutHost = new System.Collections.Specialized.NameValueCollection
        {
            { "custom", "value" }
        };

        Action actWithoutHost = () => new AwsSignatureV4(
            "20261119T145226Z",
            "GET",
            "http://s3.amazonaws.com/test",
            AccessKey,
            SecretKey,
            "us-east-1",
            "s3",
            headers: nvcWithoutHost,
            requireHostHeader: true);

        actWithoutHost.Should().Throw<ArgumentException>().WithParameterName("headers");

        var nvcWithHost = new System.Collections.Specialized.NameValueCollection
        {
            { "host", "s3.amazonaws.com" }
        };

        using var sigWithHost = new AwsSignatureV4(
            "20261119T145226Z",
            "GET",
            "http://s3.amazonaws.com/test",
            AccessKey,
            SecretKey,
            "us-east-1",
            "s3",
            headers: nvcWithHost,
            requireHostHeader: true);

        sigWithHost.SignedHeaders.Should().Contain("host");
    }

    [TestMethod]
    public void AwsSignatureV4_RequireHostHeader_Overload_ArrayHeaders()
    {
        var arrayWithoutHost = new Dictionary<string, string[]>
        {
            ["custom"] = new[] { "value" }
        };

        Action actWithoutHost = () => new AwsSignatureV4(
            "20261119T145226Z",
            "GET",
            "http://s3.amazonaws.com/test",
            AccessKey,
            SecretKey,
            "us-east-1",
            "s3",
            headers: arrayWithoutHost,
            requireHostHeader: true);

        actWithoutHost.Should().Throw<ArgumentException>().WithParameterName("headers");

        var arrayWithHost = new Dictionary<string, string[]>
        {
            ["host"] = new[] { "s3.amazonaws.com" }
        };

        using var sigWithHost = new AwsSignatureV4(
            "20261119T145226Z",
            "GET",
            "http://s3.amazonaws.com/test",
            AccessKey,
            SecretKey,
            "us-east-1",
            "s3",
            headers: arrayWithHost,
            requireHostHeader: true);

        sigWithHost.SignedHeaders.Should().Contain("host");
    }

    [TestMethod]
    public void AwsSignatureV4_PrecomputedPayloadHash_HexHash()
    {
        string precomputedHex = "44136fa355b3678a1146ad16f7e8649e94fb4fc21fe77e8310c060f61caaff8a";
        var headers = new Dictionary<string, string>
        {
            ["host"] = "s3.amazonaws.com"
        };

        using var sig = new AwsSignatureV4(
            "20261119T145226Z",
            "PUT",
            "http://s3.amazonaws.com/test",
            AccessKey,
            SecretKey,
            "us-east-1",
            "s3",
            headers,
            precomputedPayloadHash: precomputedHex);

        sig.HashedPayload.Should().Be(precomputedHex);
        sig.CanonicalRequest.Should().EndWith(precomputedHex);
    }

    [TestMethod]
    public void AwsSignatureV4_PrecomputedPayloadHash_StreamingTrailerToken()
    {
        var headers = new Dictionary<string, string>
        {
            ["host"] = "s3.amazonaws.com"
        };

        using var sig = new AwsSignatureV4(
            "20261119T145226Z",
            "PUT",
            "http://s3.amazonaws.com/test",
            AccessKey,
            SecretKey,
            "us-east-1",
            "s3",
            headers,
            precomputedPayloadHash: "STREAMING-UNSIGNED-PAYLOAD-TRAILER");

        sig.HashedPayload.Should().Be("STREAMING-UNSIGNED-PAYLOAD-TRAILER");
    }

    #endregion
}
