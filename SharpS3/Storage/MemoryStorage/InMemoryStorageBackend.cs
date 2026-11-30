namespace SharpS3.Storage.MemoryStorage;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;

/// <summary>
/// Thread-safe in-memory S3 storage backend implementing IS3StorageBackend.
/// Suitable for unit tests, local development, and mock services.
/// </summary>
public partial class InMemoryStorageBackend : IS3StorageBackend
{
    /// <inheritdoc />
    public IS3StorageBackendListingLimits ListingLimits => _BucketOperations;
    /// <inheritdoc />
    public IS3StorageCapabilities StorageCapabilities => _Capabilities;
    /// <inheritdoc />
    public IS3ObjectLockBackend ObjectLock => _ObjectLock;
    /// <inheritdoc />
    public IS3ChecksumPutBackend ChecksumPut => _ObjectOperations;
    /// <inheritdoc />
    public IS3MultipartChecksumBackend MultipartChecksums => _MultipartOperations;

    /// <inheritdoc />
    public IS3MultipartUploadOptionsBackend MultipartUploadOptions => _MultipartOperations;
    /// <inheritdoc />
    public IS3ObjectRestoreBackend? ObjectRestore => null;

    private static readonly IS3StorageCapabilities _Capabilities = new MemoryCapabilities();
    private readonly InMemoryProviderContext _Context = new();
    private readonly BucketMetadataOperations _BucketMetadata;
    private readonly BucketOperations _BucketOperations;
    private readonly ObjectMetadataOperations _ObjectMetadata;
    private readonly MultipartOperations _MultipartOperations;
    private readonly ObjectOperations _ObjectOperations;
    private readonly ObjectLockOperations _ObjectLock;

    /// <summary>
    /// Creates an in-memory storage backend.
    /// </summary>
    public InMemoryStorageBackend()
    {
        _BucketMetadata = new BucketMetadataOperations(_Context);
        _BucketOperations = new BucketOperations(_Context);
        _ObjectMetadata = new ObjectMetadataOperations(_Context);
        _MultipartOperations = new MultipartOperations(_Context);
        _ObjectOperations = new ObjectOperations(_Context);
        _ObjectLock = new ObjectLockOperations(_Context, _ObjectOperations, _MultipartOperations);
    }

    /// <summary>
    /// Gets the dictionary of active multipart uploads in progress.
    /// </summary>
    internal ConcurrentDictionary<string, StoredUpload> Uploads => _Context._Uploads;
    internal ConcurrentDictionary<string, ConcurrentDictionary<string, StoredObject>> Buckets => _Context._Buckets;

    /// <summary>
    /// Default S3 owner for mock listings.
    /// </summary>
    public Owner DefaultOwner { get => _Context.DefaultOwner; set => _Context.DefaultOwner = value; }

    /// <summary>
    /// When true, verifies that each part's ETag specified in CompleteMultipartUpload matches the uploaded part's ETag.
    /// Enabled by default to match Amazon S3 completion semantics.
    /// </summary>
    public bool ValidatePartETags { get => _Context.ValidatePartETags; set => _Context.ValidatePartETags = value; }

    /// <summary>
    /// Gets or sets the maximum allowed size (in bytes) for a single object or part in memory.
    /// If null, size is unlimited (subject only to host memory and dispatcher limits).
    /// </summary>
    public long? MaxObjectSize { get => _Context.MaxObjectSize; set => _Context.MaxObjectSize = value; }

    /// <summary>
    /// Gets or sets the maximum total bytes held by stored object versions and pending multipart parts.
    /// Writes that would exceed it fail with ServiceUnavailable (HTTP 503). Null means unlimited.
    /// </summary>
    /// <remarks>
    /// Completing a multipart upload briefly holds both the parts and the assembled object, so peak memory can
    /// approach twice the object size during completion.
    /// </remarks>
    public long? MaxTotalBytes
    {
        get => _Context.MaxTotalBytes;
        set
        {
            if (value.HasValue && value.Value < 0) throw new ArgumentOutOfRangeException(nameof(MaxTotalBytes));
            _Context.MaxTotalBytes = value;
        }
    }


}

