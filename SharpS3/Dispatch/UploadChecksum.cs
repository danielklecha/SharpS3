namespace SharpS3.Dispatch;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Auth;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Streams;

internal sealed class UploadChecksum : Stream
{
    private const string Prefix = "x-amz-checksum-";
    private readonly Stream _Inner;
    private readonly AwsChunkedDecodingStream? _Chunked;
    private readonly string? _HeaderValue;
    private readonly bool _Trailer;
    private readonly ChecksumCalculator _Calculator;

    private UploadChecksum(Stream inner, AwsChunkedDecodingStream? chunked, string algorithm, string? value, bool trailer)
    {
        _Inner = inner;
        _Chunked = chunked;
        _HeaderValue = value;
        _Trailer = trailer;
        HeaderName = Prefix + algorithm.ToLowerInvariant();
        _Calculator = new ChecksumCalculator(algorithm);
        if (value != null)
        {
            try { ParseExpected(value, _Calculator.DigestSize); }
            catch
            {
                _Calculator.Dispose();
                throw;
            }
        }
    }

    internal string HeaderName { get; }
    internal string? Value { get; private set; }

    internal static UploadChecksum? Create(S3Request request, Stream inner)
    {
        string? algorithm = SingleHeader(request, "x-amz-sdk-checksum-algorithm");
        string? headerName = null;
        string? headerValue = null;
        foreach (var header in request.Headers)
        {
            if (!header.Key.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            if (headerName != null)
                throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Only one checksum may be supplied."));
            headerName = header.Key;
            headerValue = SingleHeader(request, header.Key);
        }

        string? trailerName = null;
        string? declaredTrailers = SingleHeader(request, "x-amz-trailer");
        if (declaredTrailers != null)
        {
            foreach (string item in declaredTrailers.Split(','))
            {
                string name = item.Trim();
                if (!name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (trailerName != null)
                    throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Only one checksum trailer may be supplied."));
                trailerName = name;
            }
        }
        if (headerName != null && trailerName != null)
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "A checksum cannot be supplied in both a header and a trailer."));

        string? nameToVerify = headerName ?? trailerName;
        if (nameToVerify == null)
        {
            if (algorithm != null)
                throw new S3Exception(new Error(ErrorCode.InvalidRequest, "The declared checksum value is missing."));
            return null;
        }
        string selected = nameToVerify.Substring(Prefix.Length).ToUpperInvariant();
        if (algorithm != null && !string.Equals(algorithm, selected, StringComparison.OrdinalIgnoreCase))
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "The checksum algorithm does not match the checksum value."));
        var chunked = request.BodyStream as AwsChunkedDecodingStream;
        if (trailerName != null && chunked == null)
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Checksum trailers require an AWS-chunked body."));
        return new UploadChecksum(inner, chunked, selected, headerValue, trailerName != null);
    }

    internal void Verify()
    {
        if (Value != null)
            return;
        string? expected = _HeaderValue;
        if (_Trailer && (_Chunked == null || !_Chunked.Trailers.TryGetValue(HeaderName, out expected)))
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "The declared checksum trailer is missing."));
        byte[] expectedBytes = ParseExpected(expected!, _Calculator.DigestSize);
        byte[] actual = _Calculator.GetBytes();
        if (!ConstantTimeHelper.FixedTimeEquals(actual, expectedBytes))
            throw new S3Exception(new Error(ErrorCode.BadDigest, "The supplied checksum does not match the payload."));
        Value = Convert.ToBase64String(actual);
    }

    internal static void ValidateTrailers(S3Request request, UploadChecksum? checksum)
    {
        if (request.BodyStream is not AwsChunkedDecodingStream chunked)
            return;
        if (checksum != null && !chunked.HasFinalChunk)
            throw new S3Exception(new Error(ErrorCode.IncompleteBody, "The AWS-chunked payload is missing its final chunk."));
        foreach (var trailer in chunked.Trailers)
        {
            if (trailer.Key.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) &&
                (checksum == null || !checksum._Trailer || !trailer.Key.Equals(checksum.HeaderName, StringComparison.OrdinalIgnoreCase)))
                throw new S3Exception(new Error(ErrorCode.InvalidRequest, "An undeclared checksum trailer was supplied."));
        }
    }

    private static string? SingleHeader(S3Request request, string name)
    {
        if (!request.Headers.TryGetValue(name, out var values))
            return null;
        if (values.Length != 1 || string.IsNullOrWhiteSpace(values[0]))
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Checksum headers must have one non-empty value."));
        return values[0].Trim();
    }

    private static byte[] ParseExpected(string value, int size)
    {
        try
        {
            byte[] bytes = Convert.FromBase64String(value);
            if (bytes.Length == size)
                return bytes;
        }
        catch (FormatException) { }
        throw new S3Exception(new Error(ErrorCode.BadDigest, "The supplied checksum is malformed."));
    }

    private void Append(byte[] buffer, int offset, int count)
        => _Calculator.Append(buffer, offset, count);

    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = _Inner.Read(buffer, offset, count);
        Append(buffer, offset, read);
        return read;
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        int read = await _Inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
        Append(buffer, offset, read);
        return read;
    }

    public override bool CanRead => _Inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => _Inner.Flush();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) _Calculator.Dispose();
        base.Dispose(disposing);
    }
}
