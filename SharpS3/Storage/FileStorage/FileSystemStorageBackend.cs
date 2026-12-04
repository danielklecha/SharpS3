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

/// <summary>
/// Persistent disk-based S3 storage backend storing buckets as directories
/// and objects as files with streaming I/O.
/// </summary>
public partial class FileSystemStorageBackend : IS3StorageBackend
{
    /// <inheritdoc />
    public IS3StorageBackendListingLimits ListingLimits => _BucketOperations;
    /// <inheritdoc />
    public IS3StorageCapabilities? StorageCapabilities => null;
    /// <inheritdoc />
    public IS3ObjectLockBackend? ObjectLock => null;
    /// <inheritdoc />
    public IS3ChecksumPutBackend ChecksumPut => _ObjectOperations;
    /// <inheritdoc />
    public IS3MultipartChecksumBackend MultipartChecksums => _MultipartOperations;

    /// <inheritdoc />
    public IS3MultipartUploadOptionsBackend MultipartUploadOptions => _MultipartOperations;
    /// <inheritdoc />
    public IS3ObjectRestoreBackend? ObjectRestore => null;

    private readonly FileSystemProviderContext _Context;
    private readonly BucketMetadataOperations _BucketMetadata;
    private readonly BucketOperations _BucketOperations;
    private readonly ObjectMetadataOperations _ObjectMetadata;
    private readonly MultipartOperations _MultipartOperations;
    private readonly ObjectOperations _ObjectOperations;

    /// <summary>
    /// Gets the dictionary of active writes currently in progress.
    /// </summary>
    internal ConcurrentDictionary<string, ActiveWriteState> ActiveWrites => _Context._ActiveWrites;
    internal string GetStagingDirectory(string uploadId) => _Context.GetStagingDirectory(uploadId);
    internal string GetBucketPath(string bucket) => _Context.GetBucketPath(bucket);
    internal string GetObjectPath(string bucket, string? key) => _Context.GetObjectPath(bucket, key);
    internal bool IsIncludedDirectory(string path) => _Context.IsIncludedDirectory(path);
    internal BucketMetadata ReadBucketMeta(string path) => _Context.ReadBucketMeta(path);
    internal void WriteBucketMeta(string path, BucketMetadata metadata) => _Context.WriteBucketMeta(path, metadata);
    internal Task WriteBucketMetaAsync(string path, BucketMetadata metadata, CancellationToken cancellationToken = default) =>
        _Context.WriteBucketMetaAsync(path, metadata, cancellationToken);
    internal FileMetadata? ReadMeta(string path) => _Context.ReadMeta(path);
    internal void WriteMeta(string path, FileMetadata metadata) => _Context.WriteMeta(path, metadata);
    internal Task WriteMetaAsync(string path, FileMetadata metadata, CancellationToken cancellationToken = default) =>
        _Context.WriteMetaAsync(path, metadata, cancellationToken);
    internal Task<string> WriteStreamToFileWithEtagAsync(string path, Stream data, long contentLength, CancellationToken cancellationToken) =>
        _Context.WriteStreamToFileWithEtagAsync(path, data, contentLength, cancellationToken);
    internal void PruneEmptyParentDirectories(string bucket, string path, string key) =>
        _Context.PruneEmptyParentDirectories(bucket, path, key);

    /// <summary>
    /// Default S3 owner for listings.
    /// </summary>
    public Owner DefaultOwner { get => _Context.DefaultOwner; set => _Context.DefaultOwner = value; }

    /// <summary>
    /// When true, verifies that each part's ETag specified in CompleteMultipartUpload matches the uploaded part's ETag.
    /// Enabled by default to match Amazon S3 semantics.
    /// </summary>
    public bool ValidatePartETags { get => _Context.ValidatePartETags; set => _Context.ValidatePartETags = value; }

    /// <summary>
    /// Optional action invoked when deleting an empty directory during parent directory pruning.
    /// Defaults to null, in which case <see cref="Directory.Delete(string)"/> is used.
    /// </summary>
    internal Action<string>? DirectoryDeleter { get => _Context.DirectoryDeleter; set => _Context.DirectoryDeleter = value; }

    /// <summary>
    /// Optional action invoked when deleting recursive staging directories.
    /// Defaults to null, in which case <see cref="Directory.Delete(string, bool)"/> is used.
    /// </summary>
    internal Action<string, bool>? RecursiveDirectoryDeleter { get => _Context.RecursiveDirectoryDeleter; set => _Context.RecursiveDirectoryDeleter = value; }

    /// <summary>
    /// Optional action invoked when deleting a file during cleanup or deletion.
    /// Defaults to null, in which case <see cref="File.Delete(string)"/> is used.
    /// </summary>
    internal Action<string>? FileDeleter { get => _Context.FileDeleter; set => _Context.FileDeleter = value; }
    internal Action? RollbackFailure { get => _Context.RollbackFailure; set => _Context.RollbackFailure = value; }

    internal static bool IsTransientFileLockException(Exception ex)
    {
        return ex is IOException || ex is UnauthorizedAccessException;
    }

    /// <summary>
    /// Atomically replaces or moves the source temporary file to the destination path with retry logic
    /// to handle transient Windows sharing violations.
    /// </summary>
    internal static void AtomicReplaceFile(string sourceTempPath, string destinationPath)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (File.Exists(destinationPath))
                {
                    File.Replace(sourceTempPath, destinationPath, null);
                    return;
                }
                else
                {
                    File.Move(sourceTempPath, destinationPath);
                    return;
                }
            }
            catch (Exception ex) when (IsTransientFileLockException(ex) && attempt < 4)
            {
                Thread.Sleep(10 * (attempt + 1));
            }
        }
    }

    /// <summary>
    /// Initializes a new instance with separate storage and upload staging directories.
    /// </summary>
    /// <param name="rootDirectory">Directory containing the buckets.</param>
    /// <param name="uploadsDirectory">Directory for temporary uploads and backups, on the same filesystem as the storage root.</param>
    public FileSystemStorageBackend(string rootDirectory, string uploadsDirectory)
        : this(rootDirectory, uploadsDirectory, null)
    {
    }

    internal FileSystemStorageBackend(
        string rootDirectory,
        string uploadsDirectory,
        Action<string>? beforeCommitRecovery)
    {
        _Context = new FileSystemProviderContext(rootDirectory, uploadsDirectory, beforeCommitRecovery);
        _BucketMetadata = new BucketMetadataOperations(_Context);
        _BucketOperations = new BucketOperations(_Context);
        _ObjectMetadata = new ObjectMetadataOperations(_Context);
        _MultipartOperations = new MultipartOperations(_Context);
        _ObjectOperations = new ObjectOperations(_Context);
    }

    /// <summary>
    /// Checks whether the specified file or bucket name matches a Windows-reserved device name.
    /// </summary>
    internal static bool IsWindowsReservedName(string name) =>
        FileSystemPathResolver.IsWindowsReservedName(name);

    /// <summary>
    /// Validates the format and safety of a multipart upload identifier.
    /// </summary>
    internal static void ValidateUploadId(string uploadId) =>
        FileSystemPathResolver.ValidateUploadId(uploadId);

    /// <summary>
    /// Checks whether the specified directory is empty, ignoring internal S3 metadata files.
    /// </summary>
    internal static bool IsEmptyDirectory(string dirPath) => FileSystemPathResolver.IsEmptyDirectory(dirPath);

    internal static Error CreateDeleteError(Exception exception, string key, string versionId)
    {
        var s3Exception = exception as S3Exception;
        var error = new Error(
            s3Exception?.Error?.Code ?? ErrorCode.InternalError,
            exception.Message)
        {
            Key = key,
            VersionId = versionId
        };
        return error;
    }

    internal static bool TryGetStoredVersionId(FileMetadata? metadata, out string? versionId)
    {
        versionId = null;
        if (metadata?.UserMetadata is not { } userMetadata)
            return false;

        return userMetadata.TryGetValue("x-amz-version-id", out versionId);
    }

}


