namespace SharpS3.Tests.Unit;

using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Streams;

[TestClass]
public class AwsChunkedDecodingStreamCoverageGapTests
{
    private static readonly byte[] SigningKey = Encoding.UTF8.GetBytes("coverage-gap-signing-key");
    private const string SeedSignature = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    [TestMethod]
    public async Task ReadAsync_SignedChunkTruncatedBeforeDeclaredLength_ThrowsEndOfStream()
    {
        var signer = CreateSigner();
        string signature = signer.ComputeChunkSignature(Encoding.UTF8.GetBytes("Hello"));
        byte[] raw = Encoding.UTF8.GetBytes($"5;chunk-signature={signature}\r\nHi");
        using var inner = new MemoryStream(raw);
        using var stream = new AwsChunkedDecodingStream(inner, signer);
        byte[] buffer = new byte[8];

        Func<Task> read = async () => await stream.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None);
        await read.Should().ThrowAsync<EndOfStreamException>();
    }

    [TestMethod]
    public async Task EmptyInput_IsRejectedForSignedAndUnsignedStreams()
    {
        byte[] buffer = new byte[1];
        using var syncInner = new MemoryStream();
        using var syncStream = new AwsChunkedDecodingStream(syncInner);
        Action unsignedSyncRead = () => syncStream.Read(buffer, 0, buffer.Length);
        unsignedSyncRead.Should().Throw<EndOfStreamException>();

        using var asyncInner = new MemoryStream();
        using var asyncStream = new AwsChunkedDecodingStream(asyncInner);
        Func<Task> unsignedAsyncRead = async () =>
            await asyncStream.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None);
        await unsignedAsyncRead.Should().ThrowAsync<EndOfStreamException>();

        using var signedSyncInner = new MemoryStream();
        using var signedSyncStream = new AwsChunkedDecodingStream(signedSyncInner, CreateSigner());
        Action syncRead = () => signedSyncStream.Read(buffer, 0, buffer.Length);
        syncRead.Should().Throw<EndOfStreamException>();

        using var signedAsyncInner = new MemoryStream();
        using var signedAsyncStream = new AwsChunkedDecodingStream(signedAsyncInner, CreateSigner());
        Func<Task> asyncRead = async () => await signedAsyncStream.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None);
        await asyncRead.Should().ThrowAsync<EndOfStreamException>();
    }

    [TestMethod]
    public async Task ReadAsync_EnforcesTrailerCountAndHeaderLineLimit()
    {
        using var trailerInner = new MemoryStream(Encoding.UTF8.GetBytes("0\r\nx-one: 1\r\nx-two: 2\r\n\r\n"));
        using var trailerStream = new AwsChunkedDecodingStream(trailerInner)
        {
            MaxTrailersCount = 1
        };
        byte[] buffer = new byte[1];
        Func<Task> readTrailers = async () =>
            await trailerStream.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None);
        await readTrailers.Should().ThrowAsync<InvalidDataException>();

        using var lineInner = new MemoryStream(Encoding.UTF8.GetBytes("1234\r\n"));
        using var lineStream = new AwsChunkedDecodingStream(lineInner)
        {
            MaxLineLength = 3
        };
        Func<Task> readLongLine = async () =>
            await lineStream.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None);
        await readLongLine.Should().ThrowAsync<InvalidDataException>();
    }

    [TestMethod]
    public void MaxTrailersCount_AcceptsNonnegativeLimits()
    {
        using var stream = new AwsChunkedDecodingStream(Stream.Null)
        {
            MaxTrailersCount = 0
        };
        stream.MaxTrailersCount.Should().Be(0);
    }

    private static AwsChunkSigner CreateSigner() =>
        new("20261114", "us-east-1", "s3", SigningKey, SeedSignature);
}
