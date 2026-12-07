namespace SharpS3.Tests.Unit.Auth;

using System;
using System.Collections.Generic;
using System.IO;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Auth;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;

[TestClass]
public class S3AclPolicyBuilderTests
{
    private static S3Request RequestWithHeaders(Dictionary<string, string[]> headers) =>
        new("PUT", "/bucket/key", new Dictionary<string, string>(), headers, Stream.Null);

    private static readonly Owner Owner = new("owner-id", "owner-name");

    [TestMethod]
    public void HasAclHeaders_CannedAcl_ReturnsTrue()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "private" } });
        S3AclPolicyBuilder.HasAclHeaders(req).Should().BeTrue();
    }

    [TestMethod]
    public void HasAclHeaders_GrantHeader_ReturnsTrue()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-grant-read"] = new[] { "id=abc" } });
        S3AclPolicyBuilder.HasAclHeaders(req).Should().BeTrue();
    }

    [TestMethod]
    public void HasAclHeaders_NoAclHeaders_ReturnsFalse()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]>());
        S3AclPolicyBuilder.HasAclHeaders(req).Should().BeFalse();
    }

    [TestMethod]
    public void CreateOwner_ReturnsOwnerWithSameIdAndDisplayName()
    {
        var owner = S3AclPolicyBuilder.CreateOwner("abc");
        owner.ID.Should().Be("abc");
        owner.DisplayName.Should().Be("abc");
    }

    [TestMethod]
    public void CreatePrivate_ReturnsFullControlForOwner()
    {
        var policy = S3AclPolicyBuilder.CreatePrivate(Owner);
        policy.Owner.ID.Should().Be("owner-id");
        policy.Acl.Grants.Should().ContainSingle();
        policy.Acl.Grants[0].Grantee.ID.Should().Be("owner-id");
        policy.Acl.Grants[0].Permission.Should().Be(PermissionEnum.FullControl);
    }

    [TestMethod]
    public void FromHeaders_CannedAndGrants_ThrowsInvalidRequest()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]>
        {
            ["x-amz-acl"] = new[] { "private" },
            ["x-amz-grant-read"] = new[] { "id=abc" }
        });
        Action act = () => S3AclPolicyBuilder.FromHeaders(req, Owner, null, false);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidRequest);
    }

    [TestMethod]
    public void FromHeaders_CannedPrivate_ReturnsOwnerFullControl()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "private" } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, null, false);
        policy.Should().NotBeNull();
        policy.Owner.ID.Should().Be("owner-id");
    }

    [TestMethod]
    public void FromHeaders_CannedAwsExecRead_ThrowsNotImplemented()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "aws-exec-read" } });
        Action act = () => S3AclPolicyBuilder.FromHeaders(req, Owner, null, false);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public void FromHeaders_CannedLogDeliveryWrite_ThrowsNotImplemented()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "log-delivery-write" } });
        Action act = () => S3AclPolicyBuilder.FromHeaders(req, Owner, null, false);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.NotImplemented);
    }

    [TestMethod]
    public void FromHeaders_CannedPublicRead_AddsAllUsersRead()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "public-read" } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, null, false);
        policy.Acl.Grants.Should().HaveCount(2);
        policy.Acl.Grants.Should().Contain(g => g.Grantee.URI == S3AclAuthorizer.AllUsersUri && g.Permission == PermissionEnum.Read);
    }

    [TestMethod]
    public void FromHeaders_CannedPublicReadWrite_AddsAllUsersReadAndWrite()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "public-read-write" } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, null, false);
        policy.Acl.Grants.Should().HaveCount(3);
    }

    [TestMethod]
    public void FromHeaders_CannedAuthenticatedRead_AddsAuthenticatedUsersRead()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "authenticated-read" } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, null, false);
        policy.Acl.Grants.Should().Contain(g => g.Grantee.URI == S3AclAuthorizer.AuthenticatedUsersUri && g.Permission == PermissionEnum.Read);
    }

    [TestMethod]
    public void FromHeaders_CannedUnknown_ThrowsInvalidArgument()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "weird-acl" } });
        Action act = () => S3AclPolicyBuilder.FromHeaders(req, Owner, null, false);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
    }

    [TestMethod]
    public void FromHeaders_NoAclHeaders_ReturnsNull()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]>());
        S3AclPolicyBuilder.FromHeaders(req, Owner, null, false).Should().BeNull();
    }

    [TestMethod]
    public void FromHeaders_GrantRead_AddsCanonicalGrantee()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-grant-read"] = new[] { "id=grantee-id" } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, null, false);
        policy.Should().NotBeNull();
        policy.Acl.Grants.Should().ContainSingle();
        policy.Acl.Grants[0].Grantee.ID.Should().Be("grantee-id");
        policy.Acl.Grants[0].Permission.Should().Be(PermissionEnum.Read);
    }

    [TestMethod]
    public void FromHeaders_GrantFullControl_AddsFullControl()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-grant-full-control"] = new[] { "uri=" + S3AclAuthorizer.AllUsersUri } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, null, false);
        policy.Acl.Grants.Should().ContainSingle(g => g.Permission == PermissionEnum.FullControl && g.Grantee.URI == S3AclAuthorizer.AllUsersUri);
    }

    [TestMethod]
    public void FromHeaders_BucketOwnerRead_MatchingOwner_NoExtraGrant()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "bucket-owner-read" } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, "owner-id", false);
        policy.Acl.Grants.Should().HaveCount(1);
    }

    [TestMethod]
    public void FromHeaders_BucketOwnerRead_DifferentOwner_AddsGrant()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "bucket-owner-read" } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, "other-id", false);
        policy.Acl.Grants.Should().HaveCount(2);
    }

    [TestMethod]
    public void FromHeaders_BucketOwnerFullControl_MatchingOwner_NoExtraGrant()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "bucket-owner-full-control" } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, "owner-id", false);
        policy.Acl.Grants.Should().HaveCount(1);
    }

    [TestMethod]
    public void NormalizeUploaded_NullPolicy_ThrowsMalformedACLError()
    {
        Action act = () => S3AclPolicyBuilder.NormalizeUploaded(null!, Owner, false);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.MalformedACLError);
    }

    [TestMethod]
    public void NormalizeUploaded_AllowOwnerChange_UsesPolicyOwner()
    {
        var policy = new AccessControlPolicy(new Owner("new-owner", "new"), new AccessControlList(new List<Grant>()));
        var result = S3AclPolicyBuilder.NormalizeUploaded(policy, Owner, true);
        result.Owner.ID.Should().Be("new-owner");
    }

    [TestMethod]
    public void NormalizeUploaded_OwnerMismatch_ThrowsAccessDenied()
    {
        var policy = new AccessControlPolicy(new Owner("other-owner", "other"), new AccessControlList(new List<Grant>()));
        Action act = () => S3AclPolicyBuilder.NormalizeUploaded(policy, Owner, false);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.AccessDenied);
    }

    [TestMethod]
    public void NormalizeUploaded_NullGrantee_ThrowsMalformedACLError()
    {
        var policy = new AccessControlPolicy(Owner, new AccessControlList(new List<Grant> { new Grant(null!, PermissionEnum.Read) }));
        Action act = () => S3AclPolicyBuilder.NormalizeUploaded(policy, Owner, false);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.MalformedACLError);
    }

    [TestMethod]
    public void NormalizeUploaded_AmazonCustomerByEmailGrantee_ThrowsUnresolvableGrantByEmailAddress()
    {
        var policy = new AccessControlPolicy(Owner, new AccessControlList(new List<Grant>
        {
            new Grant(new AmazonCustomerByEmail(), PermissionEnum.Read)
        }));
        Action act = () => S3AclPolicyBuilder.NormalizeUploaded(policy, Owner, false);
        act.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.UnresolvableGrantByEmailAddress);
    }

    [TestMethod]
    public void Clone_ReturnsCopyWithSameGrants()
    {
        var policy = new AccessControlPolicy(Owner, new AccessControlList(new List<Grant>
        {
            new Grant(new CanonicalUser { ID = "id1", DisplayName = "dn1" }, PermissionEnum.Read)
        }));
        var clone = S3AclPolicyBuilder.Clone(policy);
        clone.Owner.ID.Should().Be("owner-id");
        clone.Acl.Grants.Should().HaveCount(1);
        clone.Acl.Grants[0].Grantee.ID.Should().Be("id1");
    }

    [TestMethod]
    public void Clone_NullGrantee_Skips()
    {
        var policy = new AccessControlPolicy(Owner, new AccessControlList(new List<Grant>
        {
            new Grant(null!, PermissionEnum.Read)
        }));
        var clone = S3AclPolicyBuilder.Clone(policy);
        clone.Acl.Grants.Should().BeEmpty();
    }
    [TestMethod]
    public void FromHeaders_BucketOwnerRead_ForBucket_AddsGrant()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "bucket-owner-read" } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, "owner-id", true);
        policy.Acl.Grants.Should().HaveCount(1);
    }

    [TestMethod]
    public void FromHeaders_BucketOwnerFullControl_ForBucket_AddsGrant()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "bucket-owner-full-control" } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, "owner-id", true);
        policy.Acl.Grants.Should().HaveCount(1);
    }

    [TestMethod]
    public void FromHeaders_BucketOwnerRead_ForBucket_DifferentBucketOwner_NoGrant()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "bucket-owner-read" } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, "other-id", true);
        policy.Acl.Grants.Should().HaveCount(1);
    }

    [TestMethod]
    public void ValidateGrantee_AllUsersUri_ReturnsGroupGrantee()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-grant-read"] = new[] { "uri=" + S3AclAuthorizer.AllUsersUri } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, null, false);
        policy.Acl.Grants[0].Grantee.URI.Should().Be(S3AclAuthorizer.AllUsersUri);
    }

    [TestMethod]
    public void ValidateGrantee_AuthenticatedUsersUri_ReturnsGroupGrantee()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-grant-read"] = new[] { "uri=" + S3AclAuthorizer.AuthenticatedUsersUri } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, null, false);
        policy.Acl.Grants[0].Grantee.URI.Should().Be(S3AclAuthorizer.AuthenticatedUsersUri);
    }

    [TestMethod]
    public void CanonicalGrantee_ReturnsCanonicalUser()
    {
        var policy = S3AclPolicyBuilder.CreatePrivate(Owner);
        policy.Acl.Grants[0].Grantee.Should().BeOfType<CanonicalUser>();
        ((CanonicalUser)policy.Acl.Grants[0].Grantee!).ID.Should().Be("owner-id");
    }

    [TestMethod]
    public void GroupGrantee_ReturnsGroup()
    {
        var req = RequestWithHeaders(new Dictionary<string, string[]> { ["x-amz-acl"] = new[] { "public-read" } });
        var policy = S3AclPolicyBuilder.FromHeaders(req, Owner, null, false);
        policy.Acl.Grants.Should().Contain(g => g.Grantee is Group && g.Grantee.URI == S3AclAuthorizer.AllUsersUri);
    }

    [TestMethod]
    public void CopyOwner_ReturnsCopy()
    {
        var policy = S3AclPolicyBuilder.CreatePrivate(Owner);
        policy.Owner.ID.Should().Be("owner-id");
        policy.Owner.DisplayName.Should().Be("owner-name");
    }
}