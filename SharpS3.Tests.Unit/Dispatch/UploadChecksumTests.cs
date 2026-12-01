namespace SharpS3.Tests.Unit;

using System.Security.Cryptography;
using System.Text;
using SharpS3.Auth;
using SharpS3.Dispatch;
using SharpS3.Models;
using SharpS3.Storage;
using SharpS3.Storage.CallbackStorage;
using SharpS3.Storage.FileStorage;
using SharpS3.Storage.MemoryStorage;
using SharpS3.Streams;

[TestClass]
public class UploadChecksumTests
{
    [TestMethod]
    public async Task SeparateChecksumService_IsUsedWithoutImplementingTheInterfaceOnTheBackend()
    {
        var storage = new InMemoryStorageBackend();
        await storage.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        var backend = new SeparateServicesBackend(storage);
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());

        using var response = await dispatcher.DispatchAsync(Request("PUT", "/checksum-bucket/object",
            Encoding.ASCII.GetBytes("123456789"), new() { ["x-amz-checksum-crc32"] = new[] { "y/Q5Jg==" } }));

        response.StatusCode.Should().Be(200);
        (await storage.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", "object"))!.Checksum!.Value.Should().Be("y/Q5Jg==");
    }

    [TestMethod]
    public async Task SeparateMultipartChecksumService_ReceivesParts()
    {
        var storage = new InMemoryStorageBackend();
        await storage.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        var upload = await storage.MultipartChecksums.CreateChecksumMultipartUploadAsync("checksum-bucket", "object",
            new MultipartChecksumOptions("CRC32", "COMPOSITE"), null, null);
        var dispatcher = new S3RequestDispatcher(new SeparateServicesBackend(storage), TestSharpS3Settings.Unsigned());

        using var response = await dispatcher.DispatchAsync(Request("PUT",
            $"/checksum-bucket/object?partNumber=1&uploadId={upload.UploadId}",
            Encoding.ASCII.GetBytes("123456789"), new() { ["x-amz-checksum-crc32"] = new[] { "y/Q5Jg==" } }));

        response.StatusCode.Should().Be(200);
        var part = (await storage.ListPartsService!.ListPartsAsync("checksum-bucket", "object", upload.UploadId)).Parts.Single();
        MultipartChecksumService.GetPartChecksum(part)!.Value.Should().Be("y/Q5Jg==");
    }

    private sealed class SeparateServicesBackend(InMemoryStorageBackend storage) : CallbackStorageBackend
    {
        public override IS3ChecksumPutBackend ChecksumPut => storage.ChecksumPut;
        public override IS3MultipartChecksumBackend MultipartChecksums => storage.MultipartChecksums;
    }

    [TestMethod]
    public async Task PutObject_VerifiesSupportedHeaderChecksums()
    {
        byte[] body = Encoding.ASCII.GetBytes("123456789");
        var checksums = new Dictionary<string, string>
        {
            ["CRC32"] = "y/Q5Jg==",
            ["CRC32C"] = "4waSgw==",
            ["CRC64NVME"] = "rosUhgp5mIg=",
            ["SHA1"] = Convert.ToBase64String(SHA1.HashData(body)),
            ["SHA256"] = Convert.ToBase64String(SHA256.HashData(body))
        };
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());

        foreach (var checksum in checksums)
        {
            string header = "x-amz-checksum-" + checksum.Key.ToLowerInvariant();
            var request = Request("PUT", "/checksum-bucket/object", body, new()
            {
                [header] = new[] { checksum.Value },
                ["x-amz-sdk-checksum-algorithm"] = new[] { checksum.Key }
            });
            using var response = await dispatcher.DispatchAsync(request);
            response.StatusCode.Should().Be(200);
            response.Headers[header].Should().Be(checksum.Value);

            foreach (string method in new[] { "HEAD", "GET" })
            {
                using var read = await dispatcher.DispatchAsync(Request(method, "/checksum-bucket/object", Array.Empty<byte>(),
                    new() { ["x-amz-checksum-mode"] = new[] { "ENABLED" } }));
                read.Headers[header].Should().Be(checksum.Value);
            }
        }
    }

    [TestMethod]
    public async Task PutChecksums_AreVersionSpecificAndCopied()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        await backend.SetBucketVersioningService!.SetBucketVersioningAsync("checksum-bucket", new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        using var put = await dispatcher.DispatchAsync(Request("PUT", "/checksum-bucket/object", Encoding.ASCII.GetBytes("123456789"),
            new() { ["x-amz-checksum-crc32"] = new[] { "y/Q5Jg==" } }));
        string version = put.Headers["x-amz-version-id"];
        await backend.CopyObjectService!.CopyObjectAsync("checksum-bucket", "object", "checksum-bucket", "copy");
        await backend.PutObjectService!.PutObjectAsync("checksum-bucket", "object", new MemoryStream(new byte[] { 1 }), 1, null);
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", "object", version))!.Checksum!.Value.Should().Be("y/Q5Jg==");
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", "object"))!.Checksum.Should().BeNull();
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", "copy"))!.Checksum!.Value.Should().Be("y/Q5Jg==");
    }

    [TestMethod]
    public async Task PutObject_VerifiesEmptyAndMultiBufferPayloads()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        foreach (var test in new[]
        {
            (Body: Array.Empty<byte>(), Checksum: "AAAAAA=="),
            (Body: Enumerable.Repeat((byte)'a', 100000).ToArray(), Checksum: "G+L6hw==")
        })
        {
            var request = Request("PUT", "/checksum-bucket/object", test.Body,
                new() { ["x-amz-checksum-crc32"] = new[] { test.Checksum } });
            using var response = await dispatcher.DispatchAsync(request);
            response.Headers["x-amz-checksum-crc32"].Should().Be(test.Checksum);
        }
    }

    [TestMethod]
    public async Task InvalidChecksums_DoNotOverwriteExistingObjectOrPart()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        byte[] original = Encoding.UTF8.GetBytes("original");
        await backend.PutObjectService!.PutObjectAsync("checksum-bucket", "object", new MemoryStream(original), original.Length, null);
        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("checksum-bucket", "object");
        string partEtag = await backend.UploadPartService!.UploadPartAsync("checksum-bucket", "object", upload.UploadId, 1, new MemoryStream(original), original.Length);
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var badHeader = new Dictionary<string, string[]> { ["x-amz-checksum-crc32"] = new[] { "AAAAAA==" } };

        foreach (string path in new[] { "/checksum-bucket/object", "/checksum-bucket/object?partNumber=1&uploadId=" + upload.UploadId })
        {
            var request = Request("PUT", path, Encoding.UTF8.GetBytes("changed"), badHeader);
            var act = () => dispatcher.DispatchAsync(request);
            (await act.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.BadDigest);
        }

        using var payload = await backend.GetObjectService!.GetObjectAsync("checksum-bucket", "object");
        using var copy = new MemoryStream();
        await payload.Stream.CopyToAsync(copy);
        copy.ToArray().Should().Equal(original);
        var parts = await backend.ListPartsService!.ListPartsAsync("checksum-bucket", "object", upload.UploadId);
        parts.Parts.Should().ContainSingle().Which.ETag.Should().Be(partEtag);
    }

    [TestMethod]
    public async Task ChunkedTrailer_IsVerifiedAndMustBeDeclaredAndPresent()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var headers = new Dictionary<string, string[]>
        {
            ["content-encoding"] = new[] { "aws-chunked" },
            ["x-amz-decoded-content-length"] = new[] { "9" },
            ["x-amz-trailer"] = new[] { "x-amz-checksum-crc32c" },
            ["x-amz-sdk-checksum-algorithm"] = new[] { "CRC32C" }
        };

        using (var response = await dispatcher.DispatchAsync(Request("PUT", "/checksum-bucket/good",
            Encoding.ASCII.GetBytes("9\r\n123456789\r\n0\r\nx-amz-checksum-crc32c:4waSgw==\r\n\r\n"), headers, false)))
            response.Headers["x-amz-checksum-crc32c"].Should().Be("4waSgw==");

        foreach (string trailer in new[] { "x-amz-checksum-crc32c:AAAAAA==\r\n", "", "x-amz-checksum-crc32:AAAAAA==\r\n", "x-amz-checksum-crc32c:4waSgw==\r\nx-amz-checksum-crc32c:4waSgw==\r\n" })
        {
            var request = Request("PUT", "/checksum-bucket/bad",
                Encoding.ASCII.GetBytes("9\r\n123456789\r\n0\r\n" + trailer + "\r\n"), headers, false);
            var act = () => dispatcher.DispatchAsync(request);
            await act.Should().ThrowAsync<S3Exception>();
        }
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", "bad")).Should().BeNull();

        var undeclared = Request("PUT", "/checksum-bucket/undeclared",
            Encoding.ASCII.GetBytes("9\r\n123456789\r\n0\r\nx-amz-checksum-crc32c:4waSgw==\r\n\r\n"),
            new() { ["content-encoding"] = new[] { "aws-chunked" } }, false);
        var undeclaredAct = () => dispatcher.DispatchAsync(undeclared);
        (await undeclaredAct.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);

        var truncated = Request("PUT", "/checksum-bucket/truncated",
            Encoding.ASCII.GetBytes("9\r\n123456789\r\n"), new()
            {
                ["content-encoding"] = new[] { "aws-chunked" },
                ["x-amz-checksum-crc32c"] = new[] { "4waSgw==" }
            }, false);
        var truncatedAct = () => dispatcher.DispatchAsync(truncated);
        (await truncatedAct.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.IncompleteBody);
    }

    [TestMethod]
    public async Task XmlBodyChecksumMismatch_DoesNotDeleteObjects()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        await backend.PutObjectService!.PutObjectAsync("checksum-bucket", "object", new MemoryStream(new byte[] { 1 }), 1, null);
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        var request = Request("POST", "/checksum-bucket?delete", Encoding.UTF8.GetBytes(
            "<Delete><Object><Key>object</Key></Object></Delete>"),
            new() { ["x-amz-checksum-crc32"] = new[] { "AAAAAA==" } });
        var act = () => dispatcher.DispatchAsync(request);
        (await act.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.BadDigest);
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", "object")).Should().NotBeNull();
    }

    [TestMethod]
    public async Task SignedTrailer_WithValidSignatureButWrongChecksum_IsRejected()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        byte[] key = new byte[32];
        string seed = new string('0', 64);
        var signer = new AwsChunkSigner("20261114", "us-east-1", "s3", key, seed);
        byte[] body = Encoding.ASCII.GetBytes("123456789");
        string signature = signer.ComputeChunkSignature(body);
        string finalSignature = signer.ComputeChunkSignature(Array.Empty<byte>());
        var trailers = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["x-amz-checksum-crc32"] = "AAAAAA=="
        };
        string trailerSignature = signer.ComputeTrailerSignature(trailers);
        string encoded = $"9;chunk-signature={signature}\r\n123456789\r\n0;chunk-signature={finalSignature}\r\n" +
                         $"x-amz-checksum-crc32:AAAAAA==\r\nx-amz-trailer-signature:{trailerSignature}\r\n\r\n";
        var request = Request("PUT", "/checksum-bucket/signed", Encoding.ASCII.GetBytes(encoded), new()
        {
            ["content-encoding"] = new[] { "aws-chunked" },
            ["x-amz-decoded-content-length"] = new[] { "9" },
            ["x-amz-trailer"] = new[] { "x-amz-checksum-crc32" }
        }, false);
        ((AwsChunkedDecodingStream)request.BodyStream).AttachSigner(
            new AwsChunkSigner("20261114", "us-east-1", "s3", key, seed), true);

        var act = () => dispatcher.DispatchAsync(request);
        (await act.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.BadDigest);
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", "signed")).Should().BeNull();
    }

    [TestMethod]
    public async Task UploadPart_ChecksumIsVerified_ButCompletionChecksumsAreRejected()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync("checksum-bucket", "object");
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        string path = "/checksum-bucket/object?partNumber=1&uploadId=" + upload.UploadId;
        using var response = await dispatcher.DispatchAsync(Request("PUT", path, Encoding.ASCII.GetBytes("123456789"),
            new() { ["x-amz-checksum-crc32"] = new[] { "y/Q5Jg==" } }));
        response.Headers["x-amz-checksum-crc32"].Should().Be("y/Q5Jg==");
        string etag = response.Headers["ETag"];
        string xml = $"<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>{etag}</ETag>" +
                     "<ChecksumCRC64NVME>rosUhgp5mIg=</ChecksumCRC64NVME></Part></CompleteMultipartUpload>";
        var complete = Request("POST", "/checksum-bucket/object?uploadId=" + upload.UploadId,
            Encoding.UTF8.GetBytes(xml), new());
        var act = () => dispatcher.DispatchAsync(complete);
        (await act.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", "object")).Should().BeNull();
        (await backend.ListPartsService!.ListPartsAsync("checksum-bucket", "object", upload.UploadId)).Parts.Should().ContainSingle();
    }

    [TestMethod]
    public async Task InvalidOrUnsupportedChecksumControls_AreRejected()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        foreach (var headers in new[]
        {
            new Dictionary<string, string[]> { ["x-amz-checksum-crc32"] = new[] { "not-base64" } },
            new Dictionary<string, string[]> { ["x-amz-checksum-crc32"] = new[] { "AAAAAA==" }, ["x-amz-sdk-checksum-algorithm"] = new[] { "SHA256" } },
            new Dictionary<string, string[]> { ["x-amz-sdk-checksum-algorithm"] = new[] { "CRC32" } },
            new Dictionary<string, string[]> { ["x-amz-checksum-unknown"] = new[] { "AAAAAA==" } },
            new Dictionary<string, string[]> { ["x-amz-checksum-type"] = new[] { "FULL_OBJECT" } }
        })
        {
            var request = Request("PUT", "/checksum-bucket/object", Array.Empty<byte>(), headers);
            var act = () => dispatcher.DispatchAsync(request);
            await act.Should().ThrowAsync<S3Exception>();
        }

        var initiation = Request("POST", "/checksum-bucket/object?uploads", Array.Empty<byte>(),
            new() { ["x-amz-checksum-algorithm"] = new[] { "SHA256" }, ["x-amz-checksum-type"] = new[] { "FULL_OBJECT" } });
        var initiate = () => dispatcher.DispatchAsync(initiation);
        (await initiate.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
    }

    [TestMethod]
    public async Task MultipartChecksums_PersistValidateAndSurviveFilesystemRestart()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SharpS3_Checksums_" + Guid.NewGuid().ToString("N"));
        string root = Path.Combine(directory, "objects");
        string staging = Path.Combine(directory, "uploads");
        try
        {
            foreach (bool filesystem in new[] { false, true })
            {
                IS3StorageBackend backend = filesystem
                    ? new FileSystemStorageBackend(root, staging)
                    : new InMemoryStorageBackend();
                await backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
                byte[] body = Encoding.ASCII.GetBytes("123456789");
                var vectors = new[]
                {
                    ("CRC32", "COMPOSITE", "y/Q5Jg==", "7kxlUA==-1"),
                    ("CRC32C", "COMPOSITE", "4waSgw==", "pzJFoA==-1"),
                    ("SHA1", "COMPOSITE", Convert.ToBase64String(SHA1.HashData(body)), "zGcEPHvP9e6lVmvZsfPHT9mlz10=-1"),
                    ("SHA256", "COMPOSITE", Convert.ToBase64String(SHA256.HashData(body)), "KSsNAHVmgy25S/rmic1w0at3KBH9RLn0nYVQ7p6mpJQ=-1"),
                    ("CRC32", "FULL_OBJECT", "y/Q5Jg==", "y/Q5Jg=="),
                    ("CRC32C", "FULL_OBJECT", "4waSgw==", "4waSgw=="),
                    ("CRC64NVME", "FULL_OBJECT", "rosUhgp5mIg=", "rosUhgp5mIg=")
                };
                foreach (var (algorithm, type, partChecksum, completedChecksum) in vectors)
                {
                    var multipart = backend.MultipartChecksums!;
                    var upload = await multipart.CreateChecksumMultipartUploadAsync("checksum-bucket", algorithm + type,
                        new MultipartChecksumOptions(algorithm, type), null, null);
                    var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
                    string key = algorithm + type;
                    string header = "x-amz-checksum-" + algorithm.ToLowerInvariant();
                    using var uploaded = await dispatcher.DispatchAsync(Request("PUT",
                        $"/checksum-bucket/{key}?partNumber=1&uploadId={upload.UploadId}", body,
                        new() { [header] = new[] { partChecksum } }));
                    uploaded.Headers[header].Should().Be(partChecksum);
                    string etag = uploaded.Headers["ETag"];
                    if (filesystem)
                    {
                        backend = new FileSystemStorageBackend(root, staging);
                        dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
                    }
                    var listed = await backend.ListPartsService!.ListPartsAsync("checksum-bucket", key, upload.UploadId);
                    MultipartChecksumService.GetPartChecksum(listed.Parts.Single())!.Value.Should().Be(partChecksum);
                    listed.IncludeChecksumAlgorithm.Should().BeTrue();
                    listed.ChecksumAlgorithm.ToString().Should().Be(algorithm);
                    listed.ChecksumType.Should().Be(type);
                    using (var listResponse = await dispatcher.DispatchAsync(Request("GET",
                        $"/checksum-bucket/{key}?uploadId={upload.UploadId}", Array.Empty<byte>(), new())))
                    using (var listReader = new StreamReader(listResponse.BodyStream))
                    {
                        string listXml = await listReader.ReadToEndAsync();
                        listXml.Should().Contain($"<ChecksumAlgorithm>{algorithm}</ChecksumAlgorithm>")
                            .And.Contain($"<ChecksumType>{type}</ChecksumType>").And.Contain(partChecksum);
                    }
                    string xml = $"<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>{etag}</ETag>" +
                                 $"<Checksum{algorithm}>{partChecksum}</Checksum{algorithm}></Part></CompleteMultipartUpload>";
                    string url = $"/checksum-bucket/{key}?uploadId={upload.UploadId}";
                    var bad = () => dispatcher.DispatchAsync(Request("POST", url, Encoding.UTF8.GetBytes(xml),
                        new() { [header] = new[] { "wrong" }, ["x-amz-checksum-type"] = new[] { type } }));
                    (await bad.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.BadDigest);
                    (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", key)).Should().BeNull();
                    using var completed = await dispatcher.DispatchAsync(Request("POST", url, Encoding.UTF8.GetBytes(xml),
                        new() { [header] = new[] { completedChecksum }, ["x-amz-checksum-type"] = new[] { type }, ["x-amz-mp-object-size"] = new[] { "9" } }));
                    using var reader = new StreamReader(completed.BodyStream);
                    string result = await reader.ReadToEndAsync();
                    result.Should().Contain(completedChecksum).And.Contain(type);
                    if (filesystem)
                        backend = new FileSystemStorageBackend(root, staging);
                    var metadata = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", key);
                    metadata!.Checksum!.Value.Should().Be(completedChecksum);
                    metadata.Checksum.Type.Should().Be(type);
                    dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
                    foreach (string method in new[] { "HEAD", "GET" })
                    {
                        using var read = await dispatcher.DispatchAsync(Request(method, $"/checksum-bucket/{key}", Array.Empty<byte>(),
                            new() { ["x-amz-checksum-mode"] = new[] { "ENABLED" } }));
                        read.Headers[header].Should().Be(completedChecksum);
                        read.Headers["x-amz-checksum-type"].Should().Be(type);
                    }
                    await backend.CopyObjectService!.CopyObjectAsync("checksum-bucket", key, "checksum-bucket", key + "-copy");
                    var copy = await backend.GetObjectMetadataService!.GetObjectMetadataAsync("checksum-bucket", key + "-copy");
                    copy!.Checksum!.Value.Should().Be(partChecksum);
                    if (type == "COMPOSITE") copy.Checksum.Type.Should().Be("FULL_OBJECT");
                }
            }
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [TestMethod]
    public async Task MultipartChecksums_RejectBadPartAndSizeWithoutReplacingStoredPart()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        await backend.PutObjectService!.PutObjectAsync("checksum-bucket", "object", new MemoryStream(new byte[] { 7 }), 1, null);
        var upload = await backend.MultipartChecksums.CreateChecksumMultipartUploadAsync("checksum-bucket", "object",
            new MultipartChecksumOptions("CRC32", "FULL_OBJECT"), null, null);
        byte[] body = Encoding.ASCII.GetBytes("123456789");
        var part = await backend.MultipartChecksums.UploadChecksumPartAsync("checksum-bucket", "object", upload.UploadId, 1,
            new MemoryStream(body), body.Length, null);
        var badPart = () => backend.MultipartChecksums.UploadChecksumPartAsync("checksum-bucket", "object", upload.UploadId, 1,
            new MemoryStream(body), body.Length, new ObjectChecksum { Algorithm = "CRC32", Value = "AAAAAA==" });
        (await badPart.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.BadDigest);
        var parts = new CompleteMultipartUpload(new() { part });
        var badSize = () => backend.MultipartChecksums.CompleteChecksumMultipartUploadAsync("checksum-bucket", "object", upload.UploadId,
            parts, null, null, 10);
        (await badSize.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);
        (await backend.ListPartsService!.ListPartsAsync("checksum-bucket", "object", upload.UploadId)).Parts.Single().ETag.Should().Be(part.ETag);
        using (var original = await backend.GetObjectService!.GetObjectAsync("checksum-bucket", "object"))
            original.Stream.ReadByte().Should().Be(7);
        await backend.MultipartChecksums.CompleteChecksumMultipartUploadAsync("checksum-bucket", "object", upload.UploadId, parts, null, null, 9);
    }

    [TestMethod]
    public async Task MultipartChecksum_PreservesVersionAndLegalHold()
    {
        var backend = new InMemoryStorageBackend();
        await backend.ObjectLock.CreateLockedBucketAsync("locked-bucket", null);
        var upload = await backend.MultipartChecksums.CreateChecksumMultipartUploadAsync("locked-bucket", "object",
            new MultipartChecksumOptions("CRC32", "FULL_OBJECT"), new LegalHold("ON"), null);
        var part = await backend.MultipartChecksums.UploadChecksumPartAsync("locked-bucket", "object", upload.UploadId, 1,
            new MemoryStream(new byte[] { 1 }), 1, null);
        var completed = await backend.MultipartChecksums.CompleteChecksumMultipartUploadAsync("locked-bucket", "object", upload.UploadId,
            new CompleteMultipartUpload(new() { part }), null, null, 1);
        (await backend.ObjectLock.GetLegalHoldAsync("locked-bucket", "object", completed.VersionId)).Status.Should().Be("ON");
        (await backend.GetObjectMetadataService!.GetObjectMetadataAsync("locked-bucket", "object", completed.VersionId))!.Checksum!.Value.Should().Be(part.ChecksumCRC32);
        var delete = () => backend.DeleteObjectService!.DeleteObjectAsync("locked-bucket", "object", completed.VersionId);
        (await delete.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
    }

    [TestMethod]
    public async Task MultipartChecksumControls_RejectUnknownPartAlgorithmsAndTypeMismatch()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("checksum-bucket", null);
        var dispatcher = new S3RequestDispatcher(backend, TestSharpS3Settings.Unsigned());
        using var initiation = await dispatcher.DispatchAsync(Request("POST", "/checksum-bucket/other?uploads", Array.Empty<byte>(),
            new() { ["x-amz-checksum-algorithm"] = new[] { "CRC64NVME" } }));
        initiation.Headers["x-amz-checksum-algorithm"].Should().Be("CRC64NVME");
        initiation.Headers["x-amz-checksum-type"].Should().Be("FULL_OBJECT");

        var upload = await backend.MultipartChecksums.CreateChecksumMultipartUploadAsync("checksum-bucket", "object",
            new MultipartChecksumOptions("CRC32", "FULL_OBJECT"), null, null);
        var part = await backend.MultipartChecksums.UploadChecksumPartAsync("checksum-bucket", "object", upload.UploadId, 1,
            new MemoryStream(new byte[] { 1 }), 1, null);
        string prefix = $"<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>{part.ETag}</ETag>";
        string suffix = "</Part></CompleteMultipartUpload>";
        string url = "/checksum-bucket/object?uploadId=" + upload.UploadId;
        var unknown = () => dispatcher.DispatchAsync(Request("POST", url, Encoding.UTF8.GetBytes(prefix + "<ChecksumSHA512>abc</ChecksumSHA512>" + suffix), new()));
        (await unknown.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
        var wrongType = () => dispatcher.DispatchAsync(Request("POST", url, Encoding.UTF8.GetBytes(prefix + suffix),
            new() { ["x-amz-checksum-type"] = new[] { "COMPOSITE" } }));
        (await wrongType.Should().ThrowAsync<S3Exception>()).Which.Error.Code.Should().Be(ErrorCode.BadDigest);
        (await backend.ListPartsService!.ListPartsAsync("checksum-bucket", "object", upload.UploadId)).Parts.Should().ContainSingle();
    }

    [TestMethod]
    public async Task MultipartComposite_ValidatesMultiplePartsAndCopiedPart()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SharpS3_Checksums_" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (IS3StorageBackend backend in new IS3StorageBackend[]
            {
                new InMemoryStorageBackend(),
                new FileSystemStorageBackend(Path.Combine(directory, "objects"), Path.Combine(directory, "uploads"))
            })
            {
                const string bucket = "checksum-bucket";
                await backend.CreateBucketService!.CreateBucketAsync(bucket, null);
                byte[] first = Enumerable.Repeat((byte)'a', 5 * 1024 * 1024).ToArray();
                byte[] second = Encoding.ASCII.GetBytes("123456789");
                await backend.PutObjectService!.PutObjectAsync(bucket, "source", new MemoryStream(second), second.Length, null);
                var multipart = backend.MultipartChecksums!;
                var upload = await multipart.CreateChecksumMultipartUploadAsync(bucket, "object",
                    new MultipartChecksumOptions("SHA256", "COMPOSITE"), null, null);
                var part = await multipart.UploadChecksumPartAsync(bucket, "object", upload.UploadId, 1,
                    new MemoryStream(first), first.Length, null);
                var copied = await multipart.UploadChecksumPartCopyAsync(bucket, "source", bucket, "object", upload.UploadId, 2, null, null, null);
                copied.ChecksumSHA256.Should().Be(Convert.ToBase64String(SHA256.HashData(second)));
                var listed = await backend.ListPartsService!.ListPartsAsync(bucket, "object", upload.UploadId);
                listed.Parts[1].ChecksumSHA256.Should().Be(copied.ChecksumSHA256);
                var request = new CompleteMultipartUpload(new() { part, listed.Parts[1] });
                byte[] digests = SHA256.HashData(first).Concat(SHA256.HashData(second)).ToArray();
                string composite = Convert.ToBase64String(SHA256.HashData(digests)) + "-2";
                var complete = await multipart.CompleteChecksumMultipartUploadAsync(bucket, "object", upload.UploadId,
                    request, new ObjectChecksum { Algorithm = "SHA256", Value = composite }, "COMPOSITE", first.Length + second.Length);
                complete.ChecksumSHA256.Should().Be(composite);
            }
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [TestMethod]
    public void Stream_CanSeek_IsFalse()
    {
        var req = Request("PUT", "/bucket/key", Array.Empty<byte>(), new Dictionary<string, string[]> { ["x-amz-checksum-sha256"] = new[] { Convert.ToBase64String(SHA256.HashData(Array.Empty<byte>())) } });
        var checksum = UploadChecksum.Create(req, Stream.Null)!;
        checksum.CanSeek.Should().BeFalse();
    }

    [TestMethod]
    public void Stream_CanWrite_IsFalse()
    {
        var req = Request("PUT", "/bucket/key", Array.Empty<byte>(), new Dictionary<string, string[]> { ["x-amz-checksum-sha256"] = new[] { Convert.ToBase64String(SHA256.HashData(Array.Empty<byte>())) } });
        var checksum = UploadChecksum.Create(req, Stream.Null)!;
        checksum.CanWrite.Should().BeFalse();
    }

    [TestMethod]
    public void Stream_Length_ThrowsNotSupported()
    {
        var req = Request("PUT", "/bucket/key", Array.Empty<byte>(), new Dictionary<string, string[]> { ["x-amz-checksum-sha256"] = new[] { Convert.ToBase64String(SHA256.HashData(Array.Empty<byte>())) } });
        var checksum = UploadChecksum.Create(req, Stream.Null)!;
        var act = () => _ = checksum.Length;
        act.Should().Throw<NotSupportedException>();
    }

    [TestMethod]
    public void Stream_Position_ThrowsNotSupported()
    {
        var req = Request("PUT", "/bucket/key", Array.Empty<byte>(), new Dictionary<string, string[]> { ["x-amz-checksum-sha256"] = new[] { Convert.ToBase64String(SHA256.HashData(Array.Empty<byte>())) } });
        var checksum = UploadChecksum.Create(req, Stream.Null)!;
        var actGet = () => _ = checksum.Position;
        actGet.Should().Throw<NotSupportedException>();
        var actSet = () => checksum.Position = 0;
        actSet.Should().Throw<NotSupportedException>();
    }

    [TestMethod]
    public void Stream_Flush_DoesNotThrow()
    {
        var req = Request("PUT", "/bucket/key", Array.Empty<byte>(), new Dictionary<string, string[]> { ["x-amz-checksum-sha256"] = new[] { Convert.ToBase64String(SHA256.HashData(Array.Empty<byte>())) } });
        var checksum = UploadChecksum.Create(req, new MemoryStream())!;
        checksum.Invoking(c => c.Flush()).Should().NotThrow();
    }

    [TestMethod]
    public void Stream_Seek_ThrowsNotSupported()
    {
        var req = Request("PUT", "/bucket/key", Array.Empty<byte>(), new Dictionary<string, string[]> { ["x-amz-checksum-sha256"] = new[] { Convert.ToBase64String(SHA256.HashData(Array.Empty<byte>())) } });
        var checksum = UploadChecksum.Create(req, Stream.Null)!;
        var act = () => checksum.Seek(0, SeekOrigin.Begin);
        act.Should().Throw<NotSupportedException>();
    }

    [TestMethod]
    public void Stream_SetLength_ThrowsNotSupported()
    {
        var req = Request("PUT", "/bucket/key", Array.Empty<byte>(), new Dictionary<string, string[]> { ["x-amz-checksum-sha256"] = new[] { Convert.ToBase64String(SHA256.HashData(Array.Empty<byte>())) } });
        var checksum = UploadChecksum.Create(req, Stream.Null)!;
        var act = () => checksum.SetLength(0);
        act.Should().Throw<NotSupportedException>();
    }

    [TestMethod]
    public void Stream_Write_ThrowsNotSupported()
    {
        var req = Request("PUT", "/bucket/key", Array.Empty<byte>(), new Dictionary<string, string[]> { ["x-amz-checksum-sha256"] = new[] { Convert.ToBase64String(SHA256.HashData(Array.Empty<byte>())) } });
        var checksum = UploadChecksum.Create(req, Stream.Null)!;
        var act = () => checksum.Write(new byte[] { 1 }, 0, 1);
        act.Should().Throw<NotSupportedException>();
    }

    [TestMethod]
    public void Stream_ReadAsync_Passthrough()
    {
        byte[] data = new byte[] { 1, 2, 3 };
        string expected = Convert.ToBase64String(SHA256.HashData(data));
        var req = Request("PUT", "/bucket/key", data, new Dictionary<string, string[]> { ["x-amz-checksum-sha256"] = new[] { expected } });
        var checksum = UploadChecksum.Create(req, new MemoryStream(data))!;
        var buffer = new byte[3];
        var read = checksum.ReadAsync(buffer, 0, 3).GetAwaiter().GetResult();
        read.Should().Be(3);
        checksum.Verify();
        checksum.Value.Should().Be(expected);
    }

    private static S3Request Request(string method, string path, byte[] body, Dictionary<string, string[]> headers, bool contentLength = true)
    {
        if (contentLength)
            headers["content-length"] = new[] { body.Length.ToString() };
        var uri = new Uri("http://localhost" + path);
        var query = new Dictionary<string, string>();
        foreach (string pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = pair.Split('=', 2);
            query[parts[0]] = parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
        }
        return new S3Request(method, uri.AbsolutePath, query, headers, new MemoryStream(body));
    }
}
