namespace SharpS3.Protocol;

using System;
using System.Globalization;
using SharpS3.Models;

/// <summary>
/// Parses HTTP Range headers per RFC 9110 / RFC 7233.
/// </summary>
public static class RangeHeaderParser
{
    /// <summary>
    /// Attempts to parse a standard HTTP Range header (e.g. "bytes=0-499", "bytes=500-", "bytes=-500") into start, end, or suffix length components.
    /// </summary>
    /// <param name="header">The raw Range header string.</param>
    /// <param name="start">The inclusive start offset, if specified.</param>
    /// <param name="end">The inclusive end offset, if specified.</param>
    /// <param name="suffixLength">The suffix length, if specified.</param>
    /// <returns><c>true</c> if the header was successfully parsed; otherwise, <c>false</c>.</returns>
    public static bool TryParse(string? header, out long? start, out long? end, out long? suffixLength)
    {
        start = null;
        end = null;
        suffixLength = null;

        if (string.IsNullOrWhiteSpace(header)) return false;

        string value = header!.Trim();
        if (!value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;

        value = value.Substring(6).Trim();
        if (value.IndexOf(',') >= 0) return false;

        int dash = value.IndexOf('-');
        if (dash < 0 || dash != value.LastIndexOf('-')) return false;

        string first = value.Substring(0, dash).Trim();
        string last = value.Substring(dash + 1).Trim();

        if (first.Length == 0 && last.Length == 0) return false;

        if (first.Length == 0)
        {
            if (!long.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out long suffix)) return false;
            suffixLength = suffix;
            return true;
        }

        if (!long.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out long firstPos)) return false;

        if (last.Length == 0)
        {
            start = firstPos;
            return true;
        }

        if (!long.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out long lastPos)) return false;
        if (lastPos < firstPos) return false;

        start = firstPos;
        end = lastPos;
        return true;
    }

    /// <summary>
    /// Attempts to parse a standard HTTP Range header into a <see cref="ByteRange"/> instance.
    /// </summary>
    /// <param name="header">The raw Range header string.</param>
    /// <param name="byteRange">The parsed <see cref="ByteRange"/> if successful.</param>
    /// <returns><c>true</c> if successfully parsed; otherwise, <c>false</c>.</returns>
    public static bool TryParseByteRange(string? header, out ByteRange byteRange)
    {
        if (TryParse(header, out var start, out var end, out var suffixLength))
        {
            if (suffixLength.HasValue)
            {
                byteRange = ByteRange.FromSuffix(suffixLength.Value);
            }
            else if (end.HasValue)
            {
                byteRange = ByteRange.FromStartEnd(start!.Value, end.Value);
            }
            else
            {
                byteRange = ByteRange.FromStart(start!.Value);
            }
            return true;
        }

        byteRange = default;
        return false;
    }
}
