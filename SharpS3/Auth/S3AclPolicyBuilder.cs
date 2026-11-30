namespace SharpS3.Auth;

using System;
using System.Collections.Generic;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;

/// <summary>
/// Builds and validates access control policies from canned ACL headers, grant headers, and ACL request bodies.
/// </summary>
internal static class S3AclPolicyBuilder
{
    private static readonly (string Header, PermissionEnum Permission)[] GrantHeaders =
    {
        ("x-amz-grant-read", PermissionEnum.Read),
        ("x-amz-grant-write", PermissionEnum.Write),
        ("x-amz-grant-read-acp", PermissionEnum.ReadAcp),
        ("x-amz-grant-write-acp", PermissionEnum.WriteAcp),
        ("x-amz-grant-full-control", PermissionEnum.FullControl)
    };

    internal static bool HasAclHeaders(S3Request request)
    {
        if (request.HeaderExists("x-amz-acl")) return true;
        foreach (var (header, _) in GrantHeaders)
            if (request.HeaderExists(header)) return true;
        return false;
    }

    internal static Owner CreateOwner(string id) => new(id, id);

    internal static AccessControlPolicy CreatePrivate(Owner owner) =>
        new(CopyOwner(owner), new AccessControlList(new List<Grant> { new(CanonicalGrantee(owner.ID), PermissionEnum.FullControl) }));

    /// <summary>
    /// Builds a policy from the x-amz-acl or x-amz-grant-* headers, or returns null when none are present.
    /// </summary>
    internal static AccessControlPolicy? FromHeaders(S3Request request, Owner owner, string? bucketOwnerId, bool forBucket)
    {
        string? canned = request.RetrieveHeaderValue("x-amz-acl");
        bool hasGrants = false;
        foreach (var (header, _) in GrantHeaders)
            hasGrants |= request.HeaderExists(header);

        if (canned != null && hasGrants)
            throw new S3Exception(new Error(ErrorCode.InvalidRequest, "Specifying both Canned ACLs and Header Grants is not allowed."));
        if (canned != null)
            return FromCanned(canned.Trim(), owner, bucketOwnerId, forBucket);
        if (!hasGrants)
            return null;

        var grants = new List<Grant>();
        foreach (var (header, permission) in GrantHeaders)
        {
            if (!request.Headers.TryGetValue(header, out string[]? values))
                continue;
            foreach (string value in values)
            {
                foreach (string rawGrantee in SplitGrantees(value))
                    grants.Add(new Grant(ParseGrantee(rawGrantee), permission));
            }
        }

        return new AccessControlPolicy(CopyOwner(owner), new AccessControlList(grants));
    }

    /// <summary>
    /// Validates an uploaded ACL and pins its owner to the current owner. Changing ownership through an ACL is denied.
    /// </summary>
    internal static AccessControlPolicy NormalizeUploaded(AccessControlPolicy policy, Owner currentOwner, bool allowOwnerChange = false)
    {
        if (policy == null) throw new S3Exception(new Error(ErrorCode.MalformedACLError));
        if (allowOwnerChange && policy.Owner != null && !string.IsNullOrEmpty(policy.Owner.ID))
            currentOwner = policy.Owner;
        if (policy.Owner != null && !string.IsNullOrEmpty(policy.Owner.ID) &&
            !string.Equals(policy.Owner.ID, currentOwner.ID, StringComparison.Ordinal))
        {
            throw new S3Exception(new Error(ErrorCode.AccessDenied, "The ACL owner cannot be changed."));
        }

        var grants = new List<Grant>();
        if (policy.Acl?.Grants != null)
        {
            foreach (Grant grant in policy.Acl.Grants)
            {
                if (grant?.Grantee == null)
                    throw new S3Exception(new Error(ErrorCode.MalformedACLError));
                grants.Add(new Grant(ValidateGrantee(grant.Grantee), grant.Permission));
            }
        }

        return new AccessControlPolicy(CopyOwner(currentOwner), new AccessControlList(grants));
    }

    internal static AccessControlPolicy Clone(AccessControlPolicy policy)
    {
        var grants = new List<Grant>();
        if (policy.Acl?.Grants != null)
        {
            foreach (Grant grant in policy.Acl.Grants)
            {
                if (grant?.Grantee == null) continue;
                grants.Add(new Grant(CloneGrantee(grant.Grantee), grant.Permission));
            }
        }

        return new AccessControlPolicy(policy.Owner == null ? null! : CopyOwner(policy.Owner), new AccessControlList(grants));
    }

    private static AccessControlPolicy FromCanned(string canned, Owner owner, string? bucketOwnerId, bool forBucket)
    {
        var grants = new List<Grant> { new(CanonicalGrantee(owner.ID), PermissionEnum.FullControl) };
        switch (canned)
        {
            case "private":
                break;
            case "aws-exec-read":
            case "log-delivery-write":
                throw new S3Exception(new Error(ErrorCode.NotImplemented,
                    $"The canned ACL '{canned}' is not supported."));
            case "public-read":
                grants.Add(new Grant(GroupGrantee(S3AclAuthorizer.AllUsersUri), PermissionEnum.Read));
                break;
            case "public-read-write":
                grants.Add(new Grant(GroupGrantee(S3AclAuthorizer.AllUsersUri), PermissionEnum.Read));
                grants.Add(new Grant(GroupGrantee(S3AclAuthorizer.AllUsersUri), PermissionEnum.Write));
                break;
            case "authenticated-read":
                grants.Add(new Grant(GroupGrantee(S3AclAuthorizer.AuthenticatedUsersUri), PermissionEnum.Read));
                break;
            case "bucket-owner-read":
            case "bucket-owner-full-control":
                if (!forBucket && !string.IsNullOrEmpty(bucketOwnerId) &&
                    !string.Equals(bucketOwnerId, owner.ID, StringComparison.Ordinal))
                {
                    grants.Add(new Grant(CanonicalGrantee(bucketOwnerId!),
                        canned == "bucket-owner-read" ? PermissionEnum.Read : PermissionEnum.FullControl));
                }
                break;
            default:
                throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Unknown canned ACL '" + canned + "'."));
        }

        return new AccessControlPolicy(CopyOwner(owner), new AccessControlList(grants));
    }

    private static IEnumerable<string> SplitGrantees(string value)
    {
        int start = 0;
        bool inQuotes = false;
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '"') inQuotes = !inQuotes;
            else if (value[i] == ',' && !inQuotes)
            {
                string part = value.Substring(start, i - start).Trim();
                if (part.Length > 0) yield return part;
                start = i + 1;
            }
        }

        string last = value.Substring(start).Trim();
        if (last.Length > 0) yield return last;
    }

    private static Grantee ParseGrantee(string raw)
    {
        int eq = raw.IndexOf('=');
        if (eq <= 0)
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Invalid grant header value."));
        string type = raw.Substring(0, eq).Trim();
        string value = raw.Substring(eq + 1).Trim().Trim('"');
        if (value.Length == 0)
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Invalid grant header value."));

        if (type.Equals("id", StringComparison.OrdinalIgnoreCase))
            return CanonicalGrantee(value);
        if (type.Equals("uri", StringComparison.OrdinalIgnoreCase))
            return ValidateGrantee(GroupGrantee(value));
        if (type.Equals("emailAddress", StringComparison.OrdinalIgnoreCase))
            throw new S3Exception(new Error(ErrorCode.UnresolvableGrantByEmailAddress));
        throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Invalid grant header value."));
    }

    private static Grantee ValidateGrantee(Grantee grantee)
    {
        if (grantee.GranteeType == "AmazonCustomerByEmail" || !string.IsNullOrEmpty(grantee.EmailAddress))
            throw new S3Exception(new Error(ErrorCode.UnresolvableGrantByEmailAddress));
        if (!string.IsNullOrEmpty(grantee.URI))
        {
            if (grantee.URI.Equals(S3AclAuthorizer.LogDeliveryUri, StringComparison.OrdinalIgnoreCase))
                throw new S3Exception(new Error(ErrorCode.NotImplemented, "LogDelivery ACL grants are not supported."));

            if (!grantee.URI.Equals(S3AclAuthorizer.AllUsersUri, StringComparison.OrdinalIgnoreCase) &&
                !grantee.URI.Equals(S3AclAuthorizer.AuthenticatedUsersUri, StringComparison.OrdinalIgnoreCase))
            {
                throw new S3Exception(new Error(ErrorCode.InvalidArgument, "Invalid group URI."));
            }

            return GroupGrantee(grantee.URI);
        }

        if (string.IsNullOrEmpty(grantee.ID))
            throw new S3Exception(new Error(ErrorCode.MalformedACLError));
        return CanonicalGrantee(grantee.ID);
    }

    private static Grantee CloneGrantee(Grantee grantee) =>
        !string.IsNullOrEmpty(grantee.URI) ? GroupGrantee(grantee.URI) :
        new CanonicalUser { ID = grantee.ID, DisplayName = grantee.DisplayName, EmailAddress = grantee.EmailAddress };

    private static Grantee CanonicalGrantee(string id) => new CanonicalUser { ID = id, DisplayName = id };

    private static Grantee GroupGrantee(string uri) => new Group { URI = uri };

    private static Owner CopyOwner(Owner owner) => new(owner.ID, owner.DisplayName);
}
