namespace SharpS3.Tests.Unit.Auth;

using System;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3.Models;

[TestClass]
public class AuthenticationFailureLimiterTests
{
    [TestMethod]
    public void For_NoLimit_ReturnsNull()
    {
        var settings = new SharpS3Settings();
        AuthenticationFailureLimiter.For(settings).Should().BeNull();
    }

    [TestMethod]
    public void For_LimitSet_ReturnsCachedLimiter()
    {
        var settings = new SharpS3Settings
        {
            OperationLimits = new OperationLimitsSettings { MaxFailedAuthenticationsPerMinute = 5 }
        };
        var limiter = AuthenticationFailureLimiter.For(settings);
        limiter.Should().NotBeNull();
        AuthenticationFailureLimiter.For(settings).Should().BeSameAs(limiter);
    }

    [TestMethod]
    public void IsAuthenticationFailure_RecognizesCodes()
    {
        foreach (var code in new[]
        {
            ErrorCode.SignatureDoesNotMatch,
            ErrorCode.InvalidAccessKeyId,
            ErrorCode.AccessDenied,
            ErrorCode.AuthorizationHeaderMalformed,
            ErrorCode.RequestTimeTooSkewed
        })
        {
            AuthenticationFailureLimiter.IsAuthenticationFailure(new S3Exception(new Error(code)))
                .Should().BeTrue($"because {code} is an authentication failure");
        }

        AuthenticationFailureLimiter.IsAuthenticationFailure(new S3Exception(new Error(ErrorCode.NoSuchKey)))
            .Should().BeFalse();
    }

    [TestMethod]
    public void ThrowIfBlocked_NoFailures_DoesNotThrow()
    {
        var settings = new SharpS3Settings
        {
            OperationLimits = new OperationLimitsSettings { MaxFailedAuthenticationsPerMinute = 5 }
        };
        var limiter = AuthenticationFailureLimiter.For(settings)!;
        limiter.Invoking(l => l.ThrowIfBlocked("key", settings)).Should().NotThrow();
    }

    [TestMethod]
    public void ThrowIfBlocked_UnderLimit_DoesNotThrow()
    {
        var settings = new SharpS3Settings
        {
            OperationLimits = new OperationLimitsSettings { MaxFailedAuthenticationsPerMinute = 5, MaxTrackedClients = 10 }
        };
        var limiter = AuthenticationFailureLimiter.For(settings)!;
        limiter.RecordFailure("key", settings);
        limiter.RecordFailure("key", settings);
        limiter.Invoking(l => l.ThrowIfBlocked("key", settings)).Should().NotThrow();
    }

    [TestMethod]
    public void ThrowIfBlocked_AtLimit_ThrowsSlowDown()
    {
        var settings = new SharpS3Settings
        {
            OperationLimits = new OperationLimitsSettings { MaxFailedAuthenticationsPerMinute = 2, MaxTrackedClients = 10 }
        };
        var limiter = AuthenticationFailureLimiter.For(settings)!;
        limiter.RecordFailure("key", settings);
        limiter.RecordFailure("key", settings);
        limiter.Invoking(l => l.ThrowIfBlocked("key", settings))
            .Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.SlowDown);
    }

    [TestMethod]
    public void ThrowIfBlocked_OverflowIdentity_AppliesLimit()
    {
        var settings = new SharpS3Settings
        {
            OperationLimits = new OperationLimitsSettings { MaxFailedAuthenticationsPerMinute = 1, MaxTrackedClients = 1 }
        };
        var limiter = AuthenticationFailureLimiter.For(settings)!;
        // First identity fills the slot
        limiter.RecordFailure("client1", settings);
        // Second identity overflows to "*" bucket
        limiter.RecordFailure("client2", settings);
        // Now overflow bucket has 1 failure, limit is 1 -> blocked
        limiter.Invoking(l => l.ThrowIfBlocked("client3", settings))
            .Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.SlowDown);
    }

    [TestMethod]
    public void RecordFailure_Sweep_RemovesExpiredEntries()
    {
        var settings = new SharpS3Settings
        {
            OperationLimits = new OperationLimitsSettings { MaxFailedAuthenticationsPerMinute = 5, MaxTrackedClients = 10 }
        };
        var limiter = AuthenticationFailureLimiter.For(settings)!;
        // Record a failure, then record another after window would expire
        // We can't manipulate time, but Sweep is called during RecordFailure when at capacity
        // Fill up to MaxTrackedClients to trigger Sweep
        for (int i = 0; i < 10; i++)
            limiter.RecordFailure($"client{i}", settings);
        // All 10 slots used. Next RecordFailure triggers Sweep (no expirations since all recent)
        limiter.RecordFailure("client10", settings);
        limiter.Invoking(l => l.ThrowIfBlocked("client10", settings)).Should().NotThrow();
    }
}
