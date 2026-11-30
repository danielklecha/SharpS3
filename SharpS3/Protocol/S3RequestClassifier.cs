namespace SharpS3.Protocol;

using System;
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

        switch (httpMethod?.ToUpperInvariant())
        {
            case "HEAD":
                if (!hasBucket && !hasKey)
                    return S3RequestType.ServiceExists;
                if (anySubResource)
                    return S3RequestType.Unsupported;
                if (hasBucket && !hasKey)
                    return S3RequestType.BucketExists;
                if (hasBucket && hasKey)
                    return S3RequestType.ObjectExists;
                break;

            case "GET":
                if (!hasBucket && !hasKey)
                    return anySubResource ? S3RequestType.Unsupported : S3RequestType.ListBuckets;
                if (hasBucket && !hasKey)
                {
                    if (queryExists("object-lock")) return S3RequestType.BucketReadObjectLock;
                    if (queryExists("acl")) return S3RequestType.BucketReadAcl;
                    if (queryExists("location")) return S3RequestType.BucketReadLocation;
                    if (queryExists("logging")) return S3RequestType.BucketReadLogging;
                    if (queryExists("tagging")) return S3RequestType.BucketReadTags;
                    if (queryExists("uploads")) return S3RequestType.BucketReadMultipartUploads;
                    if (queryExists("versions")) return S3RequestType.BucketReadVersions;
                    if (queryExists("versioning")) return S3RequestType.BucketReadVersioning;
                    if (queryExists("website")) return S3RequestType.BucketReadWebsite;
                    return anySubResource ? S3RequestType.Unsupported : S3RequestType.BucketRead;
                }
                if (hasBucket && hasKey)
                {
                    if (queryExists("acl")) return S3RequestType.ObjectReadAcl;
                    if (queryExists("legal-hold")) return S3RequestType.ObjectReadLegalHold;
                    if (queryExistsAny(UploadIdKeys)) return S3RequestType.ObjectReadParts;
                    if (queryExists("retention")) return S3RequestType.ObjectReadRetention;
                    if (queryExists("tagging")) return S3RequestType.ObjectReadTags;
                    if (anySubResource) return S3RequestType.Unsupported;
                    if (hasRange) return S3RequestType.ObjectReadRange;
                    return S3RequestType.ObjectRead;
                }
                break;

            case "PUT":
                if (hasBucket && !hasKey)
                {
                    if (queryExists("object-lock")) return S3RequestType.BucketWriteObjectLock;
                    if (queryExists("acl")) return S3RequestType.BucketWriteAcl;
                    if (queryExists("logging")) return S3RequestType.BucketWriteLogging;
                    if (queryExists("tagging")) return S3RequestType.BucketWriteTags;
                    if (queryExists("versioning")) return S3RequestType.BucketWriteVersioning;
                    if (queryExists("website")) return S3RequestType.BucketWriteWebsite;
                    return anySubResource ? S3RequestType.Unsupported : S3RequestType.BucketWrite;
                }
                if (hasBucket && hasKey)
                {
                    if (queryExists("tagging")) return S3RequestType.ObjectWriteTags;
                    if (queryExists("acl")) return S3RequestType.ObjectWriteAcl;
                    if (queryExists("legal-hold")) return S3RequestType.ObjectWriteLegalHold;
                    if (queryExists("retention")) return S3RequestType.ObjectWriteRetention;
                    bool hasUploadId = queryExistsAny(UploadIdKeys);
                    bool hasPartNumber = queryExistsAny(PartNumberKeys);
                    if (hasPartNumber && hasUploadId)
                        return copySourcePresent ? S3RequestType.ObjectUploadPartCopy : S3RequestType.ObjectUploadPart;
                    // An upload ID or part number alone must never overwrite the object.
                    if (hasUploadId || hasPartNumber || anySubResource) return S3RequestType.Unsupported;
                    if (copySourcePresent) return S3RequestType.ObjectCopy;
                    return S3RequestType.ObjectWrite;
                }
                break;

            case "POST":
                if (hasBucket)
                {
                    if (queryExists("delete"))
                        return hasKey ? S3RequestType.Unsupported : S3RequestType.ObjectDeleteMultiple;

                    if (hasKey)
                    {
                        if (queryExists("restore")) return S3RequestType.ObjectRestore;
                        if (queryExists("select") && queryExists("select-type") && getQueryValue("select-type") == "2")
                            return S3RequestType.ObjectSelectContent;
                        if (queryExistsAny(UploadIdKeys)) return S3RequestType.ObjectCompleteMultipartUpload;
                        if (queryExists("uploads")) return S3RequestType.ObjectCreateMultipartUpload;
                    }

                    if (anySubResource) return S3RequestType.Unsupported;
                }
                break;

            case "DELETE":
                if (hasBucket && !hasKey)
                {
                    if (queryExists("acl")) return S3RequestType.BucketDeleteAcl;
                    if (queryExists("tagging")) return S3RequestType.BucketDeleteTags;
                    if (queryExists("website")) return S3RequestType.BucketDeleteWebsite;
                    return anySubResource ? S3RequestType.Unsupported : S3RequestType.BucketDelete;
                }
                if (hasBucket && hasKey)
                {
                    if (queryExists("acl")) return S3RequestType.ObjectDeleteAcl;
                    if (queryExists("tagging")) return S3RequestType.ObjectDeleteTags;
                    if (queryExistsAny(UploadIdKeys)) return S3RequestType.ObjectAbortMultipartUpload;
                    return anySubResource ? S3RequestType.Unsupported : S3RequestType.ObjectDelete;
                }
                break;

            case "OPTIONS":
                return S3RequestType.Options;
        }

        return S3RequestType.Unknown;
    }
}