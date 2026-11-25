namespace SharpS3.Storage.FileSystem;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SharpS3.Exceptions;
using SharpS3.Models;

/// <summary>
/// Resolves, validates, and sanitizes filesystem paths for buckets, objects, and multipart upload staging directories.
/// Defends against path traversal, Windows reserved device names, internal metadata file tampering, and illegal characters.
/// </summary>
public static class FileSystemPathResolver
{
    private static readonly HashSet<string> _WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly char[] _InvalidFileNameChars = Path.GetInvalidFileNameChars()
        .Union(new[] { '\"', '<', '>', '|', ':', '*', '?', '\\', '/' })
        .Union(Enumerable.Range(0, 32).Select(i => (char)i))
        .Distinct()
        .ToArray();

    /// <summary>
    /// Gets the array of invalid filename characters.
    /// </summary>
    public static char[] InvalidFileNameChars => (char[])_InvalidFileNameChars.Clone();

    /// <summary>
    /// Checks whether the specified name matches a Windows-reserved device name (e.g. CON, NUL, COM1).
    /// </summary>
    /// <param name="name">Name or segment to check.</param>
    /// <returns>True if the name matches a reserved device name; otherwise, false.</returns>
    public static bool IsWindowsReservedName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        string baseName = name.Trim();
        int dotIndex = baseName.IndexOf('.');
        if (dotIndex >= 0)
            baseName = baseName.Substring(0, dotIndex).TrimEnd();
        return _WindowsReservedNames.Contains(baseName);
    }

    /// <summary>
    /// Checks whether a path segment matches internal S3 metadata file patterns (e.g. .s3bucket.xml, *.s3meta.xml, 8.3 aliases).
    /// </summary>
    /// <param name="segment">Path segment to check.</param>
    /// <returns>True if the segment is an internal metadata file; otherwise, false.</returns>
    public static bool IsInternalMetadataFile(string segment)
    {
        string cleanSeg = segment.TrimEnd('.', ' ');
        return cleanSeg.Equals(".s3bucket.xml", StringComparison.OrdinalIgnoreCase) ||
               cleanSeg.EndsWith(".s3meta.xml", StringComparison.OrdinalIgnoreCase) ||
               cleanSeg.StartsWith("s3buck~", StringComparison.OrdinalIgnoreCase) ||
               cleanSeg.StartsWith("s3meta~", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Validates the format and safety of a multipart upload identifier.
    /// </summary>
    /// <param name="uploadId">Upload identifier to validate.</param>
    public static void ValidateUploadId(string uploadId)
    {
        if (string.IsNullOrWhiteSpace(uploadId) ||
            uploadId.Length > 128 ||
            uploadId.IndexOfAny(_InvalidFileNameChars) >= 0 ||
            uploadId.Contains('/') || uploadId.Contains('\\') ||
            uploadId.Contains(".."))
        {
            throw new S3Exception(new Error(ErrorCode.NoSuchUpload));
        }
    }

    /// <summary>
    /// Resolves and validates the filesystem path for the specified bucket name.
    /// </summary>
    /// <param name="rootDirectory">Root storage directory.</param>
    /// <param name="bucket">Target bucket name.</param>
    /// <returns>Full filesystem path to the bucket directory.</returns>
    public static string GetBucketPath(string rootDirectory, string bucket)
    {
        if (string.IsNullOrWhiteSpace(bucket) ||
            bucket.StartsWith(".") ||
            bucket.EndsWith(".") ||
            bucket.Contains('/') || bucket.Contains('\\') ||
            bucket.IndexOfAny(_InvalidFileNameChars) >= 0 ||
            IsWindowsReservedName(bucket))
        {
            throw new S3Exception(new Error(ErrorCode.InvalidBucketName));
        }

        return Path.Combine(rootDirectory, bucket);
    }

    /// <summary>
    /// Resolves and validates the filesystem path for an object in the specified bucket.
    /// </summary>
    /// <param name="rootDirectory">Root storage directory.</param>
    /// <param name="bucket">Target bucket name.</param>
    /// <param name="key">Target object key.</param>
    /// <returns>Full filesystem path to the target object.</returns>
    public static string GetObjectPath(string rootDirectory, string bucket, string? key)
    {
        key ??= string.Empty;

        if (Encoding.UTF8.GetByteCount(key) > 1024)
            throw new S3Exception(new Error(ErrorCode.KeyTooLongError));

        if (key == "." || key == "..")
            throw new S3Exception(new Error(ErrorCode.InvalidRequest));

        string bPath = GetBucketPath(rootDirectory, bucket);
        if (!Directory.Exists(bPath)) throw new S3Exception(new Error(ErrorCode.NoSuchBucket));

        // Disallow NTFS Alternate Data Streams (colons)
        if (key.IndexOf(':') >= 0)
        {
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Colons are not permitted in object keys."));
        }

        string[] segments = key.Split('/', '\\');
        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment)) continue;

            if (IsInternalMetadataFile(segment))
            {
                throw new S3Exception(new Error(ErrorCode.AccessDenied, "Access to internal metadata files is prohibited."));
            }

            if (IsWindowsReservedName(segment))
            {
                throw new S3Exception(new Error(ErrorCode.InvalidRequest, "The specified key contains a reserved device name."));
            }
        }

        string normalizedKey = key.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        string fullPath = Path.GetFullPath(Path.Combine(bPath, normalizedKey));

        // Path traversal defense
        string bPathWithSep = bPath + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(bPathWithSep, StringComparison.OrdinalIgnoreCase) &&
            !fullPath.Equals(bPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new S3Exception(new Error(ErrorCode.InvalidRequest));
        }

        return fullPath;
    }

    /// <summary>
    /// Resolves the filesystem path to the staging directory for the specified upload ID.
    /// </summary>
    /// <param name="uploadsDirectory">Base staging directory for in-progress uploads.</param>
    /// <param name="uploadId">Upload identifier.</param>
    /// <returns>Full filesystem path to the upload staging directory.</returns>
    public static string GetStagingDirectory(string uploadsDirectory, string uploadId)
    {
        ValidateUploadId(uploadId);
        string stagingDir = Path.GetFullPath(Path.Combine(uploadsDirectory, uploadId.Trim()));
        string uploadsWithSep = uploadsDirectory + Path.DirectorySeparatorChar;
        if (!stagingDir.StartsWith(uploadsWithSep, StringComparison.OrdinalIgnoreCase) ||
            stagingDir.Length <= uploadsWithSep.Length)
        {
            throw new S3Exception(new Error(ErrorCode.NoSuchUpload));
        }
        return stagingDir;
    }

    /// <summary>
    /// Gets the path to the sidecar metadata file for the specified object.
    /// </summary>
    public static string GetMetaPath(string objectPath) => objectPath + ".s3meta.xml";

    /// <summary>
    /// Gets the path to the bucket metadata file for the specified bucket directory.
    /// </summary>
    public static string GetBucketMetaPath(string bucketPath) => Path.Combine(bucketPath, ".s3bucket.xml");

    /// <summary>
    /// Gets the target directory path for a directory key.
    /// </summary>
    public static string GetTargetPath(string path, string? key) =>
        path.TrimEnd(Path.DirectorySeparatorChar, '/', '\\');

    /// <summary>
    /// Determines whether the specified object key represents a directory marker.
    /// </summary>
    public static bool IsDirectoryKey(string? key) =>
        key != null && (key.EndsWith("/") || key.EndsWith("\\"));

    /// <summary>
    /// Checks whether the specified directory is empty, ignoring internal S3 metadata files.
    /// </summary>
    public static bool IsEmptyDirectory(string dirPath)
    {
        try
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(dirPath))
            {
                if (!entry.EndsWith(".s3meta.xml", StringComparison.OrdinalIgnoreCase) &&
                    !Path.GetFileName(entry).Equals(".s3bucket.xml", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Determines whether the specified directory should be included in object listings.
    /// </summary>
    public static bool IsIncludedDirectory(string dirPath)
    {
        if (Path.GetFileName(dirPath).StartsWith(".", StringComparison.Ordinal))
            return false;

        return IsEmptyDirectory(dirPath) || File.Exists(GetMetaPath(dirPath));
    }

    /// <summary>
    /// Recursively deletes empty parent directories up to the bucket root after object deletion.
    /// </summary>
    public static void PruneEmptyParentDirectories(string rootDirectory, string bucket, string path, string key, Action<string>? directoryDeleter = null)
    {
        string bPath = GetBucketPath(rootDirectory, bucket);
        string? current = Path.GetDirectoryName(GetTargetPath(path, key));
        while (current != null && current.Length > bPath.Length && Directory.Exists(current))
        {
            if (!Directory.EnumerateFileSystemEntries(current).Any())
            {
                try
                {
                    if (directoryDeleter != null)
                    {
                        directoryDeleter(current);
                    }
                    else
                    {
                        Directory.Delete(current);
                    }
                }
                catch (Exception)
                {
                    if (Directory.Exists(current))
                    {
                        break;
                    }
                }

                current = Path.GetDirectoryName(current);
            }
            else
            {
                break;
            }
        }
    }
}
