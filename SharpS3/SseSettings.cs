namespace SharpS3;

using System;

/// <summary>
/// Reserved configuration for server-side encryption, which is currently unsupported.
/// </summary>
/// <remarks>
/// SharpS3 does not apply or enforce these settings. Any non-default setting causes <see cref="SharpS3Server"/> and
/// <see cref="Dispatch.S3RequestDispatcher"/> construction to fail with <see cref="NotSupportedException"/>.
/// </remarks>
public class SseSettings
{
    /// <summary>
    /// Reserved for enabling SSE-S3 by default. Setting this to true is unsupported.
    /// </summary>
    public bool EnableSseS3ByDefault { get; set; } = false;

    /// <summary>
    /// Reserved for enabling SSE-KMS by default. Setting this to true is unsupported.
    /// </summary>
    public bool EnableSseKmsByDefault { get; set; } = false;

    /// <summary>
    /// Reserved for a default SSE-KMS key ID. Setting a value is unsupported.
    /// </summary>
    public string? DefaultKmsKeyId { get; set; }

    /// <summary>
    /// Reserved for allowed SSE-KMS key IDs. Adding entries is unsupported.
    /// </summary>
    public System.Collections.Generic.List<string> AllowedKmsKeyIds { get; set; } = new();

    /// <summary>
    /// Reserved for requiring encryption on uploads. Setting this to true is unsupported.
    /// </summary>
    public bool RequireEncryptionOnPut { get; set; } = false;

    /// <summary>
    /// Reserved for a KMS key provider. Setting a provider is unsupported.
    /// </summary>
    public IKmsKeyProvider? KmsKeyProvider { get; set; }

    internal void ValidateConfiguration()
    {
        if (AllowedKmsKeyIds == null)
            throw new ArgumentNullException(nameof(AllowedKmsKeyIds));

        if (EnableSseS3ByDefault ||
            EnableSseKmsByDefault ||
            DefaultKmsKeyId != null ||
            AllowedKmsKeyIds.Count > 0 ||
            RequireEncryptionOnPut ||
            KmsKeyProvider != null)
        {
            throw new NotSupportedException(
                "Server-side encryption settings are not supported. Leave SharpS3Settings.Sse at its defaults; SharpS3 does not encrypt objects or enforce encryption settings.");
        }
    }
}

/// <summary>
/// Interface for KMS key providers to support encryption/decryption operations.
/// </summary>
public interface IKmsKeyProvider
{
    /// <summary>
    /// Generates a data key encrypted with the specified KMS key.
    /// Returns the plaintext key and the encrypted key.
    /// </summary>
    Task<(byte[] PlaintextKey, byte[] EncryptedKey)> GenerateDataKeyAsync(string keyId, int keySizeBytes = 32, CancellationToken cancellationToken = default);

    /// <summary>
    /// Decrypts an encrypted data key using the specified KMS key.
    /// </summary>
    Task<byte[]> DecryptDataKeyAsync(string keyId, byte[] encryptedKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates that the specified KMS key ID is allowed and accessible.
    /// </summary>
    Task<bool> ValidateKeyIdAsync(string keyId, CancellationToken cancellationToken = default);
}

/// <summary>
/// No-op KMS key provider for tests only; it does not encrypt or protect data.
/// </summary>
public class NoOpKmsKeyProvider : IKmsKeyProvider
{
    /// <inheritdoc />
    public Task<(byte[] PlaintextKey, byte[] EncryptedKey)> GenerateDataKeyAsync(string keyId, int keySizeBytes = 32, CancellationToken cancellationToken = default)
    {
        var plaintext = new byte[keySizeBytes];
        var encrypted = new byte[keySizeBytes];
        return Task.FromResult((plaintext, encrypted));
    }

    /// <inheritdoc />
    public Task<byte[]> DecryptDataKeyAsync(string keyId, byte[] encryptedKey, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(encryptedKey);
    }

    /// <inheritdoc />
    public Task<bool> ValidateKeyIdAsync(string keyId, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(true);
    }
}