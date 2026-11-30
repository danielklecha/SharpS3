namespace SharpS3.Storage;

using System;
using System.Collections.Generic;
using System.Linq;
using SharpS3.Models;

/// <summary>
/// Shared S3 user-metadata response helpers.
/// </summary>
internal static class S3MetadataHelper
{
    /// <summary>
    /// Default ACL for resources without a stored ACL: private to the backend's default owner.
    /// </summary>
    internal static AccessControlPolicy CreateDefaultPolicy(Owner owner) => S3AclPolicyBuilder.CreatePrivate(owner);

    /// <summary>Deep-copies an ACL so stored state cannot be changed through a shared reference.</summary>
    internal static AccessControlPolicy CopyAcl(AccessControlPolicy acl) => S3AclPolicyBuilder.Clone(acl);

    /// <summary>Deep-copies a tag set so stored state cannot be changed through a shared reference.</summary>
    internal static Tagging CopyTags(Tagging tags) =>
        new(new TagSet((tags.Tags?.Tags ?? new List<Tag>()).Select(tag => new Tag(tag.Key, tag.Value)).ToList()));

    internal static void PopulateMetadataHeaders(
        S3ObjectPayload payload,
        Dictionary<string, string>? metadata)
    {
        if (metadata == null)
            return;

        foreach (var pair in S3SystemMetadata.ToResponseHeaders(metadata))
            payload.Headers[pair.Key] = pair.Value;

        string? contentType = S3SystemMetadata.GetContentTypeOverride(metadata);
        if (contentType != null)
            payload.ContentType = contentType;
    }
}
