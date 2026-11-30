namespace SharpS3.Tests.Unit;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Streams;

[TestClass]
public class Sha256PayloadVerifyingStreamTests
{
    [TestMethod]
    public void Sha256PayloadVerifyingStream_RejectsNonHexHashWithMatchingLowBytes()
    {
        byte[] data = Encoding.UTF8.GetBytes("payload");
        using var sha = SHA256.Create();
        string hash = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        string malformedHash = ((char)(hash[0] + 0x100)) + hash.Substring(1);
        using var inner = new MemoryStream(data);
        using var stream = new Sha256PayloadVerifyingStream(inner, malformedHash);
        byte[] buffer = new byte[data.Length];
        stream.Read(buffer, 0, buffer.Length).Should().Be(data.Length);

        Action verify = () => stream.Verify();
        verify.Should().Throw<S3Exception>()
            .Which.Error!.Code.Should().Be(ErrorCode.XAmzContentSHA256Mismatch);
    }

    [TestMethod]
    public async Task Sha256PayloadVerifyingStream_AutoVerifiesOnEof()
    {
        byte[] data = Encoding.UTF8.GetBytes("PayloadToVerify");
        using var ms = new MemoryStream(data);

        string wrongHash = "0000000000000000000000000000000000000000000000000000000000000000";
        using var verifyingStream = new Sha256PayloadVerifyingStream(ms, wrongHash);

        byte[] buffer = new byte[32];
        var act = async () =>
        {
            while (await verifyingStream.ReadAsync(buffer, 0, buffer.Length) > 0) { }
        };

        var ex = await act.Should().ThrowAsync<S3Exception>();
        ex.Which.Error.Code.Should().Be(ErrorCode.XAmzContentSHA256Mismatch);
    }

    [TestMethod]
    public async Task Sha256PayloadVerifyingStream_AsyncByteArray_ValidData_VerifiesOnEof()
    {
        byte[] data = Encoding.UTF8.GetBytes("Valid async byte-array payload");
        using var sha = SHA256.Create();
        string expectedHash = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        using var inner = new MemoryStream(data);
        using var stream = new Sha256PayloadVerifyingStream(inner, expectedHash);
        byte[] buffer = new byte[7];
        int total = 0;
        int read;

        while ((read = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
        }

        total.Should().Be(data.Length);
        stream.BytesRead.Should().Be(data.Length);
        stream.Verify();
    }

    [TestMethod]
    public void Sha256PayloadVerifyingStream_SynchronousRead_ZeroCountAndEof()
    {
        byte[] data = Encoding.UTF8.GetBytes("SyncPayload");
        using var sha = SHA256.Create();
        string expectedHex = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();

        using var ms = new MemoryStream(data);
        using var stream = new Sha256PayloadVerifyingStream(ms, expectedHex);

        byte[] buffer = new byte[4];
        stream.Read(buffer, 0, 0).Should().Be(0);

        int total = 0;
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += n;
        }
        total.Should().Be(data.Length);
        stream.BytesRead.Should().Be(data.Length);
    }

    #region Security-Remediation-Sha256Stream-Tests

    private sealed class NonSeekableDummyStream : MemoryStream
    {
        public override bool CanSeek => false;
    }

    [TestMethod]
    public async Task Sha256PayloadVerifyingStream_StreamProperties_ExerciseAllMethods()
    {
        Action actNullInner = () => new Streams.Sha256PayloadVerifyingStream(null!, "hash");
        actNullInner.Should().Throw<ArgumentNullException>();

        Action actNullHash = () => new Streams.Sha256PayloadVerifyingStream(Stream.Null, null!);
        actNullHash.Should().Throw<ArgumentNullException>();

        using var nonSeekable = new NonSeekableDummyStream();
        using var vNonSeek = new Streams.Sha256PayloadVerifyingStream(nonSeekable, "dummy");
        Action actNonSeekLen = () => { _ = vNonSeek.Length; };
        actNonSeekLen.Should().Throw<NotSupportedException>();

        byte[] data = Encoding.UTF8.GetBytes("sample verifying data stream");
        using var sha = System.Security.Cryptography.SHA256.Create();
        string expectedSha = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();

        using var ms = new MemoryStream(data);
        using var vStream = new Streams.Sha256PayloadVerifyingStream(ms, expectedSha);

        vStream.CanRead.Should().BeTrue();
        vStream.CanSeek.Should().BeFalse();
        vStream.CanWrite.Should().BeFalse();
        vStream.Length.Should().Be(data.Length);
        vStream.Position.Should().Be(0);
        vStream.ExpectedSha256.Should().Be(expectedSha);

        Action actPos = () => vStream.Position = 10;
        actPos.Should().Throw<NotSupportedException>();

        Action actSeek = () => vStream.Seek(0, SeekOrigin.Begin);
        actSeek.Should().Throw<NotSupportedException>();

        Action actSetLen = () => vStream.SetLength(10);
        actSetLen.Should().Throw<NotSupportedException>();

        Action actWrite = () => vStream.Write(new byte[1], 0, 1);
        actWrite.Should().Throw<NotSupportedException>();

        vStream.Flush();
        await vStream.FlushAsync(CancellationToken.None);

        // Read 0 count returns 0
        byte[] readBuf = new byte[vStream.Length];
        vStream.Read(readBuf, 0, 0).Should().Be(0);
        (await vStream.ReadAsync(readBuf, 0, 0, CancellationToken.None)).Should().Be(0);

        // Read synchronously
        int n = vStream.Read(readBuf, 0, readBuf.Length);
        n.Should().Be(data.Length);
        vStream.BytesRead.Should().Be(data.Length);

        // Verify succeeds
        vStream.Verify();
        // Calling verify twice is idempotent
        vStream.Verify();

        // Also test ReadAsync with data
        using var msAsync = new MemoryStream(data);
        using var vStreamAsync = new Streams.Sha256PayloadVerifyingStream(msAsync, expectedSha);
        byte[] asyncBuf = new byte[data.Length];
        int asyncRead = await vStreamAsync.ReadAsync(asyncBuf, 0, asyncBuf.Length, CancellationToken.None);
        asyncRead.Should().Be(data.Length);
        vStreamAsync.Verify();
    }

    #endregion



    #region Relocated-Sha256PayloadVerifyingStream-Tests

    [TestMethod]
    public void Sha256PayloadVerifyingStream_SpanRead()
    {
        byte[] data = Encoding.UTF8.GetBytes("Data to hash synchronously");
        using var sha256 = SHA256.Create();
        string expectedHex = BitConverter.ToString(sha256.ComputeHash(data)).Replace("-", "").ToLowerInvariant();

        using var inner = new MemoryStream(data);
        using var stream = new Sha256PayloadVerifyingStream(inner, expectedHex);

        Span<byte> span = new byte[data.Length];
        int sRead = stream.Read(span);
        sRead.Should().Be(data.Length);
        Encoding.UTF8.GetString(span).Should().Be("Data to hash synchronously");

        // EOF read triggers SHA256 verification
        int eof = stream.Read(span);
        eof.Should().Be(0);
    }

    [TestMethod]
    public async Task Sha256PayloadVerifyingStream_MemoryReadAsync()
    {
        byte[] data = Encoding.UTF8.GetBytes("Data to hash asynchronously");
        using var sha256 = SHA256.Create();
        string expectedHex = BitConverter.ToString(sha256.ComputeHash(data)).Replace("-", "").ToLowerInvariant();

        using var inner = new MemoryStream(data);
        using var stream = new Sha256PayloadVerifyingStream(inner, expectedHex);

        Memory<byte> mem = new byte[100];
        int mRead = await stream.ReadAsync(mem);
        mRead.Should().Be(data.Length);

        // EOF read triggers SHA256 verification
        int eof = await stream.ReadAsync(mem);
        eof.Should().Be(0);
    }

    #endregion
}
