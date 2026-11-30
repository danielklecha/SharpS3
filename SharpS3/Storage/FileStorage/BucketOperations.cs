namespace SharpS3.Storage.FileStorage;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Serialization;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;
using SharpS3.Streams;

internal sealed class BucketOperations : IS3BucketOperationProvider, IS3StorageBackendListingLimits
{
    private readonly FileSystemProviderContext _Context;

    public BucketOperations(FileSystemProviderContext context) => _Context = context;

    #region Service

    /// <inheritdoc />
    public Task<ListAllMyBucketsResult> ListBucketsAsync(IS3Request request, CancellationToken cancellationToken = default)
    {
        var dirs = Directory.GetDirectories(_Context._RootDirectory)
            .Select(d => Path.GetFileName(d))
            .Where(name => !name.StartsWith("."))
            .OrderBy(n => n, StringComparer.Ordinal)
            .Select(n => new Bucket(n, Directory.GetCreationTimeUtc(Path.Combine(_Context._RootDirectory, n))))
            .ToList();

        var result = new ListAllMyBucketsResult
        {
            Owner = _Context.DefaultOwner,
            Buckets = new Buckets(dirs)
        };

        return Task.FromResult(result);
    }

    #endregion

    #region Bucket

    /// <inheritdoc />
    public Task<bool> BucketExistsAsync(string bucket, CancellationToken cancellationToken = default)
    {
        string path = _Context.GetBucketPath(bucket);
        return Task.FromResult(Directory.Exists(path));
    }

    /// <inheritdoc />
    public Task CreateBucketAsync(string bucket, CreateBucketConfiguration? configuration, CancellationToken cancellationToken = default)
    {
        SemaphoreSlim bucketLock = _Context.GetBucketLock(bucket);
        bucketLock.Wait(cancellationToken);
        try
        {
            string path = _Context.GetBucketPath(bucket);
            bool created = !Directory.Exists(path);
            Directory.CreateDirectory(path);
            if (created && !string.IsNullOrEmpty(configuration?.LocationConstraint))
                _Context.WriteBucketMeta(path, new BucketMetadata { Location = configuration!.LocationConstraint });
        }
        finally
        {
            bucketLock.Release();
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteBucketAsync(string bucket, CancellationToken cancellationToken = default)
    {
        SemaphoreSlim bucketLock = _Context.GetBucketLock(bucket);
        bucketLock.Wait(cancellationToken);
        try
        {
            string path = _Context.EnsureBucketExists(bucket);

            if (EnumerateMultipartUploads(bucket).Any())
                throw new S3Exception(new Error(ErrorCode.BucketNotEmpty));

            // Check if there are any actual object files or directory marker objects
            bool hasFiles = FileSystemPathResolver.EnumerateFilesSafely(path)
                .Any(f => !f.EndsWith(".s3meta.xml", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).Equals(".s3bucket.xml", StringComparison.OrdinalIgnoreCase));
            if (hasFiles)
                throw new S3Exception(new Error(ErrorCode.BucketNotEmpty));

            bool hasDirs = FileSystemPathResolver.EnumerateDirectoriesSafely(path)
                .Any(_Context.IsIncludedDirectory);
            if (hasDirs)
                throw new S3Exception(new Error(ErrorCode.BucketNotEmpty));

            Directory.Delete(path, recursive: true);
        }
        finally
        {
            bucketLock.Release();
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<LocationConstraint> GetBucketLocationAsync(string bucket, CancellationToken cancellationToken = default)
    {
        string path = _Context.EnsureBucketExists(bucket);
        string? location;
        try
        {
            location = _Context.ReadBucketMeta(path).Location;
        }
        catch (S3Exception)
        {
            // Unreadable bucket metadata must not hide the bucket; report the default region.
            location = null;
        }
        return Task.FromResult(new LocationConstraint(string.IsNullOrEmpty(location) ? "us-east-1" : location));
    }

    /// <inheritdoc />
    public Task<ListBucketResult> ListObjectsAsync(string bucket, S3Request request, CancellationToken cancellationToken = default)
    {
        string bPath = _Context.EnsureBucketExists(bucket);

        bool isV2 = request.RetrieveQueryValue("list-type") == "2";
        string prefix = request.Prefix ?? "";
        string? delimiter = request.Delimiter;
        string? after = isV2 ? (request.ContinuationToken ?? request.StartAfter) : request.Marker;
        if (request.MaxKeys < 0)
            throw new S3Exception(new Error(ErrorCode.InvalidArgument));
        int max = Math.Min(request.MaxKeys, 1000);

        var r = new ListBucketResult
        {
            Name = bucket,
            Prefix = prefix,
            Delimiter = delimiter!,
            MaxKeys = max,
            Marker = (isV2 ? null : request.Marker)!,
            ContinuationToken = (isV2 ? request.ContinuationToken : null)!,
            StartAfter = (isV2 ? request.StartAfter : null)!
        };

        // Only the deepest directory implied by the prefix can contain matching keys, so the walk starts there
        // instead of at the bucket root.
        string enumerationRoot = bPath;
        int lastPrefixSlash = prefix.LastIndexOf('/');
        if (lastPrefixSlash >= 0)
        {
            string directoryKey = prefix.Substring(0, lastPrefixSlash + 1);
            string? candidate;
            try
            {
                candidate = FileSystemPathResolver.GetTargetPath(_Context.GetObjectPath(bucket, directoryKey), directoryKey);
            }
            catch (S3Exception ex) when (ex.Error?.Code != ErrorCode.NoSuchBucket)
            {
                candidate = null;
            }

            if (candidate == null || !Directory.Exists(candidate))
            {
                if (isV2) r.KeyCount = 0;
                return Task.FromResult(r);
            }
            enumerationRoot = candidate;
        }

        var filesList = FileSystemPathResolver.EnumerateFilesSafely(enumerationRoot)
            .Where(f => !f.EndsWith(".s3meta.xml", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).Equals(".s3bucket.xml", StringComparison.OrdinalIgnoreCase))
            .Select(f => FileSystemPathResolver.DecodeObjectRelativePath(
                f.Substring(bPath.Length).TrimStart(Path.DirectorySeparatorChar)));

        IEnumerable<string> directories = FileSystemPathResolver.EnumerateDirectoriesSafely(enumerationRoot);
        if (!string.Equals(enumerationRoot, bPath, StringComparison.Ordinal))
            directories = new[] { enumerationRoot }.Concat(directories);
        var dirsList = directories
            .Where(_Context.IsIncludedDirectory)
            .Select(d => FileSystemPathResolver.DecodeObjectRelativePath(
                d.Substring(bPath.Length).TrimStart(Path.DirectorySeparatorChar)) + "/");

        int enumerationLimit = request.MaxListObjectsEntries > 0
            ? (request.MaxListObjectsEntries >= int.MaxValue
                ? int.MaxValue
                : (int)request.MaxListObjectsEntries + 1)
            : int.MaxValue;
        // Keys at or before the marker can never appear on this page (their common prefixes sort no later),
        // so they are skipped before counting against the enumeration limit.
        var allFiles = filesList
            .Concat(dirsList)
            .Where(k => k.StartsWith(prefix, StringComparison.Ordinal) &&
                        (after == null || string.CompareOrdinal(k, after) > 0))
            .Distinct(StringComparer.Ordinal)
            .Take(enumerationLimit)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        if (request.MaxListObjectsEntries > 0 && allFiles.Count > request.MaxListObjectsEntries)
            throw new S3Exception(new Error(ErrorCode.SlowDown, "The listing exceeded the configured enumeration limit."));

        string? last = null;
        var seenPrefixes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var key in allFiles)
        {
            string entry = key;
            bool isPrefix = false;

            if (!string.IsNullOrEmpty(delimiter))
            {
                int i = key.IndexOf(delimiter, prefix.Length, StringComparison.Ordinal);
                if (i >= 0)
                {
                    entry = key.Substring(0, i + delimiter!.Length);
                    isPrefix = true;
                }
            }

            if (after != null && string.CompareOrdinal(entry, after) <= 0) continue;
            if (isPrefix && seenPrefixes.Contains(entry)) continue;

            if (r.Contents.Count + seenPrefixes.Count >= max)
            {
                r.IsTruncated = true;
                break;
            }

            if (isPrefix)
            {
                seenPrefixes.Add(entry);
                r.CommonPrefixes.Add(new CommonPrefixes(entry));
            }
            else
            {
                string objPath = _Context.GetObjectPath(bucket, key);
                DateTime lastModified;
                long length;
                string etag;
                if (FileSystemPathResolver.IsDirectoryKey(key))
                {
                    string dirPath = FileSystemPathResolver.GetTargetPath(objPath, key);
                    var di = new DirectoryInfo(dirPath);
                    var meta = _Context.ReadMeta(dirPath);
                    lastModified = meta?.LastModified ?? di.LastWriteTimeUtc;
                    length = 0;
                    etag = meta?.ETag ?? "\"d41d8cd98f00b204e9800998ecf8427e\"";
                }
                else
                {
                    var fi = new FileInfo(objPath);
                    var meta = _Context.ReadMeta(objPath);
                    lastModified = meta?.LastModified ?? fi.LastWriteTimeUtc;
                    length = fi.Length;
                    etag = meta?.ETag ?? "\"\"";
                }
                r.Contents.Add(new ObjectMetadata(key, lastModified, etag, length, _Context.DefaultOwner));
            }

            last = entry;
        }

        if (r.IsTruncated)
        {
            if (isV2) r.NextContinuationToken = last!;
            else r.NextMarker = last!;
        }

        if (isV2) r.KeyCount = r.Contents.Count + r.CommonPrefixes.Count;

        return Task.FromResult(r);
    }

    /// <inheritdoc />
    public Task<ListVersionsResult> ListObjectVersionsAsync(string bucket, CancellationToken cancellationToken = default)
    {
        return ListObjectVersionsAsync(bucket, 0, cancellationToken);
    }

    /// <inheritdoc />
    public Task<ListVersionsResult> ListObjectVersionsAsync(
        string bucket,
        long maxEntries,
        CancellationToken cancellationToken = default)
    {
        string bPath = _Context.EnsureBucketExists(bucket);

        var r = new ListVersionsResult { Name = bucket, MaxKeys = 1000 };
        long entryCount = 0;
        foreach (var f in FileSystemPathResolver.EnumerateFilesSafely(bPath))
        {
            if (f.EndsWith(".s3meta.xml", StringComparison.OrdinalIgnoreCase))
                continue;
            ListingEnumerationLimit.ThrowIfExceeded(++entryCount, maxEntries);
            string key = FileSystemPathResolver.DecodeObjectRelativePath(
                f.Substring(bPath.Length).TrimStart(Path.DirectorySeparatorChar));
            var fi = new FileInfo(f);
            var meta = _Context.ReadMeta(f);
            r.Versions.Add(new ObjectVersion(key, "null", true, meta?.LastModified ?? fi.LastWriteTimeUtc, meta?.ETag ?? "\"\"", fi.Length, _Context.DefaultOwner));
        }

        r.Versions = r.Versions
            .OrderBy(v => v.Key, StringComparer.Ordinal)
            .ThenByDescending(v => v.LastModified)
            .ToList();

        return Task.FromResult(r);
    }

    /// <inheritdoc />
    public Task<ListMultipartUploadsResult> ListMultipartUploadsAsync(string bucket, CancellationToken cancellationToken = default)
    {
        return ListMultipartUploadsAsync(bucket, 0, cancellationToken);
    }

    /// <inheritdoc />
    public Task<ListMultipartUploadsResult> ListMultipartUploadsAsync(
        string bucket,
        long maxEntries,
        CancellationToken cancellationToken = default)
    {
        _Context.EnsureBucketExists(bucket);
        var r = new ListMultipartUploadsResult { Bucket = bucket, MaxUploads = 1000 };

        long entryCount = 0;
        foreach (UploadState upload in EnumerateMultipartUploads(bucket))
        {
            ListingEnumerationLimit.ThrowIfExceeded(++entryCount, maxEntries);
            r.Uploads.Add(new Upload
            {
                Key = upload.Key,
                UploadId = upload.UploadId,
                Owner = _Context.DefaultOwner,
                Initiator = _Context.DefaultOwner,
                StorageClass = StorageClassEnum.STANDARD,
                Initiated = upload.Initiated
            });
        }

        r.Uploads = r.Uploads
            .OrderBy(u => u.Key, StringComparer.Ordinal)
            .ThenBy(u => u.UploadId, StringComparer.Ordinal)
            .ToList();

        return Task.FromResult(r);
    }

    private IEnumerable<UploadState> EnumerateMultipartUploads(string bucket)
    {
        foreach (string directory in Directory.EnumerateDirectories(_Context.UploadsDirectory))
        {
            FileSystemPathResolver.ThrowIfReparsePoint(directory);
            string uploadId = Path.GetFileName(directory);
            try
            {
                FileSystemPathResolver.ValidateUploadId(uploadId);
            }
            catch (S3Exception)
            {
                continue;
            }

            UploadState? upload = _Context.GetUploadState(uploadId, directory, cacheRecovered: false, requireValidState: true);
            if (upload != null && string.Equals(upload.Bucket, bucket, StringComparison.Ordinal))
                yield return upload;
        }
    }

    #endregion
}
