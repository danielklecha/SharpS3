namespace SharpS3.Dispatch;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;

internal sealed class RequestLimiter
{
    private static readonly TimeSpan Retention = TimeSpan.FromMinutes(1);
    private readonly SharpS3Settings _Settings;
    private readonly SemaphoreSlim? _GlobalGate;
    private readonly object _Lock = new();
    private readonly Dictionary<string, ClientState> _States = new(StringComparer.Ordinal);
    private int _SweepCounter;

    public RequestLimiter(SharpS3Settings settings)
    {
        _Settings = settings;
        int? maxConcurrency = settings.OperationLimits?.MaxConcurrentRequests;
        if (maxConcurrency.HasValue && maxConcurrency.Value > 0)
            _GlobalGate = new SemaphoreSlim(maxConcurrency.Value, maxConcurrency.Value);
    }

    public async Task<Lease> AcquireAsync(S3Request request, CancellationToken cancellationToken)
    {
        var limits = _Settings.OperationLimits;
        if (limits == null)
            return new Lease(null, false);
        if (limits.MaxConcurrentRequests == 0)
            throw new S3Exception(new Error(ErrorCode.SlowDown));

        bool acquired = false;
        try
        {
            if (_GlobalGate != null)
            {
                await _GlobalGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                acquired = true;
            }
            return _Settings.EnableSignatures
                ? new Lease(_GlobalGate, acquired)
                : AcquireClient(request, _GlobalGate, acquired, cancellationToken);
        }
        catch
        {
            if (acquired)
                _GlobalGate!.Release();
            throw;
        }
    }

    public Lease AcquireAuthenticatedClient(S3Request request, CancellationToken cancellationToken)
    {
        if (_Settings.OperationLimits == null)
            return new Lease(null, false);
        return AcquireClient(request, null, false, cancellationToken);
    }

    private Lease AcquireClient(S3Request request, SemaphoreSlim? globalGate, bool globalAcquired, CancellationToken cancellationToken)
    {
        var limits = _Settings.OperationLimits!;
        bool hasConcurrentLimit = limits.MaxConcurrentRequestsPerClient.HasValue;
        bool hasRateLimit = limits.MaxRequestsPerClientPerMinute.HasValue;
        if (!hasConcurrentLimit && !hasRateLimit)
            return new Lease(globalGate, globalAcquired);

        cancellationToken.ThrowIfCancellationRequested();
        string client = _Settings.EnableSignatures && !string.IsNullOrEmpty(request.AccessKey)
            ? request.AccessKey!
            : "anonymous";
        DateTime utcNow = DateTime.UtcNow;

        lock (_Lock)
        {
            if (_States.Count >= limits.MaxTrackedClients || ++_SweepCounter % 256 == 0)
                RemoveExpiredStates(utcNow);
            if (!_States.TryGetValue(client, out ClientState? state))
            {
                if (_States.Count >= limits.MaxTrackedClients)
                    throw new S3Exception(new Error(ErrorCode.SlowDown));
                state = new ClientState();
                _States.Add(client, state);
            }

            state.LastUsedUtc = utcNow;
            bool slotAcquired = false;
            try
            {
                if (hasConcurrentLimit)
                {
                    int concurrencyLimit = limits.MaxConcurrentRequestsPerClient!.Value;
                    if (concurrencyLimit == 0 || state.ActiveRequests >= concurrencyLimit)
                        throw new S3Exception(new Error(ErrorCode.SlowDown));
                    state.ActiveRequests++;
                    slotAcquired = true;
                }

                if (hasRateLimit)
                {
                    PruneTimestamps(state, utcNow);
                    int rateLimit = limits.MaxRequestsPerClientPerMinute!.Value;
                    if (rateLimit == 0 || state.Timestamps.Count >= rateLimit)
                        throw new S3Exception(new Error(ErrorCode.SlowDown));
                    state.Timestamps.Enqueue(utcNow);
                }
                return new Lease(globalGate, globalAcquired, slotAcquired ? () => ReleaseClient(state) : null);
            }
            catch
            {
                if (slotAcquired)
                    state.ActiveRequests--;
                throw;
            }
        }
    }

    private void RemoveExpiredStates(DateTime utcNow)
    {
        List<string>? expired = null;
        foreach (var entry in _States)
        {
            PruneTimestamps(entry.Value, utcNow);
            if (entry.Value.ActiveRequests == 0 && entry.Value.Timestamps.Count == 0 &&
                utcNow - entry.Value.LastUsedUtc >= Retention)
                (expired ??= new List<string>()).Add(entry.Key);
        }
        if (expired != null)
            foreach (string client in expired)
                _States.Remove(client);
    }

    private static void PruneTimestamps(ClientState state, DateTime utcNow)
    {
        while (state.Timestamps.Count > 0 && utcNow - state.Timestamps.Peek() >= Retention)
            state.Timestamps.Dequeue();
    }

    private void ReleaseClient(ClientState state)
    {
        lock (_Lock)
            state.ActiveRequests--;
    }

    private sealed class ClientState
    {
        public Queue<DateTime> Timestamps { get; } = new();
        public int ActiveRequests { get; set; }
        public DateTime LastUsedUtc { get; set; }
    }

    internal sealed class Lease : IDisposable
    {
        private SemaphoreSlim? _GlobalGate;
        private readonly bool _GlobalAcquired;
        private Action? _ReleaseClient;

        public Lease(SemaphoreSlim? globalGate, bool globalAcquired, Action? releaseClient = null)
        {
            _GlobalGate = globalGate;
            _GlobalAcquired = globalAcquired;
            _ReleaseClient = releaseClient;
        }

        /// <summary>Gets whether disposing this lease releases a concurrency slot.</summary>
        public bool HoldsSlot => (_GlobalAcquired && _GlobalGate != null) || _ReleaseClient != null;

        public void Dispose()
        {
            Interlocked.Exchange(ref _ReleaseClient, null)?.Invoke();
            if (_GlobalAcquired)
                Interlocked.Exchange(ref _GlobalGate, null)?.Release();
        }
    }
}
