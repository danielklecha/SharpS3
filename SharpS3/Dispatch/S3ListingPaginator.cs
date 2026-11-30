namespace SharpS3.Dispatch;

using System;
using System.Collections.Generic;
using System.Linq;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;

internal static class S3ListingPaginator
{
    public static ListVersionsResult PaginateVersions(ListVersionsResult result, S3Request request)
    {
        List<VersionedEntity> entries = result.Entries.Count > 0
            ? result.Entries.ToList()
            : result.Versions.Cast<VersionedEntity>()
                .Concat(result.DeleteMarkers)
                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .ThenByDescending(entry => entry.IsLatest == true)
                .ThenByDescending(entry => entry.LastModified)
                .ToList();

        if (!string.IsNullOrEmpty(request.VersionIdMarker) &&
            string.IsNullOrEmpty(request.KeyMarker))
        {
            throw new S3Exception(new Error(
                ErrorCode.InvalidArgument,
                "version-id-marker requires key-marker."));
        }

        entries = entries.Where(entry =>
                (request.Prefix == null || entry.Key.StartsWith(request.Prefix, StringComparison.Ordinal)) &&
                IsAfterVersionMarker(entry, request, entries))
            .ToList();

        var candidates = new List<(VersionedEntity? Entry, string? CommonPrefix)>();
        var seenPrefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (VersionedEntity entry in entries)
        {
            string? commonPrefix = GetCommonPrefix(entry.Key, request.Prefix, request.Delimiter);
            if (commonPrefix != null)
            {
                if (!string.IsNullOrEmpty(request.KeyMarker) &&
                    string.CompareOrdinal(commonPrefix, request.KeyMarker) <= 0)
                    continue;
                if (seenPrefixes.Add(commonPrefix))
                    candidates.Add((null, commonPrefix));
            }
            else
            {
                candidates.Add((entry, null));
            }
        }

        int maxKeys = NormalizeMaximum(request.MaxKeys, "max-keys");
        var page = candidates.Take(maxKeys).ToList();
        bool truncated = candidates.Count > page.Count;

        result.Name = request.Bucket ?? result.Name;
        result.Prefix = request.Prefix ?? string.Empty;
        result.KeyMarker = request.KeyMarker ?? string.Empty;
        result.VersionIdMarker = request.VersionIdMarker ?? string.Empty;
        result.MaxKeys = maxKeys;
        result.Delimiter = request.Delimiter ?? string.Empty;
        result.EncodingType = request.EncodingType ?? string.Empty;
        result.IsTruncated = truncated;
        result.NextKeyMarker = string.Empty;
        result.NextVersionIdMarker = string.Empty;
        result.CommonPrefixes = page
            .Where(item => item.CommonPrefix != null)
            .Select(item => new CommonPrefixes(item.CommonPrefix!))
            .ToList();
        result.Entries = page
            .Where(item => item.Entry != null)
            .Select(item => item.Entry!)
            .ToList();
        result.Versions = result.Entries.OfType<ObjectVersion>().ToList();
        result.DeleteMarkers = result.Entries.OfType<DeleteMarker>().ToList();

        if (truncated && page.Count > 0)
        {
            var last = page[page.Count - 1];
            result.NextKeyMarker = last.Entry?.Key ?? last.CommonPrefix ?? string.Empty;
            result.NextVersionIdMarker = last.Entry?.VersionId ?? string.Empty;
        }

        return result;
    }

    public static ListMultipartUploadsResult PaginateUploads(ListMultipartUploadsResult result, S3Request request)
    {
        if (!string.IsNullOrEmpty(request.UploadIdMarker) &&
            string.IsNullOrEmpty(request.KeyMarker))
        {
            throw new S3Exception(new Error(
                ErrorCode.InvalidArgument,
                "upload-id-marker requires key-marker."));
        }

        IEnumerable<Upload> uploads = result.Uploads
            .OrderBy(upload => upload.Key, StringComparer.Ordinal)
            .ThenBy(upload => upload.UploadId, StringComparer.Ordinal)
            .Where(upload => request.Prefix == null ||
                upload.Key.StartsWith(request.Prefix, StringComparison.Ordinal));

        if (!string.IsNullOrEmpty(request.KeyMarker))
        {
            uploads = uploads.Where(upload =>
                string.CompareOrdinal(upload.Key, request.KeyMarker) > 0 ||
                (string.Equals(upload.Key, request.KeyMarker, StringComparison.Ordinal) &&
                 (!string.IsNullOrEmpty(request.UploadIdMarker) &&
                  string.CompareOrdinal(upload.UploadId, request.UploadIdMarker) > 0)));
        }

        var candidates = new List<(Upload? Upload, string? CommonPrefix)>();
        var seenPrefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (Upload upload in uploads)
        {
            string? commonPrefix = GetCommonPrefix(upload.Key, request.Prefix, request.Delimiter);
            if (commonPrefix != null)
            {
                if (!string.IsNullOrEmpty(request.KeyMarker) &&
                    string.CompareOrdinal(commonPrefix, request.KeyMarker) <= 0)
                    continue;
                if (seenPrefixes.Add(commonPrefix))
                    candidates.Add((null, commonPrefix));
            }
            else
            {
                candidates.Add((upload, null));
            }
        }

        int maxUploads = NormalizeMaximum(request.MaxUploads, "max-uploads");
        var page = candidates.Take(maxUploads).ToList();
        bool truncated = candidates.Count > page.Count;

        result.Bucket = request.Bucket ?? result.Bucket;
        result.Prefix = request.Prefix ?? string.Empty;
        result.Delimiter = request.Delimiter ?? string.Empty;
        result.KeyMarker = request.KeyMarker ?? string.Empty;
        result.UploadIdMarker = request.UploadIdMarker ?? string.Empty;
        result.MaxUploads = maxUploads;
        result.IsTruncated = truncated;
        result.NextKeyMarker = string.Empty;
        result.NextUploadIdMarker = string.Empty;
        result.Uploads = page.Where(item => item.Upload != null).Select(item => item.Upload!).ToList();
        result.CommonPrefixes = page
            .Where(item => item.CommonPrefix != null)
            .Select(item => new CommonPrefixes(item.CommonPrefix!))
            .ToList();

        if (truncated && page.Count > 0)
        {
            var last = page[page.Count - 1];
            result.NextKeyMarker = last.Upload?.Key ?? last.CommonPrefix ?? string.Empty;
            result.NextUploadIdMarker = last.Upload?.UploadId ?? string.Empty;
        }

        return result;
    }

    public static ListPartsResult PaginateParts(ListPartsResult result, S3Request request)
    {
        List<Part> candidates = result.Parts
            .Where(part => part.PartNumber > request.PartNumberMarker)
            .OrderBy(part => part.PartNumber)
            .ToList();
        int maxParts = NormalizeMaximum(request.MaxParts, "max-parts");
        result.Parts = candidates.Take(maxParts).ToList();
        result.PartNumberMarker = request.PartNumberMarker;
        result.MaxParts = maxParts;
        result.IsTruncated = candidates.Count > result.Parts.Count;
        result.NextPartNumberMarker = result.Parts.Count > 0
            ? result.Parts[result.Parts.Count - 1].PartNumber
            : request.PartNumberMarker;
        return result;
    }

    private static bool IsAfterVersionMarker(
        VersionedEntity entry,
        S3Request request,
        IReadOnlyList<VersionedEntity> entries)
    {
        if (string.IsNullOrEmpty(request.KeyMarker))
            return true;

        int keyComparison = string.CompareOrdinal(entry.Key, request.KeyMarker);
        if (keyComparison > 0)
            return true;
        if (keyComparison < 0 || string.IsNullOrEmpty(request.VersionIdMarker))
            return false;

        int markerIndex = -1;
        for (int i = 0; i < entries.Count; i++)
        {
            if (string.Equals(entries[i].Key, request.KeyMarker, StringComparison.Ordinal) &&
                string.Equals(entries[i].VersionId, request.VersionIdMarker, StringComparison.Ordinal))
            {
                markerIndex = i;
                break;
            }
        }

        if (markerIndex < 0)
        {
            throw new S3Exception(new Error(
                ErrorCode.InvalidArgument,
                "The version ID marker does not identify a version for the key marker."));
        }

        int entryIndex = -1;
        for (int i = 0; i < entries.Count; i++)
        {
            if (ReferenceEquals(entries[i], entry))
            {
                entryIndex = i;
                break;
            }
        }

        return entryIndex > markerIndex;
    }

    private static string? GetCommonPrefix(string key, string? prefix, string? delimiter)
    {
        if (delimiter == null || delimiter.Length == 0)
            return null;

        int delimiterIndex = key.IndexOf(delimiter, prefix?.Length ?? 0, StringComparison.Ordinal);
        return delimiterIndex < 0 ? null : key.Substring(0, delimiterIndex + delimiter.Length);
    }

    private static int NormalizeMaximum(int value, string argumentName)
    {
        if (value < 0)
        {
            throw new S3Exception(new Error(
                ErrorCode.InvalidArgument,
                $"{argumentName} cannot be negative."));
        }

        return Math.Min(value, 1000);
    }
}
