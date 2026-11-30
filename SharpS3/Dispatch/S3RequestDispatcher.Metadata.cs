namespace SharpS3.Dispatch;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Serialization;
using SharpS3.Storage;
using SharpS3.Streams;

public partial class S3RequestDispatcher
{
    private const int MaxUserMetadataBytes = 2048;

    /// <summary>
    /// Builds the metadata stored with a new object: x-amz-meta-* user entries plus standard system headers.
    /// </summary>
    private static Dictionary<string, string> BuildObjectMetadata(S3Request req, bool includeContentTypeOverride = false)
    {
        var metadata = ExtractUserMetadata(req);
        long userBytes = 0;
        foreach (var pair in metadata)
            userBytes += Encoding.UTF8.GetByteCount(pair.Key) + Encoding.UTF8.GetByteCount(pair.Value ?? string.Empty);
        if (userBytes > MaxUserMetadataBytes)
            throw new S3Exception(new Error(ErrorCode.MetadataTooLarge));

        S3SystemMetadata.CaptureFromRequest(req, metadata);
        if (includeContentTypeOverride && !string.IsNullOrEmpty(req.ContentType))
            metadata[S3SystemMetadata.ToKey(S3SystemMetadata.ContentTypeHeader)] = req.ContentType!;
        return metadata;
    }

    /// <summary>
    /// Parses the URL-encoded x-amz-tagging header, or returns null when it is absent.
    /// </summary>
    private static Tagging? ParseTaggingHeader(S3Request req)
    {
        string? header = req.RetrieveHeaderValue("x-amz-tagging");
        if (header == null)
            return null;

        var tags = new List<Tag>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string pair in header.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = Uri.UnescapeDataString((eq < 0 ? pair : pair.Substring(0, eq)).Replace('+', ' '));
            string value = eq < 0 ? string.Empty : Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
            if (key.Length == 0 || key.Length > 128 || value.Length > 256 || !seen.Add(key))
                throw new S3Exception(new Error(ErrorCode.InvalidArgument, "The x-amz-tagging header is invalid."));
            tags.Add(new Tag(key, value));
        }

        if (tags.Count > 10)
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Object tags cannot be greater than 10."));
        return new Tagging(new TagSet(tags));
    }

    private void EnsureTaggingSupported(Tagging? tagging)
    {
        if (tagging != null && _Backend.SetObjectTagsService == null)
            throw new S3Exception(new Error(ErrorCode.NotImplemented, "The storage backend does not support object tagging."));
    }

    /// <summary>
    /// Applies x-amz-tagging-directive: REPLACE uses the request's tags; COPY (default) copies the source tags.
    /// </summary>
    private async Task ApplyCopyTagsAsync(S3Request req, bool replaceTags, Tagging? replacement, string? destinationVersionId, CancellationToken cancellationToken)
    {
        if (_Backend.SetObjectTagsService == null)
            return;

        Tagging? tags = replacement;
        if (!replaceTags && _Backend.GetObjectTagsService != null)
        {
            try
            {
                tags = await _Backend.GetObjectTagsService.GetObjectTagsAsync(req.CopySourceBucket!, req.CopySourceKey!, req.CopySourceVersionId, cancellationToken).ConfigureAwait(false);
            }
            catch (S3Exception ex) when (ex.Error?.Code == ErrorCode.NoSuchTagSet || ex.Error?.Code == ErrorCode.NoSuchKey || ex.Error?.Code == ErrorCode.NoSuchVersion)
            {
                tags = null;
            }
        }

        if (tags?.Tags?.Tags != null && tags.Tags.Tags.Count > 0)
            await _Backend.SetObjectTagsService.SetObjectTagsAsync(req.Bucket!, req.Key!, tags, destinationVersionId, cancellationToken).ConfigureAwait(false);
        else if (_Backend.DeleteObjectTagsService != null)
            await _Backend.DeleteObjectTagsService.DeleteObjectTagsAsync(req.Bucket!, req.Key!, destinationVersionId, cancellationToken).ConfigureAwait(false);
    }

    private static Dictionary<string, string> ExtractUserMetadata(S3Request req)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in req.Headers)
        {
            if (h.Key.StartsWith("x-amz-meta-", StringComparison.OrdinalIgnoreCase))
            {
                string key = h.Key.Substring("x-amz-meta-".Length);
                dict[key] = string.Join(",", h.Value);
            }
        }
        return dict;
    }
}
