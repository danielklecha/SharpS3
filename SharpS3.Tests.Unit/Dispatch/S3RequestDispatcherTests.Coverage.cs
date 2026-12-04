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
using SharpS3.Dispatch;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.CallbackStorage;
using SharpS3.Storage.MemoryStorage;
using SharpS3.Storage.FileStorage;

public partial class S3RequestDispatcherTests
{
    private static S3Request BuildRequest(
        string method,
        string path,
        Dictionary<string, string>? query = null,
        Dictionary<string, string[]>? headers = null,
        Stream? body = null,
        SharpS3Settings? settings = null)
    {
        return new S3Request(
            method,
            path,
            query ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            headers ?? new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase),
            body ?? Stream.Null,
            settings);
    }

    private static Stream StringToStreamCoverage(string str)
    {
        return new MemoryStream(Encoding.UTF8.GetBytes(str));
    }

    private class NonS3GenericRequest : IS3Request
    {
        public string RequestId => "req-id";
        public string TraceId => "trace-id";
        public string HttpMethod => "GET";
        public string RawPath => "/";
        public S3RequestType RequestType => S3RequestType.ServiceExists;
        public S3RequestStyle RequestStyle => S3RequestStyle.PathStyle;
        public string? Bucket => null;
        public string? Key => null;
        public string? AccessKey => null;
        public S3SignatureVersion SignatureVersion => S3SignatureVersion.Unknown;
        public IReadOnlyDictionary<string, string[]> Headers => new Dictionary<string, string[]>();
        public IReadOnlyDictionary<string, string> QueryParameters => new Dictionary<string, string>();
        public Stream BodyStream => Stream.Null;
        public object? Metadata { get; set; }
        public void Dispose() { }
    }

    private class CustomMetadataBackend : InMemoryStorageBackend, IS3StorageBackend, IS3GetObjectMetadataService
    {
        private readonly ObjectMetadata? _metadataToReturn;

        public CustomMetadataBackend(ObjectMetadata? metadataToReturn)
        {
            _metadataToReturn = metadataToReturn;
        }

        IS3GetObjectMetadataService? IS3StorageBackend.GetObjectMetadataService => this;

        public Task<ObjectMetadata?> GetObjectMetadataAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_metadataToReturn);
        }
    }

    #region Constructor & Basic Dispatch Tests (Lines 40, 50)

    [TestMethod]
    public void Constructor_NullBackend_ThrowsArgumentNullException()
    {
        Action act = () => new S3RequestDispatcher(null!);
        act.Should().Throw<ArgumentNullException>().WithParameterName("backend");
    }

    [TestMethod]
    public void Constructor_NullSettings_UsesDefaultSettings_And_ExposesProperties()
    {
        var backend = new InMemoryStorageBackend();
        var dispatcher = new S3RequestDispatcher(backend, null);

        dispatcher.Backend.Should().BeSameAs(backend);
        dispatcher.Settings.Should().NotBeNull();
        dispatcher.Settings.EnableSignatures.Should().BeTrue();
        dispatcher.Settings.ValidateSignaturesBeforePreRequestHandler.Should().BeTrue();
    }

    [TestMethod]
    public async Task DispatchAsync_NonS3Request_ThrowsArgumentException()
    {
        var backend = new InMemoryStorageBackend();
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());

        var act = async () => await dispatcher.DispatchAsync(new NonS3GenericRequest());
        (await act.Should().ThrowAsync<ArgumentException>())
            .WithMessage("*Request must be of type S3Request*");
    }

    #endregion

    #region Standard Response Headers Branches (Lines 145, 149)

    [TestMethod]
    public async Task ApplyStandardResponseHeaders_RequestId_And_TraceId_Branches()
    {
        var backend = new InMemoryStorageBackend();
        var settings = new SharpS3Settings { EnableSignatures = false };

        // 1. When preResponse already has x-amz-request-id and x-amz-id-2, dispatcher should NOT overwrite them
        settings.PreRequestHandler = req =>
        {
            var r = new S3ServerResponse { StatusCode = 200 };
            r.Headers["x-amz-request-id"] = "pre-existing-request-id";
            r.Headers["x-amz-id-2"] = "pre-existing-trace-id";
            return Task.FromResult<S3ServerResponse?>(r);
        };

        var dispatcher = new S3RequestDispatcher(backend, settings);
        var req1 = BuildRequest("GET", "/");
        req1.RequestId = "new-request-id";
        req1.TraceId = "new-trace-id";

        var resp1 = await dispatcher.DispatchAsync(req1);
        resp1.Headers["x-amz-request-id"].Should().Be("pre-existing-request-id");
        resp1.Headers["x-amz-id-2"].Should().Be("pre-existing-trace-id");

        // 2. Normal dispatch where response does NOT have headers -> headers are added from req
        settings.PreRequestHandler = null;
        var req2 = BuildRequest("GET", "/");
        req2.RequestType = S3RequestType.ServiceExists;
        req2.RequestId = "fresh-request-id";
        req2.TraceId = "fresh-trace-id";

        var resp2 = await dispatcher.DispatchAsync(req2);
        resp2.Headers["x-amz-request-id"].Should().Be("fresh-request-id");
        resp2.Headers["x-amz-id-2"].Should().Be("fresh-trace-id");

        // 3. Request without RequestId and TraceId -> headers are not added
        var req3 = BuildRequest("GET", "/");
        req3.RequestType = S3RequestType.ServiceExists;
        req3.RequestId = null!;
        req3.TraceId = null!;

        var resp3 = await dispatcher.DispatchAsync(req3);
        resp3.Headers.ContainsKey("x-amz-request-id").Should().BeFalse();
        resp3.Headers.ContainsKey("x-amz-id-2").Should().BeFalse();
    }

    #endregion

    #region Missing / Empty Bucket Validation Tests (Lines 204, 210, 226, 232, 238, 244, 250, 262, 268, 274, 282, 293, 301, 307, 315, 321, 327, 447)

    [TestMethod]
    public async Task BucketOperations_EmptyOrNullBucket_ThrowsNoSuchBucket()
    {
        var backend = new InMemoryStorageBackend();
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());

        var bucketOperations = new[]
        {
            S3RequestType.BucketExists,
            S3RequestType.BucketDelete,
            S3RequestType.BucketRead,
            S3RequestType.BucketReadLocation,
            S3RequestType.BucketReadVersions,
            S3RequestType.BucketReadMultipartUploads,
            S3RequestType.BucketReadAcl,
            S3RequestType.BucketWriteAcl,
            S3RequestType.BucketDeleteAcl,
            S3RequestType.BucketReadTags,
            S3RequestType.BucketWriteTags,
            S3RequestType.BucketDeleteTags,
            S3RequestType.BucketReadVersioning,
            S3RequestType.BucketWriteVersioning,
            S3RequestType.BucketReadWebsite,
            S3RequestType.BucketWriteWebsite,
            S3RequestType.BucketDeleteWebsite,
            S3RequestType.BucketReadLogging,
            S3RequestType.BucketWriteLogging,
            S3RequestType.ObjectDeleteMultiple
        };

        foreach (var op in bucketOperations)
        {
            // Empty bucket string
            var reqEmpty = BuildRequest("GET", "/");
            reqEmpty.RequestType = op;
            reqEmpty.Bucket = string.Empty;

            var actEmpty = async () => await dispatcher.DispatchAsync(reqEmpty);
            (await actEmpty.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket, $"operation {op} should throw NoSuchBucket on empty bucket");

            // Null bucket string
            var reqNull = BuildRequest("GET", "/");
            reqNull.RequestType = op;
            reqNull.Bucket = null;

            var actNull = async () => await dispatcher.DispatchAsync(reqNull);
            (await actNull.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.NoSuchBucket, $"operation {op} should throw NoSuchBucket on null bucket");
        }
    }

    #endregion

    #region ObjectExists Metadata & ContentType Branches (Lines 344, 351)

    [TestMethod]
    public async Task ObjectExists_Metadata_ContentType_And_HeaderPrefix_Branches()
    {
        // 1. Metadata with ContentType == null, and mixed metadata keys (one with x-amz-meta- and one without)
        var owner = new Owner("owner-id", "owner-name");
        var mdWithPrefixes = new ObjectMetadata("file.bin", DateTime.UtcNow, "\"etag123\"", 100, owner)
        {
            ContentType = null
        };
        mdWithPrefixes.Metadata["x-amz-meta-already-prefixed"] = "value1";
        mdWithPrefixes.Metadata["custom-key"] = "value2";

        var backend1 = new CustomMetadataBackend(mdWithPrefixes);
        var dispatcher1 = new S3RequestDispatcher(backend1, TestSharpS3Settings.Unsigned());

        var reqHead1 = BuildRequest("HEAD", "/mybucket/file.bin");
        reqHead1.RequestType = S3RequestType.ObjectExists;
        reqHead1.Bucket = "mybucket";
        reqHead1.Key = "file.bin";

        var respHead1 = await dispatcher1.DispatchAsync(reqHead1);
        respHead1.StatusCode.Should().Be(200);
        // Line 344: ContentType is null -> defaults to ContentTypeOctetStream
        respHead1.Headers["Content-Type"].Should().Be(Constants.ContentTypeOctetStream);
        // Line 351: StartsWith x-amz-meta- true branch
        respHead1.Headers["x-amz-meta-already-prefixed"].Should().Be("value1");
        // Line 351: StartsWith x-amz-meta- false branch (prepends x-amz-meta-)
        respHead1.Headers["x-amz-meta-custom-key"].Should().Be("value2");

        // 2. Metadata with non-null ContentType and null Metadata dictionary
        var mdWithoutMeta = new ObjectMetadata("file2.bin", DateTime.UtcNow, "\"etag456\"", 200, owner)
        {
            ContentType = "application/json"
        };
        // Reflection to set _Metadata to null
        var metaField = typeof(ObjectMetadata).GetField("_Metadata", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        metaField?.SetValue(mdWithoutMeta, null);

        var backend2 = new CustomMetadataBackend(mdWithoutMeta);
        var dispatcher2 = new S3RequestDispatcher(backend2, TestSharpS3Settings.Unsigned());

        var reqHead2 = BuildRequest("HEAD", "/mybucket/file2.bin");
        reqHead2.RequestType = S3RequestType.ObjectExists;
        reqHead2.Bucket = "mybucket";
        reqHead2.Key = "file2.bin";

        var respHead2 = await dispatcher2.DispatchAsync(reqHead2);
        respHead2.StatusCode.Should().Be(200);
        // Line 344: Non-null ContentType preserved
        respHead2.Headers["Content-Type"].Should().Be("application/json");
    }

    #endregion

    #region OperationLimits on ObjectWrite & UploadPart (Lines 416, 422, 522, 527)

    [TestMethod]
    public async Task ObjectWrite_And_UploadPart_OperationLimits_Branches()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("validbucket", null);

        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            OperationLimits = new OperationLimitsSettings
            {
                MaxPutObjectSize = 100,
                MaxUploadPartSize = 100
            }
        };
        var dispatcher = new S3RequestDispatcher(backend, settings);

        // --- ObjectWrite (PUT Object) ---

        // 1. Line 416: contentLength > MaxPutObjectSize -> throws EntityTooLarge
        var reqPutTooLarge = BuildRequest("PUT", "/validbucket/huge.bin", body: new MemoryStream(new byte[150]));
        reqPutTooLarge.RequestType = S3RequestType.ObjectWrite;
        reqPutTooLarge.Bucket = "validbucket";
        reqPutTooLarge.Key = "huge.bin";
        reqPutTooLarge.DecodedContentLength = 150;

        var actPutTooLarge = async () => await dispatcher.DispatchAsync(reqPutTooLarge);
        (await actPutTooLarge.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);

        // 2. Line 422: MaxPutObjectSize > 0 && req.BodyStream != Stream.Null -> wraps in BoundedReadStream and succeeds
        using var putStreamValid = new MemoryStream(new byte[] { 1, 2, 3, 4 });
        var reqPutValid = BuildRequest("PUT", "/validbucket/valid.bin", body: putStreamValid);
        reqPutValid.RequestType = S3RequestType.ObjectWrite;
        reqPutValid.Bucket = "validbucket";
        reqPutValid.Key = "valid.bin";
        reqPutValid.DecodedContentLength = 4;

        var respPutValid = await dispatcher.DispatchAsync(reqPutValid);
        respPutValid.StatusCode.Should().Be(200);

        // 3. Line 422: MaxPutObjectSize > 0 && req.BodyStream == Stream.Null
        var reqPutNullStream = BuildRequest("PUT", "/validbucket/empty.bin", body: Stream.Null);
        reqPutNullStream.RequestType = S3RequestType.ObjectWrite;
        reqPutNullStream.Bucket = "validbucket";
        reqPutNullStream.Key = "empty.bin";
        reqPutNullStream.DecodedContentLength = 0;

        var respPutNullStream = await dispatcher.DispatchAsync(reqPutNullStream);
        respPutNullStream.StatusCode.Should().Be(200);

        // --- ObjectUploadPart ---
        var initMp = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("validbucket", "upload.bin");

        // 4. Line 522: partLength > MaxUploadPartSize -> throws EntityTooLarge
        var reqPartTooLarge = BuildRequest("PUT", $"/validbucket/upload.bin?partNumber=1&uploadId={initMp.UploadId}", body: new MemoryStream(new byte[150]));
        reqPartTooLarge.RequestType = S3RequestType.ObjectUploadPart;
        reqPartTooLarge.Bucket = "validbucket";
        reqPartTooLarge.Key = "upload.bin";
        reqPartTooLarge.UploadId = initMp.UploadId;
        reqPartTooLarge.PartNumber = 1;
        reqPartTooLarge.DecodedContentLength = 150;

        var actPartTooLarge = async () => await dispatcher.DispatchAsync(reqPartTooLarge);
        (await actPartTooLarge.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);

        // 5. Line 527: MaxUploadPartSize > 0 && req.BodyStream != Stream.Null -> wraps in BoundedReadStream and succeeds
        using var partStreamValid = new MemoryStream(new byte[] { 10, 20, 30 });
        var reqPartValid = BuildRequest("PUT", $"/validbucket/upload.bin?partNumber=1&uploadId={initMp.UploadId}", body: partStreamValid);
        reqPartValid.RequestType = S3RequestType.ObjectUploadPart;
        reqPartValid.Bucket = "validbucket";
        reqPartValid.Key = "upload.bin";
        reqPartValid.UploadId = initMp.UploadId;
        reqPartValid.PartNumber = 1;
        reqPartValid.DecodedContentLength = 3;

        var respPartValid = await dispatcher.DispatchAsync(reqPartValid);
        respPartValid.StatusCode.Should().Be(200);

        // 6. Line 527: MaxUploadPartSize > 0 && req.BodyStream == Stream.Null
        var reqPartNullStream = BuildRequest("PUT", $"/validbucket/upload.bin", query: new Dictionary<string, string> { ["partNumber"] = "2", ["uploadId"] = initMp.UploadId }, body: Stream.Null);
        reqPartNullStream.RequestType = S3RequestType.ObjectUploadPart;
        reqPartNullStream.Bucket = "validbucket";
        reqPartNullStream.Key = "upload.bin";
        reqPartNullStream.UploadId = initMp.UploadId;
        reqPartNullStream.PartNumber = 2;
        reqPartNullStream.DecodedContentLength = 0;

        var respPartNullStream = await dispatcher.DispatchAsync(reqPartNullStream);
        respPartNullStream.StatusCode.Should().Be(200);

        // 7. OperationLimits is null -> limits checking skipped for ObjectWrite and ObjectUploadPart
        var settingsNullLimits = new SharpS3Settings { EnableSignatures = false, OperationLimits = null! };
        var dispatcherNullLimits = new S3RequestDispatcher(backend, settingsNullLimits);

        using var putStreamNullLimits = new MemoryStream(new byte[] { 1, 2, 3 });
        var reqPutNullLimits = BuildRequest("PUT", "/validbucket/nolimits.bin", body: putStreamNullLimits);
        reqPutNullLimits.RequestType = S3RequestType.ObjectWrite;
        reqPutNullLimits.Bucket = "validbucket";
        reqPutNullLimits.Key = "nolimits.bin";
        reqPutNullLimits.DecodedContentLength = 3;

        var respPutNullLimits = await dispatcherNullLimits.DispatchAsync(reqPutNullLimits);
        respPutNullLimits.StatusCode.Should().Be(200);

        using var partStreamNullLimits = new MemoryStream(new byte[] { 4, 5, 6 });
        var reqPartNullLimits = BuildRequest("PUT", "/validbucket/upload.bin", query: new Dictionary<string, string> { ["partNumber"] = "3", ["uploadId"] = initMp.UploadId }, body: partStreamNullLimits);
        reqPartNullLimits.RequestType = S3RequestType.ObjectUploadPart;
        reqPartNullLimits.Bucket = "validbucket";
        reqPartNullLimits.Key = "upload.bin";
        reqPartNullLimits.UploadId = initMp.UploadId;
        reqPartNullLimits.PartNumber = 3;
        reqPartNullLimits.DecodedContentLength = 3;

        var respPartNullLimits = await dispatcherNullLimits.DispatchAsync(reqPartNullLimits);
        respPartNullLimits.StatusCode.Should().Be(200);
    }

    #endregion

    #region Telemetry-Active Branches (Lines 73, 127, 139, 169, 363, 387, 427, 532)

    [TestMethod]
    public async Task Telemetry_Active_Execution_And_Exception_Paths()
    {
        using var actListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(actListener);

        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("validbucket", null);
        await backend.PutObjectService!.PutObjectAsync("validbucket", "sample.txt", new MemoryStream(Encoding.UTF8.GetBytes("hello world")), 11, "text/plain");

        var telemetrySettings = new S3ServerTelemetrySettings { EnableTraces = true, EnableMetrics = true };
        var settings = new SharpS3Settings { EnableSignatures = false };
        using var telemetry = new S3ServerTelemetry(telemetrySettings, () => settings, () => true);
        var dispatcher = new S3RequestDispatcher(backend, settings);

        // 1. Normal requests with active RequestTelemetry
        var rt = telemetry.BeginRequest()!;
        RequestTelemetry.Current = rt;
        try
        {
            // Lines 169 (StartCallback), 139 (Complete)
            var reqService = BuildRequest("GET", "/");
            reqService.Telemetry = rt;
            reqService.RequestType = S3RequestType.ServiceExists;
            var respService = await dispatcher.DispatchAsync(reqService);
            respService.StatusCode.Should().Be(200);

            // Line 363: ObjectRead -> rt.RecordObjectSize(objPayload.ContentLength)
            var reqGet = BuildRequest("GET", "/validbucket/sample.txt");
            reqGet.Telemetry = telemetry.BeginRequest();
            reqGet.RequestType = S3RequestType.ObjectRead;
            reqGet.Bucket = "validbucket";
            reqGet.Key = "sample.txt";
            var respGet = await dispatcher.DispatchAsync(reqGet);
            respGet.StatusCode.Should().Be(200);

            // Line 387: ObjectReadRange -> rt.RecordObjectSize(rangePayload.ContentLength)
            var reqRange = BuildRequest("GET", "/validbucket/sample.txt");
            reqRange.Telemetry = telemetry.BeginRequest();
            reqRange.RequestType = S3RequestType.ObjectReadRange;
            reqRange.Bucket = "validbucket";
            reqRange.Key = "sample.txt";
            reqRange.RangeStart = 0;
            reqRange.RangeEnd = 4;
            var respRange = await dispatcher.DispatchAsync(reqRange);
            respRange.StatusCode.Should().Be(206);

            // Line 427: ObjectWrite -> rt.RecordObjectSize(contentLength)
            var reqPut = BuildRequest("PUT", "/validbucket/new.bin", body: new MemoryStream(new byte[] { 1, 2, 3 }));
            reqPut.Telemetry = telemetry.BeginRequest();
            reqPut.RequestType = S3RequestType.ObjectWrite;
            reqPut.Bucket = "validbucket";
            reqPut.Key = "new.bin";
            reqPut.DecodedContentLength = 3;
            var respPut = await dispatcher.DispatchAsync(reqPut);
            respPut.StatusCode.Should().Be(200);

            // Line 532: ObjectUploadPart -> rt.RecordObjectSize(partLength)
            var initMp = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("validbucket", "upload.bin");
            var reqPart = BuildRequest("PUT", "/validbucket/upload.bin", query: new Dictionary<string, string> { ["partNumber"] = "1", ["uploadId"] = initMp.UploadId }, body: new MemoryStream(new byte[] { 1, 2 }));
            reqPart.Telemetry = telemetry.BeginRequest();
            reqPart.RequestType = S3RequestType.ObjectUploadPart;
            reqPart.Bucket = "validbucket";
            reqPart.Key = "upload.bin";
            reqPart.UploadId = initMp.UploadId;
            reqPart.PartNumber = 1;
            reqPart.DecodedContentLength = 2;
            var respPart = await dispatcher.DispatchAsync(reqPart);
            respPart.StatusCode.Should().Be(200);

            // Line 127: Exception inside InternalDispatchAsync -> rt.MarkException
            var reqMissingKey = BuildRequest("GET", "/validbucket/missing.txt");
            reqMissingKey.Telemetry = telemetry.BeginRequest();
            reqMissingKey.RequestType = S3RequestType.ObjectRead;
            reqMissingKey.Bucket = "validbucket";
            reqMissingKey.Key = "missing.txt";
            var actMissingKey = async () => await dispatcher.DispatchAsync(reqMissingKey);
            await actMissingKey.Should().ThrowAsync<Exception>();
        }
        finally
        {
            RequestTelemetry.Current = null;
        }

        // 2. Line 73: Signature validation with active RequestTelemetry (Success path)
        settings.EnableSignatures = true;
        settings.IsAnonymousRequestAllowedAsync = _ => Task.FromResult(true);
        var rtSigSuccess = telemetry.BeginRequest()!;
        RequestTelemetry.Current = rtSigSuccess;
        try
        {
            var reqSig = BuildRequest("GET", "/validbucket/sample.txt");
            reqSig.Telemetry = rtSigSuccess;
            reqSig.RequestType = S3RequestType.ObjectRead;
            reqSig.Bucket = "validbucket";
            reqSig.Key = "sample.txt";
            reqSig.AccessKey = "test-key";
            reqSig.IsSignatureValidated = false;
            await backend.SetObjectAclService!.SetObjectAclAsync("validbucket", "sample.txt",
                new AccessControlPolicy(new Owner("owner", "owner"), new AccessControlList(new List<Grant>
                {
                    new Grant(new Group { URI = "http://acs.amazonaws.com/groups/global/AllUsers" }, PermissionEnum.Read)
                })));

            var respSig = await dispatcher.DispatchAsync(reqSig);
            respSig.StatusCode.Should().Be(200);
            reqSig.IsSignatureValidated.Should().BeTrue();
            reqSig.AccessKey.Should().BeNull("unsigned identity claims must not survive anonymous authentication");
        }
        finally
        {
            RequestTelemetry.Current = null;
        }

        // 3. Line 73: Signature validation with active RequestTelemetry (Failure path -> TelemetryStage.Fail)
        settings.EnableSignatures = true;
        settings.IsAnonymousRequestAllowedAsync = null; // No anonymous allowed -> ValidateSignatureAsync throws AccessDenied
        var rtSigFail = telemetry.BeginRequest()!;
        RequestTelemetry.Current = rtSigFail;
        try
        {
            var reqSigFail = BuildRequest("GET", "/validbucket/sample.txt");
            reqSigFail.Telemetry = rtSigFail;
            reqSigFail.RequestType = S3RequestType.ObjectRead;
            reqSigFail.Bucket = "validbucket";
            reqSigFail.Key = "sample.txt";
            reqSigFail.IsSignatureValidated = false;

            var actSigFail = async () => await dispatcher.DispatchAsync(reqSigFail);
            (await actSigFail.Should().ThrowAsync<S3Exception>())
                .Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
        }
        finally
        {
            RequestTelemetry.Current = null;
        }
    }

    #endregion

    #region ReadBodyStringAsync & DeserializeXmlPayload Branches (Lines 640, 646, 696)

    [TestMethod]
    public async Task ReadBodyStringAsync_OperationLimits_MaxXmlPayloadSize_Branches()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("validbucket", null);

        // 1. Line 640: MaxXmlPayloadSize configured in OperationLimits
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            OperationLimits = new OperationLimitsSettings
            {
                MaxXmlPayloadSize = 50
            }
        };
        var dispatcher = new S3RequestDispatcher(backend, settings);

        // Payload > 50 bytes -> ReadBodyStringAsync throws EntityTooLarge
        string bigXml = "<Tagging><TagSet>" + new string('x', 60) + "</TagSet></Tagging>";
        using var bigStream = StringToStreamCoverage(bigXml);
        var reqBig = BuildRequest("PUT", "/validbucket", new() { ["tagging"] = "" }, body: bigStream);
        reqBig.RequestType = S3RequestType.BucketWriteTags;
        reqBig.Bucket = "validbucket";

        var actBig = async () => await dispatcher.DispatchAsync(reqBig);
        (await actBig.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);

        // 2. Line 643: OperationLimits is null -> falls back to default 10MB
        var settingsNullLimits = new SharpS3Settings { EnableSignatures = false, OperationLimits = null! };
        var dispatcherNullLimits = new S3RequestDispatcher(backend, settingsNullLimits);
        using var validStream = StringToStreamCoverage("<Tagging><TagSet><Tag><Key>k</Key><Value>v</Value></Tag></TagSet></Tagging>");
        var reqNullLimits = BuildRequest("PUT", "/validbucket", new() { ["tagging"] = "" }, body: validStream);
        reqNullLimits.RequestType = S3RequestType.BucketWriteTags;
        reqNullLimits.Bucket = "validbucket";

        var respNullLimits = await dispatcherNullLimits.DispatchAsync(reqNullLimits);
        respNullLimits.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task ReadBodyStringAsync_NullOrStreamNull_ReturnsEmptyString()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("validbucket", null);

        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());

        // An empty ACL body without ACL headers must be rejected instead of wiping all grants.
        var reqEmpty = BuildRequest("PUT", "/validbucket", new() { ["acl"] = "" }, body: Stream.Null);
        reqEmpty.RequestType = S3RequestType.BucketWriteAcl;
        reqEmpty.Bucket = "validbucket";
        (await FluentActions.Awaiting(() => dispatcher.DispatchAsync(reqEmpty)).Should().ThrowAsync<S3Exception>())
            .Which.Error!.Code.Should().Be(ErrorCode.MissingSecurityHeader);

        var cannedPrivate = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { ["x-amz-acl"] = new[] { "private" } };
        var reqStreamNull = BuildRequest("PUT", "/validbucket", new() { ["acl"] = "" }, headers: cannedPrivate, body: Stream.Null);
        reqStreamNull.RequestType = S3RequestType.BucketWriteAcl;
        reqStreamNull.Bucket = "validbucket";

        var respStreamNull = await dispatcher.DispatchAsync(reqStreamNull);
        respStreamNull.StatusCode.Should().Be(200);

        // Line 649: stream == null in BucketWriteAcl
        var reqNullStream = BuildRequest("PUT", "/validbucket", new() { ["acl"] = "" }, headers: cannedPrivate);
        typeof(S3Request).GetProperty(nameof(S3Request.BodyStream))!.SetValue(reqNullStream, null);
        reqNullStream.RequestType = S3RequestType.BucketWriteAcl;
        reqNullStream.Bucket = "validbucket";

        var respNullStream = await dispatcher.DispatchAsync(reqNullStream);
        respNullStream.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task DeserializeXmlPayload_MalformedXml_ThrowsMalformedXML()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("validbucket", null);
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());

        // Line 696: Malformed XML throws S3Exception with ErrorCode.MalformedXML
        using var malformedStream = StringToStreamCoverage("<Tagging><BrokenXml>");
        var reqMalformed = BuildRequest("PUT", "/validbucket", new() { ["tagging"] = "" }, body: malformedStream);
        reqMalformed.RequestType = S3RequestType.BucketWriteTags;
        reqMalformed.Bucket = "validbucket";

        var actMalformed = async () => await dispatcher.DispatchAsync(reqMalformed);
        (await actMalformed.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.MalformedXML);
    }

    #endregion

    #region Security-Remediation-Dispatcher-Tests

    private sealed class TempFileBackend : IDisposable
    {
        public FileSystemStorageBackend Backend { get; }
        public string TempDir { get; }

        public TempFileBackend()
        {
            TempDir = Path.Combine(Path.GetTempPath(), "SharpS3_DispSec_" + Guid.NewGuid().ToString("N"));
            Backend = new FileSystemStorageBackend(Path.Combine(TempDir, "storage"), Path.Combine(TempDir, "staging"));
        }

        public void Dispose()
        {
            try { Directory.Delete(TempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task MultipartUpload_CrossTenant_BucketMismatch_ThrowsNoSuchUpload()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        await fileBackend.CreateBucketService!.CreateBucketAsync("tenant-a", null);
        await fileBackend.CreateBucketService!.CreateBucketAsync("tenant-b", null);

        var init = await fileBackend.CreateMultipartUploadService!.CreateMultipartUploadAsync("tenant-a", "secret.doc");

        using var partData = new MemoryStream(new byte[] { 1, 2, 3 });

        // Attempting to upload a part targeting tenant-b with tenant-a's uploadId
        Func<Task> actPart = async () => await fileBackend.UploadPartService!.UploadPartAsync("tenant-b", "secret.doc", init.UploadId, 1, partData, 3);
        (await actPart.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        // Attempting to complete upload in tenant-b
        Func<Task> actComplete = async () => await fileBackend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("tenant-b", "secret.doc", init.UploadId, new CompleteMultipartUpload());
        (await actComplete.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);

        // Attempting to abort upload in tenant-b
        Func<Task> actAbort = async () => await fileBackend.AbortMultipartUploadService!.AbortMultipartUploadAsync("tenant-b", "secret.doc", init.UploadId);
        (await actAbort.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NoSuchUpload);
    }

    [TestMethod]
    public async Task MultipartUpload_InvalidPartNumber_ThrowsInvalidArgument()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        await fileBackend.CreateBucketService!.CreateBucketAsync("mybucket", null);
        var init = await fileBackend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mybucket", "data.bin");

        using var data = new MemoryStream(new byte[] { 1 });

        // Part number 0
        Func<Task> actZero = async () => await fileBackend.UploadPartService!.UploadPartAsync("mybucket", "data.bin", init.UploadId, 0, data, 1);
        (await actZero.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);

        // Negative part number
        Func<Task> actNeg = async () => await fileBackend.UploadPartService!.UploadPartAsync("mybucket", "data.bin", init.UploadId, -1, data, 1);
        (await actNeg.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);

        // Part number > 10000
        Func<Task> actHigh = async () => await fileBackend.UploadPartService!.UploadPartAsync("mybucket", "data.bin", init.UploadId, 10001, data, 1);
        (await actHigh.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
    }

    [TestMethod]
    public async Task MultipartUpload_Complete_PartValidation_OrderingAndMissingPart()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        await fileBackend.CreateBucketService!.CreateBucketAsync("mybucket", null);
        var init = await fileBackend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mybucket", "ordered.bin");

        using var p1 = new MemoryStream(new byte[] { 1, 2 });
        string etag1 = await fileBackend.UploadPartService!.UploadPartAsync("mybucket", "ordered.bin", init.UploadId, 1, p1, 2);
        using var p2 = new MemoryStream(new byte[] { 3, 4 });
        string etag2 = await fileBackend.UploadPartService!.UploadPartAsync("mybucket", "ordered.bin", init.UploadId, 2, p2, 2);

        // Non-ascending order in CompleteMultipartUpload
        var badOrder = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new Part { PartNumber = 2, ETag = etag2 },
                new Part { PartNumber = 1, ETag = etag1 }
            }
        };

        Func<Task> actOrder = async () => await fileBackend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("mybucket", "ordered.bin", init.UploadId, badOrder);
        (await actOrder.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidPartOrder);

        // Missing part
        var missingPart = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new Part { PartNumber = 1, ETag = etag1 },
                new Part { PartNumber = 3, ETag = etag2 }
            }
        };

        Func<Task> actMissing = async () => await fileBackend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("mybucket", "ordered.bin", init.UploadId, missingPart);
        (await actMissing.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidPart);
    }

    [TestMethod]
    public async Task MultipartUpload_Complete_ETagMismatch_WhenValidationEnabled_ThrowsInvalidPart()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        fileBackend.ValidatePartETags = true;
        await fileBackend.CreateBucketService!.CreateBucketAsync("mybucket", null);
        var init = await fileBackend.CreateMultipartUploadService!.CreateMultipartUploadAsync("mybucket", "etagcheck.bin");

        using var p1 = new MemoryStream(new byte[] { 1, 2, 3 });
        await fileBackend.UploadPartService!.UploadPartAsync("mybucket", "etagcheck.bin", init.UploadId, 1, p1, 3);

        var badEtag = new CompleteMultipartUpload
        {
            Parts = new List<Part>
            {
                new Part { PartNumber = 1, ETag = "\"mismatched-etag\"" }
            }
        };

        Func<Task> act = async () => await fileBackend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync("mybucket", "etagcheck.bin", init.UploadId, badEtag);
        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidPart);
    }

    [TestMethod]
    public async Task DeleteMultipleObjectsAsync_ErrorRecordedInResult()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        await fileBackend.CreateBucketService!.CreateBucketAsync("del-bucket", null);

        // Exceed the S3 key limit to verify per-item errors are recorded.
        var deleteMultiple = new DeleteMultiple
        {
            Objects = new List<SharpS3.Models.Object>
            {
                new SharpS3.Models.Object(new string('a', 1025))
            }
        };

        var result = await fileBackend.DeleteMultipleObjectsService!.DeleteMultipleObjectsAsync("del-bucket", deleteMultiple);
        result.Errors.Should().NotBeEmpty();
        result.Errors[0].Code.Should().Be(ErrorCode.KeyTooLongError);
    }

    [TestMethod]
    public async Task S3RequestDispatcher_IfMatch_ConditionEvaluation()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        var dispatcher = new S3RequestDispatcher(fileBackend, TestSharpS3Settings.Unsigned());
        await fileBackend.CreateBucketService!.CreateBucketAsync("cond-bucket", null);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("test conditional"));
        string etag = await fileBackend.PutObjectService!.PutObjectAsync("cond-bucket", "file.txt", stream, 16, "text/plain");

        // 1. If-Match with matching ETag succeeds (200 OK)
        var matchReq = new S3Request(
            "GET",
            "/cond-bucket/file.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-match"] = new[] { etag }
            },
            Stream.Null);

        var respMatch = await dispatcher.DispatchAsync(matchReq);
        respMatch.StatusCode.Should().Be(200);

        // 2. If-Match with mismatching ETag throws 412 PreconditionFailed
        var mismatchReq = new S3Request(
            "GET",
            "/cond-bucket/file.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-match"] = new[] { "\"wrong-etag\"" }
            },
            Stream.Null);

        Func<Task> actMismatch = async () => await dispatcher.DispatchAsync(mismatchReq);
        var ex = await actMismatch.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.PreconditionFailed);
    }

    [TestMethod]
    public async Task S3RequestDispatcher_IfNoneMatch_Returns304NotModified()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        var dispatcher = new S3RequestDispatcher(fileBackend, TestSharpS3Settings.Unsigned());
        await fileBackend.CreateBucketService!.CreateBucketAsync("cond-bucket", null);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("test conditional"));
        string etag = await fileBackend.PutObjectService!.PutObjectAsync("cond-bucket", "cached.txt", stream, 16, "text/plain");

        var ifNoneMatchReq = new S3Request(
            "GET",
            "/cond-bucket/cached.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-none-match"] = new[] { etag }
            },
            Stream.Null);

        var resp = await dispatcher.DispatchAsync(ifNoneMatchReq);
        resp.StatusCode.Should().Be(304);
    }

    [TestMethod]
    public async Task S3RequestDispatcher_IfModifiedSince_Returns304NotModified()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        var dispatcher = new S3RequestDispatcher(fileBackend, TestSharpS3Settings.Unsigned());
        await fileBackend.CreateBucketService!.CreateBucketAsync("cond-bucket", null);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("test conditional"));
        await fileBackend.PutObjectService!.PutObjectAsync("cond-bucket", "date.txt", stream, 16, "text/plain");

        // If-Modified-Since with a future date -> 304 Not Modified
        string futureDate = DateTime.UtcNow.AddDays(1).ToString("r");
        var ifModReq = new S3Request(
            "GET",
            "/cond-bucket/date.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-modified-since"] = new[] { futureDate }
            },
            Stream.Null);

        var resp = await dispatcher.DispatchAsync(ifModReq);
        resp.StatusCode.Should().Be(304);
    }

    [TestMethod]
    public async Task S3RequestDispatcher_CORS_AllowedOrigins_Restricted()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            EmitCorsHeaders = true,
            AllowedCorsOrigins = new List<string> { "https://trusted.app.com" }
        };
        var dispatcher = new S3RequestDispatcher(fileBackend, settings);
        await fileBackend.CreateBucketService!.CreateBucketAsync("cors-bucket", null);

        // 1. Trusted origin -> reflected in header
        var reqTrusted = new S3Request(
            "HEAD",
            "/cors-bucket",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["origin"] = new[] { "https://trusted.app.com" }
            },
            Stream.Null,
            settings);

        var respTrusted = await dispatcher.DispatchAsync(reqTrusted);
        respTrusted.Headers["Access-Control-Allow-Origin"].Should().Be("https://trusted.app.com");

        // 2. Untrusted origin -> Access-Control-Allow-Origin omitted
        var reqUntrusted = new S3Request(
            "HEAD",
            "/cors-bucket",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["origin"] = new[] { "https://evil.attacker.com" }
            },
            Stream.Null,
            settings);

        var respUntrusted = await dispatcher.DispatchAsync(reqUntrusted);
        respUntrusted.Headers.ContainsKey("Access-Control-Allow-Origin").Should().BeFalse();
    }

    [TestMethod]
    public async Task Dispatcher_Head_And_Range_304_NotModified()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        var settings = new SharpS3Settings { EnableSignatures = false };
        var dispatcher = new S3RequestDispatcher(fileBackend, settings);

        await fileBackend.CreateBucketService!.CreateBucketAsync("cache-bucket", null);
        using var data = new MemoryStream(new byte[] { 1, 2, 3, 4, 5 });
        string etag = await fileBackend.PutObjectService!.PutObjectAsync("cache-bucket", "cached.txt", data, 5, "text/plain");

        // 1. HEAD request with matching If-None-Match -> 304
        var headReq = new S3Request(
            "HEAD",
            "/cache-bucket/cached.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-none-match"] = new[] { etag }
            },
            Stream.Null,
            settings);

        var headResp = await dispatcher.DispatchAsync(headReq);
        headResp.StatusCode.Should().Be(304);

        // 2. GET byte-range request with matching If-None-Match -> 304
        var rangeReq = new S3Request(
            "GET",
            "/cache-bucket/cached.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["range"] = new[] { "bytes=0-2" },
                ["if-none-match"] = new[] { etag }
            },
            Stream.Null,
            settings);

        var rangeResp = await dispatcher.DispatchAsync(rangeReq);
        rangeResp.StatusCode.Should().Be(304);

        // 3. GET byte-range request with mismatching If-Match -> 412 and disposes payload stream
        var rangeMismatchReq = new S3Request(
            "GET",
            "/cache-bucket/cached.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["range"] = new[] { "bytes=0-2" },
                ["if-match"] = new[] { "\"mismatched-etag\"" }
            },
            Stream.Null,
            settings);
        Func<Task> actRangeMismatch = async () => await dispatcher.DispatchAsync(rangeMismatchReq);
        (await actRangeMismatch.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.PreconditionFailed);
    }

    [TestMethod]
    public async Task Dispatcher_HeadNotModified_IncludesVersionId()
    {
        var metadata = new ObjectMetadata("object", DateTime.UtcNow, "\"etag\"", 1, new Owner())
        {
            VersionId = "version-1"
        };
        var dispatcher = new S3RequestDispatcher(new CustomMetadataBackend(metadata), TestSharpS3Settings.Unsigned());
        var request = new S3Request(
            "HEAD", "/bucket/object", new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["if-none-match"] = new[] { "\"etag\"" } }, Stream.Null);

        using var response = await dispatcher.DispatchAsync(request);
        response.StatusCode.Should().Be(304);
        response.Headers["x-amz-version-id"].Should().Be("version-1");
    }

    [TestMethod]
    public async Task Dispatcher_PartNumberBounds_Enforced()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        var settings = new SharpS3Settings { EnableSignatures = false };
        var dispatcher = new S3RequestDispatcher(fileBackend, settings);

        await fileBackend.CreateBucketService!.CreateBucketAsync("bounds-bucket", null);
        var init = await fileBackend.CreateMultipartUploadService!.CreateMultipartUploadAsync("bounds-bucket", "data.bin");

        // ObjectUploadPart with invalid PartNumber = 0
        var reqPartZero = new S3Request(
            "PUT",
            "/bounds-bucket/data.bin?partNumber=0&uploadId=" + init.UploadId,
            new Dictionary<string, string> { ["partNumber"] = "0", ["uploadId"] = init.UploadId },
            new Dictionary<string, string[]> { ["host"] = new[] { "localhost" } },
            Stream.Null,
            settings);
        Func<Task> act1 = async () => await dispatcher.DispatchAsync(reqPartZero);
        (await act1.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);

        // ObjectUploadPartCopy with invalid PartNumber = 10001
        var reqCopyLarge = new S3Request(
            "PUT",
            "/bounds-bucket/data.bin?partNumber=10001&uploadId=" + init.UploadId,
            new Dictionary<string, string> { ["partNumber"] = "10001", ["uploadId"] = init.UploadId },
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-copy-source"] = new[] { "/bounds-bucket/source.bin" }
            },
            Stream.Null,
            settings);
        Func<Task> act2 = async () => await dispatcher.DispatchAsync(reqCopyLarge);
        (await act2.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
    }

    [TestMethod]
    public async Task Dispatcher_ConditionalHeaders_IfUnmodifiedSince_And_IfNoneMatch_NonGet()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        var settings = new SharpS3Settings { EnableSignatures = false };
        var dispatcher = new S3RequestDispatcher(fileBackend, settings);

        await fileBackend.CreateBucketService!.CreateBucketAsync("cond-bucket", null);
        using var data = new MemoryStream(new byte[] { 10, 20 });
        string etag = await fileBackend.PutObjectService!.PutObjectAsync("cond-bucket", "obj.bin", data, 2, "application/octet-stream");

        // If-Unmodified-Since in past (object modified after that) -> 412 PreconditionFailed
        string pastDate = DateTime.UtcNow.AddDays(-1).ToString("r");
        var reqUnmod = new S3Request(
            "GET",
            "/cond-bucket/obj.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-unmodified-since"] = new[] { pastDate }
            },
            Stream.Null,
            settings);
        Func<Task> actUnmod = async () => await dispatcher.DispatchAsync(reqUnmod);
        (await actUnmod.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.PreconditionFailed);

        // If-None-Match on non-GET/HEAD (e.g. PUT) when ETag matches existing object -> 412 PreconditionFailed
        var reqPutMatch = new S3Request(
            "PUT",
            "/cond-bucket/obj.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-none-match"] = new[] { etag }
            },
            Stream.Null,
            settings);
        Func<Task> actPut = async () => await dispatcher.DispatchAsync(reqPutMatch);
        (await actPut.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.PreconditionFailed);

        // If-Unmodified-Since in future -> passes and returns 200
        string futureDate = DateTime.UtcNow.AddDays(1).ToString("r");
        var reqUnmodFuture = new S3Request(
            "GET",
            "/cond-bucket/obj.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-unmodified-since"] = new[] { futureDate }
            },
            Stream.Null,
            settings);
        var respUnmodFuture = await dispatcher.DispatchAsync(reqUnmodFuture);
        respUnmodFuture.StatusCode.Should().Be(200);
        respUnmodFuture.BodyStream?.Dispose();

        // If-None-Match with mismatching ETag on GET -> passes and returns 200
        var reqNoneMatchMismatch = new S3Request(
            "GET",
            "/cond-bucket/obj.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-none-match"] = new[] { "\"other-etag\"" }
            },
            Stream.Null,
            settings);
        var respNoneMatchMismatch = await dispatcher.DispatchAsync(reqNoneMatchMismatch);
        respNoneMatchMismatch.StatusCode.Should().Be(200);
        respNoneMatchMismatch.BodyStream?.Dispose();

        // If-Modified-Since in past on GET -> object was modified, returns 200
        var reqModSincePast = new S3Request(
            "GET",
            "/cond-bucket/obj.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-modified-since"] = new[] { pastDate }
            },
            Stream.Null,
            settings);
        var respModSincePast = await dispatcher.DispatchAsync(reqModSincePast);
        respModSincePast.StatusCode.Should().Be(200);
        respModSincePast.BodyStream?.Dispose();

        // PUT on non-existing object with If-Match -> PreconditionFailed
        var reqPutIfMatchNonExistent = new S3Request(
            "PUT",
            "/cond-bucket/nonexistent.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-match"] = new[] { "\"any-etag\"" }
            },
            Stream.Null,
            settings);
        Func<Task> actPutIfMatch = async () => await dispatcher.DispatchAsync(reqPutIfMatchNonExistent);
        (await actPutIfMatch.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.PreconditionFailed);

        // PUT on existing object with matching If-Match -> Precondition holds, succeeds with 200
        var reqPutIfMatchSuccess = new S3Request(
            "PUT",
            "/cond-bucket/obj.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-match"] = new[] { etag }
            },
            Stream.Null,
            settings);
        var respPutIfMatch = await dispatcher.DispatchAsync(reqPutIfMatchSuccess);
        respPutIfMatch.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task Dispatcher_CopySource_ConditionalHeaders_AllBranches()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        var settings = new SharpS3Settings { EnableSignatures = false };
        var dispatcher = new S3RequestDispatcher(fileBackend, settings);

        await fileBackend.CreateBucketService!.CreateBucketAsync("copysrc-bucket", null);
        using var data = new MemoryStream(new byte[] { 1, 2, 3 });
        string etag = await fileBackend.PutObjectService!.PutObjectAsync("copysrc-bucket", "src.bin", data, 3, "application/octet-stream");

        // 1. CopySourceIfMatch mismatch -> PreconditionFailed
        var reqMatchFail = new S3Request(
            "PUT",
            "/copysrc-bucket/dest1.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-copy-source"] = new[] { "/copysrc-bucket/src.bin" },
                ["x-amz-copy-source-if-match"] = new[] { "\"mismatch-etag\"" }
            },
            Stream.Null,
            settings);
        Func<Task> act1 = async () => await dispatcher.DispatchAsync(reqMatchFail);
        (await act1.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.PreconditionFailed);

        // 2. CopySourceIfUnmodifiedSince in the past -> PreconditionFailed
        var reqUnmodFail = new S3Request(
            "PUT",
            "/copysrc-bucket/dest2.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-copy-source"] = new[] { "/copysrc-bucket/src.bin" },
                ["x-amz-copy-source-if-unmodified-since"] = new[] { DateTime.UtcNow.AddDays(-1).ToString("r") }
            },
            Stream.Null,
            settings);
        Func<Task> act2 = async () => await dispatcher.DispatchAsync(reqUnmodFail);
        (await act2.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.PreconditionFailed);

        // 3. CopySourceIfNoneMatch matches -> PreconditionFailed
        var reqNoneMatchFail = new S3Request(
            "PUT",
            "/copysrc-bucket/dest3.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-copy-source"] = new[] { "/copysrc-bucket/src.bin" },
                ["x-amz-copy-source-if-none-match"] = new[] { etag }
            },
            Stream.Null,
            settings);
        Func<Task> act3 = async () => await dispatcher.DispatchAsync(reqNoneMatchFail);
        (await act3.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.PreconditionFailed);

        // 4. CopySourceIfModifiedSince in the future -> PreconditionFailed
        var reqModSinceFail = new S3Request(
            "PUT",
            "/copysrc-bucket/dest4.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-copy-source"] = new[] { "/copysrc-bucket/src.bin" },
                ["x-amz-copy-source-if-modified-since"] = new[] { DateTime.UtcNow.AddDays(1).ToString("r") }
            },
            Stream.Null,
            settings);
        Func<Task> act4 = async () => await dispatcher.DispatchAsync(reqModSinceFail);
        (await act4.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.PreconditionFailed);

        // 5. Valid copy with all preconditions matching -> Succeeds
        var reqSuccess = new S3Request(
            "PUT",
            "/copysrc-bucket/dest-ok.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-copy-source"] = new[] { "/copysrc-bucket/src.bin" },
                ["x-amz-copy-source-if-match"] = new[] { etag },
                ["x-amz-copy-source-if-unmodified-since"] = new[] { DateTime.UtcNow.AddDays(1).ToString("r") },
                ["x-amz-copy-source-if-none-match"] = new[] { "\"other-etag\"" },
                ["x-amz-copy-source-if-modified-since"] = new[] { DateTime.UtcNow.AddDays(-1).ToString("r") }
            },
            Stream.Null,
            settings);
        var respSuccess = await dispatcher.DispatchAsync(reqSuccess);
        respSuccess.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task S3RequestDispatcher_CorsEmptyOriginHeader_And_EmptyAllowedCorsOrigins()
    {
        var memBackend = new InMemoryStorageBackend();
        // 1. AllowedCorsOrigins == null with Origin header -> covers AllowedCorsOrigins != null being false
        var settingsNullOrigins = new SharpS3Settings
        {
            EnableSignatures = false,
            EmitCorsHeaders = true,
            AllowedCorsOrigins = null
        };
        var dispNull = new S3RequestDispatcher(memBackend, settingsNullOrigins);
        var reqNullOrigins = new S3Request(
            "GET",
            "/",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["origin"] = new[] { "https://client.example.com" }
            },
            Stream.Null,
            settingsNullOrigins);
        var respNull = await dispNull.DispatchAsync(reqNullOrigins);
        respNull.StatusCode.Should().Be(200);
        respNull.Headers["Access-Control-Allow-Origin"].Should().Be("*");

        // 2. AllowedCorsOrigins empty list (Count == 0) and origin header empty array (RetrieveHeaderValue null)
        var settingsEmpty = new SharpS3Settings
        {
            EnableSignatures = false,
            EmitCorsHeaders = true,
            AllowedCorsOrigins = new List<string>()
        };
        var dispatcher = new S3RequestDispatcher(memBackend, settingsEmpty);

        var req = new S3Request(
            "GET",
            "/",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["origin"] = new string[0]
            },
            Stream.Null,
            settingsEmpty);

        var resp = await dispatcher.DispatchAsync(req);
        resp.StatusCode.Should().Be(200);
        resp.Headers.ContainsKey("Access-Control-Allow-Origin").Should().BeTrue();
    }

    [TestMethod]
    public async Task S3RequestDispatcher_ConditionalHeaders_CoverageCompletion()
    {
        var memBackend = new InMemoryStorageBackend();
        var settings = new SharpS3Settings { EnableSignatures = false };
        var dispatcher = new S3RequestDispatcher(memBackend, settings);

        // 1. EvaluateConditionalHeaders with etag == null
        var dummyReq = new S3Request("GET", "/validbucket/k", new Dictionary<string, string>(), new Dictionary<string, string[]> { ["host"] = new[] { "localhost" } }, Stream.Null, settings);
        S3RequestDispatcher.EvaluateConditionalHeaders(dummyReq, null, DateTime.UtcNow, out bool notMod);
        notMod.Should().BeFalse();

        // 2. IfMatch with "*"
        var reqIfMatchStar = new S3Request("GET", "/validbucket/k", new Dictionary<string, string>(), new Dictionary<string, string[]>
        {
            ["host"] = new[] { "localhost" },
            ["if-match"] = new[] { "*" }
        }, Stream.Null, settings);
        S3RequestDispatcher.EvaluateConditionalHeaders(reqIfMatchStar, "\"any-etag\"", DateTime.UtcNow, out bool _);

        // 3. IfNoneMatch with "*"
        var reqIfNoneMatchStar = new S3Request("GET", "/validbucket/k", new Dictionary<string, string>(), new Dictionary<string, string[]>
        {
            ["host"] = new[] { "localhost" },
            ["if-none-match"] = new[] { "*" }
        }, Stream.Null, settings);
        S3RequestDispatcher.EvaluateConditionalHeaders(reqIfNoneMatchStar, "\"any-etag\"", DateTime.UtcNow, out bool notModStar);
        notModStar.Should().BeTrue();

        // 4. IfModifiedSince with HEAD method
        var reqHeadMod = new S3Request("HEAD", "/validbucket/k", new Dictionary<string, string>(), new Dictionary<string, string[]>
        {
            ["host"] = new[] { "localhost" },
            ["if-modified-since"] = new[] { DateTime.UtcNow.AddMinutes(5).ToString("r") }
        }, Stream.Null, settings);
        S3RequestDispatcher.EvaluateConditionalHeaders(reqHeadMod, "\"any-etag\"", DateTime.UtcNow, out bool headNotMod);
        headNotMod.Should().BeTrue();

        // 5. IfModifiedSince with non-GET/HEAD method (PUT)
        var reqPutMod = new S3Request("PUT", "/validbucket/k", new Dictionary<string, string>(), new Dictionary<string, string[]>
        {
            ["host"] = new[] { "localhost" },
            ["if-modified-since"] = new[] { DateTime.UtcNow.AddMinutes(5).ToString("r") }
        }, Stream.Null, settings);
        S3RequestDispatcher.EvaluateConditionalHeaders(reqPutMod, "\"any-etag\"", DateTime.UtcNow, out bool putNotMod);
        putNotMod.Should().BeFalse();

        // 6. EvaluateCopySourceConditionalHeaders with etag == null
        S3RequestDispatcher.EvaluateCopySourceConditionalHeaders(dummyReq, null, DateTime.UtcNow);

        // 7. CopySourceIfMatch with "*"
        var reqCopyMatchStar = new S3Request("PUT", "/validbucket/k", new Dictionary<string, string>(), new Dictionary<string, string[]>
        {
            ["host"] = new[] { "localhost" },
            ["x-amz-copy-source-if-match"] = new[] { "*" }
        }, Stream.Null, settings);
        S3RequestDispatcher.EvaluateCopySourceConditionalHeaders(reqCopyMatchStar, "\"any-etag\"", DateTime.UtcNow);

        // 8. CopySourceIfNoneMatch with "*"
        var reqCopyNoneMatchStar = new S3Request("PUT", "/validbucket/k", new Dictionary<string, string>(), new Dictionary<string, string[]>
        {
            ["host"] = new[] { "localhost" },
            ["x-amz-copy-source-if-none-match"] = new[] { "*" }
        }, Stream.Null, settings);
        Action actCopyNone = () => S3RequestDispatcher.EvaluateCopySourceConditionalHeaders(reqCopyNoneMatchStar, "\"any-etag\"", DateTime.UtcNow);
        actCopyNone.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.PreconditionFailed);
    }

    [TestMethod]
    public async Task S3RequestDispatcher_PutObject_ConditionalNonExistent_And_EmptyIfMatch()
    {
        var memBackend = new InMemoryStorageBackend();
        await memBackend.CreateBucketService!.CreateBucketAsync("new-bucket", null);
        var settings = new SharpS3Settings { EnableSignatures = false };
        var dispatcher = new S3RequestDispatcher(memBackend, settings);

        // 1. PUT on non-existent object with If-None-Match: * (req.IfMatch is null)
        var reqPutIfNoneMatch = new S3Request(
            "PUT",
            "/new-bucket/new-key.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-none-match"] = new[] { "*" },
                ["content-length"] = new[] { "3" }
            },
            new MemoryStream(new byte[] { 1, 2, 3 }),
            settings);

        var resp1 = await dispatcher.DispatchAsync(reqPutIfNoneMatch);
        resp1.StatusCode.Should().Be(200);

        // 2. PUT with IfMatch empty list on non-existent object
        var reqEmptyIfMatch = new S3Request(
            "PUT",
            "/new-bucket/new-key-2.bin",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["if-none-match"] = new[] { "*" },
                ["content-length"] = new[] { "3" }
            },
            new MemoryStream(new byte[] { 1, 2, 3 }),
            settings);
        reqEmptyIfMatch.IfMatch = new List<string>();

        var resp2 = await dispatcher.DispatchAsync(reqEmptyIfMatch);
        resp2.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task S3RequestDispatcher_UploadPartCopy_PartNumberTooHigh_ThrowsInvalidArgument()
    {
        var memBackend = new InMemoryStorageBackend();
        var settings = new SharpS3Settings { EnableSignatures = false };
        var dispatcher = new S3RequestDispatcher(memBackend, settings);

        // 1. PartNumber < 1 (e.g. 0)
        var reqZero = new S3Request(
            "PUT",
            "/validbucket/k",
            new Dictionary<string, string>
            {
                ["uploadId"] = "up1",
                ["partNumber"] = "0"
            },
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-copy-source"] = new[] { "/src-b/src-k" }
            },
            Stream.Null,
            settings);

        Func<Task> actZero = async () => await dispatcher.DispatchAsync(reqZero);
        var exZero = await actZero.Should().ThrowAsync<S3Exception>();
        exZero.Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);

        // 2. PartNumber > 10000 (e.g. 10001)
        var reqHigh = new S3Request(
            "PUT",
            "/validbucket/k",
            new Dictionary<string, string>
            {
                ["uploadId"] = "up1",
                ["partNumber"] = "10001"
            },
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-copy-source"] = new[] { "/src-b/src-k" }
            },
            Stream.Null,
            settings);

        Func<Task> actHigh = async () => await dispatcher.DispatchAsync(reqHigh);
        var ex = await actHigh.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
    }

    [TestMethod]
    public async Task Dispatcher_PutObject_PayloadSha256_ValidAndMismatch()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        var settings = new SharpS3Settings { EnableSignatures = false };
        var dispatcher = new S3RequestDispatcher(fileBackend, settings);
        await fileBackend.CreateBucketService!.CreateBucketAsync("sha-bkt", null);

        byte[] payloadData = Encoding.UTF8.GetBytes("hello sha256 verification test");
        using var sha = System.Security.Cryptography.SHA256.Create();
        string validSha = BitConverter.ToString(sha.ComputeHash(payloadData)).Replace("-", "").ToLowerInvariant();

        // 1. Valid SHA-256 matches body
        var validReq = new S3Request(
            "PUT",
            "/sha-bkt/item.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-content-sha256"] = new[] { validSha },
                ["content-length"] = new[] { payloadData.Length.ToString() }
            },
            new MemoryStream(payloadData),
            settings);

        var validResp = await dispatcher.DispatchAsync(validReq);
        validResp.StatusCode.Should().Be(200);

        // Object exists and content is verified
        var meta = await fileBackend.GetObjectMetadataService!.GetObjectMetadataAsync("sha-bkt", "item.txt");
        meta.Should().NotBeNull();

        // 2. Mismatched SHA-256 throws XAmzContentSHA256Mismatch and cleans up
        string wrongSha = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        var mismatchReq = new S3Request(
            "PUT",
            "/sha-bkt/mismatch.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-content-sha256"] = new[] { wrongSha },
                ["content-length"] = new[] { payloadData.Length.ToString() }
            },
            new MemoryStream(payloadData),
            settings);

        Func<Task> actMismatch = async () => await dispatcher.DispatchAsync(mismatchReq);
        var ex = await actMismatch.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.XAmzContentSHA256Mismatch);

        // Cleaned up after mismatch failure
        var deletedMeta = await fileBackend.GetObjectMetadataService!.GetObjectMetadataAsync("sha-bkt", "mismatch.txt");
        deletedMeta.Should().BeNull();
    }

    [TestMethod]
    public async Task Dispatcher_ControlRequest_PayloadSha256Mismatch_IsRejected()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        var settings = new SharpS3Settings { EnableSignatures = false };
        var dispatcher = new S3RequestDispatcher(fileBackend, settings);
        await fileBackend.CreateBucketService!.CreateBucketAsync("control-bkt", null);

        byte[] payload = Encoding.UTF8.GetBytes(
            "<Delete xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Object><Key>item.txt</Key></Object></Delete>");
        var request = new S3Request(
            "POST",
            "/control-bkt?delete",
            new Dictionary<string, string> { ["delete"] = "" },
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-content-sha256"] = new[] { "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855" },
                ["content-length"] = new[] { payload.Length.ToString() }
            },
            new MemoryStream(payload),
            settings);

        Func<Task> act = async () => await dispatcher.DispatchAsync(request);
        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.XAmzContentSHA256Mismatch);
    }

    [TestMethod]
    public async Task Dispatcher_PutObject_ContentMd5_ValidAndMismatch()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        var settings = new SharpS3Settings { EnableSignatures = false };
        var dispatcher = new S3RequestDispatcher(fileBackend, settings);
        await fileBackend.CreateBucketService!.CreateBucketAsync("md5-bkt", null);

        byte[] payloadData = Encoding.UTF8.GetBytes("hello content-md5 validation");
        using var md5 = System.Security.Cryptography.MD5.Create();
        string validMd5Base64 = Convert.ToBase64String(md5.ComputeHash(payloadData));

        // 1. Valid Content-MD5
        var validReq = new S3Request(
            "PUT",
            "/md5-bkt/file.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["content-md5"] = new[] { validMd5Base64 },
                ["content-length"] = new[] { payloadData.Length.ToString() }
            },
            new MemoryStream(payloadData),
            settings);

        var validResp = await dispatcher.DispatchAsync(validReq);
        validResp.StatusCode.Should().Be(200);

        // 2. Mismatched Content-MD5 throws BadDigest and cleans up
        string badMd5Base64 = Convert.ToBase64String(new byte[16]);
        var badReq = new S3Request(
            "PUT",
            "/md5-bkt/badfile.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["content-md5"] = new[] { badMd5Base64 },
                ["content-length"] = new[] { payloadData.Length.ToString() }
            },
            new MemoryStream(payloadData),
            settings);

        Func<Task> actBad = async () => await dispatcher.DispatchAsync(badReq);
        var ex = await actBad.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.BadDigest);

        var deletedMeta = await fileBackend.GetObjectMetadataService!.GetObjectMetadataAsync("md5-bkt", "badfile.txt");
        deletedMeta.Should().BeNull();
    }

    [TestMethod]
    public async Task Dispatcher_UploadPart_ContentSha256_And_ContentMd5()
    {
        using var tempBackend = new TempFileBackend();
        var fileBackend = tempBackend.Backend;
        var settings = new SharpS3Settings { EnableSignatures = false };
        var dispatcher = new S3RequestDispatcher(fileBackend, settings);
        await fileBackend.CreateBucketService!.CreateBucketAsync("part-bkt", null);
        var init = await fileBackend.CreateMultipartUploadService!.CreateMultipartUploadAsync("part-bkt", "part-data.bin");

        byte[] partBytes = Encoding.UTF8.GetBytes("part chunk payload");
        using var sha = System.Security.Cryptography.SHA256.Create();
        string validSha = BitConverter.ToString(sha.ComputeHash(partBytes)).Replace("-", "").ToLowerInvariant();

        using var md5 = System.Security.Cryptography.MD5.Create();
        string validMd5 = Convert.ToBase64String(md5.ComputeHash(partBytes));

        // 1. Valid SHA256 and MD5 on UploadPart
        var validPartReq = new S3Request(
            "PUT",
            "/part-bkt/part-data.bin",
            new Dictionary<string, string>
            {
                ["uploadId"] = init.UploadId,
                ["partNumber"] = "1"
            },
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-content-sha256"] = new[] { validSha },
                ["content-md5"] = new[] { validMd5 },
                ["content-length"] = new[] { partBytes.Length.ToString() }
            },
            new MemoryStream(partBytes),
            settings);

        var validPartResp = await dispatcher.DispatchAsync(validPartReq);
        validPartResp.StatusCode.Should().Be(200);

        // 2. Mismatch SHA256 on UploadPart throws XAmzContentSHA256Mismatch
        var badShaPartReq = new S3Request(
            "PUT",
            "/part-bkt/part-data.bin",
            new Dictionary<string, string>
            {
                ["uploadId"] = init.UploadId,
                ["partNumber"] = "2"
            },
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["x-amz-content-sha256"] = new[] { "0000000000000000000000000000000000000000000000000000000000000000" },
                ["content-length"] = new[] { partBytes.Length.ToString() }
            },
            new MemoryStream(partBytes),
            settings);

        Func<Task> actBadSha = async () => await dispatcher.DispatchAsync(badShaPartReq);
        (await actBadSha.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.XAmzContentSHA256Mismatch);

        // 3. Mismatch MD5 on UploadPart throws BadDigest
        var badMd5PartReq = new S3Request(
            "PUT",
            "/part-bkt/part-data.bin",
            new Dictionary<string, string>
            {
                ["uploadId"] = init.UploadId,
                ["partNumber"] = "3"
            },
            new Dictionary<string, string[]>
            {
                ["host"] = new[] { "localhost" },
                ["content-md5"] = new[] { Convert.ToBase64String(new byte[16]) },
                ["content-length"] = new[] { partBytes.Length.ToString() }
            },
            new MemoryStream(partBytes),
            settings);

        Func<Task> actBadMd5 = async () => await dispatcher.DispatchAsync(badMd5PartReq);
        (await actBadMd5.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.BadDigest);
    }

    [TestMethod]
    public void ValidateContentMd5_MalformedAndWrongLength_ThrowsBadDigest()
    {
        // Malformed Base64 throws FormatException -> BadDigest
        Action actMalformed = () => S3RequestDispatcher.ValidateContentMd5("!not-base64!", "\"d41d8cd98f00b204e9800998ecf8427e\"");
        actMalformed.Should().Throw<S3Exception>().Where(e => e.Error.Code == ErrorCode.BadDigest);

        // Valid Base64 but wrong length (8 bytes instead of 16) -> BadDigest
        string wrongLengthBase64 = Convert.ToBase64String(new byte[8]);
        Action actWrongLen = () => S3RequestDispatcher.ValidateContentMd5(wrongLengthBase64, "\"d41d8cd98f00b204e9800998ecf8427e\"");
        actWrongLen.Should().Throw<S3Exception>().Where(e => e.Error.Code == ErrorCode.BadDigest);

        // Null/empty contentMd5 or invalid hex etag -> no-op
        S3RequestDispatcher.ValidateContentMd5(null, "\"d41d8cd98f00b204e9800998ecf8427e\"");
        S3RequestDispatcher.ValidateContentMd5("", "\"d41d8cd98f00b204e9800998ecf8427e\"");
        S3RequestDispatcher.ValidateContentMd5("d41d8cd98f00b204e9800998ecf8427e", "");
        S3RequestDispatcher.ValidateContentMd5("d41d8cd98f00b204e9800998ecf8427e", null!);
        S3RequestDispatcher.ValidateContentMd5("d41d8cd98f00b204e9800998ecf8427e", "\"abc\"");
    }

    private sealed class NonSeekableDummyStream : MemoryStream
    {
        public override bool CanSeek => false;
    }

    #endregion



    #region Relocated-CoverageCompletion-Dispatcher-Tests

    [TestMethod]
    public async Task Dispatcher_ReadBodyStringAsync_NonSeekableStream_Exceeded_Throws_EntityTooLarge()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("nonseekable-bucket", null);

        var settings = new SharpS3Settings { EnableSignatures = false };
        settings.OperationLimits.MaxXmlPayloadSize = 30;

        var dispatcher = new S3RequestDispatcher(backend, settings);

        string xmlPayload = "<Tagging><TagSet><Tag><Key>env</Key><Value>production</Value></Tag></TagSet></Tagging>";
        byte[] xmlBytes = Encoding.UTF8.GetBytes(xmlPayload);
        xmlBytes.Length.Should().BeGreaterThan(30);

        var req = new S3Request(
            "PUT",
            "/nonseekable-bucket",
            new Dictionary<string, string> { { "tagging", "" } },
            new Dictionary<string, string[]>(),
            new NonSeekableStream(new MemoryStream(xmlBytes)),
            settings);

        var act = () => dispatcher.DispatchAsync(req);
        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);
    }

    [TestMethod]
    public async Task Dispatcher_ReadBodyStringAsync_NonSeekableStream_WithinLimit_Succeeds()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("nonseekable-bucket-ok", null);

        var settings = new SharpS3Settings { EnableSignatures = false };
        settings.OperationLimits.MaxXmlPayloadSize = 1000;

        var dispatcher = new S3RequestDispatcher(backend, settings);

        string xmlPayload = "<Tagging><TagSet><Tag><Key>env</Key><Value>prod</Value></Tag></TagSet></Tagging>";
        byte[] xmlBytes = Encoding.UTF8.GetBytes(xmlPayload);

        var req = new S3Request(
            "PUT",
            "/nonseekable-bucket-ok",
            new Dictionary<string, string> { { "tagging", "" } },
            new Dictionary<string, string[]>(),
            new NonSeekableStream(new MemoryStream(xmlBytes)),
            settings);

        using var resp = await dispatcher.DispatchAsync(req);
        resp.StatusCode.Should().Be(200);
    }

    #endregion


    private class NonSeekableStream : Stream
    {
        private readonly Stream _Inner;
        public NonSeekableStream(Stream inner) => _Inner = inner;
        public override bool CanRead => _Inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _Inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => _Inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            _Inner.ReadAsync(buffer, offset, count, cancellationToken);
    }



    #region Issues-Remediation-Dispatcher-Tests

    [TestMethod]
    public async Task PutObjectAsync_Overwrite_WithInvalidContentSha256_PreservesOriginalObject()
    {
        var memBackend = new InMemoryStorageBackend();
        await memBackend.CreateBucketService!.CreateBucketAsync("test-bucket", null);
        byte[] originalData = Encoding.UTF8.GetBytes("Original Content");
        using (var origMs = new MemoryStream(originalData))
        {
            await memBackend.PutObjectService!.PutObjectAsync("test-bucket", "item.txt", origMs, originalData.Length, "text/plain");
        }

        var dispatcher = new S3RequestDispatcher(memBackend, TestSharpS3Settings.Unsigned());
        byte[] newData = Encoding.UTF8.GetBytes("Corrupted New Content");
        using var newMs = new MemoryStream(newData);

        var req = new S3Request(
            "PUT",
            "/test-bucket/item.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-content-sha256"] = new[] { "0000000000000000000000000000000000000000000000000000000000000000" },
                ["content-length"] = new[] { newData.Length.ToString() }
            },
            newMs);

        var act = async () => await dispatcher.DispatchAsync(req);
        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.XAmzContentSHA256Mismatch);

        // Preexisting object must not have been deleted
        var existing = await memBackend.GetObjectService!.GetObjectAsync("test-bucket", "item.txt");
        using var ms = new MemoryStream();
        await existing.Stream.CopyToAsync(ms);
        ms.ToArray().Should().BeEquivalentTo(originalData);
    }

    [TestMethod]
    public async Task PutObjectAsync_Overwrite_WithInvalidContentMd5_PreservesOriginalObject()
    {
        var memBackend = new InMemoryStorageBackend();
        await memBackend.CreateBucketService!.CreateBucketAsync("test-bucket", null);
        byte[] originalData = Encoding.UTF8.GetBytes("Original Content");
        using (var origMs = new MemoryStream(originalData))
        {
            await memBackend.PutObjectService!.PutObjectAsync("test-bucket", "item.txt", origMs, originalData.Length, "text/plain");
        }

        var dispatcher = new S3RequestDispatcher(memBackend, TestSharpS3Settings.Unsigned());
        byte[] newData = Encoding.UTF8.GetBytes("New Content");
        using var newMs = new MemoryStream(newData);

        var req = new S3Request(
            "PUT",
            "/test-bucket/item.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["content-md5"] = new[] { Convert.ToBase64String(new byte[16]) }, // mismatched MD5
                ["content-length"] = new[] { newData.Length.ToString() }
            },
            newMs);

        var act = async () => await dispatcher.DispatchAsync(req);
        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.BadDigest);

        // Original object must still exist and be intact
        var existing = await memBackend.GetObjectService!.GetObjectAsync("test-bucket", "item.txt");
        using var ms = new MemoryStream();
        await existing.Stream.CopyToAsync(ms);
        ms.ToArray().Should().BeEquivalentTo(originalData);
    }

    [TestMethod]
    public void ConditionalHeaders_Rfc9110Precedence_IfNoneMatchMismatch_IgnoresIfModifiedSince()
    {
        DateTime lastModified = DateTime.UtcNow.AddHours(-2);
        DateTime ifModifiedSince = DateTime.UtcNow.AddHours(2);

        var req = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["if-none-match"] = new[] { "\"other-etag\"" },
                ["if-modified-since"] = new[] { ifModifiedSince.ToString("r") }
            },
            Stream.Null);

        S3RequestDispatcher.EvaluateConditionalHeaders(req, "\"current-etag\"", lastModified, out bool notModified);
        notModified.Should().BeFalse();
    }

    [TestMethod]
    public void ConditionalHeaders_Rfc9110Precedence_IfMatch_IgnoresIfUnmodifiedSince()
    {
        DateTime lastModified = DateTime.UtcNow;
        DateTime ifUnmodifiedSince = DateTime.UtcNow.AddHours(-5);

        var req = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["if-match"] = new[] { "\"matching-etag\"" },
                ["if-unmodified-since"] = new[] { ifUnmodifiedSince.ToString("r") }
            },
            Stream.Null);

        Action act = () => S3RequestDispatcher.EvaluateConditionalHeaders(req, "\"matching-etag\"", lastModified, out _);
        act.Should().NotThrow();
    }

    [TestMethod]
    public void CopySourceConditionalHeaders_Rfc9110Precedence_IfMatch_IgnoresIfUnmodifiedSince()
    {
        DateTime lastModified = DateTime.UtcNow;
        DateTime ifUnmodifiedSince = DateTime.UtcNow.AddHours(-5);

        var req = new S3Request(
            "PUT",
            "/dest-bucket/dest-key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-copy-source"] = new[] { "/src-bucket/src-key" },
                ["x-amz-copy-source-if-match"] = new[] { "\"src-etag\"" },
                ["x-amz-copy-source-if-unmodified-since"] = new[] { ifUnmodifiedSince.ToString("r") }
            },
            Stream.Null);

        Action act = () => S3RequestDispatcher.EvaluateCopySourceConditionalHeaders(req, "\"src-etag\"", lastModified);
        act.Should().NotThrow();
    }

    [TestMethod]
    public void CopySourceConditionalHeaders_Rfc9110Precedence_IfNoneMatchMismatch_IgnoresIfModifiedSince()
    {
        DateTime lastModified = DateTime.UtcNow.AddHours(-2);
        DateTime ifModifiedSince = DateTime.UtcNow.AddHours(2);

        var req = new S3Request(
            "PUT",
            "/dest-bucket/dest-key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-copy-source"] = new[] { "/src-bucket/src-key" },
                ["x-amz-copy-source-if-none-match"] = new[] { "\"other-etag\"" },
                ["x-amz-copy-source-if-modified-since"] = new[] { ifModifiedSince.ToString("r") }
            },
            Stream.Null);

        Action act = () => S3RequestDispatcher.EvaluateCopySourceConditionalHeaders(req, "\"current-etag\"", lastModified);
        act.Should().NotThrow();
    }

    [TestMethod]
    public void CopySourceConditionalHeaders_IfUnmodifiedSince_EvaluatesBothBranches()
    {
        DateTime lastModified = DateTime.UtcNow;
        DateTime ifUnmodifiedSincePast = DateTime.UtcNow.AddHours(-1);
        DateTime ifUnmodifiedSinceFuture = DateTime.UtcNow.AddHours(1);

        var reqFail = new S3Request(
            "PUT",
            "/dest-bucket/dest-key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-copy-source"] = new[] { "/src-bucket/src-key" },
                ["x-amz-copy-source-if-unmodified-since"] = new[] { ifUnmodifiedSincePast.ToString("r") }
            },
            Stream.Null);

        Action actFail = () => S3RequestDispatcher.EvaluateCopySourceConditionalHeaders(reqFail, "\"src-etag\"", lastModified);
        actFail.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.PreconditionFailed);

        var reqPass = new S3Request(
            "PUT",
            "/dest-bucket/dest-key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-copy-source"] = new[] { "/src-bucket/src-key" },
                ["x-amz-copy-source-if-unmodified-since"] = new[] { ifUnmodifiedSinceFuture.ToString("r") }
            },
            Stream.Null);

        Action actPass = () => S3RequestDispatcher.EvaluateCopySourceConditionalHeaders(reqPass, "\"src-etag\"", lastModified);
        actPass.Should().NotThrow();
    }

    [TestMethod]
    public void ValidateContentMd5_ValidBase64MismatchWithEtag_ThrowsBadDigest()
    {
        byte[] md5A = new byte[16];
        byte[] md5B = new byte[16];
        md5A[0] = 1;
        md5B[0] = 2;

        string base64A = Convert.ToBase64String(md5A);
        string etagB = "\"" + BitConverter.ToString(md5B).Replace("-", "").ToLowerInvariant() + "\"";

        Action act = () => S3RequestDispatcher.ValidateContentMd5(base64A, etagB);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.BadDigest);
    }

    [TestMethod]
    public async Task PutObject_BackendGetObjectMetadataThrows_DoesNotFailPut()
    {
        var cbBackend = new CallbackStorageBackend
        {
            GetObjectMetadata = (b, k, versionId, ct) => throw new InvalidOperationException("Metadata check failure"),
            PutObject = (b, k, d, len, ct, meta, sse, sseCAlgorithm, sseCKey, sseCMd5, kmsKeyId, token) => Task.FromResult("\"dummy-etag\"")
        };

        var dispatcher = new S3RequestDispatcher(cbBackend, TestSharpS3Settings.Unsigned());
        var req = new S3Request(
            "PUT",
            "/my-bucket/my-key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            new MemoryStream(new byte[10]));

        var resp = await dispatcher.DispatchAsync(req);
        resp.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public async Task UploadPart_FailureCleanup_DeletesPartAndEtagFile()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "SharpS3_UploadPartCleanupTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(baseDir);
        try
        {
            var fsBackend = new FileSystemStorageBackend(Path.Combine(baseDir, "storage"), Path.Combine(baseDir, "staging"));
            await fsBackend.CreateBucketService!.CreateBucketAsync("cleanup-bucket", null);
            var initResult = await fsBackend.CreateMultipartUploadService!.CreateMultipartUploadAsync("cleanup-bucket", "cleanup-key");

            byte[] mismatchedMd5 = new byte[16];
            mismatchedMd5[0] = 99;
            string mismatchedBase64 = Convert.ToBase64String(mismatchedMd5);

            var dispatcher = new S3RequestDispatcher(fsBackend, TestSharpS3Settings.Unsigned());
            var req = new S3Request(
                "PUT",
                "/cleanup-bucket/cleanup-key",
                new Dictionary<string, string> { ["partNumber"] = "1", ["uploadId"] = initResult.UploadId },
                new Dictionary<string, string[]>
                {
                    ["content-md5"] = new[] { mismatchedBase64 }
                },
                new MemoryStream(Encoding.UTF8.GetBytes("temporary part data")));

            Func<Task> act = async () => await dispatcher.DispatchAsync(req);
            await act.Should().ThrowAsync<S3Exception>().Where(e => e.Error.Code == ErrorCode.BadDigest);

            string stagingDir = fsBackend.GetStagingDirectory(initResult.UploadId);
            string partFile = Path.Combine(stagingDir, "1.part");
            string etagFile = partFile + ".etag";

            File.Exists(partFile).Should().BeFalse();
            File.Exists(etagFile).Should().BeFalse();
        }
        finally
        {
            try { Directory.Delete(baseDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ObjectUploadPart_WithInvalidContentMd5_ThrowsBadDigest()
    {
        var memBackend = new InMemoryStorageBackend();
        await memBackend.CreateBucketService!.CreateBucketAsync("part-md5-bucket", null);
        var init = await memBackend.CreateMultipartUploadService!.CreateMultipartUploadAsync("part-md5-bucket", "file.dat");

        var dispatcher = new S3RequestDispatcher(memBackend, TestSharpS3Settings.Unsigned());
        byte[] partData = Encoding.UTF8.GetBytes("Part data content");
        using var partMs = new MemoryStream(partData);

        var req = new S3Request(
            "PUT",
            "/part-md5-bucket/file.dat",
            new Dictionary<string, string>
            {
                ["partNumber"] = "1",
                ["uploadId"] = init.UploadId
            },
            new Dictionary<string, string[]>
            {
                ["content-md5"] = new[] { Convert.ToBase64String(new byte[16]) },
                ["content-length"] = new[] { partData.Length.ToString() }
            },
            partMs);

        var act = async () => await dispatcher.DispatchAsync(req);
        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.BadDigest);

        var parts = await memBackend.ListPartsService!.ListPartsAsync("part-md5-bucket", "file.dat", init.UploadId);
        parts.Parts.Should().BeEmpty();
    }

    [TestMethod]
    public async Task ObjectCopy_WithMetadataDirectiveReplace_ReplacesMetadata()
    {
        var memBackend = new InMemoryStorageBackend();
        await memBackend.CreateBucketService!.CreateBucketAsync("copy-meta-bucket", null);
        byte[] data = Encoding.UTF8.GetBytes("original data");
        using (var ms = new MemoryStream(data))
        {
            await memBackend.PutObjectService!.PutObjectAsync("copy-meta-bucket", "source.txt", ms, data.Length, "text/plain", new Dictionary<string, string>
            {
                ["initial"] = "v1"
            });
        }

        var dispatcher = new S3RequestDispatcher(memBackend, TestSharpS3Settings.Unsigned());

        var req = new S3Request(
            "PUT",
            "/copy-meta-bucket/dest.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-copy-source"] = new[] { "/copy-meta-bucket/source.txt" },
                ["x-amz-metadata-directive"] = new[] { "REPLACE" },
                ["x-amz-meta-custom"] = new[] { "new-val" }
            },
            Stream.Null);

        var resp = await dispatcher.DispatchAsync(req);
        resp.StatusCode.Should().Be(200);

        var destObj = await memBackend.GetObjectService!.GetObjectAsync("copy-meta-bucket", "dest.txt");
        destObj.Headers.Should().ContainKey("x-amz-meta-custom");
        destObj.Headers["x-amz-meta-custom"].Should().Be("new-val");
        destObj.Headers.Should().NotContainKey("x-amz-meta-initial");
    }

    [TestMethod]
    public async Task ObjectCopy_WithMetadataDirectiveCopy_PreservesMetadata()
    {
        var memBackend = new InMemoryStorageBackend();
        await memBackend.CreateBucketService!.CreateBucketAsync("copy-meta-bucket2", null);
        byte[] data = Encoding.UTF8.GetBytes("original data 2");
        using (var ms = new MemoryStream(data))
        {
            await memBackend.PutObjectService!.PutObjectAsync("copy-meta-bucket2", "source2.txt", ms, data.Length, "text/plain", new Dictionary<string, string>
            {
                ["initial"] = "v2"
            });
        }

        var dispatcher = new S3RequestDispatcher(memBackend, TestSharpS3Settings.Unsigned());

        var req = new S3Request(
            "PUT",
            "/copy-meta-bucket2/dest2.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-copy-source"] = new[] { "/copy-meta-bucket2/source2.txt" },
                ["x-amz-metadata-directive"] = new[] { "COPY" },
                ["x-amz-meta-ignored"] = new[] { "ignored-val" }
            },
            Stream.Null);

        var resp = await dispatcher.DispatchAsync(req);
        resp.StatusCode.Should().Be(200);

        var destObj = await memBackend.GetObjectService!.GetObjectAsync("copy-meta-bucket2", "dest2.txt");
        destObj.Headers.Should().ContainKey("x-amz-meta-initial");
        destObj.Headers["x-amz-meta-initial"].Should().Be("v2");
        destObj.Headers.Should().NotContainKey("x-amz-meta-ignored");
    }

    [TestMethod]
    public async Task ObjectCopy_WithInvalidMetadataDirective_ThrowsInvalidArgument()
    {
        var memBackend = new InMemoryStorageBackend();
        await memBackend.CreateBucketService!.CreateBucketAsync("copy-meta-bucket3", null);
        byte[] data = Encoding.UTF8.GetBytes("original data 3");
        using (var ms = new MemoryStream(data))
        {
            await memBackend.PutObjectService!.PutObjectAsync("copy-meta-bucket3", "source3.txt", ms, data.Length, "text/plain");
        }

        var dispatcher = new S3RequestDispatcher(memBackend, TestSharpS3Settings.Unsigned());

        var req = new S3Request(
            "PUT",
            "/copy-meta-bucket3/dest3.txt",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-copy-source"] = new[] { "/copy-meta-bucket3/source3.txt" },
                ["x-amz-metadata-directive"] = new[] { "INVALID_DIRECTIVE" }
            },
            Stream.Null);

        var act = async () => await dispatcher.DispatchAsync(req);
        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
    }

    #endregion



    #region Full-Coverage-Completion-Tests

    [TestMethod]
    public async Task PostRequestHandler_WhenThrows_DisposesResponseAndMarksTelemetry()
    {
        var memBackend = new InMemoryStorageBackend();
        await memBackend.CreateBucketService!.CreateBucketAsync("post-err-bucket", null);
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            PostRequestHandler = (req, resp) => throw new InvalidOperationException("PostRequestHandler test error")
        };
        var dispatcher = new S3RequestDispatcher(memBackend, settings);

        var req = new S3Request(
            "GET",
            "/post-err-bucket",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null,
            settings);

        // 1. Without telemetry (rt == null)
        var act1 = async () => await dispatcher.DispatchAsync(req);
        (await act1.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("PostRequestHandler test error");

        // 2. With telemetry active (rt != null)
        var serverTelemetry = new S3ServerTelemetry(new S3ServerTelemetrySettings(), () => settings, () => true);
        var rt = new RequestTelemetry(serverTelemetry, startActivity: false);
        req.Telemetry = rt;
        RequestTelemetry.Current = rt;
        var act2 = async () => await dispatcher.DispatchAsync(req);
        (await act2.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("PostRequestHandler test error");
    }

    [TestMethod]
    public async Task DispatchAsync_OptionsRequest_Returns200EmptyResponse()
    {
        var memBackend = new InMemoryStorageBackend();
        var dispatcher = new S3RequestDispatcher(memBackend, TestSharpS3Settings.Unsigned());

        var req = new S3Request(
            "OPTIONS",
            "/some-bucket/some-key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null);

        var resp = await dispatcher.DispatchAsync(req);
        resp.StatusCode.Should().Be(200);
    }

    [TestMethod]
    public void EvaluateConditionalHeaders_DateTimeKindUnspecified_And_Local()
    {
        var req = new S3Request("GET", "/validbucket/k", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);

        // DateTimeKind.Unspecified
        DateTime unspec = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Unspecified);
        S3RequestDispatcher.EvaluateConditionalHeaders(req, "etag", unspec, out bool notModified1);
        notModified1.Should().BeFalse();

        // DateTimeKind.Local
        DateTime local = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Local);
        S3RequestDispatcher.EvaluateConditionalHeaders(req, "etag", local, out bool notModified2);
        notModified2.Should().BeFalse();
    }

    [TestMethod]
    public void EvaluateCopySourceConditionalHeaders_DateTimeKindUnspecified_And_IfModifiedSinceNotModified()
    {
        // 1. Unspecified DateTimeKind
        var reqUnspec = new S3Request("PUT", "/validbucket/k", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        DateTime unspec = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Unspecified);
        Action actUnspec = () => S3RequestDispatcher.EvaluateCopySourceConditionalHeaders(reqUnspec, "etag", unspec);
        actUnspec.Should().NotThrow();

        // 2. x-amz-copy-source-if-modified-since when modified date is newer than header (lastModSec > modSec) -> no throw
        DateTime lastModified = DateTime.UtcNow;
        var reqModSincePass = new S3Request(
            "PUT",
            "/dest-bucket/dest-key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-copy-source"] = new[] { "/src-bucket/src-key" },
                ["x-amz-copy-source-if-modified-since"] = new[] { lastModified.AddHours(-1).ToString("r") }
            },
            Stream.Null);

        Action actPass = () => S3RequestDispatcher.EvaluateCopySourceConditionalHeaders(reqModSincePass, "src-etag", lastModified);
        actPass.Should().NotThrow();
    }

    #endregion

}



