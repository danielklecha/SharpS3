namespace SharpS3.Tests.Unit;

using SharpS3.Auth;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Storage.MemoryStorage;
using SharpS3.Storage.CallbackStorage;
using SharpS3.Dispatch;
using System.Globalization;
using System.Reflection;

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
}
