namespace SharpS3.Dispatch;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Serialization;
using SharpS3.Storage;
using SharpS3.Streams;

public partial class S3RequestDispatcher
{
    private async Task<PreparedPayload> PreparePayloadAsync(
        S3Request req,
        long declaredContentLength,
        bool hasExpectedContentLength,
        long operationMaxSize,
        CancellationToken cancellationToken,
        bool forceStaging = false)
    {
        long maxSize = operationMaxSize;
        if (_Settings.OperationLimits?.MaxRequestBodySize is long requestBodyLimit)
            maxSize = Math.Min(maxSize, requestBodyLimit);

        if (declaredContentLength > maxSize)
            throw new S3Exception(new Error(ErrorCode.EntityTooLarge));

        Stream stream = req.BodyStream ?? Stream.Null;
        if (stream != Stream.Null)
            stream = new BoundedReadStream(stream, maxSize, leaveOpen: true);

        if (hasExpectedContentLength)
            stream = new ExpectedLengthReadStream(stream, declaredContentLength, leaveOpen: true);

        var verification = new PayloadVerification(req, stream, _Settings);
        try
        {
            stream = await verification.StageVerifiedPayloadAsync(
                cancellationToken,
                hasExpectedContentLength ? declaredContentLength : null,
                forceStaging).ConfigureAwait(false);

            bool staged = verification.RequiresVerification || forceStaging;
            if (staged)
                declaredContentLength = stream.Length;

            return new PreparedPayload(stream, declaredContentLength, verification, staged);
        }
        catch
        {
            verification.Dispose();
            throw;
        }
    }

    private sealed class PreparedPayload : IDisposable
    {
        private readonly PayloadVerification _verification;

        internal PreparedPayload(Stream stream, long contentLength, PayloadVerification verification, bool isStaged)
        {
            IsStaged = isStaged;
            Stream = stream;
            ContentLength = contentLength;
            _verification = verification;
            RequiresVerification = verification.RequiresVerification;
        }

        internal Stream Stream { get; }
        internal long ContentLength { get; }
        internal bool RequiresVerification { get; }

        /// <summary>Gets whether the body was fully read from the client into a staged, seekable stream.</summary>
        internal bool IsStaged { get; }
        internal string? ChecksumHeader => _verification.ChecksumHeader;
        internal string? ChecksumValue => _verification.ChecksumValue;

        public void Dispose()
        {
            _verification.Dispose();
        }
    }

    private async Task<string> ReadBodyStringAsync(Stream? stream, CancellationToken cancellationToken)
    {
        long maxBytes = _Settings.OperationLimits?.MaxXmlPayloadSize ?? (10 * 1024 * 1024);
        if (_Settings.OperationLimits?.MaxRequestBodySize is long requestLimit)
            maxBytes = Math.Min(maxBytes, requestLimit);
        return await ReadBodyStringAsync(stream, maxBytes, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> ReadVerifiedBodyStringAsync(S3Request request, CancellationToken cancellationToken)
    {
        long contentLength = request.DecodedContentLength ?? 0;
        bool hasExpectedContentLength = request.DecodedContentLength.HasValue;
        if (contentLength <= 0 && !request.Chunked &&
            request.Headers.TryGetValue("content-length", out var values) &&
            values.Length > 0 &&
            long.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedLength))
        {
            contentLength = parsedLength;
            hasExpectedContentLength = true;
        }

        using var prepared = await PreparePayloadAsync(
            request,
            contentLength,
            hasExpectedContentLength,
            _Settings.OperationLimits?.MaxXmlPayloadSize ?? (10 * 1024 * 1024),
            cancellationToken).ConfigureAwait(false);

        return await ReadBodyStringAsync(prepared.Stream, cancellationToken).ConfigureAwait(false);
    }

    private void ValidateDeclaredRequestBodySize(S3Request request)
    {
        long? configuredLimit = _Settings.OperationLimits?.MaxRequestBodySize;
        long? declared = request.DecodedContentLength;
        if (!declared.HasValue &&
            request.Headers.TryGetValue("content-length", out var values) &&
            values.Length > 0 &&
            long.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            declared = parsed;
        }

        if (declared < 0)
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Content length cannot be negative."));
        if (configuredLimit.HasValue && declared > configuredLimit.Value)
            throw new S3Exception(new Error(ErrorCode.EntityTooLarge));
    }

    private static async Task<string> ReadBodyStringAsync(Stream? stream, long maxBytes, CancellationToken cancellationToken)
    {
        if (stream == null || stream == Stream.Null)
            return string.Empty;

        if (stream.CanSeek && (stream.Length - stream.Position) > maxBytes)
        {
            throw new S3Exception(new Error(ErrorCode.EntityTooLarge));
        }

        using var ms = new MemoryStream();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            long totalBytesRead = 0;

            while (true)
            {
                int toRead = (int)Math.Min((long)buffer.Length, maxBytes - totalBytesRead + 1);
                int read = await stream.ReadAsync(buffer, 0, toRead, cancellationToken).ConfigureAwait(false);
                if (read <= 0) break;

                totalBytesRead += read;
                if (totalBytesRead > maxBytes)
                {
                    throw new S3Exception(new Error(ErrorCode.EntityTooLarge));
                }

                ms.Write(buffer, 0, read);
            }

            return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static T DeserializeXmlPayload<T>(string xml) where T : class
    {
        try
        {
            return SerializationHelper.DeserializeXml<T>(xml);
        }
        catch (XmlException)
        {
            throw new S3Exception(new Error(ErrorCode.MalformedXML));
        }
    }

    /// <summary>
    /// Validates an incoming Content-MD5 header against the object's computed ETag.
    /// </summary>
    internal static void ValidateContentMd5(string? contentMd5, string etag)
    {
        if (string.IsNullOrEmpty(contentMd5)) return;
        string hex = (etag ?? string.Empty).Trim('"');
        if (hex.Length == 0 || hex.Length % 2 != 0) return;

        byte[] expectedBytes;
        try
        {
            expectedBytes = Convert.FromBase64String(contentMd5);
            if (expectedBytes.Length != 16)
            {
                throw new S3Exception(new Error(ErrorCode.BadDigest));
            }
        }
        catch (FormatException)
        {
            throw new S3Exception(new Error(ErrorCode.BadDigest));
        }

#if NET6_0_OR_GREATER
        byte[] actualBytes;
        try
        {
            actualBytes = Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return;
        }
#else
        byte[] actualBytes = new byte[hex.Length / 2];
        try
        {
            for (int i = 0; i < actualBytes.Length; i++)
            {
                actualBytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }
        }
        catch (FormatException)
        {
            return;
        }
#endif
        if (!ConstantTimeHelper.FixedTimeEquals(actualBytes, expectedBytes))
        {
            throw new S3Exception(new Error(ErrorCode.BadDigest));
        }
    }
}
