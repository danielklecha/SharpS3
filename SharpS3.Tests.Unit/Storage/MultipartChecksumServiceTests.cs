namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Storage;

[TestClass]
public class MultipartChecksumServiceTests
{
    [TestMethod]
    public void Calculate_ReturnsBase64Digest()
    {
        byte[] data = new byte[] { 1, 2, 3 };
        string hash = MultipartChecksumService.Calculate("SHA256", data);
        hash.Should().Be(Convert.ToBase64String(SHA256.HashData(data)));
    }

    [TestMethod]
    public void Calculate_UnsupportedAlgorithm_Throws()
    {
        Action act = () => MultipartChecksumService.Calculate("MD5", Array.Empty<byte>());
        act.Should().Throw<S3Exception>();
    }

    [TestMethod]
    public void CalculateComposite_HappyPath_ReturnsCompositeWithCount()
    {
        var options = new MultipartChecksumOptions("SHA256", "COMPOSITE");
        byte[] first = SHA256.HashData(new byte[] { 1 });
        byte[] second = SHA256.HashData(new byte[] { 2 });
        var checksums = new List<ObjectChecksum>
        {
            new() { Algorithm = "SHA256", Value = Convert.ToBase64String(first) },
            new() { Algorithm = "SHA256", Value = Convert.ToBase64String(second) }
        };
        string result = MultipartChecksumService.CalculateComposite(options, checksums);
        result.Should().EndWith("-2");
    }

    [TestMethod]
    public void CalculateComposite_NonCompositeType_ThrowsArgumentException()
    {
        var options = new MultipartChecksumOptions("CRC32", "FULL_OBJECT");
        Action act = () => MultipartChecksumService.CalculateComposite(options, new List<ObjectChecksum>());
        act.Should().Throw<ArgumentException>();
    }

    [TestMethod]
    public void CalculateComposite_AlgorithmMismatch_ThrowsInvalidPart()
    {
        var options = new MultipartChecksumOptions("SHA256", "COMPOSITE");
        var checksums = new List<ObjectChecksum>
        {
            new() { Algorithm = "CRC32", Value = "abc=" }
        };
        Action act = () => MultipartChecksumService.CalculateComposite(options, checksums);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidPart);
    }

    [TestMethod]
    public void CalculateComposite_MalformedDigest_ThrowsInvalidPart()
    {
        var options = new MultipartChecksumOptions("SHA256", "COMPOSITE");
        var checksums = new List<ObjectChecksum>
        {
            new() { Algorithm = "SHA256", Value = "not-base64!!!" }
        };
        Action act = () => MultipartChecksumService.CalculateComposite(options, checksums);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidPart);
    }

    [TestMethod]
    public void CalculateComposite_WrongDigestSize_ThrowsInvalidPart()
    {
        var options = new MultipartChecksumOptions("SHA256", "COMPOSITE");
        var checksums = new List<ObjectChecksum>
        {
            new() { Algorithm = "SHA256", Value = Convert.ToBase64String(new byte[16]) }
        };
        Action act = () => MultipartChecksumService.CalculateComposite(options, checksums);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidPart);
    }

    [TestMethod]
    public void ValidatePart_ValueWithNullOptions_ThrowsNotImplemented()
    {
        var part = new Part { ChecksumSHA256 = "checksum" };
        Action act = () => MultipartChecksumService.ValidatePart(null, part, null);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public void ValidatePart_StoredNull_ThrowsNotImplemented()
    {
        var options = new MultipartChecksumOptions("SHA256", "COMPOSITE");
        var part = new Part { ChecksumSHA256 = "a" };
        Action act = () => MultipartChecksumService.ValidatePart(options, part, null);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public void ValidatePart_StoredAlgorithmMismatch_ThrowsInvalidPart()
    {
        var options = new MultipartChecksumOptions("SHA256", "COMPOSITE");
        var part = new Part { ChecksumSHA256 = "a" };
        var stored = new ObjectChecksum { Algorithm = "CRC32", Value = "a" };
        Action act = () => MultipartChecksumService.ValidatePart(options, part, stored);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidPart);
    }

    [TestMethod]
    public void ValidatePart_ValueMatchesStored_Succeeds()
    {
        var options = new MultipartChecksumOptions("SHA256", "COMPOSITE");
        var part = new Part { ChecksumSHA256 = "checksum" };
        var stored = new ObjectChecksum { Algorithm = "SHA256", Value = "checksum" };
        Action act = () => MultipartChecksumService.ValidatePart(options, part, stored);
        act.Should().NotThrow();
    }

}