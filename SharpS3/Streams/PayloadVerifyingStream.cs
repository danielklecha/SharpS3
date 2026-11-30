namespace SharpS3.Streams;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Read-only stream that incrementally hashes its payload and verifies it at end of stream.
/// </summary>
public abstract class PayloadVerifyingStream : Stream
{
    private readonly Stream _InnerStream;
    private readonly HashAlgorithmName _HashAlgorithm;
    private readonly bool _LeaveOpen;
    private IncrementalHash? _Hasher;
    private bool _Verified;
    private long _BytesRead;

    /// <summary>
    /// Initializes a new instance of the <see cref="PayloadVerifyingStream"/> class.
    /// </summary>
    protected PayloadVerifyingStream(Stream innerStream, HashAlgorithmName hashAlgorithm, bool leaveOpen)
    {
        _InnerStream = innerStream ?? throw new ArgumentNullException(nameof(innerStream));
        _HashAlgorithm = hashAlgorithm;
        _LeaveOpen = leaveOpen;
    }

    /// <summary>
    /// Gets the total bytes read through this verifying stream.
    /// </summary>
    public long BytesRead => _BytesRead;

    /// <inheritdoc />
    public override bool CanRead => _InnerStream.CanRead;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => _InnerStream.CanSeek ? _InnerStream.Length : throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => _BytesRead;
        set => throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override void Flush() => _InnerStream.Flush();

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken) => _InnerStream.FlushAsync(cancellationToken);

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (count <= 0) return 0;
        int read = _InnerStream.Read(buffer, offset, count);
        CompleteRead(read, buffer, offset);
        return read;
    }

    /// <inheritdoc />
    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        if (count <= 0) return 0;
        int read = await _InnerStream.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
        CompleteRead(read, buffer, offset);
        return read;
    }

#if NETCOREAPP || NETSTANDARD2_1_OR_GREATER
    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        if (buffer.Length <= 0) return 0;
        int read = _InnerStream.Read(buffer);
        CompleteRead(read, buffer);
        return read;
    }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length <= 0) return 0;
        int read = await _InnerStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        CompleteRead(read, buffer.Span);
        return read;
    }
#endif

    /// <summary>
    /// Finalizes the hash computation and checks it against the expected value.
    /// </summary>
    public void Verify()
    {
        if (_Verified) return;
        _Verified = true;
        VerifyHash(Hasher.GetHashAndReset());
    }

    /// <summary>
    /// Validates the computed payload hash.
    /// </summary>
    protected abstract void VerifyHash(byte[] computedHash);

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _Hasher?.Dispose();
            if (!_LeaveOpen)
            {
                _InnerStream.Dispose();
            }
        }
        base.Dispose(disposing);
    }

    private void CompleteRead(int read, byte[] buffer, int offset)
    {
        if (read > 0)
        {
            Hasher.AppendData(buffer, offset, read);
            _BytesRead += read;
        }
        else if (!_Verified)
        {
            Verify();
        }
    }

#if NETCOREAPP || NETSTANDARD2_1_OR_GREATER
    private void CompleteRead(int read, ReadOnlySpan<byte> buffer)
    {
        if (read > 0)
        {
            Hasher.AppendData(buffer.Slice(0, read));
            _BytesRead += read;
        }
        else if (!_Verified)
        {
            Verify();
        }
    }
#endif

    private IncrementalHash Hasher => _Hasher ??= IncrementalHash.CreateHash(_HashAlgorithm);
}
