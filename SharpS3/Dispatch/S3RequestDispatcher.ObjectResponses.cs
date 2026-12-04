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
    private static readonly (string Query, string Header)[] ResponseOverrides =
    {
        ("response-content-type", "Content-Type"),
        ("response-content-language", "Content-Language"),
        ("response-expires", "Expires"),
        ("response-cache-control", "Cache-Control"),
        ("response-content-disposition", "Content-Disposition"),
        ("response-content-encoding", "Content-Encoding")
    };

    /// <summary>
    /// Copies stored object headers to a GET/HEAD response and applies response-* query overrides.
    /// </summary>
    private void ApplyObjectResponseHeaders(S3Request req, S3ServerResponse response, IEnumerable<KeyValuePair<string, string>>? storedHeaders, int? partsCount)
    {
        if (storedHeaders != null)
        {
            foreach (var header in storedHeaders)
                response.Headers[header.Key] = header.Value;
        }

        if (partsCount.HasValue)
            response.Headers["x-amz-mp-parts-count"] = partsCount.Value.ToString(CultureInfo.InvariantCulture);

        foreach (var (query, header) in ResponseOverrides)
        {
            string? value = req.RetrieveQueryValue(query);
            if (value == null)
                continue;
            if (_Settings.EnableSignatures && (req.Principal == null || req.Principal.IsAnonymous))
                throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Request specific response headers cannot be used for anonymous GET requests."));
            if (header == "Content-Type")
                response.ContentType = value;
            else
                response.Headers[header] = value;
        }
    }

    /// <summary>
    /// Resolves a GET/HEAD ?partNumber request to the byte range of that part. Objects without recorded part
    /// boundaries consist of a single part.
    /// </summary>
    private async Task<(long Start, long End, long Total, int Count)?> ResolvePartNumberAsync(S3Request req, CancellationToken cancellationToken)
    {
        if (!req.QuerystringExistsAny("partNumber", "partnumber", "PartNumber"))
            return null;
        if (req.PartNumber < 1 || req.PartNumber > 10000)
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Part number must be an integer between 1 and 10000."));
        if (req.HeaderExists("range"))
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Cannot specify both Range header and partNumber query parameter."));

        ObjectMetadata metadata = await RequireStorageService(_Backend.GetObjectMetadataService, nameof(IS3StorageBackend.GetObjectMetadataService))
            .GetObjectMetadataAsync(req.Bucket!, req.Key!, req.VersionId, cancellationToken).ConfigureAwait(false)
            ?? throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        long[] sizes = S3SystemMetadata.GetPartSizes(metadata.Metadata) ?? new[] { metadata.Size };
        if (req.PartNumber > sizes.Length)
            throw new S3Exception(new Error(ErrorCode.InvalidRange, "The requested partnumber is not satisfiable."));

        long start = 0;
        for (int i = 0; i < req.PartNumber - 1; i++)
            start += sizes[i];
        return (start, start + sizes[req.PartNumber - 1] - 1, metadata.Size, sizes.Length);
    }

    private async Task<S3ServerResponse> CreateRangeResponseAsync(
        S3Request req, long? rangeStart, long? rangeEnd, int? partsCount, RequestTelemetry? rt, CancellationToken cancellationToken)
    {
        var rangePayload = await RequireStorageService(_Backend.GetObjectService, nameof(IS3StorageBackend.GetObjectService)).GetObjectAsync(
            req.Bucket!, req.Key!, rangeStart, rangeEnd, req.VersionId, cancellationToken).ConfigureAwait(false);
        rt?.RecordObjectSize(rangePayload.ContentLength);

        try
        {
            EvaluateConditionalHeaders(req, rangePayload.ETag, rangePayload.LastModified, out bool rangeNotModified);
            if (rangeNotModified)
            {
                rangePayload.Dispose();
                var range304 = CreateEmptyResponse(304);
                if (!string.IsNullOrEmpty(rangePayload.ETag)) range304.Headers["ETag"] = rangePayload.ETag!;
                range304.Headers["Last-Modified"] = rangePayload.LastModified.ToString("r", CultureInfo.InvariantCulture);
                return range304;
            }

            var rangeResp = new S3ServerResponse
            {
                StatusCode = 206,
                ContentType = rangePayload.ContentType,
                BodyStream = rangePayload.Stream
            };
            rangeResp.Headers["Content-Length"] = rangePayload.ContentLength.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(rangePayload.ETag)) rangeResp.Headers["ETag"] = rangePayload.ETag!;
            rangeResp.Headers["Last-Modified"] = rangePayload.LastModified.ToString("r", CultureInfo.InvariantCulture);
            rangeResp.Headers["Content-Range"] = $"bytes {rangePayload.RangeStart}-{rangePayload.RangeEnd}/{rangePayload.TotalSize}";
            rangeResp.Headers["Accept-Ranges"] = "bytes";
            ApplyObjectResponseHeaders(req, rangeResp, rangePayload.Headers, partsCount);
            AddChecksumHeader(req, rangeResp, rangePayload.Checksum);
            return rangeResp;
        }
        catch
        {
            rangePayload.Dispose();
            throw;
        }
    }

    private static S3ServerResponse CreateEmptyResponse(int statusCode, params (string Key, string Value)[] headers)
    {
        var resp = new S3ServerResponse { StatusCode = statusCode };
        foreach (var h in headers)
            resp.Headers[h.Key] = h.Value;
        return resp;
    }

    private static void AddChecksumHeader(S3Request request, S3ServerResponse response, ObjectChecksum? checksum)
    {
        if (checksum != null && string.Equals(request.RetrieveHeaderValue("x-amz-checksum-mode"), "ENABLED", StringComparison.OrdinalIgnoreCase))
        {
            response.Headers["x-amz-checksum-" + checksum.Algorithm.ToLowerInvariant()] = checksum.Value;
            if (!string.IsNullOrEmpty(checksum.Type))
                response.Headers["x-amz-checksum-type"] = checksum.Type!;
        }
    }

    private static S3ServerResponse CreateXmlResponse<T>(int statusCode, T model, bool urlEncodeListing = false)
    {
        string xml = SerializationHelper.SerializeXml(model!, true, urlEncodeListing);
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        var resp = new S3ServerResponse
        {
            StatusCode = statusCode,
            ContentType = "application/xml",
            BodyStream = new MemoryStream(bytes)
        };
        resp.Headers["Content-Length"] = bytes.Length.ToString(CultureInfo.InvariantCulture);
        return resp;
    }
}
