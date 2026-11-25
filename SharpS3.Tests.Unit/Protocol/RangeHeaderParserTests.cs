namespace SharpS3.Tests.Unit.Protocol;

using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Models;
using SharpS3.Protocol;

[TestClass]
public class RangeHeaderParserTests
{
    [TestMethod]
    public void TryParseByteRange_WhenHeaderIsNullOrEmptyOrInvalid_ReturnsFalse()
    {
        RangeHeaderParser.TryParseByteRange(null, out _).Should().BeFalse();
        RangeHeaderParser.TryParseByteRange("", out _).Should().BeFalse();
        RangeHeaderParser.TryParseByteRange("   ", out _).Should().BeFalse();
        RangeHeaderParser.TryParseByteRange("notbytes=0-10", out _).Should().BeFalse();
        RangeHeaderParser.TryParseByteRange("bytes=abc-def", out _).Should().BeFalse();
        RangeHeaderParser.TryParseByteRange("bytes=0-10,20-30", out _).Should().BeFalse();
        RangeHeaderParser.TryParseByteRange("bytes=50-10", out _).Should().BeFalse();
    }

    [TestMethod]
    public void TryParseByteRange_WithSuffix_ReturnsSuffixRange()
    {
        bool success = RangeHeaderParser.TryParseByteRange("bytes=-500", out ByteRange range);
        success.Should().BeTrue();
        range.SuffixLength.Should().Be(500);
        range.Start.Should().BeNull();
        range.End.Should().BeNull();
    }

    [TestMethod]
    public void TryParseByteRange_WithStartAndEnd_ReturnsStartEndRange()
    {
        bool success = RangeHeaderParser.TryParseByteRange("bytes=0-499", out ByteRange range);
        success.Should().BeTrue();
        range.Start.Should().Be(0);
        range.End.Should().Be(499);
        range.SuffixLength.Should().BeNull();
    }

    [TestMethod]
    public void TryParseByteRange_WithStartOnly_ReturnsStartRange()
    {
        bool success = RangeHeaderParser.TryParseByteRange("bytes=1000-", out ByteRange range);
        success.Should().BeTrue();
        range.Start.Should().Be(1000);
        range.End.Should().BeNull();
        range.SuffixLength.Should().BeNull();
    }
}
