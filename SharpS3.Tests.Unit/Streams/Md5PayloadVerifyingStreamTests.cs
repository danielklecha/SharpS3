namespace SharpS3.Tests.Unit;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Streams;

[TestClass]
public class Md5PayloadVerifyingStreamTests
{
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
        public override Task FlushAsync(CancellationToken cancellationToken) => _Inner.FlushAsync(cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => _Inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            _Inner.ReadAsync(buffer, offset, count, cancellationToken);
#if NETCOREAPP || NETSTANDARD2_1_OR_GREATER
        public override int Read(Span<byte> buffer) => _Inner.Read(buffer);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _Inner.ReadAsync(buffer, cancellationToken);
#endif
    }

    private static (byte[] Data, string ValidMd5Base64) CreateTestData(string text = "Hello Md5 Verifying Stream")
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        using var md5 = MD5.Create();
        string base64 = Convert.ToBase64String(md5.ComputeHash(bytes));
        return (bytes, base64);
    }

    [TestMethod]
    public void Constructor_NullArguments_ThrowsArgumentNullException()
    {
        var (_, md5) = CreateTestData();
        using var ms = new MemoryStream();

        Action nullInner = () => new Md5PayloadVerifyingStream(null!, md5);
        nullInner.Should().Throw<ArgumentNullException>();

        Action nullMd5 = () => new Md5PayloadVerifyingStream(ms, null!);
        nullMd5.Should().Throw<ArgumentNullException>();
    }

    [TestMethod]
    public void Constructor_InvalidBase64OrLength_ThrowsBadDigest()
    {
        using var ms = new MemoryStream();

        // Invalid base64 string
        Action invalidBase64 = () => new Md5PayloadVerifyingStream(ms, "not-valid-base64!!!");
        invalidBase64.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.BadDigest);

        // Valid base64 but invalid length (not 16 bytes)
        string wrongLengthBase64 = Convert.ToBase64String(new byte[8]);
        Action invalidLength = () => new Md5PayloadVerifyingStream(ms, wrongLengthBase64);
        invalidLength.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.BadDigest);
    }

    [TestMethod]
    public void Properties_And_UnsupportedMethods()
    {
        var (data, md5) = CreateTestData();
        using var ms = new MemoryStream(data);
        using var stream = new Md5PayloadVerifyingStream(ms, md5);

        stream.ExpectedContentMd5.Should().Be(md5);
        stream.BytesRead.Should().Be(0);
        stream.CanRead.Should().BeTrue();
        stream.CanSeek.Should().BeFalse();
        stream.CanWrite.Should().BeFalse();
        stream.Length.Should().Be(data.Length);
        stream.Position.Should().Be(0);

        stream.Invoking(s => s.Position = 10).Should().Throw<NotSupportedException>();
        stream.Invoking(s => s.Seek(0, SeekOrigin.Begin)).Should().Throw<NotSupportedException>();
        stream.Invoking(s => s.SetLength(10)).Should().Throw<NotSupportedException>();
        stream.Invoking(s => s.Write(new byte[1], 0, 1)).Should().Throw<NotSupportedException>();

        stream.Flush();
        stream.FlushAsync(CancellationToken.None).GetAwaiter().GetResult();

        // Length on non-seekable stream throws
        using var nonSeek = new NonSeekableStream(new MemoryStream(data));
        using var streamNonSeek = new Md5PayloadVerifyingStream(nonSeek, md5);
        streamNonSeek.Invoking(s => s.Length).Should().Throw<NotSupportedException>();
    }

    [TestMethod]
    public void Read_Synchronous_ValidData_VerifiesOnEof()
    {
        var (data, md5) = CreateTestData();
        using var ms = new MemoryStream(data);
        using var stream = new Md5PayloadVerifyingStream(ms, md5);

        byte[] buffer = new byte[8];
        int total = 0;

        // Zero count read returns 0
        stream.Read(buffer, 0, 0).Should().Be(0);

        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
        }

        total.Should().Be(data.Length);
        stream.BytesRead.Should().Be(data.Length);

        // Subsequent verify call is idempotent
        stream.Verify();
    }

    [TestMethod]
    public void Read_Synchronous_DigestMismatch_ThrowsOnEof()
    {
        var (data, _) = CreateTestData("Original Data");
        var (_, otherMd5) = CreateTestData("Different Data");
        using var ms = new MemoryStream(data);
        using var stream = new Md5PayloadVerifyingStream(ms, otherMd5);

        byte[] buffer = new byte[64];
        Action act = () =>
        {
            while (stream.Read(buffer, 0, buffer.Length) > 0) { }
        };

        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.BadDigest);
    }

    [TestMethod]
    public async Task ReadAsync_ZeroCount_ReturnsZero()
    {
        var (data, md5) = CreateTestData();
        using var ms = new MemoryStream(data);
        using var stream = new Md5PayloadVerifyingStream(ms, md5);

        byte[] buffer = new byte[8];
        int read = await stream.ReadAsync(buffer, 0, 0);
        read.Should().Be(0);
    }

    [TestMethod]
    public async Task ReadAsync_ByteArray_ValidData_VerifiesOnEof()
    {
        var (data, md5) = CreateTestData("Async byte-array payload");
        using var inner = new MemoryStream(data);
        using var stream = new Md5PayloadVerifyingStream(inner, md5);
        byte[] buffer = new byte[8];
        int total = 0;
        int read;

        while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None)) > 0)
        {
            total += read;
        }

        total.Should().Be(data.Length);
        stream.BytesRead.Should().Be(data.Length);
        stream.Verify();
    }

    [TestMethod]
    public async Task ReadAsync_ByteArray_DigestMismatch_ThrowsOnEof()
    {
        var (data, _) = CreateTestData("Async byte-array original");
        var (_, wrongMd5) = CreateTestData("Async byte-array altered");
        using var inner = new MemoryStream(data);
        using var stream = new Md5PayloadVerifyingStream(inner, wrongMd5);
        byte[] buffer = new byte[8];

        Func<Task> readToEnd = async () =>
        {
            while (await stream.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None) > 0) { }
        };

        await readToEnd.Should().ThrowAsync<S3Exception>()
            .Where(ex => ex.Error.Code == ErrorCode.BadDigest);
    }

#if NETCOREAPP || NETSTANDARD2_1_OR_GREATER
    [TestMethod]
    public void Read_Span_ValidData_VerifiesOnEof()
    {
        var (data, md5) = CreateTestData();
        using var ms = new MemoryStream(data);
        using var stream = new Md5PayloadVerifyingStream(ms, md5);

        Span<byte> empty = Span<byte>.Empty;
        stream.Read(empty).Should().Be(0);

        byte[] buffer = new byte[8];
        int total = 0;
        int read;
        while ((read = stream.Read(buffer.AsSpan())) > 0)
        {
            total += read;
        }

        total.Should().Be(data.Length);
        stream.BytesRead.Should().Be(data.Length);
    }

    [TestMethod]
    public void Read_Span_DigestMismatch_ThrowsOnEof()
    {
        var (data, _) = CreateTestData("Span original");
        var (_, otherMd5) = CreateTestData("Span different");
        using var ms = new MemoryStream(data);
        using var stream = new Md5PayloadVerifyingStream(ms, otherMd5);

        byte[] buffer = new byte[64];
        Action act = () =>
        {
            while (stream.Read(buffer.AsSpan()) > 0) { }
        };

        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.BadDigest);
    }

    [TestMethod]
    public async Task ReadAsync_Memory_ValidData_VerifiesOnEof()
    {
        var (data, md5) = CreateTestData();
        using var ms = new MemoryStream(data);
        using var stream = new Md5PayloadVerifyingStream(ms, md5);

        Memory<byte> empty = Memory<byte>.Empty;
        int emptyRead = await stream.ReadAsync(empty);
        emptyRead.Should().Be(0);

        byte[] buffer = new byte[8];
        int total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory())) > 0)
        {
            total += read;
        }

        total.Should().Be(data.Length);
        stream.BytesRead.Should().Be(data.Length);
    }

    [TestMethod]
    public async Task ReadAsync_Memory_DigestMismatch_ThrowsOnEof()
    {
        var (data, _) = CreateTestData("Memory original");
        var (_, otherMd5) = CreateTestData("Memory different");
        using var ms = new MemoryStream(data);
        using var stream = new Md5PayloadVerifyingStream(ms, otherMd5);

        byte[] buffer = new byte[64];
        Func<Task> act = async () =>
        {
            while (await stream.ReadAsync(buffer.AsMemory()) > 0) { }
        };

        await act.Should().ThrowAsync<S3Exception>().Where(ex => ex.Error.Code == ErrorCode.BadDigest);
    }
#endif

    [TestMethod]
    public void Dispose_LeaveOpen_ControlsInnerStreamDisposal()
    {
        var (data, md5) = CreateTestData();

        // leaveOpen = false (default) -> disposes inner
        var ms1 = new MemoryStream(data);
        using (var s1 = new Md5PayloadVerifyingStream(ms1, md5, leaveOpen: false))
        {
        }
        ms1.Invoking(m => m.Read(new byte[1], 0, 1)).Should().Throw<ObjectDisposedException>();

        // leaveOpen = true -> does not dispose inner
        var ms2 = new MemoryStream(data);
        using (var s2 = new Md5PayloadVerifyingStream(ms2, md5, leaveOpen: true))
        {
        }
        ms2.Invoking(m => m.Read(new byte[1], 0, 1)).Should().NotThrow();
        ms2.Dispose();
    }
}
