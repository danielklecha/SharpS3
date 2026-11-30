namespace SharpS3.Tests.Unit;

using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Dispatch;
using SharpS3.Storage.MemoryStorage;

[TestClass]
public class SseSettingsTests
{
    [TestMethod]
    public void Settings_ExposeDocumentedDefaults_AndRetainAssignedValues()
    {
        var settings = new SseSettings();

        settings.EnableSseS3ByDefault.Should().BeFalse();
        settings.EnableSseKmsByDefault.Should().BeFalse();
        settings.DefaultKmsKeyId.Should().BeNull();
        settings.AllowedKmsKeyIds.Should().BeEmpty();
        settings.RequireEncryptionOnPut.Should().BeFalse();
        settings.KmsKeyProvider.Should().BeNull();

        var keys = new System.Collections.Generic.List<string> { "key-1" };
        var provider = new NoOpKmsKeyProvider();
        settings.EnableSseS3ByDefault = true;
        settings.EnableSseKmsByDefault = true;
        settings.DefaultKmsKeyId = "alias/default";
        settings.AllowedKmsKeyIds = keys;
        settings.RequireEncryptionOnPut = true;
        settings.KmsKeyProvider = provider;

        settings.EnableSseS3ByDefault.Should().BeTrue();
        settings.EnableSseKmsByDefault.Should().BeTrue();
        settings.DefaultKmsKeyId.Should().Be("alias/default");
        settings.AllowedKmsKeyIds.Should().BeSameAs(keys);
        settings.RequireEncryptionOnPut.Should().BeTrue();
        settings.KmsKeyProvider.Should().BeSameAs(provider);
    }

    [TestMethod]
    public void DefaultSettings_AreAcceptedByServerAndDispatcher()
    {
        var settings = new SharpS3Settings();

        Action createServer = () => new SharpS3Server(settings);
        Action createDispatcher = () => new S3RequestDispatcher(new InMemoryStorageBackend(), settings);

        createServer.Should().NotThrow();
        createDispatcher.Should().NotThrow();
    }

    [TestMethod]
    public void NullEncryptionSettings_AreRejected()
    {
        var missingSettings = new SharpS3Settings { Sse = null! };
        Action constructServer = () => new SharpS3Server(missingSettings);
        constructServer.Should().Throw<ArgumentNullException>()
            .Which.ParamName.Should().Be("Sse");

        var missingKeys = new SharpS3Settings { Sse = new SseSettings { AllowedKmsKeyIds = null! } };
        Action constructDispatcher = () => new S3RequestDispatcher(new InMemoryStorageBackend(), missingKeys);
        constructDispatcher.Should().Throw<ArgumentNullException>()
            .Which.ParamName.Should().Be("AllowedKmsKeyIds");
    }

    [TestMethod]
    public void NonDefaultSettings_AreRejectedByServerAndDispatcher()
    {
        Action<SseSettings>[] configureSse =
        {
            sse => sse.EnableSseS3ByDefault = true,
            sse => sse.EnableSseKmsByDefault = true,
            sse => sse.DefaultKmsKeyId = "alias/default",
            sse => sse.AllowedKmsKeyIds.Add("key-1"),
            sse => sse.RequireEncryptionOnPut = true,
            sse => sse.KmsKeyProvider = new NoOpKmsKeyProvider()
        };

        foreach (Action<SseSettings> configure in configureSse)
        {
            var settings = new SharpS3Settings();
            configure(settings.Sse);

            Action createServer = () => new SharpS3Server(settings);
            Action createDispatcher = () => new S3RequestDispatcher(new InMemoryStorageBackend(), settings);

            createServer.Should().Throw<NotSupportedException>()
                .WithMessage("*Server-side encryption settings are not supported*");
            createDispatcher.Should().Throw<NotSupportedException>()
                .WithMessage("*Server-side encryption settings are not supported*");
        }
    }

    [TestMethod]
    public async Task Requests_RejectSseSettingsEnabledAfterConstruction()
    {
        var serverSettings = new SharpS3Settings { EnableSignatures = false };
        var server = new SharpS3Server(serverSettings);
        serverSettings.Sse.RequireEncryptionOnPut = true;

        Func<Task> receiveRequest = async () => await server.ReceiveRequestAsync("GET", "/");
        await receiveRequest.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*Server-side encryption settings are not supported*");

        var dispatcherSettings = new SharpS3Settings();
        var dispatcher = new S3RequestDispatcher(new InMemoryStorageBackend(), dispatcherSettings);
        var request = await new SharpS3Server(new SharpS3Settings { EnableSignatures = false })
            .ReceiveRequestAsync("GET", "/");
        dispatcherSettings.Sse.RequireEncryptionOnPut = true;

        Func<Task> dispatchRequest = async () => await dispatcher.DispatchAsync(request);
        await dispatchRequest.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*Server-side encryption settings are not supported*");
    }

    [TestMethod]
    public async Task NoOpKmsKeyProvider_ReturnsPlaceholderKeys_AndAcceptsKeyIds()
    {
        var provider = new NoOpKmsKeyProvider();

        var generated = await provider.GenerateDataKeyAsync("test-key", keySizeBytes: 4);
        generated.PlaintextKey.Should().Equal(new byte[4]);
        generated.EncryptedKey.Should().Equal(new byte[4]);

        byte[] encryptedKey = { 1, 2, 3 };
        (await provider.DecryptDataKeyAsync("test-key", encryptedKey)).Should().BeSameAs(encryptedKey);
        (await provider.ValidateKeyIdAsync("test-key")).Should().BeTrue();
    }
}
