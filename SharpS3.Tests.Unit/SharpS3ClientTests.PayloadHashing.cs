namespace SharpS3.Tests.Unit;

using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;

public partial class SharpS3ClientTests
{
    [TestMethod]
    public async Task PutObjectAsync_NonSeekableStream_IsHashedAndSentFromStart()
    {
        var (client, mock) = CreateMockClient();
        using var clientScope = client;
        byte[] payload = "non-seekable payload"u8.ToArray();
        byte[]? sentPayload = null;
        string? sentHash = null;
        string? sentContentType = null;

        mock.RegisterHandler(async (request, _) =>
        {
            sentPayload = await request.Content!.ReadAsByteArrayAsync();
            sentHash = request.Headers.GetValues("x-amz-content-sha256").Single();
            sentContentType = request.Content.Headers.ContentType?.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        await client.PutObjectAsync(
            "bucket",
            "key",
            new NonSeekableMemoryStream(payload),
            payload.Length,
            "application/octet-stream");

        sentPayload.Should().Equal(payload);
        sentHash.Should().Be(Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant());
        sentContentType.Should().Be("application/octet-stream");
    }

    [TestMethod]
    public async Task PutObjectAsync_NonSeekableStreamCopyFailure_IsPropagated()
    {
        var (client, mock) = CreateMockClient();
        using var clientScope = client;
        using var stream = new FailingNonSeekableStream();
        int requestsSent = 0;
        mock.Handler = _ =>
        {
            requestsSent++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        };

        var act = () => client.PutObjectAsync("bucket", "key", stream, 1);

        await act.Should().ThrowAsync<IOException>().WithMessage("Read failed");
        requestsSent.Should().Be(0);
    }

    private sealed class NonSeekableMemoryStream(byte[] buffer) : MemoryStream(buffer)
    {
        public override bool CanSeek => false;
    }

    private sealed class FailingNonSeekableStream : MemoryStream
    {
        public override bool CanSeek => false;

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            Task.FromException<int>(new IOException("Read failed"));

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("Read failed"));
    }
}
