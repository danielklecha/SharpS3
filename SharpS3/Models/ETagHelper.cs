namespace SharpS3.Models
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Security.Cryptography;

    /// <summary>
    /// Helper methods for ETag normalization, MD5 computation, and multipart composition.
    /// ETags are opaque to clients; these helpers implement the conventional S3 MD5 formats
    /// used for unencrypted single-part and multipart uploads.
    /// </summary>
    internal static class ETagHelper
    {
        /// <summary>
        /// Normalizes an ETag by trimming whitespace and ensuring it is enclosed in double quotes.
        /// If the input is null or empty, it is returned as-is.
        /// </summary>
        /// <param name="value">The raw ETag string.</param>
        /// <returns>Quoted ETag or the original value if null or empty.</returns>
        public static string? FormatETag(string? value)
        {
            if (String.IsNullOrEmpty(value))
            {
                return value;
            }

            value = value!.Trim();

            if (value.Length == 0)
            {
                return String.Empty;
            }

            if (!value.StartsWith("\"", StringComparison.Ordinal))
            {
                value = "\"" + value;
            }

            if (!value.EndsWith("\"", StringComparison.Ordinal) || value.Length == 1)
            {
                value = value + "\"";
            }

            return value;
        }

        /// <summary>
        /// Computes the conventional quoted MD5 ETag for a single-part upload.
        /// </summary>
        public static string ComputeETag(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            using var md5 = MD5.Create();
            return "\"" + BitConverter.ToString(md5.ComputeHash(data)).Replace("-", "").ToLowerInvariant() + "\"";
        }

        /// <summary>
        /// Computes MD5(part1_md5_bytes || ... || partN_md5_bytes) + "-" + partCount.
        /// </summary>
        public static string ComputeMultipartETag(IEnumerable<byte[]> partDigests)
        {
            if (partDigests == null) throw new ArgumentNullException(nameof(partDigests));
            var list = partDigests as IList<byte[]> ?? partDigests.ToList();
            byte[] concatenated = new byte[list.Count * 16];
            for (int i = 0; i < list.Count; i++)
            {
                byte[] digest = list[i];
                if (digest == null || digest.Length != 16)
                    throw new ArgumentException("Every multipart digest must contain exactly 16 bytes.", nameof(partDigests));
                Buffer.BlockCopy(digest, 0, concatenated, i * 16, 16);
            }

            using var md5 = MD5.Create();
            byte[] hash = md5.ComputeHash(concatenated);
            return "\"" + BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant() + "-" + list.Count + "\"";
        }

        /// <summary>
        /// Parses a hex-encoded MD5 string into 16 raw bytes.
        /// Returns an empty array for malformed input.
        /// </summary>
        public static byte[] HexToBytes(string? hex)
        {
            if (string.IsNullOrEmpty(hex)) return Array.Empty<byte>();
            hex = hex!.Trim().Trim('"');
            if (hex.Length != 32) return Array.Empty<byte>();

            byte[] bytes = new byte[16];
            for (int i = 0; i < bytes.Length; i++)
            {
                if (!byte.TryParse(hex.Substring(i * 2, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out bytes[i]))
                    return Array.Empty<byte>();
            }
            return bytes;
        }
    }
}
