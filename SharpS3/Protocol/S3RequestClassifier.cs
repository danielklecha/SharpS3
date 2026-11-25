namespace SharpS3.Protocol;

using System;
using SharpS3.Models;

/// <summary>
/// Classifies HTTP requests into strongly-typed <see cref="S3RequestType"/> instances based on method, path, headers, and query parameters.
/// </summary>
public static class S3RequestClassifier
{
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
        switch (httpMethod?.ToUpperInvariant())
        {
            case "HEAD":
                if (string.IsNullOrEmpty(bucket) && string.IsNullOrEmpty(key))
                    return S3RequestType.ServiceExists;
                if (!string.IsNullOrEmpty(bucket) && string.IsNullOrEmpty(key))
                    return S3RequestType.BucketExists;
                if (!string.IsNullOrEmpty(bucket) && !string.IsNullOrEmpty(key))
                    return S3RequestType.ObjectExists;
                break;

            case "GET":
                if (string.IsNullOrEmpty(bucket) && string.IsNullOrEmpty(key))
                {
                    return S3RequestType.ListBuckets;
                }
                if (!string.IsNullOrEmpty(bucket) && string.IsNullOrEmpty(key))
                {
                    if (queryExists("acl")) return S3RequestType.BucketReadAcl;
                    if (queryExists("location")) return S3RequestType.BucketReadLocation;
                    if (queryExists("logging")) return S3RequestType.BucketReadLogging;
                    if (queryExists("tagging")) return S3RequestType.BucketReadTags;
                    if (queryExists("uploads")) return S3RequestType.BucketReadMultipartUploads;
                    if (queryExists("versions")) return S3RequestType.BucketReadVersions;
                    if (queryExists("versioning")) return S3RequestType.BucketReadVersioning;
                    if (queryExists("website")) return S3RequestType.BucketReadWebsite;
                    return S3RequestType.BucketRead;
                }
                if (!string.IsNullOrEmpty(bucket) && !string.IsNullOrEmpty(key))
                {
                    if (hasRange) return S3RequestType.ObjectReadRange;
                    if (queryExists("acl")) return S3RequestType.ObjectReadAcl;
                    if (queryExists("legal-hold")) return S3RequestType.ObjectReadLegalHold;
                    if (queryExistsAny(new[] { "uploadid", "uploadId", "UploadId" })) return S3RequestType.ObjectReadParts;
                    if (queryExists("retention")) return S3RequestType.ObjectReadRetention;
                    if (queryExists("tagging")) return S3RequestType.ObjectReadTags;
                    return S3RequestType.ObjectRead;
                }
                break;

            case "PUT":
                if (!string.IsNullOrEmpty(bucket) && string.IsNullOrEmpty(key))
                {
                    if (queryExists("acl")) return S3RequestType.BucketWriteAcl;
                    if (queryExists("logging")) return S3RequestType.BucketWriteLogging;
                    if (queryExists("tagging")) return S3RequestType.BucketWriteTags;
                    if (queryExists("versioning")) return S3RequestType.BucketWriteVersioning;
                    if (queryExists("website")) return S3RequestType.BucketWriteWebsite;
                    return S3RequestType.BucketWrite;
                }
                if (!string.IsNullOrEmpty(bucket) && !string.IsNullOrEmpty(key))
                {
                    if (queryExists("tagging")) return S3RequestType.ObjectWriteTags;
                    if (queryExists("acl")) return S3RequestType.ObjectWriteAcl;
                    if (queryExists("legal-hold")) return S3RequestType.ObjectWriteLegalHold;
                    if (queryExists("retention")) return S3RequestType.ObjectWriteRetention;
                    if (queryExistsAny(new[] { "partnumber", "partNumber", "PartNumber" }) && queryExistsAny(new[] { "uploadid", "uploadId", "UploadId" }))
                        return copySourcePresent ? S3RequestType.ObjectUploadPartCopy : S3RequestType.ObjectUploadPart;
                    if (copySourcePresent) return S3RequestType.ObjectCopy;
                    return S3RequestType.ObjectWrite;
                }
                break;

            case "POST":
                if (!string.IsNullOrEmpty(bucket))
                {
                    if (queryExists("delete"))
                        return S3RequestType.ObjectDeleteMultiple;

                    if (!string.IsNullOrEmpty(key))
                    {
                        if (queryExists("restore")) return S3RequestType.ObjectRestore;
                        if (queryExists("select") && queryExists("select-type") && getQueryValue("select-type") == "2")
                            return S3RequestType.ObjectSelectContent;
                        if (queryExistsAny(new[] { "uploadid", "uploadId", "UploadId" })) return S3RequestType.ObjectCompleteMultipartUpload;
                        if (queryExists("uploads")) return S3RequestType.ObjectCreateMultipartUpload;
                    }
                }
                break;

            case "DELETE":
                if (!string.IsNullOrEmpty(bucket) && string.IsNullOrEmpty(key))
                {
                    if (queryExists("acl")) return S3RequestType.BucketDeleteAcl;
                    if (queryExists("tagging")) return S3RequestType.BucketDeleteTags;
                    if (queryExists("website")) return S3RequestType.BucketDeleteWebsite;
                    return S3RequestType.BucketDelete;
                }
                if (!string.IsNullOrEmpty(bucket) && !string.IsNullOrEmpty(key))
                {
                    if (queryExists("acl")) return S3RequestType.ObjectDeleteAcl;
                    if (queryExists("tagging")) return S3RequestType.ObjectDeleteTags;
                    if (queryExistsAny(new[] { "uploadid", "uploadId", "UploadId" })) return S3RequestType.ObjectAbortMultipartUpload;
                    return S3RequestType.ObjectDelete;
                }
                break;

            case "OPTIONS":
                return S3RequestType.Options;
        }

        return S3RequestType.Unknown;
    }
}
