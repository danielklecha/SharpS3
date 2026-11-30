namespace SharpS3.Dispatch;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Read-only pass-through stream that releases request-limiter leases when the response body is disposed,
/// so concurrency limits cover the whole response transfer rather than only request processing.
/// </summary>
internal sealed class LeaseReleasingStream : Stream
{
    private readonly Stream _Inner;
    private List<IDisposable>? _Leases;

    public LeaseReleasingStream(Stream inner, List<IDisposable> leases)
    {
        _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _Leases = leases ?? throw new ArgumentNullException(nameof(leases));
    }

    public override bool CanRead => _Inner.CanRead;
    public override bool CanSeek => _Inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _Inner.Length;

    public override long Position
    {
        get => _Inner.Position;
        set => _Inner.Position = value;
    }

    public override void Flush() => _Inner.Flush();

    public override int Read(byte[] buffer, int offset, int count) => _Inner.Read(buffer, offset, count);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        _Inner.ReadAsync(buffer, offset, count, cancellationToken);

#if NET6_0_OR_GREATER
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        _Inner.ReadAsync(buffer, cancellationToken);
#endif

    public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) =>
        _Inner.CopyToAsync(destination, bufferSize, cancellationToken);

    public override long Seek(long offset, SeekOrigin origin) => _Inner.Seek(offset, origin);

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _Inner.Dispose();
            List<IDisposable>? leases = Interlocked.Exchange(ref _Leases, null);
            if (leases != null)
            {
                for (int i = leases.Count - 1; i >= 0; i--)
                    leases[i].Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
