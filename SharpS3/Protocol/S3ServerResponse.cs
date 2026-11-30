namespace SharpS3.Protocol;

using System;
using System.IO;
using System.Collections.Generic;

/// <summary>
/// Transport-level S3 response structure returned to the hosting web server.
/// Contains HTTP status, response headers, and output stream to write directly to the client.
/// </summary>
/// <remarks>
/// <para><strong>Disposal guarantee:</strong> the hosting framework (e.g. ASP.NET Core Minimal API endpoint)
/// owns the returned <see cref="S3ServerResponse"/> and <strong>must</strong> call <see cref="Dispose()"/>
/// (typically via <c>using</c>) once <see cref="BodyStream"/> has been fully written to the HTTP client,
/// and on every exception/failure path.</para>
/// <para><see cref="Dispose()"/> closes <see cref="BodyStream"/>. For <see cref="S3RequestType.ObjectRead"/>
/// and <see cref="S3RequestType.ObjectReadRange"/> responses, <see cref="BodyStream"/> is the
/// <see cref="SharpS3.Storage.S3ObjectPayload.Stream"/> (often a <see cref="System.IO.FileStream"/> or
/// <see cref="SharpS3.Streams.SubStream"/> wrapping one). Failing to dispose the response leaves that file
/// handle open, causing file stream leaks. Internal error paths in <see cref="SharpS3.Dispatch.S3RequestDispatcher"/>
/// already dispose the response; the success path intentionally transfers stream ownership to the caller.</para>
/// </remarks>
public class S3ServerResponse : IS3Response, IDisposable
{
    /// <summary>
    /// HTTP status code.
    /// </summary>
    public int StatusCode { get; set; } = 200;

    /// <summary>
    /// HTTP response headers.
    /// </summary>
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Stream containing the response body (XML document, object payload, etc.).
    /// </summary>
    public Stream BodyStream { get; set; } = Stream.Null;

    /// <summary>
    /// Response MIME content type.
    /// </summary>
    public string? ContentType { get; set; }

    /// <summary>
    /// Disposes <see cref="BodyStream"/> if disposable and not <see cref="Stream.Null"/>.
    /// </summary>
    /// <remarks>
    /// Call this once <see cref="BodyStream"/> has been fully streamed to the HTTP client, and on every
    /// exception path. For object GET/range responses the body stream is the
    /// <see cref="SharpS3.Storage.S3ObjectPayload.Stream"/> (typically a <see cref="System.IO.FileStream"/>),
    /// so not disposing leaks file handles.
    /// </remarks>
    public void Dispose()
    {
        if (BodyStream != Stream.Null)
        {
            BodyStream.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}
