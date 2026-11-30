namespace SharpS3.Protocol;

using System;
using System.Globalization;
using System.Linq;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3.Models;

/// <summary>
/// Evaluates HTTP conditional request headers (If-Match, If-None-Match, If-Modified-Since, If-Unmodified-Since,
/// and copy-source conditional headers) per RFC 9110 §13.2.2.
/// </summary>
public static class ConditionalHeaderEvaluator
{
    /// <summary>
    /// Evaluates standard HTTP conditional headers (If-Match, If-Unmodified-Since, If-None-Match, If-Modified-Since)
    /// following RFC 9110 §13.2.2 precedence rules.
    /// </summary>
    /// <param name="req">The S3 request containing conditional headers.</param>
    /// <param name="etag">The object ETag.</param>
    /// <param name="lastModified">The object last modified timestamp.</param>
    /// <param name="notModified">Outputs true if the resource was not modified (e.g. 304 Not Modified).</param>
    public static void EvaluateConditionalHeaders(S3Request req, string? etag, DateTime lastModified, out bool notModified)
    {
        notModified = false;
        string cleanEtag = (etag ?? string.Empty).Trim('"');
        DateTime utcLastMod = lastModified.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(lastModified, DateTimeKind.Utc)
            : lastModified.ToUniversalTime();

        // 1. If-Match
        if (req.IfMatch != null && req.IfMatch.Count > 0)
        {
            bool match = req.IfMatch.Any(t => t == "*" || ConstantTimeHelper.FixedTimeEqualsString(t.Trim('"'), cleanEtag));
            if (!match)
            {
                throw new S3Exception(new Error(ErrorCode.PreconditionFailed, "At least one of the pre-conditions you specified did not hold."));
            }
        }
        // 2. If-Unmodified-Since (evaluated only if If-Match is absent, per RFC 9110 §13.1.4)
        else if (req.IfUnmodifiedSince.HasValue)
        {
            long lastModSec = new DateTimeOffset(utcLastMod).ToUnixTimeSeconds();
            long unmodSec = new DateTimeOffset(req.IfUnmodifiedSince.Value).ToUnixTimeSeconds();
            if (lastModSec > unmodSec)
            {
                throw new S3Exception(new Error(ErrorCode.PreconditionFailed, "At least one of the pre-conditions you specified did not hold."));
            }
        }

        // 3. If-None-Match
        if (req.IfNoneMatch != null && req.IfNoneMatch.Count > 0)
        {
            bool match = req.IfNoneMatch.Any(t => t == "*" || ConstantTimeHelper.FixedTimeEqualsString(t.Trim('"'), cleanEtag));
            if (match)
            {
                if (req.HttpMethod == "GET" || req.HttpMethod == "HEAD")
                {
                    notModified = true;
                    return;
                }
                throw new S3Exception(new Error(ErrorCode.PreconditionFailed, "At least one of the pre-conditions you specified did not hold."));
            }
            // Per RFC 9110 §13.1.3: if If-None-Match is present, If-Modified-Since must be ignored.
            return;
        }

        // 4. If-Modified-Since (evaluated only if If-None-Match is absent, per RFC 9110 §13.1.3)
        if (req.IfModifiedSince.HasValue && (req.HttpMethod == "GET" || req.HttpMethod == "HEAD"))
        {
            long lastModSec = new DateTimeOffset(utcLastMod).ToUnixTimeSeconds();
            long modSec = new DateTimeOffset(req.IfModifiedSince.Value).ToUnixTimeSeconds();
            if (lastModSec <= modSec)
            {
                notModified = true;
                return;
            }
        }
    }

    /// <summary>
    /// Evaluates S3 copy-source conditional headers (x-amz-copy-source-if-*) following RFC 9110 precedence rules.
    /// </summary>
    /// <param name="req">The S3 request containing copy source conditional headers.</param>
    /// <param name="etag">The source object ETag.</param>
    /// <param name="lastModified">The source object last modified timestamp.</param>
    public static void EvaluateCopySourceConditionalHeaders(S3Request req, string? etag, DateTime lastModified)
    {
        string cleanEtag = (etag ?? string.Empty).Trim('"');
        DateTime utcLastMod = lastModified.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(lastModified, DateTimeKind.Utc)
            : lastModified.ToUniversalTime();

        // 1. x-amz-copy-source-if-match
        if (req.CopySourceIfMatch != null && req.CopySourceIfMatch.Count > 0)
        {
            bool match = req.CopySourceIfMatch.Any(t => t == "*" || ConstantTimeHelper.FixedTimeEqualsString(t.Trim('"'), cleanEtag));
            if (!match) throw new S3Exception(new Error(ErrorCode.PreconditionFailed));
        }
        // 2. x-amz-copy-source-if-unmodified-since (only if If-Match is absent)
        else if (req.CopySourceIfUnmodifiedSince.HasValue)
        {
            long lastModSec = new DateTimeOffset(utcLastMod).ToUnixTimeSeconds();
            long unmodSec = new DateTimeOffset(req.CopySourceIfUnmodifiedSince.Value).ToUnixTimeSeconds();
            if (lastModSec > unmodSec)
            {
                throw new S3Exception(new Error(ErrorCode.PreconditionFailed));
            }
        }

        // 3. x-amz-copy-source-if-none-match
        if (req.CopySourceIfNoneMatch != null && req.CopySourceIfNoneMatch.Count > 0)
        {
            bool match = req.CopySourceIfNoneMatch.Any(t => t == "*" || ConstantTimeHelper.FixedTimeEqualsString(t.Trim('"'), cleanEtag));
            if (match) throw new S3Exception(new Error(ErrorCode.PreconditionFailed));
            // Skip if-modified-since when if-none-match is present
            return;
        }

        // 4. x-amz-copy-source-if-modified-since (only if If-None-Match is absent)
        if (req.CopySourceIfModifiedSince.HasValue)
        {
            long lastModSec = new DateTimeOffset(utcLastMod).ToUnixTimeSeconds();
            long modSec = new DateTimeOffset(req.CopySourceIfModifiedSince.Value).ToUnixTimeSeconds();
            if (lastModSec <= modSec) throw new S3Exception(new Error(ErrorCode.PreconditionFailed));
        }
    }
}
