namespace SharpS3.Storage;

using System;
using System.Collections.Generic;
using System.Linq;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;

/// <summary>
/// Encodes standard object headers (Cache-Control, Content-Disposition, Content-Encoding, Content-Language,
/// Expires, x-amz-website-redirect-location, x-amz-storage-class) in an object's metadata dictionary.
/// </summary>
/// <remarks>
/// System entries use the reserved <see cref="Prefix"/>. Because ':' is not a valid character in an HTTP header
/// name, these keys can never collide with user metadata supplied through <c>x-amz-meta-*</c> headers. Storage
/// backends persist them like any other metadata entry and need no awareness of their meaning.
/// </remarks>
public static class S3SystemMetadata
{
    /// <summary>Prefix that marks a metadata key as a stored system header.</summary>
    public const string Prefix = "sys:";

    /// <summary>Stored header carrying a Content-Type override (used by CopyObject with REPLACE).</summary>
    internal const string ContentTypeHeader = "Content-Type";

    private static readonly string[] StoredHeaders =
    {
        "Cache-Control",
        "Content-Disposition",
        "Content-Encoding",
        "Content-Language",
        "Expires",
        "x-amz-website-redirect-location",
        "x-amz-storage-class"
    };

    private static readonly HashSet<string> ValidStorageClasses = new(StringComparer.Ordinal)
    {
        "STANDARD", "REDUCED_REDUNDANCY", "STANDARD_IA", "ONEZONE_IA", "INTELLIGENT_TIERING",
        "GLACIER", "DEEP_ARCHIVE", "GLACIER_IR", "OUTPOSTS", "EXPRESS_ONEZONE", "SNOW"
    };

    /// <summary>Returns the metadata key used to store the specified header.</summary>
    /// <param name="header">Header name.</param>
    /// <returns>The reserved metadata key.</returns>
    public static string ToKey(string header) => Prefix + header.ToLowerInvariant();

    /// <summary>Returns whether the metadata key stores a system header.</summary>
    /// <param name="key">Metadata key.</param>
    /// <returns>True for system entries.</returns>
    public static bool IsSystemKey(string key) => key != null && key.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// Copies stored standard headers from the request into the metadata dictionary.
    /// </summary>
    /// <param name="request">Incoming request.</param>
    /// <param name="metadata">Metadata dictionary receiving system entries.</param>
    public static void CaptureFromRequest(S3Request request, IDictionary<string, string> metadata)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        if (metadata == null) throw new ArgumentNullException(nameof(metadata));

        foreach (string header in StoredHeaders)
        {
            string? value = request.RetrieveHeaderValue(header);
            if (value == null)
                continue;

            if (header == "Content-Encoding")
            {
                // aws-chunked describes the transfer framing only and is not stored (S3 behavior).
                value = string.Join(",", value.Split(',')
                    .Select(token => token.Trim())
                    .Where(token => token.Length > 0 && !token.Equals("aws-chunked", StringComparison.OrdinalIgnoreCase)));
                if (value.Length == 0)
                    continue;
            }
            else if (header == "x-amz-storage-class")
            {
                value = value.Trim();
                if (!ValidStorageClasses.Contains(value))
                    throw new S3Exception(new Error(ErrorCode.InvalidStorageClass));
                if (value == "STANDARD")
                    continue;
            }

            metadata[ToKey(header)] = value;
        }
    }

    /// <summary>
    /// Converts stored metadata into response headers: user entries become <c>x-amz-meta-*</c> headers and
    /// system entries are restored to their original header names.
    /// </summary>
    /// <param name="metadata">Stored metadata.</param>
    /// <returns>Response header name and value pairs.</returns>
    public static IEnumerable<KeyValuePair<string, string>> ToResponseHeaders(IEnumerable<KeyValuePair<string, string>>? metadata)
    {
        if (metadata == null)
            yield break;

        foreach (var pair in metadata)
        {
            if (string.IsNullOrEmpty(pair.Key))
                continue;
            if (IsSystemKey(pair.Key))
            {
                string? header = CanonicalHeader(pair.Key.Substring(Prefix.Length));
                // Content-Type overrides are applied through the payload content type, not as an extra header.
                if (header != null && header != ContentTypeHeader)
                    yield return new KeyValuePair<string, string>(header, pair.Value);
                continue;
            }

            string name = pair.Key.StartsWith("x-amz-meta-", StringComparison.OrdinalIgnoreCase)
                ? pair.Key
                : "x-amz-meta-" + pair.Key;
            yield return new KeyValuePair<string, string>(name, pair.Value);
        }
    }

    /// <summary>
    /// Returns the stored Content-Type override, if any.
    /// </summary>
    /// <param name="metadata">Stored metadata.</param>
    /// <returns>The overriding content type, or null.</returns>
    public static string? GetContentTypeOverride(IEnumerable<KeyValuePair<string, string>>? metadata)
    {
        if (metadata == null) return null;
        string key = ToKey(ContentTypeHeader);
        foreach (var pair in metadata)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
                return pair.Value;
        }
        return null;
    }

    /// <summary>Internal key recording the part sizes of a completed multipart object; never emitted as a header.</summary>
    public const string PartSizesKey = Prefix + "part-sizes";

    /// <summary>Records part sizes for GET/HEAD ?partNumber support.</summary>
    /// <param name="metadata">Metadata dictionary.</param>
    /// <param name="sizes">Part sizes in part order.</param>
    public static void SetPartSizes(IDictionary<string, string> metadata, IEnumerable<long> sizes)
    {
        if (metadata == null) throw new ArgumentNullException(nameof(metadata));
        metadata[PartSizesKey] = string.Join(",", sizes.Select(size => size.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>Returns recorded part sizes, or null for objects that were not uploaded in parts.</summary>
    /// <param name="metadata">Stored metadata.</param>
    /// <returns>Part sizes, or null.</returns>
    public static long[]? GetPartSizes(IEnumerable<KeyValuePair<string, string>>? metadata)
    {
        if (metadata == null) return null;
        foreach (var pair in metadata)
        {
            if (!string.Equals(pair.Key, PartSizesKey, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(pair.Value))
                continue;
            var sizes = new List<long>();
            foreach (string token in pair.Value.Split(','))
            {
                if (!long.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long size))
                    return null;
                sizes.Add(size);
            }
            return sizes.Count == 0 ? null : sizes.ToArray();
        }
        return null;
    }

    /// <summary>Returns only the user metadata entries.</summary>
    /// <param name="metadata">Stored metadata.</param>
    /// <returns>Entries without system keys.</returns>
    public static Dictionary<string, string> UserEntries(IEnumerable<KeyValuePair<string, string>>? metadata)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (metadata == null) return result;
        foreach (var pair in metadata)
        {
            if (!IsSystemKey(pair.Key))
                result[pair.Key] = pair.Value;
        }
        return result;
    }

    private static string? CanonicalHeader(string lowerName)
    {
        if (lowerName.Equals(ContentTypeHeader, StringComparison.OrdinalIgnoreCase))
            return ContentTypeHeader;
        foreach (string header in StoredHeaders)
        {
            if (header.Equals(lowerName, StringComparison.OrdinalIgnoreCase))
                return header;
        }
        return null;
    }
}
