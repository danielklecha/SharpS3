namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Auth;
using SharpS3.Dispatch;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.CallbackStorage;
using SharpS3.Storage.FileStorage;
using SharpS3.Storage.MemoryStorage;
using SharpS3.Streams;

[TestClass]
public sealed class CoverageCompletionTests
{
    [TestMethod]
    public async Task Dispatcher_UnsupportedRequest_WithNullCustomResponse_ThrowsNotImplemented()
    {
        var settings = new SharpS3Settings
        {
            EnableSignatures = false,
            DefaultRequestHandler = _ => Task.FromResult<S3ServerResponse?>(null)
        };
        var dispatcher = new S3RequestDispatcher(new InMemoryStorageBackend(), settings);
        var request = new S3Request(
            "POST",
            "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null);
        request.RequestType = S3RequestType.Unsupported;

        Func<Task> act = () => dispatcher.DispatchAsync(request);

        (await act.Should().ThrowAsync<S3Exception>())
            .Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public void Dispatcher_NonChecksumTrailer_OnReadRequest_IsAllowed()
    {
        var request = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-trailer"] = ["x-amz-meta-signature"]
            },
            Stream.Null);
        request.RequestType = S3RequestType.ObjectRead;
        var dispatcher = new S3RequestDispatcher(
            new InMemoryStorageBackend(),
            TestSharpS3Settings.Unsigned());
        MethodInfo validate = typeof(S3RequestDispatcher).GetMethod(
            "RejectUnsupportedChecksumOperations",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        validate.Invoking(method => method.Invoke(dispatcher, [request]))
            .Should().NotThrow();
    }

    [TestMethod]
    public void UploadChecksum_TrailerList_IgnoresNonChecksumNames()
    {
        var request = new S3Request(
            "PUT",
            "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-trailer"] = ["x-amz-meta-signature,x-amz-checksum-crc32"]
            },
            Stream.Null);

        Action act = () => UploadChecksum.Create(request, Stream.Null);

        act.Should().Throw<S3Exception>()
            .Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);
    }

    [TestMethod]
    public void ConditionalHeaders_NonMatchingIfNoneMatch_ReturnsAfterPrecedenceEvaluation()
    {
        DateTime lastModified = DateTime.UtcNow.AddHours(-1);
        var request = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null)
        {
            IfNoneMatch = ["\"other-etag\""],
            IfModifiedSince = DateTime.UtcNow.AddHours(1)
        };

        ConditionalHeaderEvaluator.EvaluateConditionalHeaders(
            request,
            "\"current-etag\"",
            lastModified,
            out bool notModified);

        notModified.Should().BeFalse();
    }

    [TestMethod]
    public void CopySourceConditionalHeaders_NonMatchingIfNoneMatch_ReturnsAfterPrecedenceEvaluation()
    {
        DateTime lastModified = DateTime.UtcNow.AddHours(-1);
        var request = new S3Request(
            "PUT",
            "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null)
        {
            CopySourceIfNoneMatch = ["\"other-etag\""],
            CopySourceIfModifiedSince = DateTime.UtcNow.AddHours(1)
        };

        Action act = () => ConditionalHeaderEvaluator.EvaluateCopySourceConditionalHeaders(
            request,
            "\"current-etag\"",
            lastModified);

        act.Should().NotThrow();
    }

    [TestMethod]
    public void KeyEncodingService_CoversWireTransportCopyAndCanonicalEncoding()
    {
        var service = new KeyEncodingService();

        service.DecodeKeyFromTransport(null!).Should().BeEmpty();
        service.DecodeKeyFromTransport("").Should().BeEmpty();
        service.DecodeKeyFromTransport("/bucket").Should().BeEmpty();
        service.DecodeKeyFromTransport("/bucket/folder/file.txt").Should().Be("folder/file.txt");
        service.DecodeKeyFromTransport("bucket//folder///file.txt").Should().Be("folder/file.txt");

        service.EncodeKeyForWire(null!).Should().BeEmpty();
        service.EncodeKeyForWire("").Should().BeEmpty();
        service.EncodeKeyForWire("folder/a b+").Should().Be("folder/a%20b%2B");

        service.DecodeCopySourceKey("bucket/folder%2Ffile").Should().Be("bucket/folder%2Ffile");

        service.CanonicalizeKeyForSigning(null!).Should().Be("/");
        service.CanonicalizeKeyForSigning("").Should().Be("/");
        service.CanonicalizeKeyForSigning("folder/a%20b").Should().Be("/folder/a%20b");
        service.CanonicalizeKeyForSigning("a b+c/~/caf\u00e9").Should()
            .Be("/a%20b%2Bc/~/caf%C3%A9");
    }

    [TestMethod]
    public async Task BucketPolicy_RoundTripsThroughClientAndMemoryStorage()
    {
        var backend = new InMemoryStorageBackend();
        var settings = new SharpS3Settings { EnableSignatures = false };
        var handler = new SharpS3TestHttpHandler(
            new SharpS3Server(settings),
            new S3RequestDispatcher(backend, settings));
        using var client = new SharpS3Client(
            new SharpS3ClientOptions
            {
                Endpoint = new Uri("http://localhost"),
                ForcePathStyle = true
            },
            new HttpClient(handler, disposeHandler: false));

        await client.CreateBucketAsync("policy-bucket");
        var absent = async () => await client.GetBucketPolicyAsync("policy-bucket");
        await absent.Should().ThrowAsync<SharpS3ClientException>();

        const string policy = """{"Version":"2012-10-17","Statement":[]}""";
        await client.PutBucketPolicyAsync("policy-bucket", policy);
        (await client.GetBucketPolicyAsync("policy-bucket")).Should().Be(policy);
        await client.DeleteBucketPolicyAsync("policy-bucket");
        await absent.Should().ThrowAsync<SharpS3ClientException>();

        Func<Task> putEmpty = async () => await client.PutBucketPolicyAsync("policy-bucket", " ");
        await putEmpty.Should().ThrowAsync<ArgumentNullException>();
        Func<Task> getEmptyBucket = async () => await client.GetBucketPolicyAsync(" ");
        await getEmptyBucket.Should().ThrowAsync<ArgumentNullException>();
        Func<Task> deleteEmptyBucket = async () => await client.DeleteBucketPolicyAsync(null!);
        await deleteEmptyBucket.Should().ThrowAsync<ArgumentNullException>();
    }

    [TestMethod]
    public async Task BucketPolicy_RoundTripsThroughFileStorage()
    {
        string root = Path.Combine(Path.GetTempPath(), "sharps3-policy-" + Guid.NewGuid().ToString("N"));
        try
        {
            var backend = new FileSystemStorageBackend(
                Path.Combine(root, "storage"),
                Path.Combine(root, "staging"));
            await backend.CreateBucketService!.CreateBucketAsync("policy-bucket", null);

            await backend.PutBucketPolicyService!.PutBucketPolicyAsync("policy-bucket", "first-policy");
            (await backend.GetBucketPolicyService!.GetBucketPolicyAsync("policy-bucket"))
                .Should().Be("first-policy");

            var restarted = new FileSystemStorageBackend(
                Path.Combine(root, "storage"),
                Path.Combine(root, "staging"));
            (await restarted.GetBucketPolicyService!.GetBucketPolicyAsync("policy-bucket"))
                .Should().Be("first-policy");
            await restarted.DeleteBucketPolicyService!.DeleteBucketPolicyAsync("policy-bucket");
            (await restarted.GetBucketPolicyService!.GetBucketPolicyAsync("policy-bucket"))
                .Should().BeEmpty();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task CallbackBucketPolicy_InvokesConfiguredCallbacks()
    {
        var backend = new CallbackStorageBackend();
        backend.GetBucketPolicy = (bucket, _) => Task.FromResult(bucket + "-policy");
        backend.PutBucketPolicy = (bucket, policy, _) => Task.CompletedTask;
        backend.DeleteBucketPolicy = (bucket, _) => Task.CompletedTask;

        (await backend.GetBucketPolicyService!.GetBucketPolicyAsync("bucket"))
            .Should().Be("bucket-policy");
        await backend.PutBucketPolicyService!.PutBucketPolicyAsync("bucket", "policy");
        await backend.DeleteBucketPolicyService!.DeleteBucketPolicyAsync("bucket");

        var missing = new CallbackStorageBackend();
        missing.GetBucketPolicyService.Should().BeNull();
        missing.PutBucketPolicyService.Should().BeNull();
        missing.DeleteBucketPolicyService.Should().BeNull();
    }

    [TestMethod]
    public void MultipartChecksumHelpers_CoverEveryAlgorithmAndInvalidModel()
    {
        string[] algorithms = ["CRC32", "CRC32C", "CRC64NVME", "SHA1", "SHA256"];
        foreach (string algorithm in algorithms)
        {
            var checksum = new ObjectChecksum { Algorithm = algorithm, Value = "value", Type = "COMPOSITE" };
            var part = new Part();
            MultipartChecksumService.SetPartChecksum(part, checksum);
            MultipartChecksumService.GetPartChecksum(part)!.Algorithm.Should().Be(algorithm);

            var completed = new CompleteMultipartUploadResult();
            MultipartChecksumService.SetCompletedChecksum(completed, checksum);
            var copied = new CopyPartResult();
            MultipartChecksumService.SetCopyPartChecksum(copied, checksum);

            PropertyInfo property = typeof(Part).GetProperty("Checksum" + algorithm)!;
            property.GetValue(part).Should().Be("value");
            typeof(CompleteMultipartUploadResult).GetProperty("Checksum" + algorithm)!.GetValue(completed)
                .Should().Be("value");
            typeof(CopyPartResult).GetProperty("Checksum" + algorithm)!.GetValue(copied)
                .Should().Be("value");
        }

        MultipartChecksumService.SetPartChecksum(new Part(), null);
        MultipartChecksumService.SetCompletedChecksum(new CompleteMultipartUploadResult(), null);
        MultipartChecksumService.SetCopyPartChecksum(new CopyPartResult(), null);
        MultipartChecksumService.SetListPartsChecksumOptions(new ListPartsResult(), null);
        MultipartChecksumService.GetPartChecksum(new Part()).Should().BeNull();

        Action badPart = () => MultipartChecksumService.SetPartChecksum(
            new Part(), new ObjectChecksum { Algorithm = "MD5", Value = "x" });
        badPart.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.NotImplemented);
        Action badCompleted = () => MultipartChecksumService.SetCompletedChecksum(
            new CompleteMultipartUploadResult(), new ObjectChecksum { Algorithm = "MD5", Value = "x" });
        badCompleted.Should().Throw<S3Exception>();
        Action badCopy = () => MultipartChecksumService.SetCopyPartChecksum(
            new CopyPartResult(), new ObjectChecksum { Algorithm = "MD5", Value = "x" });
        badCopy.Should().Throw<S3Exception>();
        Action badList = () => MultipartChecksumService.SetListPartsChecksumOptions(
            new ListPartsResult(), new MultipartChecksumOptions("SHA256"));
        badList.Should().NotThrow();

        var options = new MultipartChecksumOptions("SHA256", "COMPOSITE");
        var stored = new ObjectChecksum { Algorithm = "SHA256", Value = "stored" };
        Action missingStored = () => MultipartChecksumService.ValidatePart(
            options, new Part { ChecksumSHA256 = "stored" }, null);
        missingStored.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.NotImplemented);
        Action wrongStoredAlgorithm = () => MultipartChecksumService.ValidatePart(
            options, new Part { ChecksumSHA256 = "stored" },
            new ObjectChecksum { Algorithm = "CRC32", Value = "stored" });
        wrongStoredAlgorithm.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.InvalidPart);
        Action noConfiguration = () => MultipartChecksumService.ValidatePart(
            null, new Part { ChecksumSHA256 = "stored" }, stored);
        noConfiguration.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.NotImplemented);
        Action expectedWithoutOptions = () => MultipartChecksumService.ValidateCompletion(
            null, stored, null, null);
        expectedWithoutOptions.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.NotImplemented);
        MultipartChecksumService.ValidateCompletion(null, null, null, null);
        Action actualMissing = () => MultipartChecksumService.ValidateCompletion(options, stored, null, null);
        actualMissing.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.BadDigest);

        var multiple = new Part { ChecksumCRC32 = "a", ChecksumCRC32C = "b" };
        Action multipleChecksums = () => MultipartChecksumService.ValidatePart(
            new MultipartChecksumOptions("CRC32"), multiple, new ObjectChecksum
            {
                Algorithm = "CRC32", Value = "a"
            });
        multipleChecksums.Should().Throw<S3Exception>();

        var list = new ListPartsResult();
        var malformedOptions = new MultipartChecksumOptions("SHA256");
        typeof(MultipartChecksumOptions).GetField("<Algorithm>k__BackingField",
            BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(malformedOptions, "MD5");
        Action unsupportedListAlgorithm = () =>
            MultipartChecksumService.SetListPartsChecksumOptions(list, malformedOptions);
        unsupportedListAlgorithm.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public void ObjectLockPolicy_CoversValidationAndDefaultRetentionBranches()
    {
        Action nullConfiguration = () => ObjectLockPolicy.CopyConfiguration(null!);
        nullConfiguration.Should().Throw<S3Exception>();
        Action noDefault = () => ObjectLockPolicy.CopyConfiguration(new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule()
        });
        noDefault.Should().Throw<S3Exception>();
        Action bothDurations = () => ObjectLockPolicy.CopyConfiguration(new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule
            {
                DefaultRetention = new DefaultRetention
                {
                    Mode = RetentionModeEnum.Governance, Days = 1, Years = 1
                }
            }
        });
        bothDurations.Should().Throw<S3Exception>();
        Action invalidDays = () => ObjectLockPolicy.CopyConfiguration(new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule
            {
                DefaultRetention = new DefaultRetention { Mode = RetentionModeEnum.Compliance, Days = 0 }
            }
        });
        invalidDays.Should().Throw<S3Exception>();
        Action invalidYears = () => ObjectLockPolicy.CopyConfiguration(new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule
            {
                DefaultRetention = new DefaultRetention { Mode = RetentionModeEnum.Governance, Years = 101 }
            }
        });
        invalidYears.Should().Throw<S3Exception>();

        var daysConfiguration = new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule
            {
                DefaultRetention = new DefaultRetention { Mode = RetentionModeEnum.Governance, Days = 3 }
            }
        };
        DateTime modified = DateTime.UtcNow;
        var resolvedDays = ObjectLockPolicy.ResolveNewVersion(daysConfiguration, modified, null, null);
        resolvedDays.Retention!.RetainUntilDate.Should().Be(modified.AddDays(3));
        var yearsConfiguration = new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule
            {
                DefaultRetention = new DefaultRetention { Mode = RetentionModeEnum.Compliance, Years = 2 }
            }
        };
        ObjectLockPolicy.ResolveNewVersion(yearsConfiguration, modified, null, null).Retention!
            .RetainUntilDate.Should().Be(modified.AddYears(2));

        Action lockWithoutConfiguration = () => ObjectLockPolicy.ResolveNewVersion(
            null, modified, new LegalHold("ON"), null);
        lockWithoutConfiguration.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.InvalidRequest);
        var explicitRetention = new Retention(RetentionModeEnum.Governance, modified.AddDays(5));
        ObjectLockPolicy.ResolveNewVersion(daysConfiguration, modified, null, explicitRetention).Retention!
            .RetainUntilDate.Should().Be(explicitRetention.RetainUntilDate);
        ObjectLockPolicy.CopyConfiguration(new ObjectLockConfiguration { ObjectLockEnabled = "Enabled" })
            .Rule.Should().BeNull();

        Action shorten = () => ObjectLockPolicy.ValidateRetentionChange(
            new Retention(RetentionModeEnum.Compliance, modified.AddDays(5)),
            new Retention(RetentionModeEnum.Governance, modified.AddDays(10)));
        shorten.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.AccessDenied);
        ObjectLockPolicy.EnsureCanDelete(new LegalHold("OFF"), new Retention(RetentionModeEnum.Governance, modified.AddDays(-1)));
        Action held = () => ObjectLockPolicy.EnsureCanDelete(new LegalHold("ON"), null);
        held.Should().Throw<S3Exception>();
        Action nullRetention = () => ObjectLockPolicy.CopyRetention(null!);
        nullRetention.Should().Throw<S3Exception>();
    }

    [TestMethod]
    public void SystemMetadata_CoversEncodingFilteringAndPartSizes()
    {
        var request = new S3Request("PUT", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["Content-Encoding"] = ["gzip, aws-chunked, br"],
                ["x-amz-storage-class"] = ["STANDARD"],
                ["Cache-Control"] = ["max-age=60"]
            },
            Stream.Null, new SharpS3Settings());
        var metadata = new Dictionary<string, string>();
        S3SystemMetadata.CaptureFromRequest(request, metadata);
        metadata.Should().Contain(S3SystemMetadata.ToKey("Content-Encoding"), "gzip,br");
        metadata.Should().Contain(S3SystemMetadata.ToKey("Cache-Control"), "max-age=60");
        metadata.Should().NotContainKey(S3SystemMetadata.ToKey("x-amz-storage-class"));

        var encodingOnly = new S3Request("PUT", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["Content-Encoding"] = ["aws-chunked"] },
            Stream.Null, settings: new SharpS3Settings());
        var onlyAwsChunked = new Dictionary<string, string>();
        S3SystemMetadata.CaptureFromRequest(encodingOnly, onlyAwsChunked);
        onlyAwsChunked.Should().NotContainKey(S3SystemMetadata.ToKey("Content-Encoding"));
        var invalidStorageClass = new S3Request("PUT", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["x-amz-storage-class"] = ["invalid"] },
            Stream.Null, settings: new SharpS3Settings());
        Action invalidClass = () => S3SystemMetadata.CaptureFromRequest(invalidStorageClass, new Dictionary<string, string>());
        invalidClass.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.InvalidStorageClass);
        S3SystemMetadata.IsSystemKey(null!).Should().BeFalse();

        var response = S3SystemMetadata.ToResponseHeaders(new[]
        {
            new KeyValuePair<string, string>("", "ignored"),
            new KeyValuePair<string, string>("sys:unknown", "ignored"),
            new KeyValuePair<string, string>("sys:content-type", "text/plain"),
            new KeyValuePair<string, string>("sys:cache-control", "no-cache"),
            new KeyValuePair<string, string>("x-amz-meta-color", "blue"),
            new KeyValuePair<string, string>("owner", "team")
        }).ToArray();
        response.Should().Contain(new KeyValuePair<string, string>("Cache-Control", "no-cache"));
        response.Should().Contain(new KeyValuePair<string, string>("x-amz-meta-color", "blue"));
        response.Should().Contain(new KeyValuePair<string, string>("x-amz-meta-owner", "team"));
        S3SystemMetadata.ToResponseHeaders(null).Should().BeEmpty();
        S3SystemMetadata.GetContentTypeOverride(null).Should().BeNull();
        S3SystemMetadata.GetContentTypeOverride([new("sys:cache-control", "none")]).Should().BeNull();
        S3SystemMetadata.GetContentTypeOverride([new("SYS:CONTENT-TYPE", "text/csv")]).Should().Be("text/csv");

        var withSizes = new Dictionary<string, string>();
        S3SystemMetadata.SetPartSizes(withSizes, [1, 22, 333]);
        S3SystemMetadata.GetPartSizes(withSizes).Should().Equal(1, 22, 333);
        S3SystemMetadata.GetPartSizes(null).Should().BeNull();
        S3SystemMetadata.GetPartSizes([new(S3SystemMetadata.PartSizesKey, "")]).Should().BeNull();
        S3SystemMetadata.GetPartSizes([new(S3SystemMetadata.PartSizesKey, "1,bad")]).Should().BeNull();
        Action nullMetadata = () => S3SystemMetadata.SetPartSizes(null!, []);
        nullMetadata.Should().Throw<ArgumentNullException>();
        S3SystemMetadata.UserEntries(null).Should().BeEmpty();
        S3SystemMetadata.UserEntries([
            new("sys:cache-control", "no-cache"),
            new("color", "blue")
        ]).Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>("color", "blue"));

        MethodInfo uriEncode = typeof(KeyEncodingService).GetMethod(
            "UriEncode", BindingFlags.NonPublic | BindingFlags.Static)!;
        uriEncode.Invoke(null, ["", true]).Should().Be("");
        uriEncode.Invoke(null, ["a/b", false]).Should().Be("a/b");
    }

    [TestMethod]
    public void AclBuilder_CoversHeaderGrantsAndCannedOwnerCases()
    {
        var settings = new SharpS3Settings();
        var owner = S3AclPolicyBuilder.CreateOwner("owner");
        var grants = new S3Request("PUT", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-grant-read"] = ["id=\"quoted\",uri=\"" + S3AclAuthorizer.AllUsersUri + "\""],
                ["x-amz-grant-write"] = ["id=writer"],
                ["x-amz-grant-read-acp"] = ["emailAddress=user@example.test"],
            }, Stream.Null, settings);
        Action emailGrant = () => S3AclPolicyBuilder.FromHeaders(grants, owner, "bucket-owner", false);
        emailGrant.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.UnresolvableGrantByEmailAddress);

        var good = new S3Request("PUT", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-grant-full-control"] = ["id=\"quoted,user\", uri=" + S3AclAuthorizer.AllUsersUri]
            }, Stream.Null, settings);
        S3AclPolicyBuilder.FromHeaders(good, owner, null, false)!.Acl!.Grants.Should().HaveCount(2);
        S3AclPolicyBuilder.HasAclHeaders(good).Should().BeTrue();
        S3AclPolicyBuilder.FromHeaders(new S3Request("PUT", "/bucket",
            new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null, settings),
            owner, null, true).Should().BeNull();

        var read = new S3Request("PUT", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>
        {
            ["x-amz-acl"] = ["bucket-owner-read"]
        }, Stream.Null, settings);
        S3AclPolicyBuilder.FromHeaders(read, owner, "bucket-owner", false)!
            .Acl!.Grants.Should().Contain(grant => grant.Grantee.ID == "bucket-owner");
        var full = new S3Request("PUT", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>
        {
            ["x-amz-acl"] = ["bucket-owner-full-control"]
        }, Stream.Null, settings);
        S3AclPolicyBuilder.FromHeaders(full, owner, "bucket-owner", false)!
            .Acl!.Grants.Should().Contain(grant => grant.Permission == PermissionEnum.FullControl
                && grant.Grantee.ID == "bucket-owner");

        foreach (string invalid in new[] { "missing-equals", "id=", "unknown=value" })
        {
            var request = new S3Request("PUT", "/bucket", new Dictionary<string, string>(),
                new Dictionary<string, string[]>
            {
                ["x-amz-grant-read"] = [invalid]
            }, Stream.Null, settings);
            Action action = () => S3AclPolicyBuilder.FromHeaders(request, owner, null, true);
            action.Should().Throw<S3Exception>();
        }

        var uploaded = new AccessControlPolicy(
            new Owner("new-owner", "New"),
            new AccessControlList([new Grant(new CanonicalUser { ID = "owner" }, PermissionEnum.Read)]));
        S3AclPolicyBuilder.NormalizeUploaded(uploaded, owner, allowOwnerChange: true).Owner!.ID
            .Should().Be("new-owner");
        var malformed = new AccessControlPolicy(owner, new AccessControlList([new Grant(null!, PermissionEnum.Read)]));
        Action malformedAction = () => S3AclPolicyBuilder.NormalizeUploaded(malformed, owner);
        malformedAction.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.MalformedACLError);

        var invalidUriPolicy = new AccessControlPolicy(owner, new AccessControlList(
            [new Grant(new Group { URI = "http://invalid.example/group" }, PermissionEnum.Read)]));
        Action invalidUri = () => S3AclPolicyBuilder.NormalizeUploaded(invalidUriPolicy, owner);
        invalidUri.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.InvalidArgument);
        var emailPolicy = new AccessControlPolicy(owner, new AccessControlList(
            [new Grant(new CanonicalUser { EmailAddress = "user@example.test" }, PermissionEnum.Read)]));
        Action email = () => S3AclPolicyBuilder.NormalizeUploaded(emailPolicy, owner);
        email.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.UnresolvableGrantByEmailAddress);
    }

    [TestMethod]
    public void AclAuthorizer_StaticPermissionRules_CoverAnonymousAndGroups()
    {
        var owner = S3Principal.ForAccessKey("owner");
        var other = S3Principal.ForAccessKey("other");
        var anonymous = S3Principal.Anonymous;
        var policy = new AccessControlPolicy(new Owner("owner", "Owner"), new AccessControlList(
            [
                new Grant(new Group { URI = S3AclAuthorizer.AllUsersUri }, PermissionEnum.Read),
                new Grant(new Group { URI = S3AclAuthorizer.AuthenticatedUsersUri }, PermissionEnum.Write),
                new Grant(new CanonicalUser { ID = "other" }, PermissionEnum.ReadAcp)
            ]));

        S3AclAuthorizer.HasPermission(policy, PermissionEnum.Write, anonymous).Should().BeFalse();
        S3AclAuthorizer.HasPermission(policy, PermissionEnum.Read, anonymous).Should().BeTrue();
        S3AclAuthorizer.HasPermission(policy, PermissionEnum.Write, other).Should().BeTrue();
        S3AclAuthorizer.HasPermission(policy, PermissionEnum.ReadAcp, other).Should().BeTrue();
        S3AclAuthorizer.HasPermission(policy, PermissionEnum.FullControl, owner).Should().BeTrue();
        S3AclAuthorizer.HasPermission(null, PermissionEnum.Read, owner).Should().BeFalse();
        S3AclAuthorizer.HasPermission(policy, PermissionEnum.Read, null!).Should().BeFalse();
        S3AclAuthorizer.IsOwner(policy, owner).Should().BeTrue();
        S3AclAuthorizer.IsOwner(policy, anonymous).Should().BeFalse();
        S3AclAuthorizer.IsOwner(new AccessControlPolicy(), owner).Should().BeFalse();
    }

    [TestMethod]
    public async Task AclAuthorizer_HandlesEmptyResourcesMissingBucketsAndDeniedOwners()
    {
        var settings = new SharpS3Settings();
        var backend = new CallbackStorageBackend();
        var authorizer = new S3AclAuthorizer(backend);
        var principal = S3Principal.ForAccessKey("owner");

        foreach (S3RequestType type in new[]
        {
            S3RequestType.BucketReadPolicy, S3RequestType.BucketWritePolicy,
            S3RequestType.ObjectRead
        })
        {
            var empty = new S3Request("GET", "/", new Dictionary<string, string>(),
                new Dictionary<string, string[]>(), Stream.Null, settings)
            {
                RequestType = type,
                Bucket = null,
                Key = null
            };
            await authorizer.AuthorizeAsync(empty, principal);
        }

        backend.GetBucketAcl = (_, _) => throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        var missing = new S3Request("GET", "/missing", new Dictionary<string, string>(),
            new Dictionary<string, string[]>(), Stream.Null, settings)
        {
            RequestType = S3RequestType.BucketReadPolicy,
            Bucket = "missing"
        };
        await authorizer.AuthorizeAsync(missing, principal);

        backend.GetBucketAcl = (_, _) => Task.FromResult(
            new AccessControlPolicy(new Owner("other", "Other"), new AccessControlList([])));
        var denied = new S3Request("PUT", "/bucket", new Dictionary<string, string>(),
            new Dictionary<string, string[]>(), Stream.Null, settings)
        {
            RequestType = S3RequestType.BucketWritePolicy,
            Bucket = "bucket"
        };
        Func<Task> deniedOwner = () => authorizer.AuthorizeAsync(denied, principal);
        await deniedOwner.Should().ThrowAsync<S3Exception>().Where(ex =>
            ex.Error!.Code == ErrorCode.AccessDenied);

        Action missingAclService = () =>
        {
            var unsupported = new S3AclAuthorizer(new EmptyStorageBackend());
            unsupported.AuthorizeAsync(missing, principal).GetAwaiter().GetResult();
        };
        missingAclService.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public async Task MemoryStorage_CoversContextAndLockDefensivePaths()
    {
        var context = new InMemoryProviderContext();
        context.HasBucketBeenVersioned("missing").Should().BeFalse();
        Action noMeta = () => context.GetBucketMeta("missing");
        noMeta.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.NoSuchBucket);
        context._Buckets.TryAdd("bucket", new ConcurrentDictionary<string, StoredObject>(StringComparer.Ordinal));
        context.GetObjectVersion("bucket", "key", null).Should().BeNull();

        var backend = new InMemoryStorageBackend();
        backend.MaxTotalBytes = 100;
        backend.MaxTotalBytes.Should().Be(100);
        await backend.CreateBucketService!.CreateBucketAsync("normal-bucket", null);
        Func<Task> noLock = () => backend.ObjectLock!.GetObjectLockConfigurationAsync("normal-bucket");
        await noLock.Should().ThrowAsync<S3Exception>().Where(ex =>
            ex.Error!.Code == ErrorCode.ObjectLockConfigurationNotFoundError);

        await backend.ObjectLock!.CreateLockedBucketAsync("locked-bucket", null);
        Func<Task> duplicate = () => backend.ObjectLock.CreateLockedBucketAsync("locked-bucket", null);
        await duplicate.Should().ThrowAsync<S3Exception>().Where(ex =>
            ex.Error!.Code == ErrorCode.BucketAlreadyOwnedByYou);
        Func<Task> missingObject = () => backend.GetLegalHoldService!.GetLegalHoldAsync(
            "locked-bucket", "missing");
        await missingObject.Should().ThrowAsync<S3Exception>().Where(ex =>
            ex.Error!.Code == ErrorCode.NoSuchKey);
    }

    [TestMethod]
    public async Task MemoryMultipart_ReplacesPartWithSmallerPayloadAndRejectsNonconsecutiveChecksumPart()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("bucket", null);
        var upload = await backend.MultipartChecksums!.CreateChecksumMultipartUploadAsync(
            "bucket", "key", new MultipartChecksumOptions("SHA256", "COMPOSITE"), null, null);
        await backend.MultipartChecksums.UploadChecksumPartAsync(
            "bucket", "key", upload.UploadId, 1, new MemoryStream([1, 2, 3, 4]), 4, null);
        await backend.MultipartChecksums.UploadChecksumPartAsync(
            "bucket", "key", upload.UploadId, 1, new MemoryStream([9]), 1, null);

        Func<Task> completeGap = () => backend.MultipartChecksums.CompleteChecksumMultipartUploadAsync(
            "bucket", "key", upload.UploadId,
            new CompleteMultipartUpload(new List<Part> { new() { PartNumber = 2, ETag = "etag" } }),
            null, null, null);
        await completeGap.Should().ThrowAsync<S3Exception>().Where(ex =>
            ex.Error!.Code == ErrorCode.InvalidPartOrder || ex.Error!.Code == ErrorCode.InvalidPart);
    }

    [TestMethod]
    public void RequestTelemetry_CompletedOperationsAreNoOps()
    {
        var settings = new SharpS3Settings();
        using var telemetry = new S3ServerTelemetry(settings.Telemetry, () => settings, () => true);
        var request = new RequestTelemetry(telemetry, startActivity: false);
        request.MarkError("First", "auth");
        request.MarkSignatureOutcome("verified");
        request.Complete(200);
        request.IsCompleted.Should().BeTrue();

        request.MarkError("Second", "dispatch");
        request.MarkSignatureOutcome("ignored");
        request.MarkResponseError(ErrorCode.AccessDenied);
        request.MarkException(new InvalidOperationException(), "callback");
        request.RecordObjectSize(10);
        request.RecordDeleteMultipleResult(new DeleteResult());
        request.RecordPutCleanupFailure(new InvalidOperationException());
        request.StartStage("after").Should().BeNull();
        request.StartCallback("after").Should().BeNull();
        request.Complete(new OperationCanceledException());
        request.Complete(new S3Exception(new Error(ErrorCode.AccessDenied)));
        RequestTelemetry.Current = request;
        RequestTelemetry.StartCurrentStage("after").Should().BeNull();
        RequestTelemetry.StartCurrentCallback("after").Should().BeNull();
        RequestTelemetry.Current = null;
    }

    [TestMethod]
    public void RequestTelemetry_MarkError_PreservesFirstStageAndHandlesEmptyValues()
    {
        var settings = new SharpS3Settings();
        using var telemetry = new S3ServerTelemetry(settings.Telemetry, () => settings, () => true);
        var request = new RequestTelemetry(telemetry, startActivity: false);

        request.MarkError("first-error", "auth");
        request.MarkError("replacement-error", "dispatch");
        request.MarkError(null, null);
        request.MarkError("", "");

        typeof(RequestTelemetry).GetField("_ErrorType", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(request).Should().Be("replacement-error");
        typeof(RequestTelemetry).GetField("_ErrorStage", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(request).Should().Be("auth");

        var emptyStageRequest = new RequestTelemetry(telemetry, startActivity: false);
        emptyStageRequest.MarkError(null, "");
        typeof(RequestTelemetry).GetField("_ErrorStage", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(emptyStageRequest).Should().BeNull();
    }

    [TestMethod]
    public void AwsChunkedStream_SyncDefensiveLineAndTrailerPaths()
    {
        foreach (string encoded in new[] { "\r", "x\rY", "0\r\n\r\nextra" })
        {
            using var stream = new AwsChunkedDecodingStream(new MemoryStream(Encoding.UTF8.GetBytes(encoded)));
            Action read = () => stream.Read(new byte[1], 0, 1);
            read.Should().Throw<Exception>();
        }

        const string missingTrailerCrLf = "0\r\ntrailer:value";
        using var truncated = new AwsChunkedDecodingStream(
            new MemoryStream(Encoding.UTF8.GetBytes(missingTrailerCrLf)));
        Action readTruncated = () => truncated.Read(new byte[1], 0, 1);
        readTruncated.Should().Throw<EndOfStreamException>();

        const string malformedTrailer = "0\r\n:ignored\r\n\r\n";
        using var malformed = new AwsChunkedDecodingStream(
            new MemoryStream(Encoding.UTF8.GetBytes(malformedTrailer)));
        malformed.Read(new byte[1], 0, 1).Should().Be(0);

        const string duplicateChecksum = "0\r\nx-amz-checksum-crc32:a\r\nx-amz-checksum-crc32:b\r\n\r\n";
        using var duplicate = new AwsChunkedDecodingStream(
            new MemoryStream(Encoding.UTF8.GetBytes(duplicateChecksum)));
        Action duplicateRead = () => duplicate.Read(new byte[1], 0, 1);
        duplicateRead.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.InvalidRequest);

        foreach (string encoded in new[] { "1\r\nA", "1\r\nA\r", "1\r\nA\n" })
        {
            using var malformedChunk = new AwsChunkedDecodingStream(
                new MemoryStream(Encoding.UTF8.GetBytes(encoded)));
            Action action = () => malformedChunk.Read(new byte[1], 0, 1);
            action.Should().Throw<Exception>();
        }
    }

    [TestMethod]
    public async Task FileStorage_CopyFileIntoDirectoryKey_CoversDirectoryCommitPath()
    {
        string root = Path.Combine(Path.GetTempPath(), "sharps3-copy-dir-" + Guid.NewGuid().ToString("N"));
        try
        {
            var backend = new FileSystemStorageBackend(
                Path.Combine(root, "storage"), Path.Combine(root, "staging"));
            await backend.CreateBucketService!.CreateBucketAsync("source-bucket", null);
            await backend.CreateBucketService.CreateBucketAsync("dest-bucket", null);
            byte[] data = Encoding.UTF8.GetBytes("payload");
            await backend.ChecksumPut.PutObjectWithChecksumAsync(
                "source-bucket", "source.txt", new MemoryStream(data), data.Length, "text/plain",
                new Dictionary<string, string> { ["source"] = "metadata" },
                new ObjectChecksum
                {
                    Algorithm = "CRC32", Type = "COMPOSITE",
                    Value = MultipartChecksumService.Calculate("CRC32", data)
                }, null, null);

            CopyObjectResult copied = await backend.CopyObjectService!.CopyObjectAsync(
                "source-bucket", "source.txt", "dest-bucket", "folder/");
            copied.ETag.Should().NotBeNullOrEmpty();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task ObjectKeyLocks_ReleasesAcquiredStripesOnCancellation()
    {
        var locks = new ObjectKeyLocks();
        (string Bucket, string Key) first = ("bucket", "key-0");
        (string Bucket, string Key) second = ("bucket", "key-1");
        uint Index((string Bucket, string Key) resource) =>
            (uint)StringComparer.Ordinal.GetHashCode(resource.Bucket + "\n" + resource.Key) % 256;
        if (Index(first) > Index(second))
            (first, second) = (second, first);

        using IDisposable held = await locks.AcquireAsync(second.Bucket, second.Key, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        Task<IDisposable> blocked = locks.AcquireManyAsync([first, second], cancellation.Token);
        await Task.Delay(25);
        cancellation.Cancel();
        Func<Task> cancelled = async () => await blocked;
        await cancelled.Should().ThrowAsync<OperationCanceledException>();
        held.Dispose();

        IDisposable releaser = await locks.AcquireAsync(first.Bucket, first.Key, CancellationToken.None);
        releaser.Dispose();
        releaser.Dispose();
    }

    [TestMethod]
    public void S3Request_RejectsCopySourceWithoutBucketAndUnsupportedPostSubresources()
    {
        var settings = new SharpS3Settings();
        var copyRequest = new S3Request("PUT", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>(), Stream.Null, settings);
        MethodInfo parseCopy = typeof(S3Request).GetMethod(
            "ParseCopySourceHeader", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Action invalidCopy = () => parseCopy.Invoke(copyRequest, ["/"]);
        invalidCopy.Should().Throw<TargetInvocationException>()
            .WithInnerException<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.InvalidArgument);

        var delete = new S3Request("POST", "/bucket/key", new Dictionary<string, string> { ["delete"] = "" },
            new Dictionary<string, string[]>(), Stream.Null, settings);
        delete.RequestType.Should().Be(S3RequestType.Unsupported);
        var unknownPost = new S3Request("POST", "/bucket/key", new Dictionary<string, string> { ["acl"] = "" },
            new Dictionary<string, string[]>(), Stream.Null, settings);
        unknownPost.RequestType.Should().Be(S3RequestType.Unsupported);
    }

    [TestMethod]
    public async Task UploadChecksum_CoversValidationAndStreamContract()
    {
        var settings = new SharpS3Settings();
        byte[] body = Encoding.ASCII.GetBytes("123456789");
        static S3Request Request(Dictionary<string, string[]> headers, Stream? body = null) =>
            new("PUT", "/bucket/key", new Dictionary<string, string>(),
                headers, body ?? Stream.Null, new SharpS3Settings());

        Action multipleHeaders = () => UploadChecksum.Create(Request(new()
        {
            ["x-amz-checksum-crc32"] = ["y/Q5Jg=="],
            ["x-amz-checksum-sha256"] = ["x"]
        }), Stream.Null);
        multipleHeaders.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.InvalidRequest);
        Action multipleTrailers = () => UploadChecksum.Create(Request(new()
        {
            ["x-amz-trailer"] = ["x-amz-checksum-crc32,x-amz-checksum-sha256"]
        }), Stream.Null);
        multipleTrailers.Should().Throw<S3Exception>();
        Action both = () => UploadChecksum.Create(Request(new()
        {
            ["x-amz-checksum-crc32"] = ["y/Q5Jg=="],
            ["x-amz-trailer"] = ["x-amz-checksum-crc32"]
        }), Stream.Null);
        both.Should().Throw<S3Exception>();
        Action algorithmOnly = () => UploadChecksum.Create(Request(new()
        {
            ["x-amz-sdk-checksum-algorithm"] = ["CRC32"]
        }), Stream.Null);
        algorithmOnly.Should().Throw<S3Exception>();
        Action mismatch = () => UploadChecksum.Create(Request(new()
        {
            ["x-amz-sdk-checksum-algorithm"] = ["SHA256"],
            ["x-amz-checksum-crc32"] = ["y/Q5Jg=="]
        }), Stream.Null);
        mismatch.Should().Throw<S3Exception>();
        Action trailerWithoutChunked = () => UploadChecksum.Create(Request(new()
        {
            ["x-amz-trailer"] = ["x-amz-checksum-crc32"]
        }), Stream.Null);
        trailerWithoutChunked.Should().Throw<S3Exception>();
        Action emptyHeader = () => UploadChecksum.Create(Request(new()
        {
            ["x-amz-checksum-crc32"] = [" "]
        }), Stream.Null);
        emptyHeader.Should().Throw<S3Exception>();
        Action malformed = () => UploadChecksum.Create(Request(new()
        {
            ["x-amz-checksum-crc32"] = ["not-base64"]
        }), Stream.Null);
        malformed.Should().Throw<S3Exception>().Which.Error!.Code.Should().Be(ErrorCode.BadDigest);

        using var checksum = UploadChecksum.Create(Request(new()
        {
            ["x-amz-checksum-crc32"] = ["y/Q5Jg=="]
        }), new MemoryStream(body))!;
        checksum.HeaderName.Should().Be("x-amz-checksum-crc32");
        checksum.CanRead.Should().BeTrue();
        checksum.CanSeek.Should().BeFalse();
        checksum.CanWrite.Should().BeFalse();
        byte[] first = new byte[4];
        (await checksum.ReadAsync(first, 0, first.Length)).Should().Be(4);
        byte[] rest = new byte[5];
        checksum.Read(rest, 0, rest.Length).Should().Be(5);
        checksum.Verify();
        checksum.Verify();
        checksum.Value.Should().Be("y/Q5Jg==");
        Action length = () => _ = checksum.Length;
        length.Should().Throw<NotSupportedException>();
        Action position = () => _ = checksum.Position;
        position.Should().Throw<NotSupportedException>();
        Action seek = () => checksum.Seek(0, SeekOrigin.Begin);
        seek.Should().Throw<NotSupportedException>();
        Action setLength = () => checksum.SetLength(0);
        setLength.Should().Throw<NotSupportedException>();
        Action write = () => checksum.Write(body, 0, body.Length);
        write.Should().Throw<NotSupportedException>();
        checksum.Flush();
        UploadChecksum.ValidateTrailers(Request(new Dictionary<string, string[]>()), null);
    }

    [TestMethod]
    public async Task FileMultipart_DefensivelyRejectsLocksAndCorruptMetadata()
    {
        string root = Path.Combine(Path.GetTempPath(), "sharps3-multipart-defensive-" + Guid.NewGuid().ToString("N"));
        try
        {
            var backend = new FileSystemStorageBackend(
                Path.Combine(root, "storage"), Path.Combine(root, "staging"));
            await backend.CreateBucketService!.CreateBucketAsync("bucket", null);
            var future = new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(1));

            Func<Task> lockedOptions = () => backend.MultipartUploadOptions!
                .CreateMultipartUploadAsync("bucket", "key", new MultipartUploadOptions { Retention = future });
            (await lockedOptions.Should().ThrowAsync<S3Exception>()).Which.Error!.Code.Should().Be(
                ErrorCode.NotImplemented);
            Func<Task> lockedChecksum = () => backend.MultipartChecksums!
                .CreateChecksumMultipartUploadAsync("bucket", "key",
                    new MultipartChecksumOptions("SHA256"), null, future);
            await lockedChecksum.Should().ThrowAsync<S3Exception>();
            Func<Task> nullOptions = () => backend.MultipartUploadOptions!
                .CreateMultipartUploadAsync("bucket", "key", null!);
            await nullOptions.Should().ThrowAsync<ArgumentNullException>();
            Func<Task> nullChecksum = () => backend.MultipartChecksums!
                .CreateChecksumMultipartUploadAsync("bucket", "key", null!, null, null);
            await nullChecksum.Should().ThrowAsync<ArgumentNullException>();

            var upload = await backend.MultipartChecksums.CreateChecksumMultipartUploadAsync(
                "bucket", "key", new MultipartChecksumOptions("SHA256"), null, null);
            byte[] bytes = [1, 2, 3];
            await backend.MultipartChecksums.UploadChecksumPartAsync(
                "bucket", "key", upload.UploadId, 1, new MemoryStream(bytes), bytes.Length, null);
            string uploadDir = Path.Combine(root, "staging", upload.UploadId);
            File.WriteAllText(Path.Combine(uploadDir, "1.partinfo"), "invalid\nmetadata\n***");
            Func<Task> corruptPart = () => backend.MultipartChecksums.CompleteChecksumMultipartUploadAsync(
                "bucket", "key", upload.UploadId,
                new CompleteMultipartUpload([new Part { PartNumber = 1, ETag = "\"etag\"" }]),
                null, null, null);
            await corruptPart.Should().ThrowAsync<InvalidDataException>();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private sealed class EmptyStorageBackend : S3StorageBackendBase;
}
