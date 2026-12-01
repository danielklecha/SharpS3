namespace SharpS3.Dispatch;

using System;
using System.Collections.Generic;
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

    public Task<IDisposable> AcquireAsync(string bucket, string key, CancellationToken cancellationToken) =>
        AcquireManyAsync([(bucket, key)], cancellationToken);

    public async Task<IDisposable> AcquireManyAsync(
        IReadOnlyCollection<(string Bucket, string Key)> resources,
        CancellationToken cancellationToken)
    {
        SemaphoreSlim[] stripes = resources
            .Where(resource => !string.IsNullOrEmpty(resource.Bucket) && !string.IsNullOrEmpty(resource.Key))
            .Select(resource => (uint)StringComparer.Ordinal.GetHashCode(resource.Bucket + "\n" + resource.Key))
            .Select(hash => _Stripes[hash % (uint)_Stripes.Length])
            .Distinct()
            .OrderBy(GetStripeIndex)
            .ToArray();
        var acquired = new List<SemaphoreSlim>(stripes.Length);
        try
        {
            foreach (SemaphoreSlim stripe in stripes)
            {
                await stripe.WaitAsync(cancellationToken).ConfigureAwait(false);
                acquired.Add(stripe);
            }
            return new Releaser(acquired);
        }
        catch
        {
            for (int i = acquired.Count - 1; i >= 0; i--)
                acquired[i].Release();
            throw;
        }
    }

    private int GetStripeIndex(SemaphoreSlim stripe) => Array.IndexOf(_Stripes, stripe);

    private sealed class Releaser : IDisposable
    {
        private SemaphoreSlim[]? _Stripes;

        public Releaser(IReadOnlyCollection<SemaphoreSlim> stripes) => _Stripes = stripes.ToArray();

        public void Dispose()
        {
            SemaphoreSlim[]? stripes = Interlocked.Exchange(ref _Stripes, null);
            if (stripes == null) return;
            for (int i = stripes.Length - 1; i >= 0; i--)
                stripes[i].Release();
        }
    }
}
