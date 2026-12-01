namespace SharpS3.Tests.Unit;

using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Models;

[TestClass]
public class SharpS3LogTests
{
    [TestMethod]
    public void Write_NullSettings_DoesNotInvokeLogger()
    {
        bool called = false;
        SharpS3Log.Write(null!, _ => true, () => { called = true; return "msg"; });
        called.Should().BeFalse();
    }

    [TestMethod]
    public void Write_NullLogger_DoesNotInvoke()
    {
        var settings = new SharpS3Settings { Logger = null!, Logging = new LoggingSettings() };
        bool called = false;
        SharpS3Log.Write(settings, _ => true, () => { called = true; return "msg"; });
        called.Should().BeFalse();
    }

    [TestMethod]
    public void Write_NullLogging_DoesNotInvoke()
    {
        var settings = new SharpS3Settings { Logger = _ => { }, Logging = null! };
        bool called = false;
        SharpS3Log.Write(settings, _ => true, () => { called = true; return "msg"; });
        called.Should().BeFalse();
    }

    [TestMethod]
    public void Write_CategoryFalse_DoesNotInvoke()
    {
        var settings = new SharpS3Settings { Logger = _ => { }, Logging = new LoggingSettings() };
        bool called = false;
        SharpS3Log.Write(settings, _ => false, () => { called = true; return "msg"; });
        called.Should().BeFalse();
    }

    [TestMethod]
    public void Write_Valid_InvokesLoggerWithPrefix()
    {
        string? captured = null;
        var settings = new SharpS3Settings
        {
            Logger = s => captured = s,
            Logging = new LoggingSettings { HttpRequests = true }
        };
        SharpS3Log.Write(settings, l => l.HttpRequests, () => "hello");
        captured.Should().Be("[SharpS3] hello");
    }

    [TestMethod]
    public void Write_LoggerThrows_SwallowsException()
    {
        var settings = new SharpS3Settings
        {
            Logger = _ => throw new InvalidOperationException("boom"),
            Logging = new LoggingSettings { HttpRequests = true }
        };
        Action act = () => SharpS3Log.Write(settings, l => l.HttpRequests, () => "hello");
        act.Should().NotThrow();
    }

    [TestMethod]
    public void Write_SettingsWithLoggerButCategoryDisabled_DoesNotInvoke()
    {
        string? captured = null;
        var settings = new SharpS3Settings
        {
            Logger = s => captured = s,
            Logging = new LoggingSettings { HttpRequests = false, S3Requests = true }
        };
        SharpS3Log.Write(settings, l => l.HttpRequests, () => "hello");
        captured.Should().BeNull();
    }

    [TestMethod]
    public void Write_SettingsWithLoggingButCategoryS3Requests_Invokes()
    {
        string? captured = null;
        var settings = new SharpS3Settings
        {
            Logger = s => captured = s,
            Logging = new LoggingSettings { S3Requests = true }
        };
        SharpS3Log.Write(settings, l => l.S3Requests, () => "s3-msg");
        captured.Should().Be("[SharpS3] s3-msg");
    }

    [TestMethod]
    public void Write_SettingsWithLoggingButCategorySignatureV4_Invokes()
    {
        string? captured = null;
        var settings = new SharpS3Settings
        {
            Logger = s => captured = s,
            Logging = new LoggingSettings { SignatureV4Validation = true }
        };
        SharpS3Log.Write(settings, l => l.SignatureV4Validation, () => "sig-msg");
        captured.Should().Be("[SharpS3] sig-msg");
    }
}
