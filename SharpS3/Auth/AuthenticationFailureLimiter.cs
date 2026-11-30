namespace SharpS3.Auth;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using SharpS3.Exceptions;
using SharpS3.Models;

/// <summary>
/// Limits repeated authentication failures per claimed access key to slow down credential guessing and
/// signature brute forcing. Shared by every server and dispatcher using the same settings instance.
/// </summary>
internal sealed class AuthenticationFailureLimiter
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private static readonly ConditionalWeakTable<SharpS3Settings, AuthenticationFailureLimiter> Instances = new();

    private readonly object _Lock = new();
    private readonly Dictionary<string, Queue<DateTime>> _Failures = new(StringComparer.Ordinal);

    internal static AuthenticationFailureLimiter? For(SharpS3Settings settings)
    {
        int? limit = settings.OperationLimits?.MaxFailedAuthenticationsPerMinute;
        return limit.HasValue ? Instances.GetValue(settings, _ => new AuthenticationFailureLimiter()) : null;
    }

    internal static bool IsAuthenticationFailure(S3Exception exception) =>
        exception.Error?.Code is ErrorCode.SignatureDoesNotMatch or ErrorCode.InvalidAccessKeyId or
            ErrorCode.AccessDenied or ErrorCode.AuthorizationHeaderMalformed or ErrorCode.RequestTimeTooSkewed;

    private const string OverflowIdentity = "*";

    internal void ThrowIfBlocked(string identity, SharpS3Settings settings)
    {
        int limit = settings.OperationLimits?.MaxFailedAuthenticationsPerMinute ?? int.MaxValue;
        int maxTracked = settings.OperationLimits?.MaxTrackedClients ?? 10000;
        DateTime utcNow = DateTime.UtcNow;
        lock (_Lock)
        {
            // Identities that could not be tracked individually share the overflow bucket and its limit.
            if (!_Failures.TryGetValue(identity, out Queue<DateTime>? failures) && _Failures.Count >= maxTracked)
                _Failures.TryGetValue(OverflowIdentity, out failures);
            if (failures != null)
            {
                Prune(failures, utcNow);
                if (failures.Count >= limit)
                    throw new S3Exception(new Error(ErrorCode.SlowDown, "Too many failed authentication attempts."));
            }
        }
    }

    internal void RecordFailure(string identity, SharpS3Settings settings)
    {
        int maxTracked = settings.OperationLimits?.MaxTrackedClients ?? 10000;
        DateTime utcNow = DateTime.UtcNow;
        lock (_Lock)
        {
            if (!_Failures.TryGetValue(identity, out Queue<DateTime>? failures))
            {
                if (_Failures.Count >= maxTracked)
                    Sweep(utcNow);
                if (_Failures.Count >= maxTracked)
                    identity = OverflowIdentity; // Collapse untracked identities into one shared, enforced bucket.
                if (!_Failures.TryGetValue(identity, out failures))
                {
                    failures = new Queue<DateTime>();
                    _Failures[identity] = failures;
                }
            }

            Prune(failures, utcNow);
            failures.Enqueue(utcNow);
        }
    }

    private void Sweep(DateTime utcNow)
    {
        var expired = new List<string>();
        foreach (var pair in _Failures)
        {
            Prune(pair.Value, utcNow);
            if (pair.Value.Count == 0)
                expired.Add(pair.Key);
        }
        foreach (string key in expired)
            _Failures.Remove(key);
    }

    private static void Prune(Queue<DateTime> failures, DateTime utcNow)
    {
        while (failures.Count > 0 && utcNow - failures.Peek() >= Window)
            failures.Dequeue();
    }
}
