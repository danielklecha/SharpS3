namespace SharpS3.Storage;

using System;
using System.Security.Cryptography;
using SharpS3.Models;

/// <summary>Incrementally calculates an S3 upload checksum.</summary>
public sealed class ChecksumCalculator : IDisposable
{
    private readonly IncrementalHash? _hash;
    private readonly ulong[]? _table;
    private ulong _crc;
    private byte[]? _result;

    /// <summary>Creates a calculator for a supported S3 checksum algorithm.</summary>
    public ChecksumCalculator(string algorithm)
    {
        Algorithm = algorithm?.ToUpperInvariant() ?? throw new ArgumentNullException(nameof(algorithm));
        switch (Algorithm)
        {
            case "SHA1": DigestSize = 20; _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1); break;
            case "SHA256": DigestSize = 32; _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); break;
            case "CRC32": DigestSize = 4; _table = MakeTable(0xedb88320UL); _crc = uint.MaxValue; break;
            case "CRC32C": DigestSize = 4; _table = MakeTable(0x82f63b78UL); _crc = uint.MaxValue; break;
            case "CRC64NVME": DigestSize = 8; _table = MakeTable(0x9a6c9329ac4bc9b5UL); _crc = ulong.MaxValue; break;
            default: throw new S3Exception(new Error(ErrorCode.NotImplemented, "The checksum algorithm is not supported."));
        }
    }

    /// <summary>Gets the normalized algorithm name.</summary>
    public string Algorithm { get; }

    /// <summary>Gets the digest length in bytes.</summary>
    public int DigestSize { get; }

    /// <summary>Adds bytes to the calculation.</summary>
    public void Append(byte[] buffer, int offset, int count)
    {
        if (_result != null) throw new InvalidOperationException("The checksum has already been finalized.");
        if (buffer == null) throw new ArgumentNullException(nameof(buffer));
        if (offset < 0 || count < 0 || offset > buffer.Length - count)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (_hash != null)
            _hash.AppendData(buffer, offset, count);
        else
            for (int i = offset; i < offset + count; i++)
                _crc = (_crc >> 8) ^ _table![(byte)(_crc ^ buffer[i])];
    }

    /// <summary>Finalizes and returns a copy of the binary checksum.</summary>
    public byte[] GetBytes()
    {
        if (_result == null)
        {
            if (_hash != null)
                _result = _hash.GetHashAndReset();
            else
            {
                ulong crc = _crc ^ (DigestSize == 4 ? uint.MaxValue : ulong.MaxValue);
                _result = new byte[DigestSize];
                for (int i = DigestSize - 1; i >= 0; i--)
                {
                    _result[i] = (byte)crc;
                    crc >>= 8;
                }
            }
        }
        return (byte[])_result.Clone();
    }

    /// <summary>Finalizes and returns the Base64 checksum.</summary>
    public string GetBase64() => Convert.ToBase64String(GetBytes());

    /// <inheritdoc />
    public void Dispose() => _hash?.Dispose();

    private static ulong[] MakeTable(ulong polynomial)
    {
        var table = new ulong[256];
        for (int i = 0; i < table.Length; i++)
        {
            ulong value = (uint)i;
            for (int bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) != 0 ? polynomial : 0);
            table[i] = value;
        }
        return table;
    }
}
