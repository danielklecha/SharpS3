namespace SharpS3.Streams;

using System;
using System.IO;
using System.Security.Cryptography;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3.Models;

/// <summary>
/// A read-only stream wrapper that incrementally computes SHA-256 while payload is read
/// and verifies that the computed hash matches the expected 'x-amz-content-sha256' value.
/// </summary>
public class Sha256PayloadVerifyingStream : PayloadVerifyingStream
{
    private readonly string _ExpectedSha256;

    /// <summary>
    /// Gets the expected SHA-256 hex string.
    /// </summary>
    public string ExpectedSha256 => _ExpectedSha256;

    /// <summary>
    /// Initializes a new instance of Sha256PayloadVerifyingStream.
    /// </summary>
    public Sha256PayloadVerifyingStream(Stream innerStream, string expectedSha256, bool leaveOpen = false)
        : base(innerStream, HashAlgorithmName.SHA256, leaveOpen)
    {
        _ExpectedSha256 = expectedSha256 ?? throw new ArgumentNullException(nameof(expectedSha256));
    }

    /// <inheritdoc />
    protected override void VerifyHash(byte[] hashBytes)
    {
        string computedHex = BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();
        if (!ConstantTimeHelper.FixedTimeEqualsHex(computedHex, _ExpectedSha256))
        {
            throw new S3Exception(new Error(ErrorCode.XAmzContentSHA256Mismatch));
        }
    }
}
