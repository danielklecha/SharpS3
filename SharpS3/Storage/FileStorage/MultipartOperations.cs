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

internal sealed class MultipartOperations : IS3MultipartOperationProvider, IS3MultipartChecksumBackend, IS3MultipartUploadOptionsBackend
{
    private const string AttributesFileName = ".uploadattrs.xml";

    private readonly FileSystemProviderContext _Context;

    public MultipartOperations(FileSystemProviderContext context) => _Context = context;

    /// <inheritdoc />
    public Task<InitiateMultipartUploadResult> CreateMultipartUploadAsync(string bucket, string key, CancellationToken cancellationToken = default)
        => CreateMultipartUploadCoreAsync(bucket, key, null, cancellationToken);

    /// <inheritdoc />
    public Task<InitiateMultipartUploadResult> CreateMultipartUploadAsync(string bucket, string key,
        MultipartUploadOptions options, CancellationToken cancellationToken = default)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (options.LegalHold != null || options.Retention != null)
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "Object Lock is not supported by the filesystem backend."));
        var attributes = new FileMetadata
        {
            ContentType = string.IsNullOrEmpty(options.ContentType) ? Constants.ContentTypeOctetStream : options.ContentType!,
            UserMetadata = options.Metadata == null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(options.Metadata, StringComparer.OrdinalIgnoreCase),
            Acl = options.Acl,
            Tags = options.Tagging
        };
        return CreateMultipartUploadCoreAsync(bucket, key,
            options.Checksum == null ? null : new MultipartChecksumOptions(options.Checksum.Algorithm, options.Checksum.Type),
            cancellationToken, attributes);
    }

    /// <inheritdoc />
    public Task<InitiateMultipartUploadResult> CreateChecksumMultipartUploadAsync(string bucket, string key,
        MultipartChecksumOptions options, LegalHold? hold, Retention? retention, CancellationToken cancellationToken = default)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (hold != null || retention != null)
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "Object Lock is not supported by the filesystem backend."));
        return CreateMultipartUploadCoreAsync(bucket, key, new MultipartChecksumOptions(options.Algorithm, options.Type), cancellationToken);
    }

    private FileMetadata? ReadUploadAttributes(string stagingDir)
    {
        string path = Path.Combine(stagingDir, AttributesFileName);
        if (!File.Exists(path)) return null;
        FileSystemPathResolver.ThrowIfReparsePoint(path);
        try
        {
            return SerializationHelper.DeserializeXml<FileMetadata>(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            throw new S3Exception(new Error(ErrorCode.InternalError, "Multipart upload attributes could not be read."), ex);
        }
    }

    private Task<InitiateMultipartUploadResult> CreateMultipartUploadCoreAsync(
        string bucket, string key, MultipartChecksumOptions? options, CancellationToken cancellationToken, FileMetadata? attributes = null)
    {
        SemaphoreSlim bucketLock = _Context.GetBucketLock(bucket);
        bucketLock.Wait(cancellationToken);
        try
        {
            _Context.EnsureBucketExists(bucket);
            if (string.IsNullOrWhiteSpace(key) || key.Trim('/').Length == 0)
                throw new S3Exception(new Error(ErrorCode.InvalidRequest));
            _Context.GetObjectPathForWrite(bucket, key);
            string uploadId = Guid.NewGuid().ToString("N");
            string stagingDir = _Context.GetStagingDirectory(uploadId);
            Directory.CreateDirectory(stagingDir);

            var upload = new UploadState
            {
                UploadId = uploadId,
                Bucket = bucket,
                Key = key,
                Initiated = DateTime.UtcNow,
                ChecksumOptions = options
            };

            string info = $"{Uri.EscapeDataString(bucket)}\n{Uri.EscapeDataString(key)}\n{upload.Initiated:O}";
            if (options != null) info += $"\n{options.Algorithm}\n{options.Type}";
            try
            {
                if (attributes != null)
                    File.WriteAllText(Path.Combine(stagingDir, AttributesFileName), SerializationHelper.SerializeXml(attributes, false));
                File.WriteAllText(Path.Combine(stagingDir, ".uploadinfo"), info);
                _Context._ActiveUploads[uploadId] = upload;
            }
            catch
            {
                _Context.DeleteStagingDirectory(stagingDir);
                throw;
            }

            var result = new InitiateMultipartUploadResult(bucket, key, uploadId);
            return Task.FromResult(result);
        }
        finally
        {
            bucketLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<string> UploadPartAsync(string bucket, string key, string uploadId, int partNumber, Stream data, long contentLength, CancellationToken cancellationToken = default)
        => (await UploadChecksumPartAsync(bucket, key, uploadId, partNumber, data, contentLength, null, cancellationToken).ConfigureAwait(false)).ETag;

    /// <inheritdoc />
    public async Task<Part> UploadChecksumPartAsync(string bucket, string key, string uploadId, int partNumber,
        Stream data, long contentLength, ObjectChecksum? verifiedChecksum, CancellationToken cancellationToken = default)
    {
        MultipartUploadRules.ValidatePartNumber(partNumber);

        string stagingDir = _Context.GetStagingDirectory(uploadId);
        SemaphoreSlim uploadLock = _Context.GetUploadLock(stagingDir);
        await uploadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(stagingDir)) throw new S3Exception(new Error(ErrorCode.NoSuchUpload));

            var upload = _Context.GetUploadState(uploadId, stagingDir);
            if (upload == null || !string.Equals(upload.Bucket, bucket, StringComparison.Ordinal) || !string.Equals(upload.Key, key, StringComparison.Ordinal))
            {
                throw new S3Exception(new Error(ErrorCode.NoSuchUpload));
            }

            if (upload.ChecksumOptions == null)
            {
                string partPath = Path.Combine(stagingDir, $"{partNumber}.part");
                string plainEtag = await _Context.WriteStreamToFileWithEtagAsync(partPath, data, contentLength, cancellationToken).ConfigureAwait(false);
                File.WriteAllText(partPath + ".etag", plainEtag);
                return new Part { PartNumber = partNumber, ETag = plainEtag, Size = new FileInfo(partPath).Length, LastModified = DateTime.UtcNow };
            }

            string id = Guid.NewGuid().ToString("N");
            string chunkName = $"{partNumber}.{id}.chunk";
            string chunkPath = Path.Combine(stagingDir, chunkName);
            string tempPath = Path.Combine(stagingDir, $"{partNumber}.{id}.tmp");
            string manifest = Path.Combine(stagingDir, $"{partNumber}.partinfo");
            string tempManifest = manifest + "." + id + ".tmp";
            string? previousChunk = File.Exists(manifest) ? ReadChecksumPart(stagingDir, partNumber, upload.ChecksumOptions).Path : null;
            bool published = false;
            try
            {
                string etag = await _Context.WriteStreamToFileWithEtagAsync(tempPath, data, contentLength, cancellationToken).ConfigureAwait(false);
                string value = await FileSystemProviderContext.CalculateChecksumFileAsync(tempPath, upload.ChecksumOptions.Algorithm, cancellationToken).ConfigureAwait(false);
                if (verifiedChecksum != null &&
                    (!string.Equals(verifiedChecksum.Algorithm, upload.ChecksumOptions.Algorithm, StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(verifiedChecksum.Value, value, StringComparison.Ordinal)))
                    throw new S3Exception(new Error(ErrorCode.BadDigest, "The part checksum does not match the upload."));
                File.Move(tempPath, chunkPath);
                File.WriteAllText(tempManifest, $"{chunkName}\n{etag}\n{value}");
                FileSystemStorageBackend.AtomicReplaceFile(tempManifest, manifest);
                published = true;
                if (previousChunk != null) File.Delete(previousChunk);
                var result = new Part { PartNumber = partNumber, ETag = etag, Size = new FileInfo(chunkPath).Length, LastModified = File.GetLastWriteTimeUtc(chunkPath) };
                MultipartChecksumService.SetPartChecksum(result, new ObjectChecksum { Algorithm = upload.ChecksumOptions.Algorithm, Value = value });
                return result;
            }
            finally
            {
                _Context.DeleteFileIfExists(tempPath);
                _Context.DeleteFileIfExists(tempManifest);
                if (!published) _Context.DeleteFileIfExists(chunkPath);
            }
        }
        finally
        {
            uploadLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<CompleteMultipartUploadResult> CompleteMultipartUploadAsync(string bucket, string key, string uploadId, CompleteMultipartUpload parts, CancellationToken cancellationToken = default)
        => await CompleteChecksumMultipartUploadAsync(bucket, key, uploadId, parts, null, null, null, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<CompleteMultipartUploadResult> CompleteChecksumMultipartUploadAsync(string bucket, string key,
        string uploadId, CompleteMultipartUpload parts, ObjectChecksum? expectedChecksum, string? checksumType,
        long? objectSize, CancellationToken cancellationToken = default)
    {
        // Lock order is upload -> bucket -> object. Parts are assembled under the upload lock only; the bucket
        // lock is held just for directory creation and the atomic commit.
        string stagingDir = _Context.GetStagingDirectory(uploadId);
        SemaphoreSlim uploadLock = _Context.GetUploadLock(stagingDir);
        await uploadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            {
                if (!Directory.Exists(stagingDir)) throw new S3Exception(new Error(ErrorCode.NoSuchUpload));

                var upload = _Context.GetUploadState(uploadId, stagingDir);
                if (upload == null || !string.Equals(upload.Bucket, bucket, StringComparison.Ordinal) || !string.Equals(upload.Key, key, StringComparison.Ordinal))
                {
                    throw new S3Exception(new Error(ErrorCode.NoSuchUpload));
                }

                _Context.GetObjectPathForWrite(bucket, key);

                List<string> partFiles;
                var partEtags = new List<string>();
                var checksums = new List<ObjectChecksum>();
                if (parts?.Parts != null && parts.Parts.Count > 0)
                {
                    partFiles = new List<string>(parts.Parts.Count);
                    int lastPartNum = 0;
                    foreach (var p in parts.Parts)
                    {
                        MultipartUploadRules.ValidateAscendingPartNumber(p.PartNumber, lastPartNum);
                        if (upload.ChecksumOptions?.Type == "COMPOSITE" && p.PartNumber != lastPartNum + 1)
                            throw new S3Exception(new Error(ErrorCode.InvalidPartOrder, "Composite checksum part numbers must be consecutive and start at 1."));
                        lastPartNum = p.PartNumber;

                        string pf;
                        string recordedEtag;
                        ObjectChecksum? partChecksum = null;
                        if (upload.ChecksumOptions != null)
                        {
                            var recorded = ReadChecksumPart(stagingDir, p.PartNumber, upload.ChecksumOptions);
                            pf = recorded.Path;
                            recordedEtag = recorded.ETag;
                            partChecksum = recorded.Checksum;
                            checksums.Add(partChecksum);
                        }
                        else
                        {
                            pf = Path.Combine(stagingDir, $"{p.PartNumber}.part");
                            if (!File.Exists(pf))
                            {
                                throw new S3Exception(new Error(ErrorCode.InvalidPart, $"Part {p.PartNumber} does not exist."));
                            }
                            FileSystemPathResolver.ThrowIfReparsePoint(pf);
                            FileSystemPathResolver.ThrowIfReparsePoint(pf + ".etag");

                            string etagPath = pf + ".etag";
                            recordedEtag = File.Exists(etagPath) ? File.ReadAllText(etagPath).Trim() : "\"\"";
                        }
                        MultipartUploadRules.ValidatePartETag(_Context.ValidatePartETags, recordedEtag, p.ETag);
                        MultipartChecksumService.ValidatePart(upload.ChecksumOptions, p, partChecksum);

                        partFiles.Add(pf);
                        partEtags.Add(recordedEtag);
                    }
                }
                else
                {
                    throw new S3Exception(new Error(ErrorCode.InvalidPart, "The completion request must contain at least one part."));
                }

                long totalSize = partFiles.Sum(path => new FileInfo(path).Length);
                if (objectSize.HasValue && objectSize.Value != totalSize)
                    throw new S3Exception(new Error(ErrorCode.InvalidRequest, "The completed object size does not match."));
                for (int i = 0; i < partFiles.Count - 1; i++)
                {
                    MultipartUploadRules.ValidateNonFinalPartSize(
                        new FileInfo(partFiles[i]).Length, i, partFiles.Count);
                }

                var partDigests = new List<byte[]>(partFiles.Count);
                string tempDestPath = Path.Combine(
                    _Context.UploadsDirectory,
                    Guid.NewGuid().ToString("N") + ".multipart.tmp");
                string etag;
                ObjectChecksum? completedChecksum = null;
                try
                {
                    using var fullChecksum = upload.ChecksumOptions?.Type == "FULL_OBJECT"
                        ? new ChecksumCalculator(upload.ChecksumOptions.Algorithm) : null;
                    using (var destFs = new FileStream(tempDestPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 81920, useAsync: true))
                    {
                        byte[] buffer = new byte[81920];
                        for (int i = 0; i < partFiles.Count; i++)
                        {
                            string pf = partFiles[i];
                            byte[] partDigest = ETagHelper.HexToBytes(partEtags[i]);

                            using var partFs = new FileStream(pf, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, useAsync: true);
                            using var partMd5 = partDigest.Length == 16 ? null : MD5.Create();
                            using var partChecksum = upload.ChecksumOptions == null ? null : new ChecksumCalculator(upload.ChecksumOptions.Algorithm);

                            while (true)
                            {
                                int n = await partFs.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                                if (n <= 0) break;
                                await destFs.WriteAsync(buffer, 0, n, cancellationToken).ConfigureAwait(false);
                                partMd5?.TransformBlock(buffer, 0, n, null, 0);
                                partChecksum?.Append(buffer, 0, n);
                                fullChecksum?.Append(buffer, 0, n);
                            }
                            if (partChecksum != null && partChecksum.GetBase64() != checksums[i].Value)
                                throw new S3Exception(new Error(ErrorCode.BadDigest, "The stored part checksum does not match its data."));

                            if (partDigest.Length != 16 && partMd5 != null)
                            {
                                partMd5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                                partDigest = partMd5.Hash!;
                            }

                            partDigests.Add(partDigest);
                        }
                    }

                    if (upload.ChecksumOptions is { } options)
                    {
                        string value = options.Type == "FULL_OBJECT"
                            ? fullChecksum!.GetBase64()
                            : MultipartChecksumService.CalculateComposite(options, checksums);
                        completedChecksum = new ObjectChecksum { Algorithm = options.Algorithm, Type = options.Type, Value = value };
                    }
                    MultipartChecksumService.ValidateCompletion(upload.ChecksumOptions, expectedChecksum, checksumType, completedChecksum);
                    etag = ETagHelper.ComputeMultipartETag(partDigests);
                    FileMetadata? attributes = ReadUploadAttributes(stagingDir);
                    var completedMetadata = attributes?.UserMetadata == null
                        ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, string>(attributes.UserMetadata, StringComparer.OrdinalIgnoreCase);
                    S3SystemMetadata.SetPartSizes(completedMetadata, partFiles.Select(path => new FileInfo(path).Length));
                    var meta = new FileMetadata
                    {
                        ContentType = attributes?.ContentType ?? Constants.ContentTypeOctetStream,
                        ETag = etag,
                        LastModified = DateTime.UtcNow,
                        Checksum = completedChecksum,
                        UserMetadata = completedMetadata,
                        Acl = attributes?.Acl,
                        Tags = attributes?.Tags
                    };
                    SemaphoreSlim bucketLock = _Context.GetBucketLock(bucket);
                    await bucketLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        string destPath = _Context.GetObjectPathForWrite(bucket, key);
                        string? destDir = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                        await _Context.CommitObjectAsync(tempDestPath, destPath, meta, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        bucketLock.Release();
                    }
                }
                catch
                {
                    _Context.DeleteFileIfExists(tempDestPath);
                    throw;
                }

                _Context.DeleteStagingDirectory(stagingDir);
                _Context._ActiveUploads.TryRemove(uploadId, out _);

                var result = new CompleteMultipartUploadResult
                {
                    Bucket = bucket,
                    Key = key,
                    ETag = etag,
                    Location = "/" + bucket + "/" + key
                };

                MultipartChecksumService.SetCompletedChecksum(result, completedChecksum);
                return result;
            }
        }
        finally
        {
            uploadLock.Release();
        }
    }

    /// <inheritdoc />
    public Task AbortMultipartUploadAsync(string bucket, string key, string uploadId, CancellationToken cancellationToken = default)
    {
        string stagingDir = _Context.GetStagingDirectory(uploadId);
        SemaphoreSlim uploadLock = _Context.GetUploadLock(stagingDir);
        uploadLock.Wait(cancellationToken);
        try
        {
            if (Directory.Exists(stagingDir))
            {
                var upload = _Context.GetUploadState(uploadId, stagingDir);
                if (upload == null || !string.Equals(upload.Bucket, bucket, StringComparison.Ordinal) || !string.Equals(upload.Key, key, StringComparison.Ordinal))
                {
                    throw new S3Exception(new Error(ErrorCode.NoSuchUpload));
                }
                _Context.DeleteStagingDirectory(stagingDir);
            }
            _Context._ActiveUploads.TryRemove(uploadId, out _);
            return Task.CompletedTask;
        }
        finally
        {
            uploadLock.Release();
        }
    }

    /// <inheritdoc />
    public Task<ListPartsResult> ListPartsAsync(string bucket, string key, string uploadId, CancellationToken cancellationToken = default)
    {
        string stagingDir = _Context.GetStagingDirectory(uploadId);
        SemaphoreSlim uploadLock = _Context.GetUploadLock(stagingDir);
        uploadLock.Wait(cancellationToken);
        try
        {
            if (!Directory.Exists(stagingDir)) throw new S3Exception(new Error(ErrorCode.NoSuchUpload));

            var upload = _Context.GetUploadState(uploadId, stagingDir);
            if (upload == null || !string.Equals(upload.Bucket, bucket, StringComparison.Ordinal) || !string.Equals(upload.Key, key, StringComparison.Ordinal))
            {
                throw new S3Exception(new Error(ErrorCode.NoSuchUpload));
            }

            var partEntries = Directory.GetFiles(stagingDir, upload.ChecksumOptions == null ? "*.part" : "*.partinfo")
                .Select(f => (File: f, Valid: int.TryParse(Path.GetFileNameWithoutExtension(f), NumberStyles.Integer, CultureInfo.InvariantCulture, out int num), PartNumber: num))
                .Where(p => p.Valid)
                .OrderBy(p => p.PartNumber)
                .ToList();

            var partsList = new List<Part>();
            foreach (var p in partEntries)
            {
                if (upload.ChecksumOptions != null)
                {
                    var recorded = ReadChecksumPart(stagingDir, p.PartNumber, upload.ChecksumOptions);
                    var info = new FileInfo(recorded.Path);
                    var part = new Part { PartNumber = p.PartNumber, ETag = recorded.ETag, Size = info.Length, LastModified = info.LastWriteTimeUtc };
                    MultipartChecksumService.SetPartChecksum(part, recorded.Checksum);
                    partsList.Add(part);
                    continue;
                }
                var fi = new FileInfo(p.File);
                FileSystemPathResolver.ThrowIfReparsePoint(p.File);
                string etagPath = p.File + ".etag";
                FileSystemPathResolver.ThrowIfReparsePoint(etagPath);
                string etag = File.Exists(etagPath) ? File.ReadAllText(etagPath).Trim() : "\"\"";
                partsList.Add(new Part
                {
                    PartNumber = p.PartNumber,
                    ETag = etag,
                    Size = fi.Length,
                    LastModified = fi.LastWriteTimeUtc
                });
            }

            var result = new ListPartsResult
            {
                Bucket = bucket,
                Key = key,
                UploadId = uploadId,
                Parts = partsList,
                MaxParts = 1000,
                IsTruncated = false
            };

            MultipartChecksumService.SetListPartsChecksumOptions(result, upload.ChecksumOptions);
            return Task.FromResult(result);
        }
        finally
        {
            uploadLock.Release();
        }
    }

    private static (string Path, string ETag, ObjectChecksum Checksum) ReadChecksumPart(
        string stagingDir, int partNumber, MultipartChecksumOptions options)
    {
        string manifest = Path.Combine(stagingDir, $"{partNumber}.partinfo");
        if (!File.Exists(manifest))
            throw new S3Exception(new Error(ErrorCode.InvalidPart, $"Part {partNumber} does not exist."));
        FileSystemPathResolver.ThrowIfReparsePoint(manifest);
        string[] lines = File.ReadAllLines(manifest);
        string prefix = partNumber.ToString(CultureInfo.InvariantCulture) + ".";
        if (lines.Length != 3 || lines[0].Length != prefix.Length + 32 + 6 || !lines[0].StartsWith(prefix, StringComparison.Ordinal) ||
            !lines[0].EndsWith(".chunk", StringComparison.Ordinal) ||
            !Guid.TryParseExact(lines[0].Substring(prefix.Length, lines[0].Length - prefix.Length - 6), "N", out _) ||
            string.IsNullOrEmpty(lines[1]))
            throw new InvalidDataException($"Multipart part {partNumber} has invalid metadata.");
        using var calculator = new ChecksumCalculator(options.Algorithm);
        byte[] digest;
        try { digest = Convert.FromBase64String(lines[2]); }
        catch (FormatException ex) { throw new InvalidDataException($"Multipart part {partNumber} has invalid checksum metadata.", ex); }
        if (digest.Length != calculator.DigestSize)
            throw new InvalidDataException($"Multipart part {partNumber} has invalid checksum metadata.");
        string path = Path.Combine(stagingDir, lines[0]);
        if (!File.Exists(path))
            throw new InvalidDataException($"Multipart part {partNumber} data is missing.");
        FileSystemPathResolver.ThrowIfReparsePoint(path);
        return (path, lines[1], new ObjectChecksum { Algorithm = options.Algorithm, Value = lines[2] });
    }

    /// <inheritdoc />
    public async Task<CopyPartResult> UploadPartCopyAsync(string srcBucket, string srcKey, string destBucket, string destKey, string uploadId, int partNumber, string? sourceVersionId = null, long? rangeStart = null, long? rangeEnd = null, CancellationToken cancellationToken = default)
        => await UploadChecksumPartCopyAsync(srcBucket, srcKey, destBucket, destKey, uploadId, partNumber, sourceVersionId, rangeStart, rangeEnd, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<CopyPartResult> UploadChecksumPartCopyAsync(string srcBucket, string srcKey, string destBucket, string destKey, string uploadId, int partNumber, string? sourceVersionId, long? rangeStart, long? rangeEnd, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrEmpty(sourceVersionId))
            throw new S3Exception(new Error(ErrorCode.NoSuchVersion));

        string srcPath = _Context.GetObjectPath(srcBucket, srcKey);

        string destBucketPath = _Context.GetBucketPath(destBucket);
        if (!Directory.Exists(destBucketPath)) throw new S3Exception(new Error(ErrorCode.NoSuchBucket));

        FileStream fs;
        SemaphoreSlim srcLock = _Context.GetObjectLock(srcPath);
        await srcLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(srcPath)) throw new S3Exception(new Error(ErrorCode.NoSuchKey));
            fs = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
        }
        finally
        {
            srcLock.Release();
        }

        using var sourceHandle = fs;
        long srcLength = fs.Length;
        long start;
        long end;
        if (srcLength == 0)
        {
            if (rangeStart.HasValue && rangeStart.Value != 0)
                throw new S3Exception(new Error(ErrorCode.InvalidRange));
            start = 0;
            end = 0;
        }
        else
        {
            start = rangeStart ?? 0;
            end = rangeEnd ?? (srcLength - 1);
            if (start < 0 || start > end || start >= srcLength)
                throw new S3Exception(new Error(ErrorCode.InvalidRange));
            if (end >= srcLength) end = srcLength - 1;
        }

        long length = (srcLength == 0) ? 0 : (end - start + 1);
        using var subStream = new SubStream(fs, start, length);

        Part part = await UploadChecksumPartAsync(destBucket, destKey, uploadId, partNumber, subStream, length, null, cancellationToken).ConfigureAwait(false);
        var result = new CopyPartResult(part.ETag, part.LastModified);
        MultipartChecksumService.SetCopyPartChecksum(result, MultipartChecksumService.GetPartChecksum(part));
        return result;
    }
}
