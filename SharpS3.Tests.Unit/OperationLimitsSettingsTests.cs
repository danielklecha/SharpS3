namespace SharpS3.Tests.Unit;

using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Models;

[TestClass]
public class OperationLimitsSettingsTests
{
    [TestMethod]
    public void MaxFailedAuthenticationsPerMinute_LessThanOne_Throws()
    {
        var settings = new OperationLimitsSettings();
        Action act = () => settings.MaxFailedAuthenticationsPerMinute = 0;
        act.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("MaxFailedAuthenticationsPerMinute");

        Action actNegative = () => settings.MaxFailedAuthenticationsPerMinute = -5;
        actNegative.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("MaxFailedAuthenticationsPerMinute");
    }

    [TestMethod]
    public void MaxFailedAuthenticationsPerMinute_ValidValue_Accepted()
    {
        var settings = new OperationLimitsSettings();
        settings.MaxFailedAuthenticationsPerMinute = null;
        settings.MaxFailedAuthenticationsPerMinute.Should().BeNull();
        settings.MaxFailedAuthenticationsPerMinute = 1;
        settings.MaxFailedAuthenticationsPerMinute.Should().Be(1);
        settings.MaxFailedAuthenticationsPerMinute = 10;
        settings.MaxFailedAuthenticationsPerMinute.Should().Be(10);
    }

    [TestMethod]
    public void MaxConcurrentRequests_Nullable_ValidValues_Accepted()
    {
        var settings = new OperationLimitsSettings();
        settings.MaxConcurrentRequests = null;
        settings.MaxConcurrentRequests.Should().BeNull();
        settings.MaxConcurrentRequests = 5;
        settings.MaxConcurrentRequests.Should().Be(5);
        Action act = () => settings.MaxConcurrentRequests = -1;
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [TestMethod]
    public void MaxConcurrentRequestsPerCity_PerClient_ValidValues_Accepted()
    {
        var settings = new OperationLimitsSettings();
        settings.MaxConcurrentRequestsPerClient = null;
        settings.MaxConcurrentRequestsPerClient.Should().BeNull();
        settings.MaxConcurrentRequestsPerClient = 3;
        settings.MaxConcurrentRequestsPerClient.Should().Be(3);
        Action act = () => settings.MaxConcurrentRequestsPerClient = -1;
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [TestMethod]
    public void MaxRequestBodySize_ValidValues_Accepted()
    {
        var settings = new OperationLimitsSettings();
        settings.MaxRequestBodySize = null;
        settings.MaxRequestBodySize.Should().BeNull();
        settings.MaxRequestBodySize = 1024;
        settings.MaxRequestBodySize.Should().Be(1024);
        Action act = () => settings.MaxRequestBodySize = 0;
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [TestMethod]
    public void MaxTrackedClients_ValidValues_Accepted()
    {
        var settings = new OperationLimitsSettings();
        settings.MaxTrackedClients.Should().Be(10000);
        settings.MaxTrackedClients = 50;
        settings.MaxTrackedClients.Should().Be(50);
        Action act = () => settings.MaxTrackedClients = 0;
        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
