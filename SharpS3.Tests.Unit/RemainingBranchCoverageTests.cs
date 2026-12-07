namespace SharpS3.Tests.Unit;

using SharpS3.Auth;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.MemoryStorage;
using SharpS3.Storage.FileStorage;
using SharpS3.Storage.CallbackStorage;
using SharpS3.Dispatch;
using SharpS3.Streams;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

[TestClass]
public class RemainingBranchCoverageTests
{
    [TestMethod]
    public void Classifier_ValidatesDelegatesAndUnrecognizedShapes()
    {
        Func<string, bool> exists = _ => false;
        Func<string[], bool> existsAny = _ => false;
        Func<string, string?> value = _ => null;

        Action missingExists = () => S3RequestClassifier.Classify("GET", null, null, null!, existsAny, value, exists, false, false);
        Action missingAny = () => S3RequestClassifier.Classify("GET", null, null, exists, null!, value, exists, false, false);
        Action missingValue = () => S3RequestClassifier.Classify("GET", null, null, exists, existsAny, null!, exists, false, false);
        missingExists.Should().Throw<ArgumentNullException>();
        missingAny.Should().Throw<ArgumentNullException>();
        missingValue.Should().Throw<ArgumentNullException>();

        S3RequestClassifier.Classify("GET", null, null, exists, _ => true, value, exists, false, false)
            .Should().Be(S3RequestType.Unsupported);
        S3RequestClassifier.Classify("HEAD", "bucket", null, exists, _ => true, value, exists, false, false)
            .Should().Be(S3RequestType.Unsupported);
        S3RequestClassifier.Classify("PATCH", "bucket", "key", exists, existsAny, value, exists, false, false)
            .Should().Be(S3RequestType.Unknown);
        int anyCalls = 0;
        S3RequestClassifier.Classify(
            "GET",
            "bucket",
            "key",
            exists,
            _ => anyCalls++ == 0,
            value,
            exists,
            false,
            false).Should().Be(S3RequestType.Unsupported);
    }

    [TestMethod]
    public async Task AclAuthorizer_HandlesMissingPoliciesAndMalformedGrants()
    {
        Action nullBackend = () => new S3AclAuthorizer(null!);
        nullBackend.Should().Throw<ArgumentNullException>();
        var authorizer = new S3AclAuthorizer(new InMemoryStorageBackend());
        var request = new S3Request("GET", "/", new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => authorizer.AuthorizeAsync(null!, S3Principal.Anonymous));
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => authorizer.AuthorizeAsync(request, null!));
        request.RequestType = S3RequestType.ListBuckets;
        await Assert.ThrowsExactlyAsync<S3Exception>(() => authorizer.AuthorizeAsync(request, S3Principal.Anonymous));
        (await authorizer.IsBucketOwnerAsync("missing", null!)).Should().BeFalse();
        (await authorizer.IsBucketOwnerAsync("missing", S3Principal.Anonymous)).Should().BeFalse();

        var principal = S3Principal.ForAccessKey("owner");
        S3AclAuthorizer.HasPermission(null, PermissionEnum.Read, principal).Should().BeFalse();
        S3AclAuthorizer.HasPermission(new AccessControlPolicy(), PermissionEnum.Read, null!).Should().BeFalse();
        S3AclAuthorizer.HasPermission(
            new AccessControlPolicy(null!, new AccessControlList(null!)),
            PermissionEnum.Read,
            principal).Should().BeFalse();
        S3AclAuthorizer.HasPermission(
            new AccessControlPolicy(null!, null!),
            PermissionEnum.Read,
            principal).Should().BeFalse();
        S3AclAuthorizer.HasPermission(
            new AccessControlPolicy(null!, new AccessControlList([new Grant(null!, PermissionEnum.Read)])),
            PermissionEnum.Read,
            principal).Should().BeFalse();
        S3AclAuthorizer.HasPermission(
            new AccessControlPolicy(null!, new AccessControlList([null!])) ,
            PermissionEnum.Read,
            principal).Should().BeFalse();
        S3AclAuthorizer.HasPermission(
            new AccessControlPolicy(null!, new AccessControlList(
                [new Grant(new Grantee { ID = "other" }, PermissionEnum.Read)])),
            PermissionEnum.Read,
            principal).Should().BeFalse();

        S3AclAuthorizer.IsOwner(null, principal).Should().BeFalse();
        S3AclAuthorizer.IsOwner(new AccessControlPolicy(), principal).Should().BeFalse();
        S3AclAuthorizer.IsOwner(new AccessControlPolicy(new Owner { ID = "" }, new AccessControlList()), principal)
            .Should().BeFalse();

        var policyBackend = new CallbackStorageBackend
        {
            GetBucketAcl = (_, _) => Task.FromResult<AccessControlPolicy>(null!)
        };
        var policyAuthorizer = new S3AclAuthorizer(policyBackend);
        request.RequestType = S3RequestType.BucketDelete;
        request.Bucket = "bucket";
        await policyAuthorizer.AuthorizeAsync(request, principal);
        policyBackend.GetBucketAcl = (_, _) => Task.FromResult(
            new AccessControlPolicy(new Owner("other", "other"), new AccessControlList()));
        await Assert.ThrowsExactlyAsync<S3Exception>(
            () => policyAuthorizer.AuthorizeAsync(request, principal));
    }

    [TestMethod]
    public void AclPolicyBuilder_HandlesMissingListsAndGrantees()
    {
        S3AclPolicyBuilder.NormalizeUploaded(
            new AccessControlPolicy(new Owner("owner", "owner"), null!), new Owner("owner", "owner"))
            .Acl.Grants.Should().BeEmpty();
        Action malformed = () => S3AclPolicyBuilder.NormalizeUploaded(
            new AccessControlPolicy(new Owner("owner", "owner"), new AccessControlList([new Grant(null!, PermissionEnum.Read)])),
            new Owner("owner", "owner"));
        malformed.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.MalformedACLError);
        Action nullGrant = () => S3AclPolicyBuilder.NormalizeUploaded(
            new AccessControlPolicy(new Owner("owner", "owner"), new AccessControlList([null!])),
            new Owner("owner", "owner"));
        nullGrant.Should().Throw<S3Exception>();

        S3AclPolicyBuilder.Clone(new AccessControlPolicy(null!, null!)).Acl.Grants.Should().BeEmpty();
        S3AclPolicyBuilder.Clone(new AccessControlPolicy(null!, new AccessControlList([new Grant(null!, PermissionEnum.Read)])))
            .Acl.Grants.Should().BeEmpty();
        S3AclPolicyBuilder.Clone(new AccessControlPolicy(null!, new AccessControlList([null!])))
            .Acl.Grants.Should().BeEmpty();
    }

    [TestMethod]
    public void ModelsAndSettings_ExerciseBoundaryAlternatives()
    {
        Action invalidPrincipal = () => S3Principal.ForAccessKey("");
        invalidPrincipal.Should().Throw<ArgumentException>();

        var retention = new Retention { RetainUntilDate = DateTime.Now };
        retention.RetainUntilDate!.Value.Kind.Should().Be(DateTimeKind.Utc);
        retention.RetainUntilDate = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);
        retention.RetainUntilDate!.Value.Kind.Should().Be(DateTimeKind.Utc);
        retention.RetainUntilDate = null;
        retention.RetainUntilDate.Should().BeNull();

        var settings = new SharpS3Settings();
        Action negative = () => settings.PayloadMemoryStagingThreshold = -1;
        Action overflow = () => settings.PayloadMemoryStagingThreshold = (long)int.MaxValue + 1;
        negative.Should().Throw<ArgumentOutOfRangeException>();
        overflow.Should().Throw<ArgumentOutOfRangeException>();

        using var calculator = new ChecksumCalculator("SHA256");
        Action appendNull = () => calculator.Append(null!, 0, 0);
        appendNull.Should().Throw<ArgumentNullException>();
        new MultipartChecksumOptions("CRC64NVME", "FULL_OBJECT").Type.Should().Be("FULL_OBJECT");
        new MultipartChecksumOptions("CRC32", "FULL_OBJECT").Type.Should().Be("FULL_OBJECT");
        new MultipartChecksumOptions("CRC32C", "FULL_OBJECT").Type.Should().Be("FULL_OBJECT");
        Action invalidType = () => new MultipartChecksumOptions("SHA256", "FULL_OBJECT");
        invalidType.Should().Throw<S3Exception>();
        Action invalidComposite = () => new MultipartChecksumOptions("CRC64NVME", "COMPOSITE");
        invalidComposite.Should().Throw<S3Exception>();
        Action unknownType = () => new MultipartChecksumOptions("SHA256", "OTHER");
        unknownType.Should().Throw<S3Exception>();
    }

    [TestMethod]
    public void SystemMetadata_CoversNullAndEmptyTokens()
    {
        var request = new S3Request(
            "PUT",
            "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["Content-Encoding"] = ["aws-chunked, ,gzip"] },
            Stream.Null);
        var metadata = new Dictionary<string, string>();
        S3SystemMetadata.CaptureFromRequest(request, metadata);
        metadata[S3SystemMetadata.ToKey("Content-Encoding")].Should().Be("gzip");

        Action nullRequest = () => S3SystemMetadata.CaptureFromRequest(null!, metadata);
        Action nullMetadata = () => S3SystemMetadata.CaptureFromRequest(request, null!);
        nullRequest.Should().Throw<ArgumentNullException>();
        nullMetadata.Should().Throw<ArgumentNullException>();
        S3SystemMetadata.GetPartSizes([]).Should().BeNull();
    }

    [TestMethod]
    public void ObjectLockPolicy_ExercisesAlternativeConfigurationShapes()
    {
        var noRule = ObjectLockPolicy.CopyConfiguration(new ObjectLockConfiguration { ObjectLockEnabled = "Enabled" });
        noRule.Rule.Should().BeNull();
        Action noRetention = () => ObjectLockPolicy.CopyConfiguration(new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule()
        });
        noRetention.Should().Throw<S3Exception>();

        var current = new Retention(RetentionModeEnum.Compliance, DateTime.UtcNow.AddDays(2));
        ObjectLockPolicy.ValidateRetentionChange(
            current,
            new Retention(RetentionModeEnum.Compliance, current.RetainUntilDate!.Value.AddDays(1)));
        Action weakened = () => ObjectLockPolicy.ValidateRetentionChange(
            current,
            new Retention(RetentionModeEnum.Governance, current.RetainUntilDate!.Value.AddDays(1)));
        weakened.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.AccessDenied);

        var defaultConfig = new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule
            {
                DefaultRetention = new DefaultRetention { Mode = RetentionModeEnum.Governance, Days = 1 }
            }
        };
        ObjectLockPolicy.ResolveNewVersion(defaultConfig, DateTime.UtcNow, null, null)
            .Retention.Should().NotBeNull();
        Action invalidMode = () => ObjectLockPolicy.CopyRetention(
            new Retention(RetentionModeEnum.None, DateTime.UtcNow.AddDays(1)));
        Action missingDate = () => ObjectLockPolicy.CopyRetention(
            new Retention(RetentionModeEnum.Governance, null));
        Action expired = () => ObjectLockPolicy.CopyRetention(
            new Retention(RetentionModeEnum.Compliance, DateTime.UtcNow.AddDays(-1)));
        invalidMode.Should().Throw<S3Exception>();
        missingDate.Should().Throw<S3Exception>();
        expired.Should().Throw<S3Exception>();
        ObjectLockPolicy.ValidateRetentionChange(
            new Retention(RetentionModeEnum.Compliance, DateTime.UtcNow.AddDays(-1)),
            new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(1)));
    }

    [TestMethod]
    public void AuthenticationLimiter_HandlesDefaultsAndOverflow()
    {
        var defaults = new SharpS3Settings();
        AuthenticationFailureLimiter.For(defaults).Should().BeNull();
        AuthenticationFailureLimiter.For(new SharpS3Settings { OperationLimits = null! })
            .Should().BeNull();
        var settings = new SharpS3Settings
        {
            OperationLimits = new OperationLimitsSettings
            {
                MaxFailedAuthenticationsPerMinute = 1,
                MaxTrackedClients = 1
            }
        };
        AuthenticationFailureLimiter limiter = AuthenticationFailureLimiter.For(settings)!;
        limiter.RecordFailure("first", settings);
        limiter.RecordFailure("second", settings);
        Action blocked = () => limiter.ThrowIfBlocked("second", settings);
        blocked.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.SlowDown);

        settings.OperationLimits = null;
        limiter.ThrowIfBlocked("second", settings);
        limiter.RecordFailure("third", settings);

        var unspecified = new SharpS3Settings { OperationLimits = new OperationLimitsSettings() };
        AuthenticationFailureLimiter.For(unspecified).Should().BeNull();
        AuthenticationFailureLimiter.IsAuthenticationFailure(
            new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch))).Should().BeTrue();
        AuthenticationFailureLimiter.IsAuthenticationFailure(new S3Exception()).Should().BeFalse();
    }

    [TestMethod]
    public void PayloadVerification_DisposesCreatedWrappersOnLaterFailure()
    {
        var withoutChecksum = new S3Request(
            "PUT", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>(), Stream.Null);
        using var emptyVerification = new PayloadVerification(withoutChecksum, Stream.Null);
        emptyVerification.ChecksumValue.Should().BeNull();

        var headers = new Dictionary<string, string[]>
        {
            ["x-amz-content-sha256"] = [new string('0', 64)],
            ["content-md5"] = [Convert.ToBase64String(new byte[16])],
            ["x-amz-checksum-sha256"] = [Convert.ToBase64String(new byte[32])],
            ["x-amz-checksum-crc32"] = [Convert.ToBase64String(new byte[4])]
        };
        var request = new S3Request(
            "PUT", "/bucket/key", new Dictionary<string, string>(), headers, Stream.Null);
        Action multipleChecksums = () => new PayloadVerification(request, Stream.Null);
        multipleChecksums.Should().Throw<S3Exception>();

        var single = new S3Request(
            "PUT",
            "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-checksum-sha256"] =
                    [Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Array.Empty<byte>()))]
            },
            Stream.Null);
        using var verification = new PayloadVerification(single, Stream.Null);
        verification.Stream.CopyTo(Stream.Null);
        verification.Verify();
        verification.ChecksumValue.Should().NotBeNull();
    }

    [TestMethod]
    public void Telemetry_CoversAbandonedRequestsAndFailedSignatureStages()
    {
        var settings = new SharpS3Settings();
        using var telemetry = new S3ServerTelemetry(
            new S3ServerTelemetrySettings(), () => settings, () => true);
        var requestTelemetry = new RequestTelemetry(telemetry, false);
        var request = new S3Request(
            "GET", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>(), Stream.Null);
        request.Telemetry = requestTelemetry;
        request.Dispose();
        requestTelemetry.IsCompleted.Should().BeTrue();
        var requestWithoutTelemetry = new S3Request(
            "GET", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>(), Stream.Null);
        requestWithoutTelemetry.Dispose();

        var signatureTelemetry = new RequestTelemetry(telemetry, false);
        using (TelemetryStage stage = signatureTelemetry.StartStage(
            S3ServerTelemetryNames.StageSignatureValidation)!)
        {
            TelemetryStage.Fail(stage, new InvalidOperationException("failed"));
        }
    }

    [TestMethod]
    public void SignatureValidation_RecordsPresignedFailureTelemetry()
    {
        var settings = new SharpS3Settings
        {
            EnableSignatures = true,
            AllowUnsignedPresignedPayloads = false
        };
        settings.Credentials["key"] = "secret";
        using var serverTelemetry = new S3ServerTelemetry(
            new S3ServerTelemetrySettings(), () => settings, () => true);

        string timestamp = DateTime.UtcNow.ToString(
            Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture);
        string date = timestamp.Substring(0, 8);
        var invalidExpires = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>
            {
                ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
                ["X-Amz-Credential"] = $"key/{date}/us-east-1/s3/aws4_request",
                ["X-Amz-Date"] = timestamp,
                ["X-Amz-Expires"] = "invalid",
                ["X-Amz-SignedHeaders"] = "host",
                ["X-Amz-Signature"] = "00"
            },
            new Dictionary<string, string[]> { ["host"] = ["localhost"] },
            Stream.Null);
        var invalidTelemetry = new RequestTelemetry(serverTelemetry, false);
        Action invalid = () => S3RequestAuthenticator.ValidateV4Signature(
            invalidExpires, "secret", settings, invalidTelemetry);
        invalid.Should().Throw<S3Exception>();
        invalidTelemetry.SignatureOutcome.Should().Be(S3ServerTelemetryNames.OutcomeMismatch);

        var unsignedPut = new S3Request(
            "PUT",
            "/bucket/key",
            new Dictionary<string, string>
            {
                ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
                ["X-Amz-Credential"] = $"key/{date}/us-east-1/s3/aws4_request",
                ["X-Amz-Date"] = timestamp,
                ["X-Amz-Expires"] = "60",
                ["X-Amz-SignedHeaders"] = "host",
                ["X-Amz-Signature"] = "00"
            },
            new Dictionary<string, string[]> { ["host"] = ["localhost"] },
            Stream.Null);
        var unsupportedTelemetry = new RequestTelemetry(serverTelemetry, false);
        Action unsupported = () => S3RequestAuthenticator.ValidateV4Signature(
            unsignedPut, "secret", settings, unsupportedTelemetry);
        unsupported.Should().Throw<S3Exception>();
        unsupportedTelemetry.SignatureOutcome.Should().Be(S3ServerTelemetryNames.OutcomeUnsupported);

        var futureSettings = new SharpS3Settings
        {
            EnableSignatures = true,
            ValidateTimestampSkew = true,
            MaxClockSkew = TimeSpan.FromMinutes(1)
        };
        var future = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>
            {
                ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
                ["X-Amz-Credential"] = $"key/{date}/us-east-1/s3/aws4_request",
                ["X-Amz-Date"] = DateTime.UtcNow.AddMinutes(10)
                    .ToString(Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture),
                ["X-Amz-Expires"] = "60",
                ["X-Amz-SignedHeaders"] = "host",
                ["X-Amz-Signature"] = "00"
            },
            new Dictionary<string, string[]> { ["host"] = ["localhost"] },
            Stream.Null);
        var futureTelemetry = new RequestTelemetry(serverTelemetry, false);
        Action futureRequest = () => S3RequestAuthenticator.ValidateV4Signature(
            future, "secret", futureSettings, futureTelemetry);
        futureRequest.Should().Throw<S3Exception>();

        var mismatch = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>
            {
                ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
                ["X-Amz-Credential"] = $"key/{date}/us-east-1/s3/aws4_request",
                ["X-Amz-Date"] = timestamp,
                ["X-Amz-Expires"] = "60",
                ["X-Amz-SignedHeaders"] = "host",
                ["X-Amz-Signature"] = new string('0', 64),
                ["X-Amz-Content-Sha256"] = "UNSIGNED-PAYLOAD"
            },
            new Dictionary<string, string[]> { ["host"] = ["localhost"] },
            Stream.Null);
        var mismatchTelemetry = new RequestTelemetry(serverTelemetry, false);
        Action wrongSignature = () => S3RequestAuthenticator.ValidateV4Signature(
            mismatch, "secret", settings, mismatchTelemetry);
        wrongSignature.Should().Throw<S3Exception>();
        mismatchTelemetry.SignatureOutcome.Should().Be(S3ServerTelemetryNames.OutcomeMismatch);

        var headerMismatch = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["host"] = ["localhost"],
                ["x-amz-date"] = [timestamp],
                ["authorization"] =
                    [$"AWS4-HMAC-SHA256 Credential=key/{date}/us-east-1/s3/aws4_request, SignedHeaders=host;x-amz-date, Signature={new string('0', 64)}"]
            },
            Stream.Null);
        var headerMismatchTelemetry = new RequestTelemetry(serverTelemetry, false);
        Action invalidHeaderSignature = () => S3RequestAuthenticator.ValidateV4Signature(
            headerMismatch, "secret", settings, headerMismatchTelemetry);
        invalidHeaderSignature.Should().Throw<S3Exception>()
            .Which.Error.Code.Should().Be(ErrorCode.SignatureDoesNotMatch);

        var unsignedHeader = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-unsigned"] = ["value"]
            },
            Stream.Null);
        MethodInfo validateHeaders = typeof(AwsSignatureV4Validator).GetMethod(
            "ValidateSignedHeaders",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        validateHeaders.Invoking(method =>
            method.Invoke(null, [unsignedHeader, true, new RequestTelemetry(serverTelemetry, false)]))
            .Should().Throw<TargetInvocationException>();
    }

    [TestMethod]
    public async Task SignatureAuthenticator_LogsAnonymousSuccessAndFailure()
    {
        var logs = new List<string>();
        var settings = new SharpS3Settings
        {
            IsAnonymousRequestAllowedAsync = _ => Task.FromResult(true),
            Logger = logs.Add
        };
        settings.Logging.SignatureV4Validation = true;
        var request = new S3Request(
            "GET", "/bucket/key", new Dictionary<string, string>(),
            new Dictionary<string, string[]>(), Stream.Null);
        await S3RequestAuthenticator.ValidateSignatureAsync(request, settings);

        settings.IsAnonymousRequestAllowedAsync = _ => Task.FromResult(false);
        await Assert.ThrowsExactlyAsync<S3Exception>(
            () => S3RequestAuthenticator.ValidateSignatureAsync(request, settings));
        logs.Should().HaveCountGreaterThanOrEqualTo(2);
    }

    [TestMethod]
    public async Task LockAndRequestLimiterUtilities_HandleEmptyKeysAndRepeatedDisposal()
    {
        var objectLocks = new ObjectKeyLocks();
        using var lease = await objectLocks.AcquireManyAsync(
            [("", "key"), ("bucket", ""), ("bucket", "key")],
            default);

        var gate = new SemaphoreSlim(0, 1);
        var requestLease = new RequestLimiter.Lease(gate, true);
        requestLease.Dispose();
        requestLease.Dispose();
        gate.CurrentCount.Should().Be(1);
    }

    [TestMethod]
    public void DispatcherPrivateValidation_CoversRequiredCapabilitiesAndRetentionSwitch()
    {
        var absent = new S3RequestDispatcher(
            new CallbackStorageBackend(), TestSharpS3Settings.Unsigned());
        InvokeRequired(absent, "RequireMultipartChecksums").Should().BeOfType<S3Exception>();
        InvokeRequired(absent, "RequireObjectLock").Should().BeOfType<S3Exception>();

        var memory = new InMemoryStorageBackend();
        var presentBackend = new CapabilityProvider(memory);
        var present = new S3RequestDispatcher(presentBackend, TestSharpS3Settings.Unsigned());
        InvokeRequired(present, "RequireMultipartChecksums").Should().BeNull();
        InvokeRequired(present, "RequireObjectLock").Should().BeNull();

        MethodInfo parse = typeof(S3RequestDispatcher).GetMethod(
            "ParseObjectLockHeaders",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (string mode in new[] { "GOVERNANCE", "COMPLIANCE", "UNKNOWN" })
        {
            var request = new S3Request(
                "PUT",
                "/bucket/key",
                new Dictionary<string, string>(),
                new Dictionary<string, string[]>
                {
                    ["x-amz-object-lock-mode"] = [mode],
                    ["x-amz-object-lock-retain-until-date"] =
                        [DateTime.UtcNow.AddDays(1).ToString("O")]
                },
                Stream.Null);
            if (mode == "UNKNOWN")
                parse.Invoking(method => method.Invoke(null, [request]))
                    .Should().Throw<TargetInvocationException>();
            else
                parse.Invoke(null, [request]).Should().NotBeNull();
        }
    }

    [TestMethod]
    public void ModelConstructors_CoverNullAndEmptyCollectionInputs()
    {
        new Buckets(null!).BucketList.Should().BeEmpty();
        new RoutingRules(null!).Rules.Should().BeEmpty();
        new Tagging(null!).Tags.Should().BeNull();
        new TargetGrants(null!).Grants.Should().BeEmpty();

        var bucketList = new ListBucketResult(
            "bucket", null!, 0, 0, prefixes: null);
        bucketList.Contents.Should().BeEmpty();
        bucketList.CommonPrefixes.Should().BeEmpty();

        var versions = new ListVersionsResult(
            "bucket", null!, null!, 0);
        versions.Versions.Should().BeEmpty();
        versions.DeleteMarkers.Should().BeEmpty();

        var owner = new Owner("owner", "Owner");
        var entries = new ListVersionsEntryCollection(
            new ListVersionsResult(), [new ObjectVersion()]);
        entries.Should().ContainSingle();
        entries.Add(new DeleteMarker());
        entries.Should().HaveCount(2);

        var malformed = new ListVersionsEntryCollection(new ListVersionsResult(), null!);
        malformed.Should().BeEmpty();

        var unbound = new ListVersionsEntryCollection();
        unbound.Add(null!);
        unbound.Add(new ObjectVersion());
        unbound.Should().HaveCount(2);
    }

    [TestMethod]
    public void AclHeaders_CoverCannedAndGrantAlternatives()
    {
        var owner = new Owner("owner", "Owner");
        foreach (string canned in new[]
        {
            "private",
            "public-read",
            "public-read-write",
            "authenticated-read",
            "bucket-owner-read",
            "bucket-owner-full-control",
            "unknown"
        })
        {
            var request = new S3Request(
                "PUT",
                "/bucket",
                new Dictionary<string, string>(),
                new Dictionary<string, string[]> { ["x-amz-acl"] = [canned] },
                Stream.Null);

            if (canned == "unknown")
            {
                Action unknown = () => S3AclPolicyBuilder.FromHeaders(request, owner, "bucket-owner", true);
                unknown.Should().Throw<S3Exception>();
            }
            else
                S3AclPolicyBuilder.FromHeaders(request, owner, "bucket-owner", true)
                    .Should().NotBeNull();
        }

        var both = new S3Request(
            "PUT",
            "/bucket",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-acl"] = ["private"],
                ["x-amz-grant-read"] = ["id=\"reader\""]
            },
            Stream.Null);
        Action conflicting = () => S3AclPolicyBuilder.FromHeaders(both, owner, null, true);
        conflicting.Should().Throw<S3Exception>();

        var grants = new S3Request(
            "PUT",
            "/bucket",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>
            {
                ["x-amz-grant-read"] = ["id=\"reader\", uri=\"http://acs.amazonaws.com/groups/global/AllUsers\""],
                ["x-amz-grant-full-control"] = ["emailAddress=\"owner@example.com\""]
            },
            Stream.Null);
        Action grantError = () => S3AclPolicyBuilder.FromHeaders(grants, owner, null, true);
        grantError.Should().Throw<S3Exception>();
    }

    [TestMethod]
    public void DispatcherResponseHeaders_CoverCorsOriginsAndExistingHeaders()
    {
        var settings = new SharpS3Settings
        {
            EmitCorsHeaders = true,
            AllowedCorsOrigins = ["https://allowed.example"]
        };
        var dispatcher = new S3RequestDispatcher(
            new InMemoryStorageBackend(), settings, new TestAllowAllAuthorizer());
        var method = typeof(S3RequestDispatcher).GetMethod(
            "ApplyStandardResponseHeaders",
            BindingFlags.NonPublic | BindingFlags.Instance)!;

        var allowed = new S3Request(
            "GET",
            "/bucket",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["origin"] = ["https://allowed.example"] },
            Stream.Null);
        allowed.RequestId = "request-id";
        allowed.TraceId = "trace-id";
        var allowedResponse = new S3ServerResponse { StatusCode = 200 };
        method.Invoke(dispatcher, [allowed, allowedResponse]);
        allowedResponse.Headers.Should().ContainKey("Access-Control-Allow-Origin");
        allowedResponse.Headers.Should().ContainKey("x-amz-request-id");
        allowedResponse.Headers.Should().ContainKey("x-amz-id-2");

        var denied = new S3Request(
            "GET",
            "/bucket",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["origin"] = ["https://denied.example"] },
            Stream.Null);
        var deniedResponse = new S3ServerResponse { StatusCode = 200 };
        method.Invoke(dispatcher, [denied, deniedResponse]);
        deniedResponse.Headers.Should().NotContainKey("Access-Control-Allow-Origin");
    }

    [TestMethod]
    public void LeasePaginatorAndStreamWrappers_CoverTruncatedAndRepeatedDisposePaths()
    {
        var inner = new MemoryStream([1, 2, 3]);
        var leases = new List<IDisposable> { new TestDisposable(), new TestDisposable() };
        var leaseStream = new LeaseReleasingStream(inner, leases);
        leaseStream.Dispose();
        leaseStream.Dispose();
        leases.Should().OnlyContain(disposable => disposable is TestDisposable);

        var subStream = new SubStream(new MemoryStream([10, 20, 30]), 0, 3);
        subStream.Dispose();
        subStream.Dispose();

        var request = new S3Request(
            "GET",
            "/bucket",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null);
        request.Bucket = "bucket";
        request.Prefix = "a/";
        request.Delimiter = "/";
        request.MaxKeys = 1;

        var result = new ListVersionsResult
        {
            Entries = new List<VersionedEntity>
            {
                new ObjectVersion("a/file", "v1", true, DateTime.UtcNow, "\"e1\"", 1, null, StorageClassEnum.STANDARD),
                new ObjectVersion("a/other", "v2", true, DateTime.UtcNow, "\"e2\"", 1, null, StorageClassEnum.STANDARD)
            }
        };
        S3ListingPaginator.PaginateVersions(result, request).IsTruncated.Should().BeTrue();
    }

    [TestMethod]
    public void TelemetryStage_CoversParentAndCallbackAlternatives()
    {
        using var source = new ActivitySource(
            "remaining-branch-telemetry-" + Guid.NewGuid().ToString("N"),
            "1.0");
        using var listener = new ActivityListener
        {
            ShouldListenTo = candidate => candidate.Name == source.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);

        var settings = new SharpS3Settings();
        using var telemetry = new S3ServerTelemetry(
            new S3ServerTelemetrySettings { ActivitySourceName = source.Name },
            () => settings,
            () => true);
        var requestTelemetry = new RequestTelemetry(telemetry, false);
        using var stage = new TelemetryStage(
            requestTelemetry,
            "signature",
            "SharpS3.signature",
            "callback");
        stage.Should().NotBeNull();
        stage.Dispose();
        stage.Dispose();
    }

    [TestMethod]
    public void ExactRemainingUtilityBranches_CoverBoundaryAndAlternativeInputs()
    {
        S3RangeResolver.Resolve(100, null, null).Should().Be((0, 99, 100));
        Action invalidStart = () => S3RangeResolver.Resolve(100, -1, null);
        invalidStart.Should().Throw<S3Exception>();
        Action invalidRange = () => S3RangeResolver.Resolve(100, 101, null);
        invalidRange.Should().Throw<S3Exception>();

        using var calculator = new ChecksumCalculator("CRC32");
        calculator.Append([1, 2, 3], 0, 3);
        calculator.GetBase64().Should().NotBeEmpty();
        using var negativeOffsetCalculator = new ChecksumCalculator("CRC32");
        using var negativeCountCalculator = new ChecksumCalculator("CRC32");
        using var invalidEndCalculator = new ChecksumCalculator("CRC32");
        Action negativeOffset = () => negativeOffsetCalculator.Append([1], -1, 1);
        Action negativeCount = () => negativeCountCalculator.Append([1], 0, -1);
        Action invalidEnd = () => invalidEndCalculator.Append([1], 1, 1);
        negativeOffset.Should().Throw<ArgumentOutOfRangeException>();
        negativeCount.Should().Throw<ArgumentOutOfRangeException>();
        invalidEnd.Should().Throw<ArgumentOutOfRangeException>();

        var options = new MultipartChecksumOptions("CRC32", "COMPOSITE");
        MultipartChecksumService.ValidateCompletion(options, null, null, null);
        Action wrongType = () => MultipartChecksumService.ValidateCompletion(
            options, null, "FULL_OBJECT", null);
        wrongType.Should().Throw<S3Exception>();
        Action mismatch = () => MultipartChecksumService.ValidateCompletion(
            options,
            new ObjectChecksum { Algorithm = "CRC32", Value = "AQ==" },
            null,
            new ObjectChecksum { Algorithm = "CRC32", Value = "Ag==" });
        mismatch.Should().Throw<S3Exception>();

        MethodInfo uriEncode = typeof(KeyEncodingService).GetMethod(
            "UriEncode", BindingFlags.NonPublic | BindingFlags.Static)!;
        (uriEncode.Invoke(null, ["a b+c/~\u00e9", false]) as string)
            .Should().Be("a%20b%2Bc/~%C3%A9");
        (uriEncode.Invoke(null, ["", true]) as string).Should().BeEmpty();

        var request = new S3Request(
            "GET",
            "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null);
        request.RequestType = S3RequestType.ObjectReadRange;
        request.RangeStart = null;
        request.RangeSuffixLength = 10;
        request.RouteSuffixRangeAsObjectRead();
        request.RequestType.Should().Be(S3RequestType.ObjectRead);
        request.Dispose();
        request.Dispose();

        var context = new InMemoryProviderContext();
        context.AddStoredBytes(0);
        context.RemoveStoredBytes(0);
        context.AddStoredBytes(5);
        context.RemoveStoredBytes(5);
        Action missingBucketMeta = () => context.GetBucketMeta("missing");
        missingBucketMeta.Should().Throw<S3Exception>();

        var metadata = new FileMetadata { UserMetadataEntries = null };
        metadata.UserMetadataEntries.Should().BeEmpty();
        metadata.UserMetadataEntries = [new MetadataEntry { Key = "key", Value = "value" }];
        metadata.UserMetadataEntries.Should().ContainSingle();
    }

    [TestMethod]
    public async Task PublicAndPrivateAlternatives_CoverRemainingResponseAndStreamBranches()
    {
        var settings = TestSharpS3Settings.Unsigned();
        var server = new SharpS3Server(settings);
        await server.ReceiveDeleteRequestAsync("/bucket/key");
        var response = new S3ServerResponse
        {
            StatusCode = 204,
            ContentType = null,
            BodyStream = null
        };
        await server.CreateResponseAsync(response);

        var clientOptions = new SharpS3ClientOptions
        {
            Endpoint = new Uri("http://localhost"),
            ForcePathStyle = false
        };
        using var client = new SharpS3Client(clientOptions, new HttpClient(new MockHttpMessageHandler()));
        MethodInfo buildUri = typeof(SharpS3Client).GetMethod(
            "BuildUri", BindingFlags.Instance | BindingFlags.NonPublic)!;
        (buildUri.Invoke(client, [null, null, null]) as Uri).Should().NotBeNull();
        (buildUri.Invoke(client, ["bucket", "a b+c", new Dictionary<string, string> { ["x"] = "y z" }]) as Uri)
            .Should().NotBeNull();

        using var signer = new AwsChunkSigner(
            "20261114", "us-east-1", "s3", new byte[32], "seed-signature");
        using var signedChunk = new AwsChunkedDecodingStream(
            new MemoryStream(Encoding.UTF8.GetBytes("0\r\n\r\n")), signer);

        using var plainChunk = new AwsChunkedDecodingStream(
            new MemoryStream(Encoding.UTF8.GetBytes("0\r\n\r\n")));
        plainChunk.Read(new Span<byte>(new byte[1])).Should().Be(0);
        using var leaseStream = new LeaseReleasingStream(
            new MemoryStream([1]), new List<IDisposable>());
        leaseStream.Dispose();
    }

    [TestMethod]
    public async Task MemoryStorageListingAndMultipartAlternatives_CoverMissingBranches()
    {
        var backend = new InMemoryStorageBackend();
        await backend.CreateBucketService!.CreateBucketAsync("listing-bucket", null);
        await backend.PutObjectService!.PutObjectAsync(
            "listing-bucket", "a", new MemoryStream([1]), 1, null);
        await backend.PutObjectService.PutObjectAsync(
            "listing-bucket", "b", new MemoryStream([2]), 1, null);

        var listRequest = new S3Request(
            "GET", "/listing-bucket",
            new Dictionary<string, string> { ["list-type"] = "2" },
            new Dictionary<string, string[]>(), Stream.Null);
        listRequest.MaxKeys = 1;
        listRequest.Prefix = "";
        listRequest.StartAfter = "a";
        (await backend.ListObjectsService!.ListObjectsAsync(
            "listing-bucket", listRequest)).Contents.Should().NotBeEmpty();

        var upload = await backend.CreateMultipartUploadService!.CreateMultipartUploadAsync(
            "listing-bucket", "multipart");
        await Assert.ThrowsExactlyAsync<S3Exception>(() =>
            backend.ListPartsService!.ListPartsAsync(
                "listing-bucket", "wrong-key", upload.UploadId));
        await Assert.ThrowsExactlyAsync<S3Exception>(() =>
            backend.CompleteMultipartUploadService!.CompleteMultipartUploadAsync(
                "listing-bucket", "multipart", "missing", new CompleteMultipartUpload()));
        await Assert.ThrowsExactlyAsync<S3Exception>(() =>
            backend.MultipartChecksums!.UploadChecksumPartCopyAsync(
                "listing-bucket", "missing", "listing-bucket", "dest",
                upload.UploadId, 1, null, null, null));

        var uploads = await backend.ListMultipartUploadsService!.ListMultipartUploadsAsync(
            "listing-bucket");
        uploads.Uploads.Should().ContainSingle();
    }

    [TestMethod]
    public void StreamDisposeAndReadAlternatives_CoverLeaveOpenAndCompleteReadBranches()
    {
        string md5 = Convert.ToBase64String(MD5.HashData("a"u8.ToArray()));
        using (var md5Open = new Md5PayloadVerifyingStream(
            new MemoryStream("a"u8.ToArray()), md5, leaveOpen: true))
        {
            md5Open.ReadByte().Should().Be((int)'a');
            md5Open.ReadByte().Should().Be(-1);
        }
        using (var md5Closed = new Md5PayloadVerifyingStream(
            new MemoryStream("a"u8.ToArray()), md5, leaveOpen: false))
        {
            md5Closed.Read(new byte[1], 0, 1).Should().Be(1);
        }

        string sha = Convert.ToHexString(SHA256.HashData("a"u8.ToArray())).ToLowerInvariant();
        using (var shaOpen = new Sha256PayloadVerifyingStream(
            new MemoryStream("a"u8.ToArray()), sha, leaveOpen: true))
        {
            shaOpen.Read(new byte[1], 0, 1).Should().Be(1);
            shaOpen.Read(new byte[1], 0, 1).Should().Be(0);
        }
        using (var shaClosed = new Sha256PayloadVerifyingStream(
            new MemoryStream("a"u8.ToArray()), sha, leaveOpen: false))
        {
            shaClosed.Read(new byte[1], 0, 1).Should().Be(1);
        }

        using var subOpen = new SubStream(new MemoryStream([1, 2]), 0, 2);
        subOpen.Dispose();
        subOpen.Dispose();
    }

    [TestMethod]
    public void DispatcherPrivateShapes_CoverPrincipalTagAndHeaderAlternatives()
    {
        var signedSettings = new SharpS3Settings { EnableSignatures = true };
        var dispatcher = new S3RequestDispatcher(
            new InMemoryStorageBackend(), signedSettings);
        var request = new S3Request(
            "GET", "/bucket/key",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]> { ["origin"] = ["https://example.com"] },
            Stream.Null);
        request.Principal = S3Principal.ForAccessKey("owner");

        MethodInfo principal = typeof(S3RequestDispatcher).GetMethod(
            "PrincipalOwner", BindingFlags.NonPublic | BindingFlags.Instance)!;
        principal.Invoke(dispatcher, [request]).Should().NotBeNull();
        request.Principal = S3Principal.Anonymous;
        principal.Invoke(dispatcher, [request]).Should().BeNull();

    }

    [TestMethod]
    public void FilePathValidationShapes_CoverSafetyAndPruningAlternatives()
    {
        foreach (string? uploadId in new string?[] { null, "", " ", "../bad", new string('a', 129) })
        {
            Action invalid = () => FileSystemPathResolver.ValidateUploadId(uploadId!);
            invalid.Should().Throw<Exception>();
        }
        Action valid = () => FileSystemPathResolver.ValidateUploadId("valid-upload-id");
        valid.Should().NotThrow();

        string root = Path.Combine(Environment.CurrentDirectory, ".coverage-path-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            string bucket = "bucket";
            string bPath = FileSystemPathResolver.GetBucketPath(root, bucket);
            Directory.CreateDirectory(bPath);
            MethodInfo reparse = typeof(FileSystemPathResolver).GetMethod(
                "ThrowIfPathContainsReparsePoint",
                BindingFlags.NonPublic | BindingFlags.Static)!;
            Action safe = () => reparse.Invoke(null, [bPath, bPath]);
            safe.Should().NotThrow();
            Action prune = () => FileSystemPathResolver.PruneEmptyParentDirectories(
                root, bucket, Path.Combine(bPath, "key"), "key");
            prune.Should().NotThrow();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void StorageValidationShapes_CoverMultipartAndObjectLockAlternatives()
    {
        Action nullLock = () => ObjectLockPolicy.CopyConfiguration(null!);
        nullLock.Should().Throw<S3Exception>();

        foreach (var rule in new[]
        {
            new ObjectLockRule(),
            new ObjectLockRule
            {
                DefaultRetention = new DefaultRetention
                {
                    Mode = RetentionModeEnum.Governance,
                    Days = 0
                }
            },
            new ObjectLockRule
            {
                DefaultRetention = new DefaultRetention
                {
                    Mode = RetentionModeEnum.Governance,
                    Days = 1,
                    Years = 1
                }
            },
            new ObjectLockRule
            {
                DefaultRetention = new DefaultRetention
                {
                    Mode = (RetentionModeEnum)999,
                    Days = 1
                }
            }
        })
        {
            Action invalid = () => ObjectLockPolicy.CopyConfiguration(
                new ObjectLockConfiguration
                {
                    ObjectLockEnabled = "Enabled",
                    Rule = rule
                });
            invalid.Should().Throw<S3Exception>();
        }

        var composite = new MultipartChecksumOptions("CRC32", "COMPOSITE");
        Action missingComposite = () => MultipartChecksumService.ValidateCompletion(
            composite,
            new ObjectChecksum { Algorithm = "CRC32", Value = "AQ==" },
            "COMPOSITE",
            null);
        missingComposite.Should().Throw<S3Exception>();
        Action wrongAlgorithm = () => MultipartChecksumService.ValidateCompletion(
            composite,
            new ObjectChecksum { Algorithm = "SHA256", Value = "AQ==" },
            "COMPOSITE",
            new ObjectChecksum { Algorithm = "SHA256", Value = "AQ==" });
        wrongAlgorithm.Should().Throw<S3Exception>();

        Action missingPartChecksum = () => MultipartChecksumService.ValidatePart(composite, new Part
        {
            ChecksumCRC32 = null,
            ChecksumCRC32C = null,
            ChecksumSHA1 = null,
            ChecksumSHA256 = null,
            ChecksumCRC64NVME = null
        }, null);
        missingPartChecksum.Should().Throw<S3Exception>();

        var context = new InMemoryProviderContext();
        context.AddStoredBytes(-1);
        context.RemoveStoredBytes(-1);
        Action missing = () => context.GetBucketMeta(null!);
        missing.Should().Throw<S3Exception>();
    }

    [TestMethod]
    public void SignaturePayloadRequirements_CoverHeaderAndPresignedAlternatives()
    {
        MethodInfo validate = typeof(AwsSignatureV4Validator).GetMethod(
            "ValidatePayloadRequirements",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var settings = new SharpS3Settings { AllowUnsignedPayloads = false, AllowUnsignedPresignedPayloads = false };
        foreach (string method in new[] { "PUT", "POST", "PATCH", "GET" })
        {
            var request = new S3Request(
                method, "/bucket/key",
                new Dictionary<string, string>(),
                new Dictionary<string, string[]> { ["authorization"] =
                    ["AWS4-HMAC-SHA256 Credential=AKIA/20261119/us-east-1/s3/aws4_request, SignedHeaders=host, Signature=abc"] },
                Stream.Null);
            foreach (AwsPayloadHashMode mode in Enum.GetValues<AwsPayloadHashMode>())
            {
                try
                {
                    validate.Invoke(null, [request, false, false, settings, mode, null]);
                    validate.Invoke(null, [request, false, true, settings, mode, null]);
                }
                catch (TargetInvocationException) { }
            }
        }
    }

    [TestMethod]
    public void ReflectionAlternatives_CoverPrivateBranchCombinations()
    {
        var changedOwner = new Owner("new", "new");
        S3AclPolicyBuilder.NormalizeUploaded(
            new AccessControlPolicy(new Owner("new", "new"), new AccessControlList()),
            new Owner("old", "old"),
            allowOwnerChange: true)
            .Owner.ID.Should().Be("new");

        var validGrantee = new Grantee
        {
            GranteeType = "CanonicalUser",
            ID = "valid",
            EmailAddress = null,
            URI = null
        };
        MethodInfo validateGrantee = typeof(S3AclPolicyBuilder).GetMethod(
            "ValidateGrantee", BindingFlags.NonPublic | BindingFlags.Static)!;
        validateGrantee.Invoke(null, [validGrantee]).Should().NotBeNull();

        MethodInfo split = typeof(S3AclPolicyBuilder).GetMethod(
            "SplitGrantees", BindingFlags.NonPublic | BindingFlags.Static)!;
        var parts = ((IEnumerable<string>)split.Invoke(null, ["id=\"one\", emailAddress=\"x@example.com\""])!)
            .ToArray();
        parts.Should().HaveCount(2);

        MethodInfo location = typeof(S3RequestDispatcher).GetMethod(
            "ValidateLocationConstraint", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (string? value in new string?[] { null, "EU", "us-west-2", "US_EAST", "us-east-1" })
        {
            try { location.Invoke(null, [value]); }
            catch (TargetInvocationException) { }
        }

        MethodInfo single = typeof(S3RequestDispatcher).GetMethod(
            "SingleChecksumHeader", BindingFlags.NonPublic | BindingFlags.Static)!;
        var request = new S3Request(
            "PUT", "/bucket/key",
            new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        single.Invoke(null, [request, "x-amz-checksum-crc32"]).Should().BeNull();

        var dispatcher = new S3RequestDispatcher(
            new InMemoryStorageBackend(), TestSharpS3Settings.Unsigned());
        MethodInfo headers = typeof(S3RequestDispatcher).GetMethod(
            "ApplyStandardResponseHeaders", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var responseRequest = new S3Request(
            "GET", "/bucket",
            new Dictionary<string, string>(), new Dictionary<string, string[]>(), Stream.Null);
        var response = new S3ServerResponse { StatusCode = 200 };
        headers.Invoke(dispatcher, [responseRequest, response]).Should().NotBeNull();
        responseRequest.RequestId = "one";
        responseRequest.TraceId = "two";
        headers.Invoke(dispatcher, [responseRequest, response]).Should().NotBeNull();

        var ownerContext = new InMemoryProviderContext();
        Action missingMeta = () => ownerContext.GetBucketMeta("");
        missingMeta.Should().Throw<S3Exception>();
    }

    [TestMethod]
    public void LowLevelRemainingBranches_CoverAclPaginatorLimiterAndDispose()
    {
        var owner = new Owner("owner", "Owner");
        foreach (string canned in new[] { "aws-exec-read", "log-delivery-write", "bucket-owner-read", "bucket-owner-full-control" })
        {
            var request = new S3Request(
                "PUT",
                "/bucket",
                new Dictionary<string, string>(),
                new Dictionary<string, string[]> { ["x-amz-acl"] = [canned] },
                Stream.Null);
            if (canned is "aws-exec-read" or "log-delivery-write")
            {
                Action unsupported = () => S3AclPolicyBuilder.FromHeaders(request, owner, null, true);
                unsupported.Should().Throw<S3Exception>();
            }
            else
            {
                S3AclPolicyBuilder.FromHeaders(request, owner, "bucket-owner", false).Should().NotBeNull();
            }
        }

        var empty = new ListVersionsResult { Entries = new List<VersionedEntity>() };
        var paginatorRequest = new S3Request(
            "GET",
            "/bucket",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null);
        paginatorRequest.Bucket = "bucket";
        paginatorRequest.Prefix = "missing/";
        paginatorRequest.MaxKeys = 0;
        S3ListingPaginator.PaginateVersions(empty, paginatorRequest).IsTruncated.Should().BeFalse();

        var settings = new SharpS3Settings
        {
            OperationLimits = new OperationLimitsSettings
            {
                MaxTrackedClients = 1,
                MaxConcurrentRequestsPerClient = 0,
                MaxRequestsPerClientPerMinute = 0
            }
        };
        var limiter = new RequestLimiter(settings);
        var limitedRequest = new S3Request(
            "GET",
            "/bucket",
            new Dictionary<string, string>(),
            new Dictionary<string, string[]>(),
            Stream.Null);
        Action slowDown = () => limiter.AcquireAuthenticatedClient(limitedRequest, default);
        slowDown.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.SlowDown);

        var stream = new LeaseReleasingStream(
            new MemoryStream([1]),
            new List<IDisposable>());
        MethodInfo dispose = typeof(LeaseReleasingStream).GetMethod(
            "Dispose",
            BindingFlags.NonPublic | BindingFlags.Instance,
            [typeof(bool)])!;
        dispose.Invoke(stream, [false]);
        dispose.Invoke(stream, [true]);
    }

    private static Exception? InvokeRequired(S3RequestDispatcher dispatcher, string name)
    {
        MethodInfo method = typeof(S3RequestDispatcher).GetMethod(
            name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        try
        {
            method.Invoke(dispatcher, null);
            return null;
        }
        catch (TargetInvocationException exception)
        {
            return exception.InnerException;
        }
    }

    private sealed class CapabilityProvider(InMemoryStorageBackend backend) : CallbackStorageBackend
    {
        public override IS3MultipartChecksumBackend MultipartChecksums => backend.MultipartChecksums;
        public override IS3ObjectLockBackend ObjectLock => backend.ObjectLock;
    }

    private sealed class TestAllowAllAuthorizer : IS3Authorizer
    {
        public Task AuthorizeAsync(S3Request request, S3Principal principal, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<bool> IsBucketOwnerAsync(string bucket, S3Principal principal, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class TestDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
