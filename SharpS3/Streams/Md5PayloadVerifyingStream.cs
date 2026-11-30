namespace SharpS3.Streams;

using System;
using System.IO;
using System.Security.Cryptography;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3.Models;

/// <summary>
/// A read-only stream wrapper that incrementally computes MD5 while payload is read
/// and verifies that the computed hash matches the expected 'Content-MD5' base64 value.
/// </summary>
public class Md5PayloadVerifyingStream : PayloadVerifyingStream
{
    private readonly string _ExpectedContentMd5;
    private readonly byte[] _ExpectedBytes;

    /// <summary>
    /// Gets the expected Content-MD5 base64 string.
    /// </summary>
    public string ExpectedContentMd5 => _ExpectedContentMd5;

    /// <summary>
    /// Initializes a new instance of Md5PayloadVerifyingStream.
    /// </summary>
    public Md5PayloadVerifyingStream(Stream innerStream, string expectedContentMd5, bool leaveOpen = false)
        : base(innerStream, HashAlgorithmName.MD5, leaveOpen)
    {
        _ExpectedContentMd5 = expectedContentMd5 ?? throw new ArgumentNullException(nameof(expectedContentMd5));

        try
        {
            _ExpectedBytes = Convert.FromBase64String(_ExpectedContentMd5);
            if (_ExpectedBytes.Length != 16)
            {
                throw new S3Exception(new Error(ErrorCode.BadDigest));
            }
        }
        catch (FormatException)
        {
            throw new S3Exception(new Error(ErrorCode.BadDigest));
        }
    }

    /// <inheritdoc />
    protected override void VerifyHash(byte[] hashBytes)
    {
        if (!ConstantTimeHelper.FixedTimeEquals(hashBytes, _ExpectedBytes))
        {
            throw new S3Exception(new Error(ErrorCode.BadDigest));
        }
    }
}
