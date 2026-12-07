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

internal sealed class FileSystemProviderContext
{
    private const string CommitExtension = ".s3commit";
    // Striped locks are shared by all backend instances.
    private const int LockStripes = 128;
    private static readonly SemaphoreSlim[] _PathLocks = Enumerable.Range(0, LockStripes).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private static readonly SemaphoreSlim[] _UploadLocks = Enumerable.Range(0, LockStripes).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private static string NormalizeDirectory(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string root = Path.GetPathRoot(fullPath)!;
        return fullPath.Length > root.Length
            ? fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : fullPath;
    }

    private static bool IsSameOrDescendant(string path, string parent, StringComparison comparison)
    {
        string prefix = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return string.Equals(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                   parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), comparison) ||
               path.StartsWith(prefix, comparison);
    }

    private static void ValidateDirectoryComponents(string path)
    {
        string? current = path;
        while (!string.IsNullOrEmpty(current))
        {
            FileSystemPathResolver.ThrowIfReparsePoint(current);
            current = Path.GetDirectoryName(current);
        }
    }

    internal static async Task<string> CalculateChecksumFileAsync(string path, string algorithm, CancellationToken cancellationToken)
    {
        using var calculator = new ChecksumCalculator(algorithm);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] buffer = new byte[81920];
        int count;
        while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) != 0)
            calculator.Append(buffer, 0, count);
        return calculator.GetBase64();
    }

    internal readonly string _RootDirectory;
    private readonly string _UploadsDirectory;
    internal readonly ConcurrentDictionary<string, UploadState> _ActiveUploads = new(StringComparer.Ordinal);
    internal readonly ConcurrentDictionary<string, ActiveWriteState> _ActiveWrites = new(StringComparer.Ordinal);
    internal Owner DefaultOwner { get; set; } = new("filesystem-owner-id", "filesystem");
    internal bool ValidatePartETags { get; set; } = true;
    internal Action<string>? DirectoryDeleter { get; set; }
    internal Action<string, bool>? RecursiveDirectoryDeleter { get; set; }
    internal Action<string>? FileDeleter { get; set; }
    internal Action? RollbackFailure { get; set; }
    internal Action<string>? BeforeCommitRecovery { get; set; }


    internal string UploadsDirectory
    {
        get
        {
            ValidateDirectoryComponents(_UploadsDirectory);
            return _UploadsDirectory;
        }
    }

    private SemaphoreSlim GetPathLock(string path)
    {
        uint hash = (uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path);
        return _PathLocks[hash % LockStripes];
    }

/// <summary>
    /// Lock guarding an object's data file and its metadata sidecar together, so readers never observe
    /// data from one write paired with metadata from another.
    /// </summary>
    internal SemaphoreSlim GetObjectLock(string objectPath) => GetPathLock(objectPath);

    internal SemaphoreSlim GetBucketLock(string bucket) => FileSystemBucketLocks.Get(GetBucketPath(bucket));

    internal SemaphoreSlim GetUploadLock(string stagingDir)
    {
        uint hash = (uint)StringComparer.OrdinalIgnoreCase.GetHashCode(stagingDir);
        return _UploadLocks[hash % LockStripes];
    }


    internal void DeleteFileIfExists(string filePath)
    {
        try
        {
            if (FileDeleter != null)
            {
                FileDeleter(filePath);
            }
            else if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch
        {
        }
    }

    internal void DeleteEmptyDirectory(string dirPath)
    {
        if (DirectoryDeleter != null)
        {
            DirectoryDeleter(dirPath);
        }
        else
        {
            Directory.Delete(dirPath);
        }
    }

    internal void DeleteStagingDirectory(string stagingDir)
    {
        if (RecursiveDirectoryDeleter != null)
        {
            RecursiveDirectoryDeleter(stagingDir, true);
        }
        else
        {
            Directory.Delete(stagingDir, true);
        }
    }

    internal void DeleteStoredFileIfExists(string filePath)
    {
        if (FileDeleter != null)
            FileDeleter(filePath);
        else if (File.Exists(filePath))
            File.Delete(filePath);
    }


    internal FileSystemProviderContext(
    string rootDirectory,
    string uploadsDirectory,
    Action<string>? beforeCommitRecovery = null)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory)) throw new ArgumentNullException(nameof(rootDirectory));
        if (string.IsNullOrWhiteSpace(uploadsDirectory)) throw new ArgumentNullException(nameof(uploadsDirectory));

        _RootDirectory = NormalizeDirectory(rootDirectory);
        _UploadsDirectory = NormalizeDirectory(uploadsDirectory);
        BeforeCommitRecovery = beforeCommitRecovery;

        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        if (IsSameOrDescendant(_RootDirectory, _UploadsDirectory, comparison) ||
            IsSameOrDescendant(_UploadsDirectory, _RootDirectory, comparison))
            throw new ArgumentException("Storage and upload directories must not overlap.", nameof(uploadsDirectory));

        ValidateDirectoryComponents(_RootDirectory);
        ValidateDirectoryComponents(_UploadsDirectory);
        Directory.CreateDirectory(_RootDirectory);
        Directory.CreateDirectory(_UploadsDirectory);
        ValidateDirectoryComponents(_RootDirectory);
        ValidateDirectoryComponents(_UploadsDirectory);
        RecoverIncompleteCommits();
        VerifyAtomicReplacement();
        IsCaseInsensitive = ProbeCaseInsensitivity();
    }

    /// <summary>
    /// Gets whether the storage filesystem matches names case-insensitively (Windows, default macOS). Object keys
    /// are case-sensitive in S3, so such filesystems need explicit collision checks.
    /// </summary>
    internal bool IsCaseInsensitive { get; }

    private bool ProbeCaseInsensitivity()
    {
        string name = "SharpS3Case" + Guid.NewGuid().ToString("N") + ".probe";
        string probe = Path.Combine(_RootDirectory, name);
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            return File.Exists(Path.Combine(_RootDirectory, name.ToUpperInvariant()));
        }
        finally
        {
            if (File.Exists(probe)) File.Delete(probe);
        }
    }

    /// <summary>
    /// Returns false when an existing path component differs from the requested name only by case, meaning the
    /// path actually belongs to a different object key.
    /// </summary>
    private bool HasExactCase(string bucketPath, string path)
    {
        var pending = new Stack<string>();
        string? current = path;
        while (IsCaseInsensitive &&
               !string.IsNullOrEmpty(current) &&
               current!.Length > bucketPath.Length)
        {
            pending.Push(current);
            current = Path.GetDirectoryName(current);
        }

        while (pending.Count > 0)
        {
            string component = pending.Pop();
            string? parent = Path.GetDirectoryName(component);
            string name = Path.GetFileName(component);
            if (parent != null && Directory.Exists(parent))
            {
                string? actual = Directory.EnumerateFileSystemEntries(parent, name).Select(Path.GetFileName).FirstOrDefault();
                if (actual != null && !string.Equals(actual, name, StringComparison.Ordinal))
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Resolves an object path for writing and rejects keys the directory-based layout cannot represent alongside
    /// existing keys: a key below an existing object ("a/b" when "a" exists), an object over an existing prefix
    /// ("a" when "a/..." exists), or a key differing only by case from an existing key on case-insensitive filesystems.
    /// </summary>
    internal string GetObjectPathForWrite(string bucket, string key)
    {
        string path = FileSystemPathResolver.GetObjectPath(_RootDirectory, bucket, key);
        string bucketPath = GetBucketPath(bucket);
        string target = FileSystemPathResolver.GetTargetPath(path, key);

        if (!HasExactCase(bucketPath, target))
            throw KeyConflict(key, "an existing key differs only by letter case and this filesystem is case-insensitive");

        string? ancestor = Path.GetDirectoryName(target);
        while (!string.IsNullOrEmpty(ancestor) && ancestor!.Length > bucketPath.Length)
        {
            if (File.Exists(ancestor))
                throw KeyConflict(key, "a parent path segment is already stored as an object");
            ancestor = Path.GetDirectoryName(ancestor);
        }

        if (FileSystemPathResolver.IsDirectoryKey(key) ? File.Exists(target) : Directory.Exists(target))
            throw KeyConflict(key, "the key is already used as both an object and a prefix");
        return path;
    }

    private static S3Exception KeyConflict(string key, string reason) =>
        new(new Error(ErrorCode.InvalidRequest,
            $"The filesystem backend cannot store key '{key}': {reason}."));


    private void VerifyAtomicReplacement()
    {
        string name = Guid.NewGuid().ToString("N") + ".probe";
        string source = Path.Combine(_UploadsDirectory, name);
        string destination = Path.Combine(_RootDirectory, name);
        try
        {
            using (new FileStream(source, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            using (new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            VerifyAtomicReplacement(source, destination);
        }
        finally
        {
            File.Delete(source);
            File.Delete(destination);
        }
    }

    internal static void VerifyAtomicReplacement(string source, string destination)
    {
        VerifyAtomicReplacement(source, destination, () => File.Replace(source, destination, null));
    }

    internal static void VerifyAtomicReplacement(string source, string destination, Action replace)
    {
        Exception? lastFailure = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                replace();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastFailure = ex;
                if (ex is IOException && attempt < 3)
                    Thread.Sleep(25);
                else
                    break;
            }
        }
        throw new IOException(
            "Storage and upload directories must support atomic file replacement on the same filesystem.",
            lastFailure);
    }


    /// <summary>
    /// Resolves the filesystem path to the staging directory for the specified upload ID.
    /// </summary>
    internal string GetStagingDirectory(string uploadId) =>
        FileSystemPathResolver.GetStagingDirectory(UploadsDirectory, uploadId);

    /// <summary>
    /// Resolves and validates the filesystem path for the specified bucket name.
    /// </summary>
    internal string GetBucketPath(string bucket) =>
        FileSystemPathResolver.GetBucketPath(_RootDirectory, bucket);

    /// <summary>
    /// Resolves and validates the filesystem path for an object in the specified bucket.
    /// </summary>
    internal string GetObjectPath(string bucket, string? key)
    {
        string path = FileSystemPathResolver.GetObjectPath(_RootDirectory, bucket, key);
        // A path that only matches another key case-insensitively does not belong to this key.
        if (IsCaseInsensitive && !string.IsNullOrEmpty(key) &&
            !HasExactCase(GetBucketPath(bucket), FileSystemPathResolver.GetTargetPath(path, key)))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        return path;
    }

    internal string GetMetaPath(string objectPath) => objectPath + ".s3meta.xml";
    private string GetBucketMetaPath(string bPath) => Path.Combine(bPath, ".s3bucket.xml");

    /// <summary>
    /// Reads and deserializes bucket metadata from disk.
    /// </summary>
    internal BucketMetadata ReadBucketMeta(string bPath)
    {
        string metaPath = GetBucketMetaPath(bPath);
        if (!File.Exists(metaPath))
            return new BucketMetadata();
        FileSystemPathResolver.ThrowIfReparsePoint(metaPath);
        try
        {
            string xml = File.ReadAllText(metaPath);
            return SerializationHelper.DeserializeXml<BucketMetadata>(xml);
        }
        catch (Exception ex)
        {
            throw new S3Exception(new Error(ErrorCode.InternalError, "Bucket metadata could not be read."), ex);
        }
    }

    /// <summary>
    /// Serializes and writes bucket metadata to disk asynchronously.
    /// </summary>
    internal async Task WriteBucketMetaAsync(string bPath, BucketMetadata meta, CancellationToken cancellationToken = default)
    {
        var pathLock = GetPathLock(GetBucketMetaPath(bPath));
        await pathLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WriteBucketMetaCore(bPath, meta);
        }
        finally
        {
            pathLock.Release();
        }
    }

    private void WriteBucketMetaCore(string bPath, BucketMetadata meta)
    {
        string metaPath = GetBucketMetaPath(bPath);
        string tempMetaPath = metaPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string xml = SerializationHelper.SerializeXml(meta, false);
            File.WriteAllText(tempMetaPath, xml);

            FileSystemPathResolver.ThrowIfReparsePoint(metaPath);
            FileSystemStorageBackend.AtomicReplaceFile(tempMetaPath, metaPath);
        }
        finally
        {
            DeleteFileIfExists(tempMetaPath);
        }
    }

    internal async Task UpdateBucketMetaAsync(
        string bPath,
        Action<BucketMetadata> update,
        CancellationToken cancellationToken)
    {
        var pathLock = GetPathLock(GetBucketMetaPath(bPath));
        await pathLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var meta = ReadBucketMeta(bPath);
            update(meta);
            WriteBucketMetaCore(bPath, meta);
        }
        finally
        {
            pathLock.Release();
        }
    }

    /// <summary>
    /// Serializes and writes bucket metadata to disk.
    /// </summary>
    internal void WriteBucketMeta(string bPath, BucketMetadata meta) =>
        WriteBucketMetaAsync(bPath, meta, CancellationToken.None).GetAwaiter().GetResult();


    /// <summary>
    /// Determines whether the specified directory should be included in object listings.
    /// </summary>
    internal bool IsIncludedDirectory(string dirPath) => FileSystemPathResolver.IsIncludedDirectory(dirPath);

    internal bool ObjectExists(string path, string key)
    {
        if (FileSystemPathResolver.IsDirectoryKey(key) || (!File.Exists(path) && Directory.Exists(path)))
        {
            string dirPath = FileSystemPathResolver.GetTargetPath(path, key);
            return Directory.Exists(dirPath);
        }
        return File.Exists(path);
    }

    internal string EnsureBucketExists(string bucket)
    {
        string bPath = GetBucketPath(bucket);
        if (!Directory.Exists(bPath))
            throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
        return bPath;
    }

    internal (string Path, string TargetPath) EnsureObjectExists(string bucket, string key)
    {
        string path = GetObjectPath(bucket, key);
        if (!ObjectExists(path, key))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));
        return (path, FileSystemPathResolver.GetTargetPath(path, key));
    }

    /// <summary>
    /// Reads and deserializes object file metadata from disk.
    /// </summary>
    internal FileMetadata? ReadMeta(string objectPath)
    {
        string metaPath = GetMetaPath(objectPath);
        if (!File.Exists(metaPath)) return null;
        FileSystemPathResolver.ThrowIfReparsePoint(metaPath);

        try
        {
            string xml = File.ReadAllText(metaPath);
            return SerializationHelper.DeserializeXml<FileMetadata>(xml);
        }
        catch (Exception ex)
        {
            throw new S3Exception(new Error(ErrorCode.InternalError, "Object metadata could not be read."), ex);
        }
    }

    /// <summary>
    /// Serializes and writes object file metadata to disk asynchronously.
    /// </summary>
    internal async Task WriteMetaAsync(string objectPath, FileMetadata meta, CancellationToken cancellationToken = default)
    {
        var pathLock = GetObjectLock(objectPath);
        await pathLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WriteMetaCore(objectPath, meta);
        }
        finally
        {
            pathLock.Release();
        }
    }

    internal async Task CommitDirectoryMarkerAsync(string directoryPath, FileMetadata metadata, CancellationToken cancellationToken)
    {
        bool existed = Directory.Exists(directoryPath);
        Directory.CreateDirectory(directoryPath);
        try
        {
            await WriteMetaAsync(directoryPath, metadata, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception commitException)
        {
            if (!existed)
            {
                try
                {
                    DeleteEmptyDirectory(directoryPath);
                }
                catch (Exception rollbackException)
                {
                    throw new AggregateException("Directory marker commit and rollback failed.", commitException, rollbackException);
                }
            }
            throw;
        }
    }

    internal async Task CommitObjectAsync(string tempPath, string objectPath, FileMetadata metadata, CancellationToken cancellationToken)
    {
        string dataBackupPath = Path.Combine(UploadsDirectory, Guid.NewGuid().ToString("N") + ".object.bak");
        string metadataPath = GetMetaPath(objectPath);
        string metadataBackupPath = Path.Combine(UploadsDirectory, Guid.NewGuid().ToString("N") + ".metadata.bak");
        string tempMetadataPath = Path.Combine(UploadsDirectory, Guid.NewGuid().ToString("N") + ".metadata.tmp");
        string commitPath = Path.Combine(UploadsDirectory, Guid.NewGuid().ToString("N") + CommitExtension);
        var pathLock = GetObjectLock(objectPath);
        bool pathAcquired = false;
        bool transactionCommitted = false;
        ObjectCommitRecord? commit = null;
        try
        {
            await pathLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            pathAcquired = true;

            File.WriteAllText(tempMetadataPath, SerializationHelper.SerializeXml(metadata, false));
            commit = new ObjectCommitRecord(
                objectPath,
                metadataPath,
                dataBackupPath,
                metadataBackupPath,
                File.Exists(objectPath),
                File.Exists(metadataPath));
            WriteCommitRecord(commitPath, commit.Value, committed: false);

            ReplaceTransactionFile(tempPath, objectPath, dataBackupPath, commit.Value.ObjectExisted);
            ReplaceTransactionFile(tempMetadataPath, metadataPath, metadataBackupPath, commit.Value.MetadataExisted);
            WriteCommitRecord(commitPath, commit.Value, committed: true);
            transactionCommitted = true;

            DeleteFileIfExists(dataBackupPath);
            DeleteFileIfExists(metadataBackupPath);
            File.Delete(commitPath);
        }
        catch (Exception commitException)
        {
            if (commit.HasValue && !transactionCommitted)
            {
                try
                {
                    RollbackFailure?.Invoke();
                    RecoverPreparedCommit(commit.Value);
                    if (File.Exists(commitPath))
                        File.Delete(commitPath);
                }
                catch (Exception rollbackException)
                {
                    throw new AggregateException(
                        $"Object commit and rollback failed; transaction record is {commitPath}.",
                        commitException, rollbackException);
                }
            }
            throw;
        }
        finally
        {
            if (pathAcquired)
                pathLock.Release();
            DeleteFileIfExists(tempPath);
            DeleteFileIfExists(tempMetadataPath);
        }
    }

    private static void ReplaceTransactionFile(
        string source,
        string destination,
        string backup,
        bool destinationExisted)
    {
        FileSystemPathResolver.ThrowIfReparsePoint(destination);
        if (destinationExisted)
            File.Replace(source, destination, backup);
        else
            FileSystemStorageBackend.AtomicReplaceFile(source, destination);
    }

    private void RecoverIncompleteCommits()
    {
        foreach (string commitPath in Directory.EnumerateFiles(_UploadsDirectory, "*" + CommitExtension, SearchOption.TopDirectoryOnly))
        {
            ObjectCommitRecord record = ReadCommitRecord(commitPath);
            SemaphoreSlim pathLock = GetObjectLock(record.ObjectPath);
            pathLock.Wait();
            try
            {
                BeforeCommitRecovery?.Invoke(commitPath);
                if (!File.Exists(commitPath))
                    continue;
                record = ReadCommitRecord(commitPath);
                if (record.Committed)
                {
                    if (!File.Exists(record.ObjectPath) || !File.Exists(record.MetadataPath))
                        throw new IOException($"Committed object transaction '{commitPath}' is incomplete.");
                    DeleteFileIfExists(record.DataBackupPath);
                    DeleteFileIfExists(record.MetadataBackupPath);
                }
                else
                {
                    RecoverPreparedCommit(record);
                }
                File.Delete(commitPath);
            }
            finally
            {
                pathLock.Release();
            }
        }
    }

    private static void RecoverPreparedCommit(ObjectCommitRecord record)
    {
        RestoreTransactionFile(record.ObjectPath, record.DataBackupPath, record.ObjectExisted);
        RestoreTransactionFile(record.MetadataPath, record.MetadataBackupPath, record.MetadataExisted);
    }

    private static void RestoreTransactionFile(string destination, string backup, bool existed)
    {
        if (existed)
        {
            if (File.Exists(backup))
                FileSystemStorageBackend.AtomicReplaceFile(backup, destination);
        }
        else if (File.Exists(destination))
        {
            File.Delete(destination);
        }
    }

    private void WriteCommitRecord(string commitPath, ObjectCommitRecord record, bool committed)
    {
        string tempPath = commitPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string[] lines =
            {
                committed ? "committed" : "prepared",
                EncodeCommitPath(record.ObjectPath),
                EncodeCommitPath(record.MetadataPath),
                EncodeCommitPath(record.DataBackupPath),
                EncodeCommitPath(record.MetadataBackupPath),
                record.ObjectExisted ? "1" : "0",
                record.MetadataExisted ? "1" : "0"
            };
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
                       FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                foreach (string line in lines)
                    writer.WriteLine(line);
            }
            FileSystemStorageBackend.AtomicReplaceFile(tempPath, commitPath);
        }
        finally
        {
            DeleteFileIfExists(tempPath);
        }
    }

    private ObjectCommitRecord ReadCommitRecord(string commitPath)
    {
        string[] lines = File.ReadAllLines(commitPath);
        if (lines.Length != 7 ||
            (lines[0] != "prepared" && lines[0] != "committed") ||
            (lines[5] != "0" && lines[5] != "1") ||
            (lines[6] != "0" && lines[6] != "1"))
            throw new IOException($"Object transaction record '{commitPath}' is invalid.");

        var record = new ObjectCommitRecord(
            DecodeCommitPath(lines[1]),
            DecodeCommitPath(lines[2]),
            DecodeCommitPath(lines[3]),
            DecodeCommitPath(lines[4]),
            lines[5] == "1",
            lines[6] == "1",
            lines[0] == "committed");
        ValidateCommitRecordPaths(record);
        return record;
    }

    private void ValidateCommitRecordPaths(ObjectCommitRecord record)
    {
        if (!IsSameOrDescendant(record.ObjectPath, _RootDirectory, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(record.ObjectPath, _RootDirectory, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(record.MetadataPath, record.ObjectPath + ".s3meta.xml", StringComparison.OrdinalIgnoreCase) ||
            !IsSameOrDescendant(record.DataBackupPath, _UploadsDirectory, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(record.DataBackupPath, _UploadsDirectory, StringComparison.OrdinalIgnoreCase) ||
            !record.DataBackupPath.EndsWith(".object.bak", StringComparison.OrdinalIgnoreCase) ||
            !IsSameOrDescendant(record.MetadataBackupPath, _UploadsDirectory, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(record.MetadataBackupPath, _UploadsDirectory, StringComparison.OrdinalIgnoreCase) ||
            !record.MetadataBackupPath.EndsWith(".metadata.bak", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Object transaction record contains paths outside the configured storage directories.");
    }

    private static string EncodeCommitPath(string path) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.GetFullPath(path)));

    private static string DecodeCommitPath(string encoded)
    {
        try
        {
            return Path.GetFullPath(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException or NotSupportedException)
        {
            throw new IOException("Object transaction record contains an invalid path.", ex);
        }
    }

    private readonly struct ObjectCommitRecord
    {
        public ObjectCommitRecord(
            string objectPath,
            string metadataPath,
            string dataBackupPath,
            string metadataBackupPath,
            bool objectExisted,
            bool metadataExisted,
            bool committed = false)
        {
            ObjectPath = objectPath;
            MetadataPath = metadataPath;
            DataBackupPath = dataBackupPath;
            MetadataBackupPath = metadataBackupPath;
            ObjectExisted = objectExisted;
            MetadataExisted = metadataExisted;
            Committed = committed;
        }

        public string ObjectPath { get; }
        public string MetadataPath { get; }
        public string DataBackupPath { get; }
        public string MetadataBackupPath { get; }
        public bool ObjectExisted { get; }
        public bool MetadataExisted { get; }
        public bool Committed { get; }
    }

    private void WriteMetaCore(string objectPath, FileMetadata meta)
    {
        string metaPath = GetMetaPath(objectPath);
        string tempMetaPath = metaPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string xml = SerializationHelper.SerializeXml(meta, false);
            File.WriteAllText(tempMetaPath, xml);

            FileSystemPathResolver.ThrowIfReparsePoint(metaPath);
            FileSystemStorageBackend.AtomicReplaceFile(tempMetaPath, metaPath);
        }
        finally
        {
            DeleteFileIfExists(tempMetaPath);
        }
    }

    internal async Task UpdateMetaAsync(
        string objectPath,
        Action<FileMetadata> update,
        CancellationToken cancellationToken)
    {
        var pathLock = GetObjectLock(objectPath);
        await pathLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var meta = ReadMeta(objectPath) ?? new FileMetadata();
            update(meta);
            WriteMetaCore(objectPath, meta);
        }
        finally
        {
            pathLock.Release();
        }
    }

    /// <summary>
    /// Serializes and writes object file metadata to disk.
    /// </summary>
    internal void WriteMeta(string objectPath, FileMetadata meta) =>
        WriteMetaAsync(objectPath, meta, CancellationToken.None).GetAwaiter().GetResult();

    internal UploadState? GetUploadState(string uploadId, string stagingDir, bool cacheRecovered = true, bool requireValidState = false)
    {
        if (_ActiveUploads.TryGetValue(uploadId, out var cached))
            return cached;

        string infoPath = GetStagingInfoPath(stagingDir);
        UploadState? recovered = TryReadAndParseUploadInfo(infoPath, uploadId);
        if (recovered != null)
        {
            if (cacheRecovered)
                _ActiveUploads[uploadId] = recovered;
            return recovered;
        }

        if (requireValidState)
            throw new InvalidDataException($"Multipart upload '{uploadId}' has missing or invalid metadata.");
        return null;
    }

    private static string GetStagingInfoPath(string stagingDir) =>
        Path.Combine(stagingDir, ".uploadinfo");

    private static UploadState? TryReadAndParseUploadInfo(string infoPath, string uploadId)
    {
        if (!File.Exists(infoPath))
            return null;

        FileSystemPathResolver.ThrowIfReparsePoint(infoPath);
        string[] lines = File.ReadAllLines(infoPath);
        return ParseUploadInfoLines(lines, uploadId);
    }

    private static UploadState? ParseUploadInfoLines(string[] lines, string uploadId)
    {
        if (lines.Length < 2 || lines[0].Length == 0 || lines[1].Length == 0)
            return null;

        string rawBucket = lines[0].Trim();
        string rawKey = lines[1].Trim();

        var recovered = new UploadState
        {
            UploadId = uploadId,
            Bucket = Uri.UnescapeDataString(rawBucket),
            Key = Uri.UnescapeDataString(rawKey)
        };

        if (lines.Length >= 3 &&
            DateTime.TryParse(lines[2].Trim(), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out DateTime initiated))
        {
            recovered.Initiated = initiated;
        }

        ValidateChecksumMetadata(lines, uploadId);

        if (lines.Length >= 5)
        {
            try { recovered.ChecksumOptions = new MultipartChecksumOptions(lines[3], lines[4]); }
            catch (S3Exception ex) { throw new InvalidDataException($"Multipart upload '{uploadId}' has invalid checksum metadata.", ex); }
        }

        return recovered;
    }

    private static void ValidateChecksumMetadata(string[] lines, string uploadId)
    {
        if (lines.Length == 4 || (lines.Length >= 5 && (string.IsNullOrEmpty(lines[3]) || string.IsNullOrEmpty(lines[4]))))
            throw new InvalidDataException($"Multipart upload '{uploadId}' has invalid checksum metadata.");
    }

    /// <summary>
    /// Streams data to a file on disk while calculating its MD5 ETag concurrently.
    /// </summary>
    internal async Task<string> WriteStreamToFileWithEtagAsync(string filePath, Stream data, long contentLength, CancellationToken cancellationToken)
    {
        if (contentLength < 0)
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Content length cannot be negative."));
        string etag;
        _ActiveWrites[filePath] = new ActiveWriteState { FilePath = filePath };
        try
        {
            using (var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 81920, useAsync: true))
            using (var md5 = MD5.Create())
            using (var cryptoStream = new CryptoStream(fs, md5, CryptoStreamMode.Write))
            {
                if (contentLength > 0)
                {
                    byte[] buffer = new byte[81920];
                    long remaining = contentLength;
                    while (remaining > 0)
                    {
                        int toRead = (int)Math.Min(buffer.Length, remaining);
                        int n = await data.ReadAsync(buffer, 0, toRead, cancellationToken).ConfigureAwait(false);
                        if (n <= 0)
                            throw new S3Exception(new Error(ErrorCode.IncompleteBody));
                        await cryptoStream.WriteAsync(buffer, 0, n, cancellationToken).ConfigureAwait(false);
                        remaining -= n;
                    }

                    if (remaining == 0)
                    {
                        // Trigger EOF check on wrapping verifying streams (e.g., Sha256PayloadVerifyingStream, Md5PayloadVerifyingStream)
                        // so that payload verification occurs before backend commit.
                        byte[] oneByte = new byte[1];
                        int extra = await data.ReadAsync(oneByte, 0, 1, cancellationToken).ConfigureAwait(false);
                        if (extra > 0)
                            throw new S3Exception(new Error(ErrorCode.EntityTooLarge));
                    }
                }
                else
                {
                    await data.CopyToAsync(cryptoStream, 81920, cancellationToken).ConfigureAwait(false);
                }

                cryptoStream.FlushFinalBlock();
                etag = "\"" + BitConverter.ToString(md5.Hash!).Replace("-", "").ToLowerInvariant() + "\"";
            }
        }
        catch
        {
            try
            {
                if (FileDeleter != null)
                {
                    FileDeleter(filePath);
                }
                else if (File.Exists(filePath))
                {
                    File.Delete(filePath);
                }
            }
            catch
            {
            }
            throw;
        }
        finally
        {
            _ActiveWrites.TryRemove(filePath, out _);
        }

        return etag;
    }
    /// <summary>
    /// Recursively deletes empty parent directories up to the bucket root after object deletion.
    /// </summary>
    internal void PruneEmptyParentDirectories(string bucket, string path, string key) =>
        FileSystemPathResolver.PruneEmptyParentDirectories(_RootDirectory, bucket, path, key, DirectoryDeleter != null ? DirectoryDeleter : DeleteEmptyDirectory);
}

