namespace SharpS3.Tests.Unit;

using System;
using System.IO;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Models;

[TestClass]
public class ETagHelperTests
{
    [TestMethod]
    public void ETagHelper_FormatETag_AllPermutations()
    {
        // Null and Empty
        ETagHelper.FormatETag(null).Should().BeNull();
        ETagHelper.FormatETag(string.Empty).Should().Be(string.Empty);
        ETagHelper.FormatETag("   ").Should().Be(string.Empty);

        // Single quote
        ETagHelper.FormatETag("\"").Should().Be("\"\"");

        // Already quoted
        ETagHelper.FormatETag("\"etag-123\"").Should().Be("\"etag-123\"");
        ETagHelper.FormatETag("  \"quoted-with-spaces\"  ").Should().Be("\"quoted-with-spaces\"");

        // Unquoted (missing both quotes)
        ETagHelper.FormatETag("etag-plain").Should().Be("\"etag-plain\"");
        ETagHelper.FormatETag("  etag-plain-spaces  ").Should().Be("\"etag-plain-spaces\"");

        // Missing end quote
        ETagHelper.FormatETag("\"missing-end").Should().Be("\"missing-end\"");

        // Missing start quote
        ETagHelper.FormatETag("missing-start\"").Should().Be("\"missing-start\"");
    }

    [TestMethod]
    public void OtherModels_ETag_FormatVerification()
    {
        var part = new Part { ETag = "part-unquoted" };
        part.ETag.Should().Be("\"part-unquoted\"");

        var meta = new ObjectMetadata { ETag = "meta-unquoted" };
        meta.ETag.Should().Be("\"meta-unquoted\"");

        var comp = new CompleteMultipartUploadResult { ETag = "comp-unquoted" };
        comp.ETag.Should().Be("\"comp-unquoted\"");

        var entity = new VersionedEntity { ETag = "entity-unquoted" };
        entity.ETag.Should().Be("\"entity-unquoted\"");
    }

    [TestMethod]
    public void ETagHelper_ComputeMultipartETag_And_HexToBytes()
    {
        // HexToBytes edge cases
        ETagHelper.HexToBytes(null).Should().BeEmpty();
        ETagHelper.HexToBytes("").Should().BeEmpty();
        ETagHelper.HexToBytes("abc").Should().BeEmpty(); // not 32 chars
        ETagHelper.HexToBytes("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz").Should().BeEmpty(); // invalid hex chars

        byte[] original = new byte[16] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 };
        string hex = BitConverter.ToString(original).Replace("-", "").ToLowerInvariant();
        byte[] parsed = ETagHelper.HexToBytes(hex);
        parsed.Should().Equal(original);

        // Quoted hex
        byte[] parsedQuoted = ETagHelper.HexToBytes("\"" + hex + "\"");
        parsedQuoted.Should().Equal(original);

        // ComputeMultipartETag
        var part1 = original;
        var part2 = (byte[])original.Clone();
        part2[0] = 0xFF;

        string composite = ETagHelper.ComputeMultipartETag(new[] { part1, part2 });
        composite.Should().StartWith("\"");
        composite.Should().EndWith("-2\"");

        // Manual verification
        byte[] combined = new byte[32];
        Buffer.BlockCopy(part1, 0, combined, 0, 16);
        Buffer.BlockCopy(part2, 0, combined, 16, 16);
        using var md5 = MD5.Create();
        string expectedHex = BitConverter.ToString(md5.ComputeHash(combined)).Replace("-", "").ToLowerInvariant();
        composite.Should().Be($"\"{expectedHex}-2\"");
    }

    [TestMethod]
    public void ETagHelper_ComputeMethods_RejectNullAndMalformedDigests()
    {
        ETagHelper.ComputeETag(Array.Empty<byte>()).Should().Be("\"d41d8cd98f00b204e9800998ecf8427e\"");

        Action nullData = () => ETagHelper.ComputeETag(null!);
        nullData.Should().Throw<ArgumentNullException>().WithParameterName("data");

        Action nullParts = () => ETagHelper.ComputeMultipartETag(null!);
        nullParts.Should().Throw<ArgumentNullException>().WithParameterName("partDigests");

        Action nullDigest = () => ETagHelper.ComputeMultipartETag(new byte[][] { null! });
        nullDigest.Should().Throw<ArgumentException>().WithParameterName("partDigests");

        Action wrongLength = () => ETagHelper.ComputeMultipartETag(new[] { new byte[15] });
        wrongLength.Should().Throw<ArgumentException>().WithParameterName("partDigests");

        ETagHelper.ComputeMultipartETag(Array.Empty<byte[]>()).Should().EndWith("-0\"");
        ETagHelper.ComputeMultipartETag(new Queue<byte[]>(new[] { new byte[16] })).Should().EndWith("-1\"");
    }
}
