namespace SharpS3.Tests.Unit;

using SharpS3.Models;
using SharpS3.Storage;
using SharpS3.Storage.CallbackStorage;

[TestClass]
public class StorageCoverageGapTests
{
    [TestMethod]
    public void S3StorageBackendBase_AllDefaultServicesAreUnsupported()
    {
        IS3StorageBackend backend = new EmptyStorageBackend();

        backend.StorageCapabilities.Should().BeNull();
        backend.ListingLimits.Should().BeNull();
        backend.ObjectLock.Should().BeNull();
        backend.ChecksumPut.Should().BeNull();
        backend.MultipartChecksums.Should().BeNull();
        backend.MultipartUploadOptions.Should().BeNull();
        backend.ObjectRestore.Should().BeNull();
        backend.ListBucketsService.Should().BeNull();
        backend.BucketExistsService.Should().BeNull();
        backend.CreateBucketService.Should().BeNull();
        backend.DeleteBucketService.Should().BeNull();
        backend.GetBucketLocationService.Should().BeNull();
        backend.ListObjectsService.Should().BeNull();
        backend.ListObjectVersionsService.Should().BeNull();
        backend.ListMultipartUploadsService.Should().BeNull();
        backend.GetBucketAclService.Should().BeNull();
        backend.SetBucketAclService.Should().BeNull();
        backend.DeleteBucketAclService.Should().BeNull();
        backend.GetBucketTagsService.Should().BeNull();
        backend.SetBucketTagsService.Should().BeNull();
        backend.DeleteBucketTagsService.Should().BeNull();
        backend.GetBucketVersioningService.Should().BeNull();
        backend.SetBucketVersioningService.Should().BeNull();
        backend.GetBucketWebsiteService.Should().BeNull();
        backend.SetBucketWebsiteService.Should().BeNull();
        backend.DeleteBucketWebsiteService.Should().BeNull();
        backend.GetBucketLoggingService.Should().BeNull();
        backend.GetBucketPolicyService.Should().BeNull();
        backend.PutBucketPolicyService.Should().BeNull();
        backend.DeleteBucketPolicyService.Should().BeNull();
        backend.SetBucketLoggingService.Should().BeNull();
        backend.GetObjectMetadataService.Should().BeNull();
        backend.GetObjectService.Should().BeNull();
        backend.PutObjectService.Should().BeNull();
        backend.DeleteObjectService.Should().BeNull();
        backend.DeleteMultipleObjectsService.Should().BeNull();
        backend.CopyObjectService.Should().BeNull();
        backend.CopyObjectWithMetadataService.Should().BeNull();
        backend.CreateMultipartUploadService.Should().BeNull();
        backend.UploadPartService.Should().BeNull();
        backend.CompleteMultipartUploadService.Should().BeNull();
        backend.AbortMultipartUploadService.Should().BeNull();
        backend.ListPartsService.Should().BeNull();
        backend.UploadPartCopyService.Should().BeNull();
        backend.GetObjectTagsService.Should().BeNull();
        backend.SetObjectTagsService.Should().BeNull();
        backend.DeleteObjectTagsService.Should().BeNull();
        backend.GetLegalHoldService.Should().BeNull();
        backend.SetLegalHoldService.Should().BeNull();
        backend.GetRetentionService.Should().BeNull();
        backend.SetRetentionService.Should().BeNull();
        backend.GetObjectAclService.Should().BeNull();
        backend.SetObjectAclService.Should().BeNull();
        backend.DeleteObjectAclService.Should().BeNull();
    }

    [TestMethod]
    public void CallbackStorageBackend_UnconfiguredProviderServicesAreNull()
    {
        var backend = new CallbackStorageBackend();

        backend.ListingLimits.Should().BeNull();
        backend.ObjectLock.Should().BeNull();
        backend.ChecksumPut.Should().BeNull();
        backend.MultipartChecksums.Should().BeNull();
        backend.MultipartUploadOptions.Should().BeNull();
        backend.ObjectRestore.Should().BeNull();
        backend.StorageCapabilities.Should().NotBeNull();
        backend.StorageCapabilities!.Capabilities.Should().Be(S3StorageCapabilities.None);
    }

    [TestMethod]
    public void MultipartChecksumOptions_ValidatesAlgorithmAndType()
    {
        new MultipartChecksumOptions("crc32").Type.Should().Be("COMPOSITE");
        new MultipartChecksumOptions("crc64nvme").Type.Should().Be("FULL_OBJECT");
        new MultipartChecksumOptions("sha256", "composite").Type.Should().Be("COMPOSITE");

        Action missing = () => new MultipartChecksumOptions(" ");
        missing.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
        Action unsupported = () => new MultipartChecksumOptions("MD5");
        unsupported.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
        Action invalidCombination = () => new MultipartChecksumOptions("CRC64NVME", "COMPOSITE");
        invalidCombination.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
    }

    [TestMethod]
    public void MultipartChecksumService_SetsAndValidatesChecksumModels()
    {
        var options = new MultipartChecksumOptions("SHA256", "COMPOSITE");
        var checksum = new ObjectChecksum { Algorithm = "SHA256", Value = "checksum", Type = "COMPOSITE" };
        var part = new Part();
        var list = new ListPartsResult();
        var completed = new CompleteMultipartUploadResult();
        var copied = new CopyPartResult();

        MultipartChecksumService.SetPartChecksum(part, checksum);
        part.ChecksumSHA256.Should().Be("checksum");
        var extracted = MultipartChecksumService.GetPartChecksum(part);
        extracted.Should().NotBeNull();
        extracted!.Algorithm.Should().Be("SHA256");
        extracted.Value.Should().Be("checksum");

        MultipartChecksumService.SetListPartsChecksumOptions(list, options);
        list.ChecksumAlgorithm.Should().Be(ChecksumAlgorithmEnum.SHA256);
        list.IncludeChecksumAlgorithm.Should().BeTrue();
        list.ChecksumType.Should().Be("COMPOSITE");

        MultipartChecksumService.SetCompletedChecksum(completed, checksum);
        completed.ChecksumSHA256.Should().Be("checksum");
        completed.ChecksumType.Should().Be("COMPOSITE");

        MultipartChecksumService.SetCopyPartChecksum(copied, checksum);
        copied.ChecksumSHA256.Should().Be("checksum");
        copied.ChecksumType.Should().BeNull();

        MultipartChecksumService.ValidatePart(options, new Part { ChecksumSHA256 = "checksum" }, checksum);
        Action mismatched = () => MultipartChecksumService.ValidatePart(
            options, new Part { ChecksumSHA256 = "different" }, checksum);
        mismatched.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidPart);
        Action multiple = () => MultipartChecksumService.ValidatePart(
            options,
            new Part { ChecksumSHA256 = "checksum", ChecksumCRC32 = "checksum" },
            checksum);
        multiple.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidPart);

        MultipartChecksumService.ValidateCompletion(options, checksum, "COMPOSITE", checksum);
        Action wrongType = () => MultipartChecksumService.ValidateCompletion(
            options, checksum, "FULL_OBJECT", checksum);
        wrongType.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.BadDigest);
    }

    [TestMethod]
    public void ChecksumCalculator_RejectsInvalidInputsAndFinalizesCopy()
    {
        Action nullAlgorithm = () => new ChecksumCalculator(null!);
        nullAlgorithm.Should().Throw<ArgumentNullException>();
        Action unsupported = () => new ChecksumCalculator("MD5");
        unsupported.Should().Throw<S3Exception>();

        using var calculator = new ChecksumCalculator("CRC32");
        byte[] buffer = new byte[] { 1, 2, 3 };
        Action invalidOffset = () => calculator.Append(buffer, 3, 1);
        invalidOffset.Should().Throw<ArgumentOutOfRangeException>();
        calculator.Append(buffer, 0, buffer.Length);
        calculator.GetBytes().Should().HaveCount(4);
        byte[] finalized = calculator.GetBytes();
        finalized[0] = 0;
        calculator.GetBytes()[0].Should().NotBe(0);
        Action appendAfterFinalize = () => calculator.Append(buffer, 0, buffer.Length);
        appendAfterFinalize.Should().Throw<InvalidOperationException>();
    }

    [TestMethod]
    public void ObjectLockPolicy_ValidatesAndCopiesSupportedConfigurations()
    {
        Action disabled = () => ObjectLockPolicy.CopyConfiguration(
            new ObjectLockConfiguration { ObjectLockEnabled = "Disabled" });
        disabled.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);

        Action eventHold = () => ObjectLockPolicy.CopyConfiguration(new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule
            {
                DefaultRetention = new DefaultRetention
                {
                    Mode = RetentionModeEnum.Governance,
                    Days = 1,
                    DefaultEventHold = new EventHoldDuration { Days = 1 }
                }
            }
        });
        eventHold.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NotImplemented);

        var valid = ObjectLockPolicy.CopyConfiguration(new ObjectLockConfiguration
        {
            ObjectLockEnabled = "Enabled",
            Rule = new ObjectLockRule
            {
                DefaultRetention = new DefaultRetention
                {
                    Mode = RetentionModeEnum.Compliance,
                    Years = 2
                }
            }
        });
        valid.Rule!.DefaultRetention!.Years.Should().Be(2);
        valid.ObjectLockEnabled.Should().Be("Enabled");

        ObjectLockPolicy.CopyLegalHold(new LegalHold("ON")).Status.Should().Be("ON");
        Action invalidHold = () => ObjectLockPolicy.CopyLegalHold(null!);
        invalidHold.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);

        var hold = new EventHoldDuration { Days = 1, Years = null };
        hold.Days.Should().Be(1);
        hold.Years.Should().BeNull();

        var futureRetention = new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(1));
        ObjectLockPolicy.CopyRetention(futureRetention).RetainUntilDate.Should().Be(futureRetention.RetainUntilDate);
        Action pastRetention = () => ObjectLockPolicy.CopyRetention(
            new Retention(RetentionModeEnum.Governance, DateTime.UtcNow.AddDays(-1)));
        pastRetention.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
    }

    [TestMethod]
    public void OperationLimitsSettings_RejectsInvalidBoundaries()
    {
        var settings = new OperationLimitsSettings();

        Action maxPut = () => settings.MaxPutObjectSize = 0;
        maxPut.Should().Throw<ArgumentOutOfRangeException>();
        Action maxPart = () => settings.MaxUploadPartSize = 0;
        maxPart.Should().Throw<ArgumentOutOfRangeException>();
        Action maxXml = () => settings.MaxXmlPayloadSize = 0;
        maxXml.Should().Throw<ArgumentOutOfRangeException>();
        Action concurrent = () => settings.MaxConcurrentRequests = -1;
        concurrent.Should().Throw<ArgumentOutOfRangeException>();
        Action perClient = () => settings.MaxConcurrentRequestsPerClient = -1;
        perClient.Should().Throw<ArgumentOutOfRangeException>();
        Action body = () => settings.MaxRequestBodySize = 0;
        body.Should().Throw<ArgumentOutOfRangeException>();
        Action tracked = () => settings.MaxTrackedClients = 0;
        tracked.Should().Throw<ArgumentOutOfRangeException>();

        settings.MaxTrackedClients = 25;
        settings.MaxTrackedClients.Should().Be(25);
    }

    private sealed class EmptyStorageBackend : S3StorageBackendBase
    {
    }
}
