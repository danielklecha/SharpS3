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

internal sealed class ObjectOperations : IS3ObjectDataOperationProvider, IS3ChecksumPutBackend
{
    private readonly FileSystemProviderContext _Context;

    public ObjectOperations(FileSystemProviderContext context) => _Context = context;

    /// <inheritdoc />
    public async Task<ObjectMetadata?> GetObjectMetadataAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        RejectUnsupportedVersionId(versionId);
        SemaphoreSlim objectLock = _Context.GetObjectLock(FileSystemPathResolver.GetTargetPath(_Context.GetObjectPath(bucket, key), key));
        await objectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return GetObjectMetadataCore(bucket, key, versionId);
        }
        finally
        {
            objectLock.Release();
        }
    }

    private ObjectMetadata? GetObjectMetadataCore(string bucket, string key, string? versionId)
    {
        RejectUnsupportedVersionId(versionId);
        string path = _Context.GetObjectPath(bucket, key);
        bool isDir = FileSystemPathResolver.IsDirectoryKey(key) || (!File.Exists(path) && Directory.Exists(path));
        if (isDir)
        {
            string dirPath = FileSystemPathResolver.GetTargetPath(path, key);
            if (!Directory.Exists(dirPath)) return null;

            var di = new DirectoryInfo(dirPath);
            var meta = _Context.ReadMeta(dirPath);

            var md = new ObjectMetadata(key ?? string.Empty, meta?.LastModified ?? di.LastWriteTimeUtc, meta?.ETag ?? "\"d41d8cd98f00b204e9800998ecf8427e\"", 0, _Context.DefaultOwner)
            {
                ContentType = meta?.ContentType ?? "application/x-directory",
                Checksum = meta?.Checksum
            };
            if (meta?.UserMetadata != null)
            {
                foreach (var kvp in meta.UserMetadata)
                {
                    md.Metadata[kvp.Key] = kvp.Value;
                }
            }
            if (!string.IsNullOrEmpty(versionId))
                md.Metadata["x-amz-version-id"] = versionId!;
            return md;
        }

        if (!File.Exists(path)) return null;

        var fi = new FileInfo(path);
        var fileMeta = _Context.ReadMeta(path);

        var fileMd = new ObjectMetadata(key, fileMeta?.LastModified ?? fi.LastWriteTimeUtc, fileMeta?.ETag ?? "\"\"", fi.Length, _Context.DefaultOwner)
        {
            ContentType = fileMeta?.ContentType ?? Constants.ContentTypeOctetStream,
            Checksum = fileMeta?.Checksum
        };
        if (fileMeta?.UserMetadata != null)
        {
            foreach (var kvp in fileMeta.UserMetadata)
            {
                fileMd.Metadata[kvp.Key] = kvp.Value;
            }
        }
        if (!string.IsNullOrEmpty(versionId))
            fileMd.Metadata["x-amz-version-id"] = versionId!;
        else if (FileSystemStorageBackend.TryGetStoredVersionId(fileMeta, out var vid))
            fileMd.Metadata["x-amz-version-id"] = vid!;

        return fileMd;
    }

    /// <inheritdoc />
    public async Task<S3ObjectPayload> GetObjectAsync(string bucket, string key, long? rangeStart = null, long? rangeEnd = null, string? versionId = null, CancellationToken cancellationToken = default)
    {
        RejectUnsupportedVersionId(versionId);
        // The data handle is opened and metadata read under the object lock; the open handle keeps serving
        // the same bytes even if a later commit replaces the file.
        SemaphoreSlim objectLock = _Context.GetObjectLock(FileSystemPathResolver.GetTargetPath(_Context.GetObjectPath(bucket, key), key));
        await objectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return GetObjectCore(bucket, key, rangeStart, rangeEnd, versionId);
        }
        finally
        {
            objectLock.Release();
        }
    }

    private S3ObjectPayload GetObjectCore(string bucket, string key, long? rangeStart, long? rangeEnd, string? versionId)
    {
        RejectUnsupportedVersionId(versionId);
        string path = _Context.GetObjectPath(bucket, key);
        bool isDir = FileSystemPathResolver.IsDirectoryKey(key) || (!File.Exists(path) && Directory.Exists(path));
        if (isDir)
        {
            string dirPath = FileSystemPathResolver.GetTargetPath(path, key);
            if (!Directory.Exists(dirPath)) throw new S3Exception(new Error(ErrorCode.NoSuchKey));

            var di = new DirectoryInfo(dirPath);
            var dirMeta = _Context.ReadMeta(dirPath);

            var payload = new S3ObjectPayload
            {
                Stream = Stream.Null,
                ContentLength = 0,
                ContentType = dirMeta?.ContentType ?? "application/x-directory",
                ETag = dirMeta?.ETag ?? "\"d41d8cd98f00b204e9800998ecf8427e\"",
                Checksum = dirMeta?.Checksum,
                LastModified = dirMeta?.LastModified ?? di.LastWriteTimeUtc,
                TotalSize = 0
            };

            S3MetadataHelper.PopulateMetadataHeaders(payload, dirMeta?.UserMetadata);

            return payload;
        }

        if (!File.Exists(path)) throw new S3Exception(new Error(ErrorCode.NoSuchKey));

        var fi = new FileInfo(path);
        long total = fi.Length;
        var meta = _Context.ReadMeta(path);

        var fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);

        if (rangeStart != null || rangeEnd != null)
        {
            (long Start, long End, long Length) range;
            try
            {
                range = S3RangeResolver.Resolve(total, rangeStart, rangeEnd);
            }
            catch
            {
                fileStream.Dispose();
                throw;
            }
            long start = range.Start;
            long end = range.End;
            long length = range.Length;
            var subStream = new SubStream(fileStream, start, length);

            var payload = new S3ObjectPayload
            {
                Stream = subStream,
                ContentLength = length,
                ContentType = meta?.ContentType ?? Constants.ContentTypeOctetStream,
                ETag = meta?.ETag,
                Checksum = meta?.Checksum,
                LastModified = meta?.LastModified ?? fi.LastWriteTimeUtc,
                TotalSize = total,
                RangeStart = start,
                RangeEnd = end
            };

            if (!string.IsNullOrEmpty(versionId))
                payload.Headers["x-amz-version-id"] = versionId!;
            else if (FileSystemStorageBackend.TryGetStoredVersionId(meta, out var vid))
                payload.Headers["x-amz-version-id"] = vid!;

            S3MetadataHelper.PopulateMetadataHeaders(payload, meta?.UserMetadata);

            return payload;
        }
        else
        {
            var payload = new S3ObjectPayload
            {
                Stream = fileStream,
                ContentLength = total,
                ContentType = meta?.ContentType ?? Constants.ContentTypeOctetStream,
                ETag = meta?.ETag,
                Checksum = meta?.Checksum,
                LastModified = meta?.LastModified ?? fi.LastWriteTimeUtc,
                TotalSize = total
            };

            if (!string.IsNullOrEmpty(versionId))
                payload.Headers["x-amz-version-id"] = versionId!;
            else if (FileSystemStorageBackend.TryGetStoredVersionId(meta, out var vid))
                payload.Headers["x-amz-version-id"] = vid!;

            S3MetadataHelper.PopulateMetadataHeaders(payload, meta?.UserMetadata);

            return payload;
        }
    }

    /// <inheritdoc />
    public async Task<string> PutObjectAsync(
        string bucket,
        string key,
        Stream data,
        long contentLength,
        string? contentType,
        Dictionary<string, string>? metadata = null,
        string? serverSideEncryption = null,
        string? serverSideEncryptionCustomerAlgorithm = null,
        string? serverSideEncryptionCustomerKey = null,
        string? serverSideEncryptionCustomerKeyMd5 = null,
        string? serverSideEncryptionAwsKmsKeyId = null,
        CancellationToken cancellationToken = default)
    {
        RejectServerSideEncryption(serverSideEncryption, serverSideEncryptionCustomerAlgorithm,
            serverSideEncryptionCustomerKey, serverSideEncryptionCustomerKeyMd5, serverSideEncryptionAwsKmsKeyId);
        return await PutObjectCoreAsync(bucket, key, data, contentLength, contentType, metadata, null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<(string ETag, string? VersionId)> PutObjectWithChecksumAsync(
        string bucket, string key, Stream data, long contentLength, string? contentType,
        Dictionary<string, string>? metadata, ObjectChecksum checksum,
        LegalHold? hold, Retention? retention, CancellationToken cancellationToken = default)
    {
        if (checksum == null) throw new ArgumentNullException(nameof(checksum));
        if (hold != null || retention != null)
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "Object Lock is not supported by the filesystem backend."));
        string etag = await PutObjectCoreAsync(bucket, key, data, contentLength, contentType, metadata, checksum, cancellationToken).ConfigureAwait(false);
        return (etag, null);
    }

    private async Task<string> PutObjectCoreAsync(
        string bucket, string key, Stream data, long contentLength, string? contentType,
        Dictionary<string, string>? metadata, ObjectChecksum? checksum, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Trim('/').Length == 0)
            throw new S3Exception(new Error(ErrorCode.InvalidRequest));

        // Validates the bucket and key before any data is consumed.
        _Context.GetObjectPathForWrite(bucket, key);

        if (FileSystemPathResolver.IsDirectoryKey(key))
        {
            if (checksum != null && contentLength != 0)
                throw new S3Exception(new Error(ErrorCode.NotImplemented, "Checksummed non-empty directory objects are not supported."));
            if (contentLength > 0 && data != Stream.Null)
                await data.CopyToAsync(Stream.Null, 81920, cancellationToken).ConfigureAwait(false);
        }

        // The payload is streamed to staging before the bucket lock is taken, so a slow upload does not block
        // other writers in the same bucket. The lock only covers directory creation and the atomic commit.
        string? tempPath = null;
        string etag = "\"d41d8cd98f00b204e9800998ecf8427e\"";
        try
        {
            if (!FileSystemPathResolver.IsDirectoryKey(key))
            {
                tempPath = Path.Combine(_Context.UploadsDirectory, Guid.NewGuid().ToString("N") + ".object.tmp");
                etag = await _Context.WriteStreamToFileWithEtagAsync(tempPath, data, contentLength, cancellationToken).ConfigureAwait(false);
            }

            SemaphoreSlim bucketLock = _Context.GetBucketLock(bucket);
            await bucketLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                string path = _Context.GetObjectPathForWrite(bucket, key);

                if (tempPath == null)
                {
                    var dirMeta = new FileMetadata
                    {
                        ContentType = string.IsNullOrEmpty(contentType) ? "application/x-directory" : contentType!,
                        ETag = etag,
                        Checksum = checksum,
                        LastModified = DateTime.UtcNow,
                        UserMetadata = metadata ?? new Dictionary<string, string>()
                    };

                    await _Context.CommitDirectoryMarkerAsync(FileSystemPathResolver.GetTargetPath(path, key), dirMeta, cancellationToken).ConfigureAwait(false);
                    return etag;
                }

                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var meta = new FileMetadata
                {
                    ContentType = string.IsNullOrEmpty(contentType) ? Constants.ContentTypeOctetStream : contentType!,
                    ETag = etag,
                    Checksum = checksum,
                    LastModified = DateTime.UtcNow,
                    UserMetadata = metadata ?? new Dictionary<string, string>()
                };
                await _Context.CommitObjectAsync(tempPath, path, meta, cancellationToken).ConfigureAwait(false);
                return etag;
            }
            finally
            {
                bucketLock.Release();
            }
        }
        finally
        {
            if (tempPath != null)
                _Context.DeleteFileIfExists(tempPath);
        }
    }

    /// <inheritdoc />
    public async Task DeleteObjectAsync(string bucket, string key, string? versionId = null, CancellationToken cancellationToken = default)
    {
        RejectUnsupportedVersionId(versionId);
        if (string.IsNullOrWhiteSpace(key) || key.Trim('/').Length == 0)
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));

        // The bucket lock keeps directory pruning from racing a concurrent commit that is creating parent directories.
        SemaphoreSlim bucketLock = _Context.GetBucketLock(bucket);
        await bucketLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string path;
            try
            {
                path = _Context.GetObjectPath(bucket, key);
            }
            catch (S3Exception ex) when (ex.Error?.Code == ErrorCode.NoSuchKey)
            {
                return; // Deleting a missing key is a no-op in S3.
            }
            SemaphoreSlim objectLock = _Context.GetObjectLock(FileSystemPathResolver.GetTargetPath(path, key));
            await objectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                DeleteObjectCore(path, key);
            }
            finally
            {
                objectLock.Release();
            }

            _Context.PruneEmptyParentDirectories(bucket, path, key);
        }
        finally
        {
            bucketLock.Release();
        }
    }

    private void DeleteObjectCore(string path, string key)
    {
        if (FileSystemPathResolver.IsDirectoryKey(key))
        {
            string dirPath = FileSystemPathResolver.GetTargetPath(path, key);
            if (Directory.Exists(dirPath))
            {
                if (!Directory.EnumerateFileSystemEntries(dirPath).Any())
                    _Context.DeleteEmptyDirectory(dirPath);
            }

            string dirMetaPath = _Context.GetMetaPath(dirPath);
            _Context.DeleteStoredFileIfExists(dirMetaPath);
        }
        else
        {
            _Context.DeleteStoredFileIfExists(path);

            string metaPath = _Context.GetMetaPath(path);
            _Context.DeleteStoredFileIfExists(metaPath);
        }
    }

    /// <inheritdoc />
    public async Task<DeleteResult> DeleteMultipleObjectsAsync(string bucket, DeleteMultiple request, CancellationToken cancellationToken = default)
    {
        var result = new DeleteResult();
        if (request?.Objects != null)
        {
            foreach (var item in request.Objects)
            {
                if (!string.IsNullOrEmpty(item.Key))
                {
                    try
                    {
                        await DeleteObjectAsync(bucket, item.Key, item.VersionId, cancellationToken).ConfigureAwait(false);
                        result.DeletedObjects.Add(new Deleted(item.Key, "null", false));
                    }
                    catch (Exception ex)
                    {
                        result.Errors.Add(FileSystemStorageBackend.CreateDeleteError(ex, item.Key, item.VersionId));
                    }
                }
            }
        }

        return result;
    }

    /// <inheritdoc />
    public Task<CopyObjectResult> CopyObjectAsync(
        string srcBucket,
        string srcKey,
        string destBucket,
        string destKey,
        string? sourceVersionId = null,
        string? serverSideEncryption = null,
        string? serverSideEncryptionCustomerAlgorithm = null,
        string? serverSideEncryptionCustomerKey = null,
        string? serverSideEncryptionCustomerKeyMd5 = null,
        string? serverSideEncryptionAwsKmsKeyId = null,
        CancellationToken cancellationToken = default)
        => CopyObjectAsync(
            srcBucket, srcKey, destBucket, destKey,
            metadata: null,
            sourceVersionId: sourceVersionId,
            serverSideEncryption: serverSideEncryption,
            serverSideEncryptionCustomerAlgorithm: serverSideEncryptionCustomerAlgorithm,
            serverSideEncryptionCustomerKey: serverSideEncryptionCustomerKey,
            serverSideEncryptionCustomerKeyMd5: serverSideEncryptionCustomerKeyMd5,
            serverSideEncryptionAwsKmsKeyId: serverSideEncryptionAwsKmsKeyId,
            cancellationToken: cancellationToken);

    /// <inheritdoc />
    public async Task<CopyObjectResult> CopyObjectAsync(
        string srcBucket,
        string srcKey,
        string destBucket,
        string destKey,
        Dictionary<string, string>? metadata,
        string? sourceVersionId = null,
        string? serverSideEncryption = null,
        string? serverSideEncryptionCustomerAlgorithm = null,
        string? serverSideEncryptionCustomerKey = null,
        string? serverSideEncryptionCustomerKeyMd5 = null,
        string? serverSideEncryptionAwsKmsKeyId = null,
        CancellationToken cancellationToken = default)
    {
        RejectServerSideEncryption(serverSideEncryption, serverSideEncryptionCustomerAlgorithm,
            serverSideEncryptionCustomerKey, serverSideEncryptionCustomerKeyMd5, serverSideEncryptionAwsKmsKeyId);
        RejectUnsupportedVersionId(sourceVersionId);
        if (string.IsNullOrWhiteSpace(destKey) || destKey.Trim('/').Length == 0)
            throw new S3Exception(new Error(ErrorCode.InvalidRequest));

        bool destIsDir = FileSystemPathResolver.IsDirectoryKey(destKey);
        bool srcIsDir = FileSystemPathResolver.IsDirectoryKey(srcKey);

        // File -> File: copy without holding bucket lock during byte transfer
        if (!destIsDir && !srcIsDir)
        {
            string fileSrcPath = _Context.GetObjectPath(srcBucket, srcKey);
            return await CopyFileObjectAsync(fileSrcPath, destBucket, destKey, metadata, cancellationToken).ConfigureAwait(false);
        }

        // All other cases require bucket lock for directory creation/pruning
        SemaphoreSlim bucketLock = _Context.GetBucketLock(destBucket);
        string dirSrcPath = _Context.GetObjectPath(srcBucket, srcKey);
        _Context.GetObjectPathForWrite(destBucket, destKey);
        await bucketLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_Context.ObjectExists(dirSrcPath, srcKey)) throw new S3Exception(new Error(ErrorCode.NoSuchKey));

            return destIsDir && srcIsDir
                ? await CopyDirectoryMarkerAsync(dirSrcPath, srcKey, destBucket, destKey, metadata, cancellationToken).ConfigureAwait(false)
                : await CopyFileToDirectoryAsync(dirSrcPath, srcKey, destBucket, destKey, metadata, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            bucketLock.Release();
        }
    }

    /// <summary>
    /// Copies a directory marker (source is a directory, destination is a directory).
    /// </summary>
    private async Task<CopyObjectResult> CopyDirectoryMarkerAsync(
        string srcPath, string srcKey, string destBucket, string destKey, Dictionary<string, string>? metadata, CancellationToken cancellationToken)
    {
        string destPath = _Context.GetObjectPathForWrite(destBucket, destKey);
        string destDirPath = FileSystemPathResolver.GetTargetPath(destPath, destKey);
        string srcTargetPath = FileSystemPathResolver.GetTargetPath(srcPath, srcKey);
        var srcDirMeta = _Context.ReadMeta(srcTargetPath);

        var destDirMeta = BuildDestinationMetadata(
            srcDirMeta,
            metadata,
            defaultContentType: "application/x-directory",
            defaultETag: "\"d41d8cd98f00b204e9800998ecf8427e\"");

        await _Context.CommitDirectoryMarkerAsync(destDirPath, destDirMeta, cancellationToken).ConfigureAwait(false);
        return new CopyObjectResult(destDirMeta.ETag, destDirMeta.LastModified);
    }

    /// <summary>
    /// Copies a file object into a destination directory (source is a file, destination is a directory).
    /// </summary>
    private async Task<CopyObjectResult> CopyFileToDirectoryAsync(
        string srcPath, string srcKey, string destBucket, string destKey, Dictionary<string, string>? metadata, CancellationToken cancellationToken)
    {
        string destPath = _Context.GetObjectPathForWrite(destBucket, destKey);
        string? destDir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

        var srcMeta = _Context.ReadMeta(srcPath);
        var destMeta = BuildDestinationMetadata(
            srcMeta,
            metadata,
            defaultContentType: Constants.ContentTypeOctetStream,
            defaultETag: "\"\"");

        string tempCopyPath = Path.Combine(_Context.UploadsDirectory, Guid.NewGuid().ToString("N") + ".copy.tmp");
        try
        {
            File.Copy(srcPath, tempCopyPath, overwrite: false);

            // Compute checksum for composite checksums
            if (srcMeta?.Checksum?.Type == "COMPOSITE")
            {
                destMeta.Checksum = new ObjectChecksum
                {
                    Algorithm = srcMeta.Checksum.Algorithm,
                    Type = "FULL_OBJECT",
                    Value = await FileSystemProviderContext.CalculateChecksumFileAsync(tempCopyPath, srcMeta.Checksum.Algorithm, cancellationToken).ConfigureAwait(false)
                };
            }

            await _Context.CommitObjectAsync(tempCopyPath, destPath, destMeta, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _Context.DeleteFileIfExists(tempCopyPath);
        }

        return new CopyObjectResult(destMeta.ETag, destMeta.LastModified);
    }

    /// <summary>
    /// Builds destination metadata by merging source metadata with optional override metadata.
    /// </summary>
    private static FileMetadata BuildDestinationMetadata(FileMetadata? srcMeta, Dictionary<string, string>? metadata, string defaultContentType, string defaultETag)
    {
        var destUserMeta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var srcUserMeta = metadata ?? srcMeta?.UserMetadata;
        if (srcUserMeta != null)
        {
            foreach (var kvp in srcUserMeta) destUserMeta[kvp.Key] = kvp.Value;
        }

        return new FileMetadata
        {
            ContentType = srcMeta?.ContentType ?? defaultContentType,
            ETag = srcMeta?.ETag ?? defaultETag,
            Checksum = srcMeta?.Checksum,
            LastModified = DateTime.UtcNow,
            UserMetadata = destUserMeta
        };
    }

    /// <summary>
    /// Copies a file object without holding the destination bucket lock while bytes are copied. The source
    /// metadata and data handle are captured together under the source object lock.
    /// </summary>
    private async Task<CopyObjectResult> CopyFileObjectAsync(
        string srcPath, string destBucket, string destKey, Dictionary<string, string>? metadata, CancellationToken cancellationToken)
    {
        FileMetadata? srcMeta;
        FileStream source;
        SemaphoreSlim srcLock = _Context.GetObjectLock(srcPath);
        await srcLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(srcPath)) throw new S3Exception(new Error(ErrorCode.NoSuchKey));
            srcMeta = _Context.ReadMeta(srcPath);
            source = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
        }
        finally
        {
            srcLock.Release();
        }

        string tempCopyPath = Path.Combine(_Context.UploadsDirectory, Guid.NewGuid().ToString("N") + ".copy.tmp");
        try
        {
            using (source)
            using (var target = new FileStream(tempCopyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await source.CopyToAsync(target, 81920, cancellationToken).ConfigureAwait(false);
            }

            var destUserMeta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var srcUserMeta = metadata ?? srcMeta?.UserMetadata;
            if (srcUserMeta != null)
            {
                foreach (var kvp in srcUserMeta) destUserMeta[kvp.Key] = kvp.Value;
            }

            var destMeta = new FileMetadata
            {
                ContentType = srcMeta?.ContentType ?? Constants.ContentTypeOctetStream,
                ETag = srcMeta?.ETag ?? "\"\"",
                Checksum = srcMeta?.Checksum,
                LastModified = DateTime.UtcNow,
                UserMetadata = destUserMeta
            };
            if (srcMeta?.Checksum?.Type == "COMPOSITE")
            {
                destMeta.Checksum = new ObjectChecksum
                {
                    Algorithm = srcMeta.Checksum.Algorithm,
                    Type = "FULL_OBJECT",
                    Value = await FileSystemProviderContext.CalculateChecksumFileAsync(tempCopyPath, srcMeta.Checksum.Algorithm, cancellationToken).ConfigureAwait(false)
                };
            }

            SemaphoreSlim bucketLock = _Context.GetBucketLock(destBucket);
            await bucketLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                string destPath = _Context.GetObjectPathForWrite(destBucket, destKey);
                string? destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                await _Context.CommitObjectAsync(tempCopyPath, destPath, destMeta, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                bucketLock.Release();
            }

            return new CopyObjectResult(destMeta.ETag, destMeta.LastModified);
        }
        finally
        {
            _Context.DeleteFileIfExists(tempCopyPath);
        }
    }

    private static void RejectServerSideEncryption(
        string? serverSideEncryption,
        string? serverSideEncryptionCustomerAlgorithm,
        string? serverSideEncryptionCustomerKey,
        string? serverSideEncryptionCustomerKeyMd5,
        string? serverSideEncryptionAwsKmsKeyId)
    {
        if (!string.IsNullOrEmpty(serverSideEncryption) ||
            !string.IsNullOrEmpty(serverSideEncryptionCustomerAlgorithm) ||
            !string.IsNullOrEmpty(serverSideEncryptionCustomerKey) ||
            !string.IsNullOrEmpty(serverSideEncryptionCustomerKeyMd5) ||
            !string.IsNullOrEmpty(serverSideEncryptionAwsKmsKeyId))
        {
            throw new S3Exception(new Error(ErrorCode.NotImplemented,
                "Server-side encryption is not supported by the filesystem backend."));
        }
    }

    private static void RejectUnsupportedVersionId(string? versionId)
    {
        if (!string.IsNullOrEmpty(versionId) && !string.Equals(versionId, "null", StringComparison.Ordinal))
            throw new S3Exception(new Error(ErrorCode.NoSuchVersion));
    }
}
