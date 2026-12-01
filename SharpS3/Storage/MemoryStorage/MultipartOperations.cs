namespace SharpS3.Storage.MemoryStorage;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;

internal sealed class MultipartOperations : IS3MultipartOperationProvider, IS3MultipartChecksumBackend, IS3MultipartUploadOptionsBackend
{
    private readonly InMemoryProviderContext _Context;

    public MultipartOperations(InMemoryProviderContext context) => _Context = context;

    /// <inheritdoc />
    public Task<InitiateMultipartUploadResult> CreateMultipartUploadAsync(string bucket, string key, CancellationToken cancellationToken = default)
        => CreateLockedMultipartUploadAsync(bucket, key, null, null, cancellationToken);

    /// <inheritdoc />
    public Task<InitiateMultipartUploadResult> CreateMultipartUploadAsync(string bucket, string key,
        MultipartUploadOptions options, CancellationToken cancellationToken = default)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));
        return CreateMultipartUploadCoreAsync(bucket, key, options.LegalHold, options.Retention,
            options.Checksum == null ? null : new MultipartChecksumOptions(options.Checksum.Algorithm, options.Checksum.Type), options);
    }

    /// <inheritdoc />
    public Task<InitiateMultipartUploadResult> CreateLockedMultipartUploadAsync(string bucket, string key, LegalHold? hold, Retention? retention, CancellationToken cancellationToken = default)
        => CreateMultipartUploadCoreAsync(bucket, key, hold, retention, null, null);

    /// <inheritdoc />
    public Task<InitiateMultipartUploadResult> CreateChecksumMultipartUploadAsync(string bucket, string key,
        MultipartChecksumOptions options, LegalHold? hold, Retention? retention, CancellationToken cancellationToken = default)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));
        return CreateMultipartUploadCoreAsync(bucket, key, hold, retention, new MultipartChecksumOptions(options.Algorithm, options.Type), null);
    }

    private Task<InitiateMultipartUploadResult> CreateMultipartUploadCoreAsync(string bucket, string key,
        LegalHold? hold, Retention? retention, MultipartChecksumOptions? checksumOptions, MultipartUploadOptions? attributes)
    {
        lock (_Context._BucketLifecycleLock)
        {
            _Context.GetBucket(bucket);
            InMemoryProviderContext.ValidateObjectKey(key);
            var lockInfo = new ObjectVersionEntry();
            _Context.ApplyObjectLock(bucket, lockInfo, hold, retention);
            string uploadId = Guid.NewGuid().ToString("N");

            var upload = new StoredUpload
            {
                UploadId = uploadId,
                Bucket = bucket,
                Key = key,
                Initiated = DateTime.UtcNow,
                LegalHold = lockInfo.LegalHold,
                Retention = retention == null ? null : lockInfo.Retention,
                ChecksumOptions = checksumOptions,
                ContentType = attributes?.ContentType,
                Metadata = attributes?.Metadata == null ? null : new Dictionary<string, string>(attributes.Metadata, StringComparer.OrdinalIgnoreCase),
                Acl = attributes?.Acl == null ? null : S3MetadataHelper.CopyAcl(attributes.Acl),
                Tags = attributes?.Tagging == null ? null : S3MetadataHelper.CopyTags(attributes.Tagging)
            };

            _Context._Uploads[uploadId] = upload;

            var result = new InitiateMultipartUploadResult(bucket, key, uploadId);
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public async Task<string> UploadPartAsync(string bucket, string key, string uploadId, int partNumber, Stream data, long contentLength, CancellationToken cancellationToken = default)
        => (await UploadChecksumPartAsync(bucket, key, uploadId, partNumber, data, contentLength, null, cancellationToken).ConfigureAwait(false)).ETag;

    /// <inheritdoc />
    public async Task<Part> UploadChecksumPartAsync(string bucket, string key, string uploadId, int partNumber,
        Stream data, long contentLength, ObjectChecksum? verifiedChecksum, CancellationToken cancellationToken = default)
    {
        if (data == null)
            throw new ArgumentNullException(nameof(data));

        MultipartUploadRules.ValidatePartNumber(partNumber);

        if (!_Context._Uploads.TryGetValue(uploadId, out var upload) ||
            !string.Equals(upload.Bucket, bucket, StringComparison.Ordinal) ||
            !string.Equals(upload.Key, key, StringComparison.Ordinal))
            throw new S3Exception(new Error(ErrorCode.NoSuchUpload));

        byte[] bytes = await _Context.ReadStreamBytesAsync(data, contentLength, cancellationToken).ConfigureAwait(false);
        string etag = ETagHelper.ComputeETag(bytes);
        ObjectChecksum? checksum = upload.ChecksumOptions == null ? null : new ObjectChecksum
        {
            Algorithm = upload.ChecksumOptions.Algorithm,
            Value = MultipartChecksumService.Calculate(upload.ChecksumOptions.Algorithm, bytes)
        };
        if (verifiedChecksum != null && checksum != null &&
            (!string.Equals(verifiedChecksum.Algorithm, checksum.Algorithm, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(verifiedChecksum.Value, checksum.Value, StringComparison.Ordinal)))
            throw new S3Exception(new Error(ErrorCode.BadDigest, "The part checksum does not match the upload."));

        var part = new StoredPart
        {
            PartNumber = partNumber,
            Data = bytes,
            ETag = etag,
            Checksum = checksum,
            LastModified = DateTime.UtcNow
        };

        lock (_Context._BucketLifecycleLock)
        {
            if (!_Context._Uploads.TryGetValue(uploadId, out var current) || !ReferenceEquals(current, upload))
                throw new S3Exception(new Error(ErrorCode.NoSuchUpload));
            long replacedBytes = upload.Parts.TryGetValue(partNumber, out StoredPart? previous)
                ? previous.Data.LongLength
                : 0;
            long netDelta = bytes.LongLength - replacedBytes;
            _Context.EnsureCapacity(netDelta);
            upload.Parts[partNumber] = part;
            if (netDelta > 0)
            {
                _Context.AddStoredBytes(netDelta);
                upload.StoredBytes += netDelta;
            }
            else if (netDelta < 0)
            {
                _Context.RemoveStoredBytes(-netDelta);
                upload.StoredBytes += netDelta; // netDelta is negative
            }
        }
        var result = new Part { PartNumber = partNumber, ETag = etag, Size = bytes.Length, LastModified = part.LastModified };
        MultipartChecksumService.SetPartChecksum(result, checksum);
        return result;
    }

    /// <inheritdoc />
    public Task<CompleteMultipartUploadResult> CompleteMultipartUploadAsync(string bucket, string key, string uploadId, CompleteMultipartUpload parts, CancellationToken cancellationToken = default)
        => CompleteChecksumMultipartUploadAsync(bucket, key, uploadId, parts, null, null, null, cancellationToken);

    /// <inheritdoc />
    public Task<CompleteMultipartUploadResult> CompleteChecksumMultipartUploadAsync(string bucket, string key,
        string uploadId, CompleteMultipartUpload parts, ObjectChecksum? expectedChecksum,
        string? checksumType, long? objectSize, CancellationToken cancellationToken = default)
    {
        // Assembly runs outside the bucket lifecycle lock; the commit below re-validates the bucket and upload.
        return CompleteMultipartUploadCore(bucket, key, uploadId, parts, expectedChecksum, checksumType, objectSize);
    }

    private Task<CompleteMultipartUploadResult> CompleteMultipartUploadCore(string bucket, string key, string uploadId,
        CompleteMultipartUpload parts, ObjectChecksum? expectedChecksum, string? checksumType, long? objectSize)
    {
        _Context.GetBucket(bucket);
        if (!_Context._Uploads.TryGetValue(uploadId, out var upload) ||
            !string.Equals(upload.Bucket, bucket, StringComparison.Ordinal) ||
            !string.Equals(upload.Key, key, StringComparison.Ordinal))
            throw new S3Exception(new Error(ErrorCode.NoSuchUpload));

        List<StoredPart> orderedParts;
        if (parts?.Parts != null && parts.Parts.Count > 0)
        {
            orderedParts = new List<StoredPart>(parts.Parts.Count);
            int lastPartNum = 0;
            foreach (var p in parts.Parts)
            {
                MultipartUploadRules.ValidateAscendingPartNumber(p.PartNumber, lastPartNum);
                if (upload.ChecksumOptions?.Type == "COMPOSITE" && p.PartNumber != lastPartNum + 1)
                    throw new S3Exception(new Error(ErrorCode.InvalidPartOrder, "Composite checksum part numbers must be consecutive and start at 1."));
                lastPartNum = p.PartNumber;

                if (!upload.Parts.TryGetValue(p.PartNumber, out var sp))
                {
                    throw new S3Exception(new Error(ErrorCode.InvalidPart, $"Part {p.PartNumber} does not exist."));
                }

                MultipartUploadRules.ValidatePartETag(_Context.ValidatePartETags, sp.ETag, p.ETag);
                MultipartChecksumService.ValidatePart(upload.ChecksumOptions, p, sp.Checksum);

                orderedParts.Add(sp);
            }
        }
        else
        {
            throw new S3Exception(new Error(ErrorCode.InvalidPart, "The completion request must contain at least one part."));
        }

        long totalSizeLong = orderedParts.Sum(p => (long)p.Data.Length);
        if (objectSize.HasValue && objectSize.Value != totalSizeLong)
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "The completed object size does not match."));
        if (totalSizeLong > int.MaxValue || (_Context.MaxObjectSize.HasValue && totalSizeLong > _Context.MaxObjectSize.Value))
            throw new S3Exception(new Error(ErrorCode.EntityTooLarge));

        for (int i = 0; i < orderedParts.Count - 1; i++)
        {
            MultipartUploadRules.ValidateNonFinalPartSize(
                orderedParts[i].Data.Length, i, orderedParts.Count);
        }

        int totalSize = (int)totalSizeLong;
        byte[] completeData = new byte[totalSize];

        int offset = 0;
        foreach (var p in orderedParts)
        {
            Buffer.BlockCopy(p.Data, 0, completeData, offset, p.Data.Length);
            offset += p.Data.Length;
        }

        ObjectChecksum? completedChecksum = null;
        if (upload.ChecksumOptions is { } options)
        {
            string value = options.Type == "FULL_OBJECT"
                ? MultipartChecksumService.Calculate(options.Algorithm, completeData)
                : MultipartChecksumService.CalculateComposite(options, orderedParts.Select(p => p.Checksum!).ToList());
            completedChecksum = new ObjectChecksum { Algorithm = options.Algorithm, Value = value, Type = options.Type };
        }
        MultipartChecksumService.ValidateCompletion(upload.ChecksumOptions, expectedChecksum, checksumType, completedChecksum);

        var partDigests = new List<byte[]>(orderedParts.Count);
        foreach (var p in orderedParts)
        {
            byte[] d = ETagHelper.HexToBytes(p.ETag);
            if (d.Length != 16)
            {
                using var md5 = MD5.Create();
                d = md5.ComputeHash(p.Data);
            }
            partDigests.Add(d);
        }

        string etag = ETagHelper.ComputeMultipartETag(partDigests);

        var completedMetadata = upload.Metadata == null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(upload.Metadata, StringComparer.OrdinalIgnoreCase);
        S3SystemMetadata.SetPartSizes(completedMetadata, orderedParts.Select(p => (long)p.Data.Length));

        var destB = _Context.GetBucket(upload.Bucket);
        var destVersion = new ObjectVersionEntry
        {
            IsDeleteMarker = false,
            Data = completeData,
            ETag = etag,
            Checksum = completedChecksum,
            LastModified = DateTime.UtcNow,
            ContentType = string.IsNullOrEmpty(upload.ContentType) ? Constants.ContentTypeOctetStream : upload.ContentType!,
            Metadata = completedMetadata,
            Acl = upload.Acl == null ? null : S3MetadataHelper.CopyAcl(upload.Acl),
            Tags = upload.Tags == null ? null : S3MetadataHelper.CopyTags(upload.Tags)
        };

        lock (_Context._BucketLifecycleLock)
        {
            if (!ReferenceEquals(_Context.GetBucket(upload.Bucket), destB))
                throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
            if (!_Context._Uploads.TryGetValue(uploadId, out var currentUpload) || !ReferenceEquals(currentUpload, upload))
                throw new S3Exception(new Error(ErrorCode.NoSuchUpload));
            destVersion.VersionId = _Context.GetBucketVersioning(upload.Bucket).Status == VersioningStatusEnum.Enabled
                ? Guid.NewGuid().ToString("N")
                : "null";
            _Context.ApplyObjectLock(upload.Bucket, destVersion, upload.LegalHold, upload.Retention);
            var destObj = destB.GetOrAdd(upload.Key, _ => new StoredObject());
            lock (destObj.SyncRoot)
            {
                long replacedBytes = destVersion.VersionId == "null"
                    ? destObj.Versions.Where(entry => entry.VersionId == "null").Sum(entry => entry.Data?.LongLength ?? 0)
                    : 0;
                long netDelta = completeData.LongLength - replacedBytes - upload.StoredBytes;
                _Context.EnsureCapacity(netDelta);
                InMemoryObjectVersions.Add(destObj, destVersion);
                if (netDelta > 0)
                    _Context.AddStoredBytes(netDelta);
                else if (netDelta < 0)
                    _Context.RemoveStoredBytes(-netDelta);
            }
            _Context._Uploads.TryRemove(uploadId, out _);
        }

        var result = new CompleteMultipartUploadResult
        {
            Bucket = upload.Bucket,
            Key = upload.Key,
            ETag = etag,
            Location = "/" + upload.Bucket + "/" + upload.Key,
            VersionId = destVersion.VersionId
        };
        MultipartChecksumService.SetCompletedChecksum(result, completedChecksum);

        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task AbortMultipartUploadAsync(string bucket, string key, string uploadId, CancellationToken cancellationToken = default)
    {
        lock (_Context._BucketLifecycleLock)
        {
            _Context.GetBucket(bucket);
            if (!_Context._Uploads.TryGetValue(uploadId, out var upload) ||
                !string.Equals(upload.Bucket, bucket, StringComparison.Ordinal) ||
                !string.Equals(upload.Key, key, StringComparison.Ordinal))
                throw new S3Exception(new Error(ErrorCode.NoSuchUpload));
            if (upload.StoredBytes > 0)
                _Context.RemoveStoredBytes(upload.StoredBytes);
            _Context._Uploads.TryRemove(uploadId, out _);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<ListPartsResult> ListPartsAsync(string bucket, string key, string uploadId, CancellationToken cancellationToken = default)
    {
        _Context.GetBucket(bucket);
        if (!_Context._Uploads.TryGetValue(uploadId, out var upload) ||
            !string.Equals(upload.Bucket, bucket, StringComparison.Ordinal) ||
            !string.Equals(upload.Key, key, StringComparison.Ordinal))
            throw new S3Exception(new Error(ErrorCode.NoSuchUpload));

        var partsList = upload.Parts.Values.OrderBy(p => p.PartNumber).Select(p =>
        {
            var part = new Part { PartNumber = p.PartNumber, ETag = p.ETag, Size = p.Data.Length, LastModified = p.LastModified };
            MultipartChecksumService.SetPartChecksum(part, p.Checksum);
            return part;
        }).ToList();

        var result = new ListPartsResult
        {
            Bucket = upload.Bucket,
            Key = upload.Key,
            UploadId = upload.UploadId,
            Parts = partsList,
            MaxParts = 1000,
            IsTruncated = false
        };

        MultipartChecksumService.SetListPartsChecksumOptions(result, upload.ChecksumOptions);
        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<CopyPartResult> UploadPartCopyAsync(string srcBucket, string srcKey, string destBucket, string destKey, string uploadId, int partNumber, string? sourceVersionId = null, long? rangeStart = null, long? rangeEnd = null, CancellationToken cancellationToken = default)
        => UploadChecksumPartCopyAsync(srcBucket, srcKey, destBucket, destKey, uploadId, partNumber, sourceVersionId, rangeStart, rangeEnd, cancellationToken);

    /// <inheritdoc />
    public Task<CopyPartResult> UploadChecksumPartCopyAsync(string srcBucket, string srcKey, string destBucket,
        string destKey, string uploadId, int partNumber, string? sourceVersionId, long? rangeStart, long? rangeEnd, CancellationToken cancellationToken = default)
    {
        MultipartUploadRules.ValidatePartNumber(partNumber);
        var srcB = _Context.GetBucket(srcBucket);
        if (!srcB.TryGetValue(srcKey, out var srcObj))
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));

        var srcVersion = _Context.GetObjectVersion(srcBucket, srcKey, sourceVersionId);
        if (srcVersion == null || srcVersion.Data == null)
            throw new S3Exception(new Error(ErrorCode.NoSuchKey));

        _Context.GetBucket(destBucket);

        if (!_Context._Uploads.TryGetValue(uploadId, out var upload) ||
            !string.Equals(upload.Bucket, destBucket, StringComparison.Ordinal) ||
            !string.Equals(upload.Key, destKey, StringComparison.Ordinal))
            throw new S3Exception(new Error(ErrorCode.NoSuchUpload));

        byte[] srcData = srcVersion.Data;
        long start;
        long end;
        if (srcData.Length == 0)
        {
            if (rangeStart.HasValue && rangeStart.Value != 0)
                throw new S3Exception(new Error(ErrorCode.InvalidRange));
            start = 0;
            end = 0;
        }
        else
        {
            start = rangeStart ?? 0;
            end = rangeEnd ?? (srcData.Length - 1);
            if (start < 0 || start > end || start >= srcData.Length)
                throw new S3Exception(new Error(ErrorCode.InvalidRange));
            if (end >= srcData.Length) end = srcData.Length - 1;
        }

        long lengthLong = (srcData.Length == 0) ? 0 : (end - start + 1);
        if (_Context.MaxObjectSize.HasValue && lengthLong > _Context.MaxObjectSize.Value)
            throw new S3Exception(new Error(ErrorCode.EntityTooLarge));

        int length = (int)lengthLong;
        byte[] partBytes = new byte[length];
        Buffer.BlockCopy(srcData, (int)start, partBytes, 0, length);

        string etag = ETagHelper.ComputeETag(partBytes);
        ObjectChecksum? checksum = upload.ChecksumOptions == null ? null : new ObjectChecksum
        {
            Algorithm = upload.ChecksumOptions.Algorithm,
            Value = MultipartChecksumService.Calculate(upload.ChecksumOptions.Algorithm, partBytes)
        };
        var part = new StoredPart
        {
            PartNumber = partNumber,
            Data = partBytes,
            ETag = etag,
            Checksum = checksum,
            LastModified = DateTime.UtcNow
        };
        lock (_Context._BucketLifecycleLock)
        {
            if (!_Context._Uploads.TryGetValue(uploadId, out var current) || !ReferenceEquals(current, upload))
                throw new S3Exception(new Error(ErrorCode.NoSuchUpload));
            long replacedBytes = upload.Parts.TryGetValue(partNumber, out StoredPart? previous)
                ? previous.Data.LongLength
                : 0;
            long netDelta = partBytes.LongLength - replacedBytes;
            _Context.EnsureCapacity(netDelta);
            upload.Parts[partNumber] = part;
            if (netDelta > 0)
            {
                _Context.AddStoredBytes(netDelta);
                upload.StoredBytes += netDelta;
            }
            else if (netDelta < 0)
            {
                _Context.RemoveStoredBytes(-netDelta);
                upload.StoredBytes += netDelta; // netDelta is negative
            }
        }

        var result = new CopyPartResult(etag, part.LastModified);
        MultipartChecksumService.SetCopyPartChecksum(result, checksum);
        return Task.FromResult(result);
    }
}
