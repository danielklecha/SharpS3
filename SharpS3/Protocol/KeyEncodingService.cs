namespace SharpS3.Protocol;

using System;
using System.Globalization;
using System.Linq;
using System.Text;

/// <summary>
/// Centralized key/path encoding for S3 wire protocol.
/// Replaces scattered Uri.UnescapeDataString / Uri.EscapeDataString calls.
/// </summary>
public interface IKeyEncodingService
{
    /// <summary>
    /// Decode a path received from the transport layer (ASP.NET Core, Kestrel, HttpListener, etc.)
    /// into the internal object key representation.
    /// Transport layers already fully decode the path EXCEPT for %2F (which would change segment boundaries).
    /// </summary>
    string DecodeKeyFromTransport(string transportPath);

    /// <summary>
    /// Encode an internal object key for use in a wire URL path (client-side).
    /// Per-segment encoding; literal '/' in key becomes %2F.
    /// </summary>
    string EncodeKeyForWire(string internalKey);

    /// <summary>
    /// Decode a CopySource header value (already transport-decoded) into internal key.
    /// </summary>
    string DecodeCopySourceKey(string transportDecodedKey);

    /// <summary>
    /// Canonicalize a key for SigV4 signing — split on '/', unescape each segment,
    /// then re-encode with encodeSlash=true (matching AWS canonical URI rules).
    /// </summary>
    string CanonicalizeKeyForSigning(string internalKey);
}

/// <summary>
/// Default implementation of <see cref="IKeyEncodingService"/> matching AWS S3 encoding rules.
/// </summary>
public sealed class KeyEncodingService : IKeyEncodingService
{
    /// <inheritdoc />
    public string DecodeKeyFromTransport(string transportPath)
    {
        if (string.IsNullOrEmpty(transportPath))
            return string.Empty;

        // ASP.NET Core / Kestrel / HttpListener already fully decode the path
        // except %2F (which would collapse segments). The path we receive is
        // already single-decoded. Do NOT call UnescapeDataString again.
        // Just extract the key portion and return segments as-is.
        var segments = transportPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        // First segment is bucket, rest is key
        return segments.Length <= 1 ? string.Empty : string.Join("/", segments.Skip(1));
    }

    /// <inheritdoc />
    public string EncodeKeyForWire(string internalKey)
    {
        if (string.IsNullOrEmpty(internalKey))
            return string.Empty;

        return string.Join("/", internalKey.Split(new[] { '/' })
            .Select(s => Uri.EscapeDataString(s)));
    }

    /// <inheritdoc />
    public string DecodeCopySourceKey(string transportDecodedKey)
    {
        // CopySource header value (e.g. "bucket/key%2Fwith%2Fslashes") comes
        // already transport-decoded. Treat same as transport path.
        return transportDecodedKey;
    }

    /// <inheritdoc />
    public string CanonicalizeKeyForSigning(string internalKey)
    {
        if (string.IsNullOrEmpty(internalKey))
            return "/";

        // AWS SigV4 canonical URI: split on '/', unescape each segment,
        // then re-encode with encodeSlash=true.
        var segments = internalKey.Split(new[] { '/' });
        var encoded = new string[segments.Length];
        for (int i = 0; i < segments.Length; i++)
        {
            var unescaped = Uri.UnescapeDataString(segments[i]);
            encoded[i] = UriEncode(unescaped, encodeSlash: true);
        }
        return "/" + string.Join("/", encoded);
    }

    /// <summary>
    /// URI-encodes the specified string in accordance with RFC 3986 and AWS SigV4 rules.
    /// </summary>
    private static string UriEncode(string input, bool encodeSlash)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var sb = new StringBuilder(input.Length * 2);
        foreach (byte b in Encoding.UTF8.GetBytes(input))
        {
            char c = (char)b;
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')
                || c == '-' || c == '_' || c == '.' || c == '~')
            {
                sb.Append(c);
            }
            else if (c == '/' && !encodeSlash)
            {
                sb.Append('/');
            }
            else
            {
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return sb.ToString();
    }
}