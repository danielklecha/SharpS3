namespace SharpS3.Protocol;

using System;
using System.Collections.Generic;
using SharpS3.Models;

/// <summary>
/// Classifies HTTP requests into strongly-typed <see cref="S3RequestType"/> instances based on method, path, headers, and query parameters.
/// </summary>
/// <remarks>
/// Recognized S3 sub-resources that are not implemented for a method/target combination classify as
/// <see cref="S3RequestType.Unsupported"/> so that they never fall through to a base bucket or object operation
/// (for example <c>DELETE /bucket?policy</c> must not delete the bucket).
/// </remarks>
public static class S3RequestClassifier
{
    private static readonly string[] UploadIdKeys = { "uploadid", "uploadId", "UploadId" };
    private static readonly string[] PartNumberKeys = { "partnumber", "partNumber", "PartNumber" };

    /// <summary>
    /// S3 query parameters that select a sub-resource and therefore change the meaning of a request.
    /// </summary>
    internal static readonly string[] SubResources =
    {
        "accelerate", "acl", "analytics", "attributes", "cors", "delete", "encryption", "intelligent-tiering",
        "inventory", "legal-hold", "lifecycle", "location", "logging", "metadataConfiguration", "metadataTable",
        "metrics", "notification", "object-lock", "ownershipControls", "policy", "policyStatus",
        "publicAccessBlock", "renameObject", "replication", "requestPayment", "restore", "retention", "select",
        "select-type", "session", "tagging", "torrent", "uploadid", "uploadId", "UploadId", "uploads",
        "versioning", "versions", "website"
    };

    // Request type classifiers for bucket-level (no key) operations per HTTP method
    private static readonly Dictionary<string, Dictionary<string, S3RequestType>> BucketSubResourceMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GET"] = new Dictionary<string, S3RequestType>(StringComparer.OrdinalIgnoreCase)
        {
            ["object-lock"] = S3RequestType.BucketReadObjectLock,
            ["acl"] = S3RequestType.BucketReadAcl,
            ["location"] = S3RequestType.BucketReadLocation,
            ["logging"] = S3RequestType.BucketReadLogging,
            ["tagging"] = S3RequestType.BucketReadTags,
            ["uploads"] = S3RequestType.BucketReadMultipartUploads,
            ["versions"] = S3RequestType.BucketReadVersions,
            ["versioning"] = S3RequestType.BucketReadVersioning,
            ["website"] = S3RequestType.BucketReadWebsite,
            ["policy"] = S3RequestType.BucketReadPolicy,
        },
        ["PUT"] = new Dictionary<string, S3RequestType>(StringComparer.OrdinalIgnoreCase)
        {
            ["object-lock"] = S3RequestType.BucketWriteObjectLock,
            ["acl"] = S3RequestType.BucketWriteAcl,
            ["logging"] = S3RequestType.BucketWriteLogging,
            ["tagging"] = S3RequestType.BucketWriteTags,
            ["versioning"] = S3RequestType.BucketWriteVersioning,
            ["website"] = S3RequestType.BucketWriteWebsite,
            ["policy"] = S3RequestType.BucketWritePolicy,
        },
        ["DELETE"] = new Dictionary<string, S3RequestType>(StringComparer.OrdinalIgnoreCase)
        {
            ["acl"] = S3RequestType.BucketDeleteAcl,
            ["tagging"] = S3RequestType.BucketDeleteTags,
            ["website"] = S3RequestType.BucketDeleteWebsite,
            ["policy"] = S3RequestType.BucketDeletePolicy,
        }
    };

    // Request type classifiers for object-level (with key) operations per HTTP method
    private static readonly Dictionary<string, Dictionary<string, S3RequestType>> ObjectSubResourceMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GET"] = new Dictionary<string, S3RequestType>(StringComparer.OrdinalIgnoreCase)
        {
            ["acl"] = S3RequestType.ObjectReadAcl,
            ["legal-hold"] = S3RequestType.ObjectReadLegalHold,
            ["retention"] = S3RequestType.ObjectReadRetention,
            ["tagging"] = S3RequestType.ObjectReadTags,
        },
        ["PUT"] = new Dictionary<string, S3RequestType>(StringComparer.OrdinalIgnoreCase)
        {
            ["tagging"] = S3RequestType.ObjectWriteTags,
            ["acl"] = S3RequestType.ObjectWriteAcl,
            ["legal-hold"] = S3RequestType.ObjectWriteLegalHold,
            ["retention"] = S3RequestType.ObjectWriteRetention,
        },
        ["DELETE"] = new Dictionary<string, S3RequestType>(StringComparer.OrdinalIgnoreCase)
        {
            ["acl"] = S3RequestType.ObjectDeleteAcl,
            ["tagging"] = S3RequestType.ObjectDeleteTags,
        }
    };

    // Base request types when no sub-resource is matched
    private static readonly Dictionary<string, S3RequestType> DefaultBucketRequestType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["HEAD"] = S3RequestType.BucketExists,
        ["GET"] = S3RequestType.BucketRead,
        ["PUT"] = S3RequestType.BucketWrite,
        ["DELETE"] = S3RequestType.BucketDelete,
    };

    private static readonly Dictionary<string, S3RequestType> DefaultObjectRequestType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["HEAD"] = S3RequestType.ObjectExists,
        ["GET"] = S3RequestType.ObjectRead,
        ["PUT"] = S3RequestType.ObjectWrite,
        ["DELETE"] = S3RequestType.ObjectDelete,
    };

    /// <summary>
    /// Determines the S3 request type for the given HTTP method, target bucket, target key, and request parameters.
    /// </summary>
    /// <param name="httpMethod">HTTP method (GET, PUT, POST, DELETE, HEAD, OPTIONS).</param>
    /// <param name="bucket">Target bucket name, if any.</param>
    /// <param name="key">Target object key, if any.</param>
    /// <param name="queryExists">Predicate checking if a specific query parameter exists.</param>
    /// <param name="queryExistsAny">Predicate checking if any of the given query parameters exist.</param>
    /// <param name="getQueryValue">Function retrieving the value of a specific query parameter.</param>
    /// <param name="headerExists">Predicate checking if a specific header exists.</param>
    /// <param name="hasRange">Indicates if a valid byte range header is present.</param>
    /// <param name="copySourcePresent">Indicates if the x-amz-copy-source header is present.</param>
    /// <returns>The classified <see cref="S3RequestType"/>.</returns>
    public static S3RequestType Classify(
        string httpMethod,
        string? bucket,
        string? key,
        Func<string, bool> queryExists,
        Func<string[], bool> queryExistsAny,
        Func<string, string?> getQueryValue,
        Func<string, bool> headerExists,
        bool hasRange,
        bool copySourcePresent)
    {
        if (queryExists == null) throw new ArgumentNullException(nameof(queryExists));
        if (queryExistsAny == null) throw new ArgumentNullException(nameof(queryExistsAny));
        if (getQueryValue == null) throw new ArgumentNullException(nameof(getQueryValue));

        bool hasBucket = !string.IsNullOrEmpty(bucket);
        bool hasKey = !string.IsNullOrEmpty(key);
        bool anySubResource = queryExistsAny(SubResources);

        string method = httpMethod?.ToUpperInvariant() ?? string.Empty;

        // HEAD, OPTIONS, and root-level requests handled specially
        if (method == "HEAD")
            return ClassifyHead(hasBucket, hasKey, anySubResource);

        if (method == "OPTIONS")
            return S3RequestType.Options;

        if (!hasBucket && !hasKey)
            return ClassifyRoot(method, anySubResource);

        // Delegate to bucket or object classifier
        if (hasBucket && !hasKey)
            return ClassifyBucket(method, queryExists, anySubResource);

        if (hasBucket && hasKey)
            return ClassifyObject(method, queryExists, queryExistsAny, getQueryValue, hasRange, copySourcePresent, anySubResource);

        return S3RequestType.Unknown;
    }

    private static S3RequestType ClassifyHead(bool hasBucket, bool hasKey, bool anySubResource)
    {
        if (!hasBucket && !hasKey) return S3RequestType.ServiceExists;
        if (anySubResource) return S3RequestType.Unsupported;
        return hasBucket ? (hasKey ? S3RequestType.ObjectExists : S3RequestType.BucketExists) : S3RequestType.Unknown;
    }

    private static S3RequestType ClassifyRoot(string method, bool anySubResource)
    {
        return method == "GET"
            ? anySubResource ? S3RequestType.Unsupported : S3RequestType.ListBuckets
            : S3RequestType.Unknown;
    }

    private static S3RequestType ClassifyBucket(string method, Func<string, bool> queryExists, bool anySubResource)
    {
        if (method == "POST" && queryExists("delete"))
            return S3RequestType.ObjectDeleteMultiple;

        if (BucketSubResourceMap.TryGetValue(method, out var subResourceMap))
        {
            foreach (var kvp in subResourceMap)
            {
                if (queryExists(kvp.Key))
                    return kvp.Value;
            }
        }

        return anySubResource ? S3RequestType.Unsupported :
            DefaultBucketRequestType.TryGetValue(method, out var defaultType) ? defaultType : S3RequestType.Unknown;
    }

    private static S3RequestType ClassifyObject(
        string method,
        Func<string, bool> queryExists,
        Func<string[], bool> queryExistsAny,
        Func<string, string?> getQueryValue,
        bool hasRange,
        bool copySourcePresent,
        bool anySubResource)
    {
        // Check explicit sub-resources first
        if (ObjectSubResourceMap.TryGetValue(method, out var subResourceMap))
        {
            foreach (var kvp in subResourceMap)
            {
                if (queryExists(kvp.Key))
                    return kvp.Value;
            }
        }

        if (method == "GET" && queryExistsAny(UploadIdKeys))
            return S3RequestType.ObjectReadParts;

        // Special cases for PUT multipart uploads
        if (method == "PUT")
        {
            bool hasUploadId = queryExistsAny(UploadIdKeys);
            bool hasPartNumber = queryExistsAny(PartNumberKeys);

            if (hasPartNumber && hasUploadId)
                return copySourcePresent ? S3RequestType.ObjectUploadPartCopy : S3RequestType.ObjectUploadPart;

            // An upload ID or part number alone must never overwrite the object.
            if (hasUploadId || hasPartNumber || anySubResource)
                return S3RequestType.Unsupported;

            if (copySourcePresent)
                return S3RequestType.ObjectCopy;
        }

        // Special cases for POST
        if (method == "POST")
        {
            if (queryExists("delete"))
                return S3RequestType.Unsupported;

            if (queryExists("restore"))
                return S3RequestType.ObjectRestore;

            if (queryExists("select") && queryExists("select-type") && getQueryValue("select-type") == "2")
                return S3RequestType.ObjectSelectContent;

            if (queryExistsAny(UploadIdKeys))
                return S3RequestType.ObjectCompleteMultipartUpload;

            if (queryExists("uploads"))
                return S3RequestType.ObjectCreateMultipartUpload;

            if (anySubResource)
                return S3RequestType.Unsupported;
        }

        // Special case for DELETE with multipart abort
        if (method == "DELETE" && queryExistsAny(UploadIdKeys))
            return S3RequestType.ObjectAbortMultipartUpload;

        // Check for range read on GET
        if (method == "GET" && hasRange)
            return S3RequestType.ObjectReadRange;

        // Default object request type
        return anySubResource ? S3RequestType.Unsupported :
            DefaultObjectRequestType.TryGetValue(method, out var defaultType) ? defaultType : S3RequestType.Unknown;
    }
}
