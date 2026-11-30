namespace SharpS3.Dispatch;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Striped asynchronous locks keyed by bucket and object key. Serializes writes to the same object inside one
/// dispatcher so conditional writes evaluate their preconditions and commit atomically.
/// </summary>
internal sealed class ObjectKeyLocks
{
    private readonly SemaphoreSlim[] _Stripes = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public async Task<IDisposable> AcquireAsync(string bucket, string key, CancellationToken cancellationToken)
    {
        uint hash = (uint)StringComparer.Ordinal.GetHashCode(bucket + "\n" + key);
        SemaphoreSlim stripe = _Stripes[hash % (uint)_Stripes.Length];
        await stripe.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Releaser(stripe);
    }

    private sealed class Releaser : IDisposable
    {
        private SemaphoreSlim? _Stripe;

        public Releaser(SemaphoreSlim stripe) => _Stripe = stripe;

        public void Dispose() => Interlocked.Exchange(ref _Stripe, null)?.Release();
    }
}
