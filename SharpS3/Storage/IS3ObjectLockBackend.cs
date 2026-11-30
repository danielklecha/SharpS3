namespace SharpS3.Storage;

using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.IO;
using SharpS3.Models;

/// <summary>Provides version-specific object legal hold and retention operations.</summary>
public interface IS3ObjectLockBackend
{
    /// <summary>Creates a bucket with Object Lock enabled.</summary>
    Task CreateLockedBucketAsync(string bucket, CreateBucketConfiguration? configuration, CancellationToken cancellationToken = default);
    /// <summary>Gets the bucket Object Lock configuration.</summary>
    Task<ObjectLockConfiguration> GetObjectLockConfigurationAsync(string bucket, CancellationToken cancellationToken = default);
    /// <summary>Enables or updates a bucket Object Lock configuration.</summary>
    Task SetObjectLockConfigurationAsync(string bucket, ObjectLockConfiguration configuration, CancellationToken cancellationToken = default);
    /// <summary>Writes an object with optional legal hold and retention.</summary>
    Task<(string ETag, string VersionId)> PutLockedObjectAsync(string bucket, string key, Stream data, long contentLength, string? contentType, Dictionary<string, string>? metadata, LegalHold? hold, Retention? retention, CancellationToken cancellationToken = default);
    /// <summary>Copies an object with optional legal hold and retention.</summary>
    Task<CopyObjectResult> CopyLockedObjectAsync(string srcBucket, string srcKey, string destBucket, string destKey, Dictionary<string, string>? metadata, string? sourceVersionId, LegalHold? hold, Retention? retention, CancellationToken cancellationToken = default);
    /// <summary>Initiates a multipart upload with optional legal hold and retention.</summary>
    Task<InitiateMultipartUploadResult> CreateLockedMultipartUploadAsync(string bucket, string key, LegalHold? hold, Retention? retention, CancellationToken cancellationToken = default);
    /// <summary>Gets the legal hold for the specified object version.</summary>
    Task<LegalHold> GetLegalHoldAsync(string bucket, string key, string? versionId, CancellationToken cancellationToken = default);
    /// <summary>Sets the legal hold for the specified object version.</summary>
    Task SetLegalHoldAsync(string bucket, string key, string? versionId, LegalHold legalHold, CancellationToken cancellationToken = default);
    /// <summary>Gets the retention for the specified object version.</summary>
    Task<Retention> GetRetentionAsync(string bucket, string key, string? versionId, CancellationToken cancellationToken = default);
    /// <summary>Sets the retention for the specified object version.</summary>
    Task SetRetentionAsync(string bucket, string key, string? versionId, Retention retention, CancellationToken cancellationToken = default);
}
