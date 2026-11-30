namespace SharpS3.Dispatch;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Protocol;
using SharpS3.Streams;

/// <summary>
/// Owns the incremental payload verifiers applied to one request body.
/// The request stream itself is left open; only verifier resources are disposed.
/// </summary>
internal sealed class PayloadVerification : IDisposable
{
    private Stream? _StagedStream;
    private readonly S3Request _Request;
    private readonly SharpS3Settings? _Settings;
    private readonly UploadChecksum? _Checksum;

    internal PayloadVerification(S3Request request, Stream inner, SharpS3Settings? settings = null)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        _Request = request;
        _Settings = settings;
        Stream = inner ?? throw new ArgumentNullException(nameof(inner));

        try
        {
            if (!string.IsNullOrEmpty(request.ContentSha256)
                && !string.Equals(request.ContentSha256, "UNSIGNED-PAYLOAD", StringComparison.OrdinalIgnoreCase)
                && !request.ContentSha256!.StartsWith("STREAMING-", StringComparison.OrdinalIgnoreCase))
            {
                Sha256 = new Sha256PayloadVerifyingStream(Stream, request.ContentSha256, leaveOpen: true);
                Stream = Sha256;
            }

            if (!string.IsNullOrEmpty(request.ContentMd5))
            {
                Md5 = new Md5PayloadVerifyingStream(Stream, request.ContentMd5!, leaveOpen: true);
                Stream = Md5;
            }

            _Checksum = request.RequestType == S3RequestType.ObjectCompleteMultipartUpload
                ? null : UploadChecksum.Create(request, Stream);
            if (_Checksum != null)
                Stream = _Checksum;
        }
        catch
        {
            Md5?.Dispose();
            Sha256?.Dispose();
            throw;
        }
    }

    internal Stream Stream { get; private set; }

    internal Sha256PayloadVerifyingStream? Sha256 { get; }

    internal Md5PayloadVerifyingStream? Md5 { get; }

    internal bool RequiresVerification => Sha256 != null || Md5 != null || _Checksum != null || _Request.BodyStream is AwsChunkedDecodingStream;

    internal string? ChecksumHeader => _Checksum?.HeaderName;
    internal string? ChecksumValue => _Checksum?.Value;

    internal void Verify()
    {
        Sha256?.Verify();
        Md5?.Verify();
        UploadChecksum.ValidateTrailers(_Request, _Checksum);
        _Checksum?.Verify();
    }

    internal async Task<Stream> StageVerifiedPayloadAsync(CancellationToken cancellationToken, long? expectedContentLength, bool forceStaging = false)
    {
        if (!RequiresVerification && !forceStaging)
        {
            return Stream;
        }

        if (_StagedStream != null)
        {
            return _StagedStream;
        }

        Stream stagedStream = CreateStagingStream(expectedContentLength);

        try
        {
            await Stream.CopyToAsync(stagedStream, 81920, cancellationToken).ConfigureAwait(false);
            Verify();
            if (expectedContentLength.HasValue && stagedStream.Length != expectedContentLength.Value)
            {
                ErrorCode errorCode = stagedStream.Length < expectedContentLength.Value
                    ? ErrorCode.IncompleteBody
                    : ErrorCode.EntityTooLarge;
                throw new S3Exception(new Error(errorCode));
            }

            stagedStream.Position = 0;
            _StagedStream = stagedStream;
            return stagedStream;
        }
        catch
        {
            stagedStream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Small payloads with a known length are staged in memory; larger or unknown-length payloads go to a private
    /// delete-on-close file in the configured staging directory (the system temp directory by default).
    /// </summary>
    private Stream CreateStagingStream(long? expectedContentLength)
    {
        long threshold = _Settings?.PayloadMemoryStagingThreshold ?? 0;
        if (expectedContentLength.HasValue && expectedContentLength.Value >= 0 && expectedContentLength.Value <= threshold)
            return new MemoryStream((int)expectedContentLength.Value);

        string directory = string.IsNullOrEmpty(_Settings?.PayloadStagingDirectory)
            ? Path.GetTempPath()
            : _Settings!.PayloadStagingDirectory!;
        Directory.CreateDirectory(directory);
        return new FileStream(
            Path.Combine(directory, $"SharpS3-{Guid.NewGuid():N}.tmp"),
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
    }

    public void Dispose()
    {
        _Checksum?.Dispose();
        Md5?.Dispose();
        Sha256?.Dispose();
        _StagedStream?.Dispose();
    }
}
