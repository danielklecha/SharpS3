namespace SharpS3.Tests.Unit;

using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Streams;

[TestClass]
public class ExpectedLengthReadStreamTests
{
    [TestMethod]
    public void Constructor_ValidatesArguments_AndExposesExpectedLength()
    {
        Action nullInner = () => new ExpectedLengthReadStream(null!, 0);
        nullInner.Should().Throw<ArgumentNullException>().WithParameterName("inner");

        using var inner = new MemoryStream();
        Action negativeLength = () => new ExpectedLengthReadStream(inner, -1);
        negativeLength.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("expectedLength");

        using var stream = new ExpectedLengthReadStream(inner, 0, leaveOpen: true);
        stream.CanRead.Should().BeTrue();
        stream.CanSeek.Should().BeFalse();
        stream.CanWrite.Should().BeFalse();
        stream.Length.Should().Be(0);
        stream.Position.Should().Be(0);
    }

    [TestMethod]
    public void Read_RequiresExactLength_AndDetectsUnexpectedExtraBytes()
    {
        using var inner = new MemoryStream(new byte[] { 1, 2 });
        using var stream = new ExpectedLengthReadStream(inner, 2, leaveOpen: true);
        byte[] buffer = new byte[4];

        stream.Read(buffer, 0, buffer.Length).Should().Be(2);
        stream.Position.Should().Be(2);
        stream.Read(buffer, 0, buffer.Length).Should().Be(0);

        using var shortInner = new MemoryStream(new byte[] { 1 });
        using var shortStream = new ExpectedLengthReadStream(shortInner, 2);
        shortStream.Read(buffer, 0, buffer.Length).Should().Be(1);
        Action incompleteRead = () => shortStream.Read(buffer, 0, buffer.Length);
        incompleteRead.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.IncompleteBody);

        using var overreportingInner = new OverreportingStream();
        using var overreportingStream = new ExpectedLengthReadStream(overreportingInner, 1);
        Action oversizedRead = () => overreportingStream.Read(buffer, 0, buffer.Length);
        oversizedRead.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.EntityTooLarge);
    }

    [TestMethod]
    public async Task ReadAsync_ByteArray_RequiresExactLength()
    {
        byte[] buffer = new byte[4];
        using var inner = new MemoryStream(new byte[] { 4, 5 });
        using var stream = new ExpectedLengthReadStream(inner, 2);

        (await stream.ReadAsync(buffer, 0, buffer.Length)).Should().Be(2);
        (await stream.ReadAsync(buffer, 0, buffer.Length)).Should().Be(0);

        using var shortInner = new MemoryStream(new byte[] { 4 });
        using var shortStream = new ExpectedLengthReadStream(shortInner, 2);
        (await shortStream.ReadAsync(buffer, 0, buffer.Length)).Should().Be(1);
        Func<Task> incompleteRead = async () => await shortStream.ReadAsync(buffer, 0, buffer.Length);
        await incompleteRead.Should().ThrowAsync<S3Exception>()
            .Where(ex => ex.Error.Code == ErrorCode.IncompleteBody);
    }

    [TestMethod]
    public async Task ReadAsync_Memory_And_DisposeAsync_HandleBoundaryCases()
    {
        using var inner = new MemoryStream(new byte[] { 7 });
        var stream = new ExpectedLengthReadStream(inner, 1);
        Memory<byte> buffer = new byte[2];

        (await stream.ReadAsync(Memory<byte>.Empty)).Should().Be(0);
        (await stream.ReadAsync(buffer)).Should().Be(1);
        (await stream.ReadAsync(buffer)).Should().Be(0);
        await stream.DisposeAsync();
        inner.CanRead.Should().BeFalse();

        var leaveOpenInner = new MemoryStream();
        var leaveOpenStream = new ExpectedLengthReadStream(leaveOpenInner, 0, leaveOpen: true);
        await leaveOpenStream.DisposeAsync();
        leaveOpenInner.CanRead.Should().BeTrue();
        leaveOpenInner.Dispose();

        using var emptyInner = new MemoryStream();
        using var emptyStream = new ExpectedLengthReadStream(emptyInner, 0);
        emptyStream.Read(Array.Empty<byte>(), 0, 0).Should().Be(0);
    }

    [TestMethod]
    public void Read_Span_HandlesEmptyBufferAndExactLength()
    {
        using var inner = new MemoryStream(new byte[] { 9 });
        using var stream = new ExpectedLengthReadStream(inner, 1);
        Span<byte> empty = Span<byte>.Empty;
        stream.Read(empty).Should().Be(0);

        Span<byte> buffer = stackalloc byte[2];
        stream.Read(buffer).Should().Be(1);
        stream.Read(buffer).Should().Be(0);
    }

    [TestMethod]
    public void Read_ValidatesArrayArguments_AndUnsupportedOperations()
    {
        using var inner = new MemoryStream();
        using var stream = new ExpectedLengthReadStream(inner, 0, leaveOpen: true);

        Action nullBuffer = () => stream.Read(null!, 0, 0);
        nullBuffer.Should().Throw<ArgumentNullException>().WithParameterName("buffer");
        Action negativeOffset = () => stream.Read(new byte[1], -1, 0);
        negativeOffset.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("offset");
        Action negativeCount = () => stream.Read(new byte[1], 0, -1);
        negativeCount.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("count");
        Action invalidRange = () => stream.Read(new byte[1], 1, 1);
        invalidRange.Should().Throw<ArgumentException>();

        Action setPosition = () => stream.Position = 0;
        setPosition.Should().Throw<NotSupportedException>();
        Action seek = () => stream.Seek(0, SeekOrigin.Begin);
        seek.Should().Throw<NotSupportedException>();
        Action setLength = () => stream.SetLength(0);
        setLength.Should().Throw<NotSupportedException>();
        Action write = () => stream.Write(new byte[1], 0, 1);
        write.Should().Throw<NotSupportedException>();
        stream.Flush();
    }

    [TestMethod]
    public void Dispose_WithFalse_DoesNotDisposeInnerStream()
    {
        var inner = new MemoryStream();
        var stream = new ExpectedLengthReadStream(inner, 0);
        // The sealed stream's protected Dispose(false) path is not reachable through public Dispose().
        MethodInfo dispose = typeof(ExpectedLengthReadStream).GetMethod(
            "Dispose",
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            types: new[] { typeof(bool) },
            modifiers: null)!;

        dispose.Invoke(stream, new object[] { false });
        inner.CanRead.Should().BeTrue();

        stream.Dispose();
        inner.CanRead.Should().BeFalse();
    }

    private sealed class OverreportingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            buffer[offset] = 1;
            buffer[offset + 1] = 2;
            return 2;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
