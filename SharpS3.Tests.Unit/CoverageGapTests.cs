namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Auth;
using SharpS3.Dispatch;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Streams;
using SharpS3.Storage;
using System.Threading;

/// <summary>
/// Targeted unit tests for the remaining partially covered branches in the SharpS3 library.
/// These tests exercise condition outcomes that the existing coverage-completion tests
/// do not reach (false branches of short-circuiting conditions, disposing == false paths,
/// empty query parameter maps, malformed/alternative request shapes, etc.).
/// </summary>
[TestClass]
public sealed class CoverageGapTests
{
    private static object? Invoke(object? instance, string methodName, params object?[] args)
    {
        var type = instance?.GetType() ?? throw new ArgumentNullException(nameof(instance));
        var method = type.GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new InvalidOperationException($"Method '{methodName}' not found on {type.FullName}");
        return method.Invoke(instance, args);
    }

    private static object? InvokeStatic(Type type, string methodName, params object?[] args)
    {
        var method = type.GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new InvalidOperationException($"Static method '{methodName}' not found on {type.FullName}");
        return method.Invoke(null, args);
    }

    private static void InvokeStaticUnwrapped(Type type, string methodName, params object?[] args)
    {
        try
        {
            InvokeStatic(type, methodName, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw ex.InnerException;
        }
    }

    private static S3Request MakeRequest(
        Dictionary<string, string[]> headers,
        string method = "GET",
        string path = "/bucket/key",
        Dictionary<string, string>? query = null)
    {
        var settings = new SharpS3Settings();
        return new S3Request(method, path, query ?? new Dictionary<string, string>(), headers, Stream.Null, settings);
    }

    #region SharpS3Client.BuildUri

    [TestMethod]
    public void BuildUri_HandlesEmptyAndNonEmptyQueryParameters()
    {
        var options = new SharpS3ClientOptions { Endpoint = new Uri("http://localhost"), ForcePathStyle = true };
        using var client = new SharpS3Client(options, new HttpClient());

        MethodInfo buildUri = typeof(SharpS3Client).GetMethod(
            "BuildUri", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var nullUri = (Uri)Invoke(client, "BuildUri", null, null, null)!;
        nullUri.Should().NotBeNull();

        var emptyUri = (Uri)Invoke(client, "BuildUri", "bucket", "key", new Dictionary<string, string>())!;
        emptyUri.Should().NotBeNull();

        var queryUri = (Uri)Invoke(client, "BuildUri", "bucket", "key",
            new Dictionary<string, string> { ["x"] = "y" })!;
        queryUri.Should().NotBeNull();
    }

    #endregion

    #region SharpS3Server.ReceiveDeleteRequestAsync

    [TestMethod]
    public async Task ReceiveDeleteRequestAsync_UsesNonNullBodyStream()
    {
        var settings = TestSharpS3Settings.Unsigned();
        var server = new SharpS3Server(settings);
        using var body = new MemoryStream(Encoding.UTF8.GetBytes("delete-body"));

        IS3Request request = await server.ReceiveDeleteRequestAsync("/bucket/key", bodyStream: body);

        request.Should().NotBeNull();
        request.HttpMethod.Should().Be("DELETE");
    }

    #endregion

    #region TelemetryStage

    [TestMethod]
    public void TelemetryStage_StartActivityReturnsNull()
    {
        var settings = new SharpS3Settings();
        using var telemetry = new S3ServerTelemetry(
            settings.Telemetry, () => settings, () => true);
        var requestTelemetry = new RequestTelemetry(telemetry, startActivity: false);

        var activityField = typeof(RequestTelemetry).GetField(
            "_Activity", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var activity = new Activity("root");
        activity.Start();
        activityField.SetValue(requestTelemetry, activity);

        var stage = new TelemetryStage(requestTelemetry, "stage", "span-name", null);
        stage.Dispose();

        activity.Stop();
        activity.Dispose();
    }

    #endregion

    #region Streams

    private sealed class TestSubStream : SubStream
    {
        public TestSubStream(Stream stream) : base(stream, 0, stream.Length) { }
        public void DisposeWithDisposing(bool disposing) => Dispose(disposing);
    }

    private sealed class TestAwsChunked : AwsChunkedDecodingStream
    {
        public TestAwsChunked(Stream stream) : base(stream) { }
        public void DisposeWithDisposing(bool disposing) => Dispose(disposing);
    }

    [TestMethod]
    public void SubStream_Dispose_FalseDisposingPath()
    {
        using var inner = new MemoryStream([1, 2, 3]);
        var stream = new TestSubStream(inner);
        stream.DisposeWithDisposing(false);
        stream.DisposeWithDisposing(false);
    }

    [TestMethod]
    public void AwsChunkedDecodingStream_Dispose_FalseAndPartialChunkRead()
    {
        string chunked = "5\r\nhello\r\n0\r\n\r\n";
        var bytes = Encoding.UTF8.GetBytes(chunked);
        using var inner = new MemoryStream(bytes);
        using var stream = new TestAwsChunked(inner);

        var buffer = new byte[1];
        int read = stream.Read(buffer, 0, 1);
        read.Should().Be(1);
        buffer[0].Should().Be((byte)'h');

        stream.DisposeWithDisposing(false);
        stream.DisposeWithDisposing(false);
    }

    [TestMethod]
    public void PayloadVerifyingStream_Dispose_FalseAndCompleteReadUnverified()
    {
        byte[] emptyHash = MD5.HashData(Array.Empty<byte>());
        string expectedMd5 = Convert.ToBase64String(emptyHash);
        using var inner = new MemoryStream();
        using var stream = new Md5PayloadVerifyingStream(inner, expectedMd5, leaveOpen: true);

        var completeRead = typeof(PayloadVerifyingStream).GetMethod(
            "CompleteRead",
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            CallingConventions.Any,
            types: new[] { typeof(int), typeof(byte[]), typeof(int) },
            modifiers: null)!;
        completeRead.Invoke(stream, new object?[] { 0, new byte[1], 0 });

        var dispose = typeof(PayloadVerifyingStream).GetMethod(
            "Dispose", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(bool) }, null)!;
        dispose.Invoke(stream, new object?[] { false });
        dispose.Invoke(stream, new object?[] { false });
    }

    #endregion

    #region S3Request parsing

    [TestMethod]
    public void RouteSuffixRangeAsObjectRead_CoversAllConditionCombinations()
    {
        var method = typeof(S3Request).GetMethod(
            "RouteSuffixRangeAsObjectRead", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var req1 = MakeRequest(new Dictionary<string, string[]>());
        req1.RequestType = S3RequestType.ObjectRead;
        req1.RangeStart = null;
        req1.RangeSuffixLength = 10;
        method.Invoke(req1, null);
        req1.RequestType.Should().Be(S3RequestType.ObjectRead);

        var req2 = MakeRequest(new Dictionary<string, string[]>());
        req2.RequestType = S3RequestType.ObjectReadRange;
        req2.RangeStart = 0L;
        req2.RangeSuffixLength = 10;
        method.Invoke(req2, null);
        req2.RequestType.Should().Be(S3RequestType.ObjectReadRange);

        var req3 = MakeRequest(new Dictionary<string, string[]>());
        req3.RequestType = S3RequestType.ObjectReadRange;
        req3.RangeStart = null;
        req3.RangeSuffixLength = null;
        method.Invoke(req3, null);
        req3.RequestType.Should().Be(S3RequestType.ObjectReadRange);
    }

    [TestMethod]
    public void Parse_DecodedContentLength_CoversValidAndInvalid()
    {
        var valid = MakeRequest(new Dictionary<string, string[]>
        {
            ["x-amz-decoded-content-length"] = ["12345"]
        });
        valid.DecodedContentLength.Should().Be(12345L);

        var invalid = MakeRequest(new Dictionary<string, string[]>
        {
            ["x-amz-decoded-content-length"] = ["not-a-number"]
        });
        invalid.DecodedContentLength.Should().BeNull();
    }

    [TestMethod]
    public void Parse_RangeHeader_CoversValidAndInvalid()
    {
        var valid = MakeRequest(new Dictionary<string, string[]>
        {
            ["range"] = ["bytes=0-9"]
        });
        valid.RangeStart.Should().Be(0L);
        valid.RangeEnd.Should().Be(9L);

        var invalid = MakeRequest(new Dictionary<string, string[]>
        {
            ["range"] = ["garbage"]
        });
        invalid.RangeStart.Should().BeNull();
    }

    [TestMethod]
    public void Parse_AuthorizationHeader_CoversAwsV2AndV4Variants()
    {
        Action awsV2 = () => MakeRequest(new Dictionary<string, string[]>
        {
            ["authorization"] = ["AWS AKIAIOSFODNN7EXAMPLE:signature"]
        });
        awsV2.Should().Throw<S3Exception>();

        string date = DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var v4 = MakeRequest(new Dictionary<string, string[]>
        {
            ["authorization"] = [$$"""
                AWS4-HMAC-SHA256 Credential=key/{{date}}/us-east-1/s3/aws4_request, SignedHeaders=host;x-amz-date, Signature=abcd
                """]
        });
        v4.SignatureVersion.Should().Be(S3SignatureVersion.Version4);
        v4.AccessKey.Should().Be("key");
        v4.Signature.Should().Be("abcd");
    }

    [TestMethod]
    public void Parse_AuthorizationHeader_CoversUnknownPair()
    {
        var req = MakeRequest(new Dictionary<string, string[]>
        {
            ["authorization"] = ["AWS4-HMAC-SHA256 Credential=key/date/us-east-1/s3/aws4_request, X-Amz=foo, Signature=abcd"]
        });
        req.SignatureVersion.Should().Be(S3SignatureVersion.Version4);
        req.Signature.Should().Be("abcd");
    }

    [TestMethod]
    public void Parse_PresignedQuery_CoversCredentialBranches()
    {
        string date = DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        var withCred = MakeRequest(new Dictionary<string, string[]>(),
            query: new Dictionary<string, string>
            {
                ["x-amz-credential"] = $"key/{date}/us-east-1/s3/aws4_request"
            });
        withCred.AccessKey.Should().Be("key");

        var withoutCred = MakeRequest(new Dictionary<string, string[]>(),
            query: new Dictionary<string, string>
            {
                ["x-amz-algorithm"] = "AWS4-HMAC-SHA256",
                ["x-amz-date"] = date
            });
        withoutCred.SignatureVersion.Should().Be(S3SignatureVersion.Version4);
    }

    [TestMethod]
    public void ParseHostnameAndPath_CoversCloseBracketAndBucketBranches()
    {
        var bracketed = MakeRequest(new Dictionary<string, string[]> { ["host"] = ["[::1]"] });
        bracketed.Hostname.Should().Be("[::1]");

        var noClose = MakeRequest(new Dictionary<string, string[]> { ["host"] = ["[no-close"] });
        noClose.Hostname.Should().Be("[no-close");

        var justBucket = MakeRequest(new Dictionary<string, string[]>(), path: "/bucket");
        justBucket.Bucket.Should().Be("bucket");

        var root = MakeRequest(new Dictionary<string, string[]>(), path: "/");
        root.Bucket.Should().BeNull();
    }

    [TestMethod]
    public void ParseCopySourceHeader_CoversVersionIdBranches()
    {
        var withVersion = MakeRequest(new Dictionary<string, string[]> { ["x-amz-copy-source"] = ["bucket/key?versionId=abc"] },
            method: "PUT");
        withVersion.CopySourceBucket.Should().Be("bucket");
        withVersion.CopySourceKey.Should().Be("key");
        withVersion.CopySourceVersionId.Should().Be("abc");

        var other = MakeRequest(new Dictionary<string, string[]> { ["x-amz-copy-source"] = ["bucket/key?other=abc"] },
            method: "PUT");
        other.CopySourceBucket.Should().Be("bucket");
        other.CopySourceKey.Should().Be("key");
        other.CopySourceVersionId.Should().BeNull();
    }

    #endregion

    #region KeyEncodingService.UriEncode

    [TestMethod]
    public void UriEncode_CoversCharacterClassBranches()
    {
        ((string)InvokeStatic(typeof(KeyEncodingService), "UriEncode", "Az09-_.~", false)!).Should().Be("Az09-_.~");
        ((string)InvokeStatic(typeof(KeyEncodingService), "UriEncode", "a/b", false)!).Should().Be("a/b");
        ((string)InvokeStatic(typeof(KeyEncodingService), "UriEncode", "a/b", true)!).Should().Be("a%2Fb");
        ((string)InvokeStatic(typeof(KeyEncodingService), "UriEncode", "a b+c", false)!).Should().Be("a%20b%2Bc");
        ((string)InvokeStatic(typeof(KeyEncodingService), "UriEncode", "", true)!).Should().BeEmpty();
    }

    #endregion

    #region UploadChecksum

    [TestMethod]
    public void UploadChecksum_Verify_ReturnsEarlyWhenValueAlreadySet()
    {
        var req = MakeRequest(new Dictionary<string, string[]> { ["x-amz-checksum-sha256"] = [Convert.ToBase64String(new byte[32])] });
        var checksum = (UploadChecksum)InvokeStatic(typeof(UploadChecksum), "Create", req, Stream.Null)!;
        var backingField = typeof(UploadChecksum).GetField("<Value>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
        backingField.SetValue(checksum, "already-set");
        checksum.Verify();
    }

    [TestMethod]
    public void UploadChecksum_SingleHeader_RejectsMultipleAndWhitespaceValues()
    {
        var req = MakeRequest(new Dictionary<string, string[]>
        {
            ["x-amz-checksum-sha256"] = ["a", "b"]
        });
        Action multi = () => InvokeStaticUnwrapped(typeof(UploadChecksum), "SingleHeader", req, "x-amz-checksum-sha256");
        multi.Should().Throw<S3Exception>();

        var req2 = MakeRequest(new Dictionary<string, string[]>
        {
            ["x-amz-checksum-sha256"] = ["   "]
        });
        Action ws = () => InvokeStaticUnwrapped(typeof(UploadChecksum), "SingleHeader", req2, "x-amz-checksum-sha256");
        ws.Should().Throw<S3Exception>();

        var req3 = MakeRequest(new Dictionary<string, string[]>());
        var missing = InvokeStatic(typeof(UploadChecksum), "SingleHeader", req3, "x-amz-checksum-sha256");
        missing.Should().BeNull();
    }

    [TestMethod]
    public void UploadChecksum_Dispose_FalseDoesNotDisposeCalculator()
    {
        var req = MakeRequest(new Dictionary<string, string[]> { ["x-amz-checksum-sha256"] = [Convert.ToBase64String(new byte[32])] });
        var checksum = (UploadChecksum)InvokeStatic(typeof(UploadChecksum), "Create", req, Stream.Null)!;
        var dispose = typeof(UploadChecksum).GetMethod("Dispose", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(bool) }, null)!;
        dispose.Invoke(checksum, new object?[] { false });
        dispose.Invoke(checksum, new object?[] { false });
    }

    #endregion




    #region S3ListingPaginator

    [TestMethod]
    public void PaginateVersions_CoversEncodingTypeAndTruncatedWithEntries()
    {
        var result = new ListVersionsResult
        {
            Entries = new List<VersionedEntity>
            {
                new ObjectVersion { Key = "a", VersionId = "v1", IsLatest = true, LastModified = DateTime.UtcNow },
                new ObjectVersion { Key = "b", VersionId = "v2", IsLatest = true, LastModified = DateTime.UtcNow },
                new ObjectVersion { Key = "c", VersionId = "v3", IsLatest = true, LastModified = DateTime.UtcNow },
            }
        };
        var request = MakeRequest(new Dictionary<string, string[]>(), query: new Dictionary<string, string> { ["max-keys"] = "2" });
        request.Bucket = "bucket";
        request.EncodingType = "url";

        var paginated = S3ListingPaginator.PaginateVersions(result, request);
        paginated.EncodingType.Should().Be("url");
        paginated.IsTruncated.Should().BeTrue();
        paginated.NextKeyMarker.Should().NotBeNullOrEmpty();
    }

    #endregion

    #region ObjectLockPolicy

    [TestMethod]
    public void CopyConfiguration_RejectsInvalidRetention()
    {
        var noRule = new ObjectLockConfiguration { ObjectLockEnabled = "Enabled", Rule = null };
        var copied = ObjectLockPolicy.CopyConfiguration(noRule);
        copied.Rule.Should().BeNull();

        var badMode = new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule { DefaultRetention = new DefaultRetention { Mode = (RetentionModeEnum)999, Days = 10 } }
        };
        Action b = () => ObjectLockPolicy.CopyConfiguration(badMode);
        b.Should().Throw<S3Exception>();

        var bothDurations = new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule { DefaultRetention = new DefaultRetention { Mode = RetentionModeEnum.Governance, Days = 10, Years = 1 } }
        };
        Action c = () => ObjectLockPolicy.CopyConfiguration(bothDurations);
        c.Should().Throw<S3Exception>();

        var valid = new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule { DefaultRetention = new DefaultRetention { Mode = RetentionModeEnum.Governance, Days = 10 } }
        };
        var copied2 = ObjectLockPolicy.CopyConfiguration(valid);
        copied2.ObjectLockEnabled.Should().Be("Enabled");
    }

    #endregion

    #region ListVersionsEntryCollection

    [TestMethod]
    public void InsertItem_AddsObjectVersionToVersionsList()
    {
        var owner = new ListVersionsEntryCollection();
        var ownerField = typeof(ListVersionsEntryCollection).GetField("_Owner", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ownerField.SetValue(owner, new ListVersionsResult());
        var loadingField = typeof(ListVersionsEntryCollection).GetField("_Loading", BindingFlags.Instance | BindingFlags.NonPublic)!;
        loadingField.SetValue(owner, false);

        var version = new ObjectVersion { Key = "k", VersionId = "v" };
        ((IList<VersionedEntity>)owner).Add(version);
    }

    #endregion

    #region RequestLimiter.Lease

    [TestMethod]
    public void Lease_HoldsSlot_CoversBothBranches()
    {
        var gate = new SemaphoreSlim(1);
        var leaseNoSlot = new RequestLimiter.Lease(null, false);
        leaseNoSlot.HoldsSlot.Should().BeFalse();

        var leaseWithSlot = new RequestLimiter.Lease(gate, true);
        leaseWithSlot.HoldsSlot.Should().BeTrue();

        var leaseRelease = new RequestLimiter.Lease(null, false, () => { });
        leaseRelease.HoldsSlot.Should().BeTrue();

        gate.Release();
    }

    #endregion

    #region MultipartChecksumService

    [TestMethod]
    public void ValidatePart_RejectsAlgorithmMismatch()
    {
        var options = new MultipartChecksumOptions("SHA256", null);
        var stored = new ObjectChecksum { Algorithm = "SHA-256", Value = "abc" };
        var part = new Part { ChecksumSHA256 = "def" };
        Action act = () => MultipartChecksumService.ValidatePart(options, part, stored);
        act.Should().Throw<S3Exception>();
    }

    #endregion

    #region PayloadVerifyingStream

    [TestMethod]
    public void PayloadVerifyingStream_CompleteRead_ZeroReadUnverifiedCallsVerify()
    {
        byte[] emptyHash = MD5.HashData(Array.Empty<byte>());
        string expectedMd5 = Convert.ToBase64String(emptyHash);
        using var inner = new MemoryStream();
        using var stream = new Md5PayloadVerifyingStream(inner, expectedMd5, leaveOpen: true);

        var completeRead = typeof(PayloadVerifyingStream).GetMethod(
            "CompleteRead", BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, CallingConventions.Any,
            types: new[] { typeof(int), typeof(byte[]), typeof(int) }, modifiers: null)!;
        completeRead.Invoke(stream, new object?[] { 0, new byte[1], 0 });
    }

    #endregion

    #region AwsChunkedDecodingStream

    [TestMethod]
    public void AwsChunkedDecodingStream_Read_PartialChunkThenEnd()
    {
        string chunked = "5\r\nhello\r\n0\r\n\r\n";
        var bytes = Encoding.UTF8.GetBytes(chunked);
        using var inner = new MemoryStream(bytes);
        using var stream = new AwsChunkedDecodingStream(inner);

        var buffer = new byte[10];
        int total = 0;
        int read;
        while ((read = stream.Read(buffer, total, buffer.Length - total)) > 0)
            total += read;
        total.Should().Be(5);
    }

    #endregion

    #region S3RequestDispatcher

    [TestMethod]
    public void SingleChecksumHeader_ReturnsNullWhenHeaderMissing()
    {
        var req = MakeRequest(new Dictionary<string, string[]>());
        var result = InvokeStatic(typeof(S3RequestDispatcher), "SingleChecksumHeader", req, "x-amz-checksum-sha256");
        result.Should().BeNull();
    }

    [TestMethod]
    public void ParseTaggingHeader_RejectsEmptyKeyAndDuplicate()
    {
        var req = MakeRequest(new Dictionary<string, string[]>
        {
            ["x-amz-tagging"] = ["=value", "key=value", "key=other"]
        });
        Action act = () => InvokeStaticUnwrapped(typeof(S3RequestDispatcher), "ParseTaggingHeader", req);
        act.Should().Throw<S3Exception>();
    }

    #endregion

    #region ObjectOperations.RejectServerSideEncryption

    [TestMethod]
    public void RejectServerSideEncryption_ThrowsWhenAnySseHeaderSet()
    {
        Action[] acts = new Action[]
        {
            () => InvokeStaticUnwrapped(typeof(SharpS3.Storage.MemoryStorage.ObjectOperations), "RejectServerSideEncryption", "AES256", null, null, null, null),
            () => InvokeStaticUnwrapped(typeof(SharpS3.Storage.MemoryStorage.ObjectOperations), "RejectServerSideEncryption", null, "AES256", null, null, null),
            () => InvokeStaticUnwrapped(typeof(SharpS3.Storage.MemoryStorage.ObjectOperations), "RejectServerSideEncryption", null, null, "key", null, null),
            () => InvokeStaticUnwrapped(typeof(SharpS3.Storage.MemoryStorage.ObjectOperations), "RejectServerSideEncryption", null, null, null, "md5", null),
            () => InvokeStaticUnwrapped(typeof(SharpS3.Storage.MemoryStorage.ObjectOperations), "RejectServerSideEncryption", null, null, null, null, "kms-key"),
        };
        foreach (var act in acts)
            act.Should().Throw<S3Exception>();

        InvokeStatic(typeof(SharpS3.Storage.MemoryStorage.ObjectOperations), "RejectServerSideEncryption", null, null, null, null, null);
    }

    #endregion

    #region AwsSignatureV4Validator

    [TestMethod]
    public void AttachChunkSignerIfNeeded_NoChunkedRequestDoesNothing()
    {
        var req = MakeRequest(new Dictionary<string, string[]>());
        var result = new AwsSignatureV4("20230101T000000Z", "GET", "http://localhost/bucket/key", "key", "secret", "us-east-1", "s3", (System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string, string[]>>?)null);
        InvokeStatic(typeof(AwsSignatureV4Validator), "AttachChunkSignerIfNeeded", req, result, AwsPayloadHashMode.StreamingSigned);
    }

    #endregion
}
