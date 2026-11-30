namespace SharpS3.Streams;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Exceptions;
using SharpS3.Models;

/// <summary>
/// Verifies that a body stream contains exactly the declared number of bytes.
/// </summary>
public sealed class ExpectedLengthReadStream : Stream
{
    private readonly Stream _Inner;
    private readonly long _ExpectedLength;
    private readonly bool _LeaveOpen;
    private long _BytesRead;

    /// <summary>
    /// Initializes a new instance.
    /// </summary>
    public ExpectedLengthReadStream(Stream inner, long expectedLength, bool leaveOpen = false)
    {
        _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        if (expectedLength < 0)
            throw new ArgumentOutOfRangeException(nameof(expectedLength));

        _ExpectedLength = expectedLength;
        _LeaveOpen = leaveOpen;
    }

    /// <inheritdoc />
    public override bool CanRead => _Inner.CanRead;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => _ExpectedLength;

    /// <inheritdoc />
    public override long Position
    {
        get => _BytesRead;
        set => throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateReadBufferArguments(buffer, offset, count);
        return CompleteRead(_Inner.Read(buffer, offset, LimitReadCount(count)));
    }

    /// <inheritdoc />
    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateReadBufferArguments(buffer, offset, count);
        return CompleteRead(await _Inner.ReadAsync(buffer, offset, LimitReadCount(count), cancellationToken).ConfigureAwait(false));
    }

#if NETCOREAPP || NETSTANDARD2_1_OR_GREATER
    /// <inheritdoc />
    public override int Read(Span<byte> buffer) =>
        buffer.Length == 0 ? 0 : CompleteRead(_Inner.Read(buffer[..LimitReadCount(buffer.Length)]));

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 0)
            return 0;

        int read = await _Inner.ReadAsync(buffer[..LimitReadCount(buffer.Length)], cancellationToken).ConfigureAwait(false);
        return CompleteRead(read);
    }
#endif

    private int LimitReadCount(int requested)
    {
        if (requested <= 0)
            return 0;

        if (_BytesRead >= _ExpectedLength)
            return 1;

        long remaining = _ExpectedLength - _BytesRead;
        return (int)Math.Min(requested, remaining);
    }

    private static void ValidateReadBufferArguments(byte[] buffer, int offset, int count)
    {
        if (buffer == null) throw new ArgumentNullException(nameof(buffer));
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        if (buffer.Length - offset < count) throw new ArgumentException("Offset and count exceed buffer length.");
    }

    private int CompleteRead(int read)
    {
        if (read <= 0)
        {
            if (_BytesRead < _ExpectedLength)
                throw new S3Exception(new Error(ErrorCode.IncompleteBody));
            return 0;
        }

        _BytesRead += read;
        if (_BytesRead > _ExpectedLength)
            throw new S3Exception(new Error(ErrorCode.EntityTooLarge));

        return read;
    }

    /// <inheritdoc />
    public override void Flush() => _Inner.Flush();

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_LeaveOpen)
            _Inner.Dispose();
        base.Dispose(disposing);
    }
#if NETCOREAPP || NETSTANDARD2_1_OR_GREATER
    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        if (!_LeaveOpen)
            await _Inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }
#endif
}
