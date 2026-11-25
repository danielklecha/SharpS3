namespace SharpS3.Streams;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3.Models;

/// <summary>
/// A read-only stream wrapper that incrementally computes MD5 while payload is read
/// and verifies that the computed hash matches the expected 'Content-MD5' base64 value.
/// </summary>
public class Md5PayloadVerifyingStream : Stream
{
    private readonly Stream _InnerStream;
    private readonly string _ExpectedContentMd5;
    private readonly byte[] _ExpectedBytes;
    private readonly IncrementalHash _Hasher;
    private readonly bool _LeaveOpen;
    private bool _Verified;
    private long _BytesRead;

    /// <summary>
    /// Gets the expected Content-MD5 base64 string.
    /// </summary>
    public string ExpectedContentMd5 => _ExpectedContentMd5;

    /// <summary>
    /// Gets the total bytes read through this verifying stream.
    /// </summary>
    public long BytesRead => _BytesRead;

    /// <summary>
    /// Initializes a new instance of Md5PayloadVerifyingStream.
    /// </summary>
    public Md5PayloadVerifyingStream(Stream innerStream, string expectedContentMd5, bool leaveOpen = false)
    {
        _InnerStream = innerStream ?? throw new ArgumentNullException(nameof(innerStream));
        _ExpectedContentMd5 = expectedContentMd5 ?? throw new ArgumentNullException(nameof(expectedContentMd5));
        _LeaveOpen = leaveOpen;

        try
        {
            _ExpectedBytes = Convert.FromBase64String(_ExpectedContentMd5);
            if (_ExpectedBytes.Length != 16)
            {
                throw new S3Exception(new Error(ErrorCode.BadDigest));
            }
        }
        catch (FormatException)
        {
            throw new S3Exception(new Error(ErrorCode.BadDigest));
        }

        _Hasher = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    }

    /// <summary>
    /// Gets a value indicating whether the current stream supports reading.
    /// </summary>
    public override bool CanRead => _InnerStream.CanRead;

    /// <summary>
    /// Gets a value indicating whether the current stream supports seeking.
    /// </summary>
    public override bool CanSeek => false;

    /// <summary>
    /// Gets a value indicating whether the current stream supports writing.
    /// </summary>
    public override bool CanWrite => false;

    /// <summary>
    /// Gets the length in bytes of the stream if the inner stream supports seeking.
    /// </summary>
    public override long Length => _InnerStream.CanSeek ? _InnerStream.Length : throw new NotSupportedException();

    /// <summary>
    /// Gets or sets the position within the current stream.
    /// </summary>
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
        if (read > 0)
        {
            _Hasher.AppendData(buffer, offset, read);
            _BytesRead += read;
        }
        else if (!_Verified)
        {
            Verify();
        }
        return read;
    }

    /// <inheritdoc />
    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        if (count <= 0) return 0;
        int read = await _InnerStream.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
        if (read > 0)
        {
            _Hasher.AppendData(buffer, offset, read);
            _BytesRead += read;
        }
        else if (!_Verified)
        {
            Verify();
        }
        return read;
    }

#if NETCOREAPP || NETSTANDARD2_1_OR_GREATER
    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        if (buffer.Length <= 0) return 0;
        int read = _InnerStream.Read(buffer);
        if (read > 0)
        {
            _Hasher.AppendData(buffer.Slice(0, read));
            _BytesRead += read;
        }
        else if (!_Verified)
        {
            Verify();
        }
        return read;
    }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length <= 0) return 0;
        int read = await _InnerStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (read > 0)
        {
            _Hasher.AppendData(buffer.Span.Slice(0, read));
            _BytesRead += read;
        }
        else if (!_Verified)
        {
            Verify();
        }
        return read;
    }
#endif

    /// <summary>
    /// Finalizes hash computation and verifies it matches the expected MD5 in constant time.
    /// Throws <see cref="S3Exception"/> with ErrorCode.BadDigest if validation fails.
    /// </summary>
    public void Verify()
    {
        if (_Verified) return;
        _Verified = true;
        byte[] hashBytes = _Hasher.GetHashAndReset();
        if (!ConstantTimeHelper.FixedTimeEquals(hashBytes, _ExpectedBytes))
        {
            throw new S3Exception(new Error(ErrorCode.BadDigest));
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _Hasher.Dispose();
            if (!_LeaveOpen)
            {
                _InnerStream.Dispose();
            }
        }
        base.Dispose(disposing);
    }
}
