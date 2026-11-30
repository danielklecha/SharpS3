using System.Net;
using System.Xml;
using SharpS3.Auth;
namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3;
using SharpS3.Models;
using SharpS3.Serialization;

[TestClass]
public class ModelsConstructorsTests
{
    [TestMethod]
    public void Model_Parameterized_Constructors_And_Properties()
    {
        var owner = new Owner("owner-id", "owner-name");

        // ObjectVersion
        var dt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var ov = new ObjectVersion("k1", "v1", true, dt, "\"etag\"", 100, owner, StorageClassEnum.STANDARD);
        ov.Key.Should().Be("k1");
        ov.VersionId.Should().Be("v1");
        ov.IsLatest.Should().BeTrue();
        ov.LastModified.Should().Be(dt);
        ov.ETag.Should().Be("\"etag\"");
        ov.Size.Should().Be(100);
        ov.Owner.Should().Be(owner);
        ov.StorageClass.Should().Be(StorageClassEnum.STANDARD);

        // DeleteMarker
        var dm = new DeleteMarker("k2", "v2", false, dt, owner);
        dm.Key.Should().Be("k2");
        dm.VersionId.Should().Be("v2");
        dm.IsLatest.Should().BeFalse();
        dm.LastModified.Should().Be(dt);
        dm.Owner.Should().Be(owner);

        // DeleteError
        var deFromError = new DeleteError(new Error(ErrorCode.AccessDenied, "k3", "v3", "req", "res"));
        deFromError.Key.Should().Be("k3");
        deFromError.VersionId.Should().Be("v3");
        deFromError.Code.Should().Be(ErrorCode.AccessDenied);

        // DeleteMultiple
        var delMulti = new DeleteMultiple(true, new List<SharpS3.Models.Object> { new SharpS3.Models.Object("k4", "v4") });
        delMulti.Quiet.Should().BeTrue();
        delMulti.Objects.Count.Should().Be(1);

        // SharpS3.Models.Object
        var obj = new SharpS3.Models.Object("k5", "v5");
        obj.Key.Should().Be("k5");
        obj.VersionId.Should().Be("v5");

        // ObjectMetadata
        var objMeta = new ObjectMetadata("k5", dt, "\"etag2\"", 200, owner, StorageClassEnum.STANDARD);
        objMeta.Key.Should().Be("k5");
        objMeta.LastModified.Should().Be(dt);
        objMeta.Size.Should().Be(200);
        objMeta.ETag.Should().Be("\"etag2\"");
        objMeta.Owner.Should().Be(owner);
        objMeta.StorageClass.Should().Be(StorageClassEnum.STANDARD);

        // Condition, Redirect, RoutingRule, WebsiteConfiguration
        var cond = new Condition("404", "images/");
        cond.HttpErrorCodeReturnedEquals.Should().Be("404");
        cond.KeyPrefixEquals.Should().Be("images/");

        var redir = new Redirect("cdn.example.com", 301, ProtocolEnum.Https, "new-images/", "index.html");
        redir.HostName.Should().Be("cdn.example.com");
        redir.HttpRedirectCode.Should().Be(301);
        redir.Protocol.Should().Be(ProtocolEnum.Https);
        redir.ReplaceKeyPrefixWith.Should().Be("new-images/");
        redir.ReplaceKeyWith.Should().Be("index.html");

        var rule = new RoutingRule(cond, redir);
        rule.Condition.Should().Be(cond);
        rule.Redirect.Should().Be(redir);

        var webConfig = new WebsiteConfiguration(
            new RedirectAllRequestsTo("example.com", ProtocolEnum.Https),
            new IndexDocument("index.html"),
            new ErrorDocument("error.html"),
            new RoutingRules(new List<RoutingRule> { rule }));
        webConfig.IndexDocument.Suffix.Should().Be("index.html");
        webConfig.ErrorDocument.Key.Should().Be("error.html");
        webConfig.RedirectAllRequestsTo.HostName.Should().Be("example.com");
        webConfig.RoutingRules.Rules.Count.Should().Be(1);

        // CreateBucketConfiguration
        var cbc = new CreateBucketConfiguration("us-west-1");
        cbc.LocationConstraint.Should().Be("us-west-1");

        // LoggingEnabled, BucketLoggingStatus
        var grant = new Grant(new Grantee("grantee1", "Grantee", "uri", "CanonicalUser", "email"), PermissionEnum.FullControl);
        var le = new LoggingEnabled("target-bucket", "logs/", new TargetGrants(new List<Grant> { grant }));
        le.TargetBucket.Should().Be("target-bucket");
        le.TargetPrefix.Should().Be("logs/");
        le.TargetGrants.Grants.Count.Should().Be(1);

        var bls = new BucketLoggingStatus(le);
        bls.Enabled.Should().Be(le);

        // RestoreRequest
        var rr = new RestoreRequest { Days = 10, Tier = RestoreTierEnum.Bulk, Description = "restore description" };
        rr.Days.Should().Be(10);
        rr.Tier.Should().Be(RestoreTierEnum.Bulk);
        rr.Description.Should().Be("restore description");

        // Grantee
        var gEmail = new Grantee("id", "disp", "uri", "AmazonCustomerByEmail", "user@example.com");
        gEmail.EmailAddress.Should().Be("user@example.com");
        gEmail.GranteeType.Should().Be("AmazonCustomerByEmail");

        var gGroup = new Grantee("id", "disp", "http://acs.amazonaws.com/groups/global/AllUsers", "Group", "email");
        gGroup.URI.Should().Be("http://acs.amazonaws.com/groups/global/AllUsers");

        var gCanon = new Grantee("c-id", "display", "uri", "CanonicalUser", "email");
        gCanon.ID.Should().Be("c-id");
        gCanon.DisplayName.Should().Be("display");

        // AccessControlPolicy
        var acp = new AccessControlPolicy(owner, new AccessControlList(new List<Grant> { grant }));
        acp.Owner.Should().Be(owner);
        acp.Acl.Grants.Count.Should().Be(1);
    }

    [TestMethod]
    public void Listing_UrlEncoding_Roundtrip()
    {
        // When urlEncodeListingValues is enabled and EncodingType is "url"
        var owner = new Owner("owner-id", "owner-name");
        var lbr = new ListBucketResult
        {
            Name = "my-bucket",
            Prefix = "folder with spaces & special <chars>/",
            Delimiter = "/",
            EncodingType = "url",
            Contents = new List<ObjectMetadata>
            {
                new ObjectMetadata("folder with spaces & special <chars>/file#1?.txt", DateTime.UtcNow, "\"etag\"", 10, owner)
            }
        };

        lbr.ShouldSerializeEncodingType().Should().BeTrue();
        string xml = ResponseSerializationContext.Run(2, false, true, () => SerializationHelper.SerializeXml(lbr));
        xml.Should().Contain("<EncodingType>url</EncodingType>");

        var deserialized = SerializationHelper.DeserializeXml<ListBucketResult>(xml);
        deserialized.Name.Should().Be("my-bucket");
        deserialized.EncodingType.Should().Be("url");
    }

    [TestMethod]
    public void S3Exception_Message_And_Properties()
    {
        var err = new Error(ErrorCode.NoSuchKey, "file.txt", "v1", "req-1", "/b/file.txt");
        var ex = new S3Exception(err);
        ex.Error.Should().Be(err);
        ex.HttpStatusCode.Should().Be(404);
        ex.Message.Should().Contain("The specified key does not exist.");
        ex.ToString().Should().Contain("The specified key does not exist.");
    }

    [TestMethod]
    public void S3Exception_Constructors_And_EdgeCases()
    {
        // Parameterless / default constructor (error = null, inner = null)
        var defaultEx = new S3Exception();
        defaultEx.Error.Should().BeNull();
        defaultEx.InnerException.Should().BeNull();
        defaultEx.HttpStatusCode.Should().Be(500);
        defaultEx.Message.Should().NotBeNullOrWhiteSpace();

        // Null error with inner exception
        var inner = new InvalidOperationException("Inner failure");
        var nullErrEx = new S3Exception(null, inner);
        nullErrEx.Error.Should().BeNull();
        nullErrEx.InnerException.Should().BeSameAs(inner);
        ((Exception)nullErrEx).InnerException.Should().BeSameAs(inner);
        nullErrEx.HttpStatusCode.Should().Be(500);

        // Error with inner exception
        var err = new Error(ErrorCode.AccessDenied);
        var exWithInner = new S3Exception(err, inner);
        exWithInner.Error.Should().BeSameAs(err);
        exWithInner.InnerException.Should().BeSameAs(inner);
        ((Exception)exWithInner).InnerException.Should().BeSameAs(inner);
        exWithInner.HttpStatusCode.Should().Be(403);
        exWithInner.Message.Should().Be(err.Message);

        // Property setters
        exWithInner.Error = null;
        exWithInner.HttpStatusCode.Should().Be(500);
        exWithInner.Error = err;
        exWithInner.HttpStatusCode.Should().Be(403);
        var inner2 = new ArgumentException("Second inner");
        exWithInner.InnerException = inner2;
        exWithInner.InnerException.Should().BeSameAs(inner2);
    }

    [TestMethod]
    public void TagSet_Constructors_And_PropertyFallback()
    {
        // Parameterless constructor
        var ts1 = new TagSet();
        ts1.Tags.Should().NotBeNull();
        ts1.Tags.Should().BeEmpty();

        // Constructor with list
        var tags = new List<Tag> { new Tag("k1", "v1"), new Tag("k2", "v2") };
        var ts2 = new TagSet(tags);
        ts2.Tags.Should().BeSameAs(tags);
        ts2.Tags.Count.Should().Be(2);

        // Constructor with null list falls back to empty list
        var ts3 = new TagSet(null);
        ts3.Tags.Should().NotBeNull();
        ts3.Tags.Should().BeEmpty();

        // Setting Tags to a new list
        var newTags = new List<Tag> { new Tag("env", "prod") };
        ts2.Tags = newTags;
        ts2.Tags.Should().BeSameAs(newTags);
    }

    [TestMethod]
    public void Tag_Constructors_And_Validation()
    {
        // Parameterless constructor
        var t1 = new Tag();
        t1.Key.Should().BeEmpty();
        t1.Value.Should().BeNull();

        // Parameterized constructor
        var t2 = new Tag("project", "sharps3");
        t2.Key.Should().Be("project");
        t2.Value.Should().Be("sharps3");

        // Constructor with null value
        var t3 = new Tag("project", null);
        t3.Key.Should().Be("project");
        t3.Value.Should().BeNull();

        // Property setters
        t2.Key = "newKey";
        t2.Key.Should().Be("newKey");
        t2.Value = "newVal";
        t2.Value.Should().Be("newVal");

        // Key validation in setter
        Action actSetNull = () => t2.Key = null!;
        actSetNull.Should().Throw<ArgumentNullException>();

        Action actSetEmpty = () => t2.Key = "";
        actSetEmpty.Should().Throw<ArgumentNullException>();

        // Key validation in constructor
        Action actCtorNull = () => new Tag(null!, "val");
        actCtorNull.Should().Throw<ArgumentNullException>();

        Action actCtorEmpty = () => new Tag("", "val");
        actCtorEmpty.Should().Throw<ArgumentNullException>();
    }

    [TestMethod]
    public void RestoreRequest_Days_Validation_And_Branches()
    {
        var rr = new RestoreRequest();
        rr.Days.Should().BeNull();

        // Valid positive days
        rr.Days = 5;
        rr.Days.Should().Be(5);

        // Null days
        rr.Days = null;
        rr.Days.Should().BeNull();

        // Days < 1 throws ArgumentOutOfRangeException
        Action actZero = () => rr.Days = 0;
        actZero.Should().Throw<ArgumentOutOfRangeException>();

        Action actNegative = () => rr.Days = -1;
        actNegative.Should().Throw<ArgumentOutOfRangeException>();

        // EffectiveTier: when Tier is set vs when GlacierJobParameters is used
        rr.Tier = RestoreTierEnum.Bulk;
        rr.EffectiveTier.Should().Be(RestoreTierEnum.Bulk);

        rr.Tier = null;
        rr.GlacierJobParameters = new GlacierJobParameters { Tier = RestoreTierEnum.Expedited };
        rr.EffectiveTier.Should().Be(RestoreTierEnum.Expedited);

        rr.GlacierJobParameters = null;
        rr.EffectiveTier.Should().BeNull();

        // HasUnsupportedRestoreSelectFields branches
        rr.HasUnsupportedRestoreSelectFields.Should().BeFalse();
        rr.AdditionalElements = Array.Empty<System.Xml.XmlElement>();
        rr.HasUnsupportedRestoreSelectFields.Should().BeFalse();

        var doc = new System.Xml.XmlDocument();
        var normalElem = doc.CreateElement("OtherElement");
        rr.AdditionalElements = new[] { normalElem };
        rr.HasUnsupportedRestoreSelectFields.Should().BeFalse();

        var selectElem = doc.CreateElement("SelectParameters");
        rr.AdditionalElements = new[] { selectElem };
        rr.HasUnsupportedRestoreSelectFields.Should().BeTrue();

        var outputElem = doc.CreateElement("OutputLocation");
        rr.AdditionalElements = new[] { outputElem };
        rr.HasUnsupportedRestoreSelectFields.Should().BeTrue();

        var typeElem = doc.CreateElement("Type");
        rr.AdditionalElements = new[] { typeElem };
        rr.HasUnsupportedRestoreSelectFields.Should().BeTrue();
    }

    [TestMethod]
    public void Object_Constructors_And_Validation()
    {
        // Parameterless constructor
        var obj1 = new SharpS3.Models.Object();
        obj1.Key.Should().BeNull();
        obj1.VersionId.Should().BeNull();

        // Parameterized constructor with key and versionId
        var obj2 = new SharpS3.Models.Object("file.txt", "v1");
        obj2.Key.Should().Be("file.txt");
        obj2.VersionId.Should().Be("v1");

        // Parameterized constructor with key only
        var obj3 = new SharpS3.Models.Object("file.txt");
        obj3.Key.Should().Be("file.txt");
        obj3.VersionId.Should().BeNull();

        // Key validation in constructor
        Action actCtorNull = () => new SharpS3.Models.Object(null!);
        actCtorNull.Should().Throw<ArgumentNullException>();

        Action actCtorEmpty = () => new SharpS3.Models.Object("");
        actCtorEmpty.Should().Throw<ArgumentNullException>();

        // Property setters
        obj1.Key = "my-key";
        obj1.VersionId = "v2";
        obj1.Key.Should().Be("my-key");
        obj1.VersionId.Should().Be("v2");
    }

    [TestMethod]
    public void LoggingEnabled_Constructors_And_Validation()
    {
        // Parameterless constructor
        var le1 = new LoggingEnabled();
        le1.TargetBucket.Should().BeNull();
        le1.TargetPrefix.Should().BeNull();
        le1.TargetGrants.Should().NotBeNull();
        le1.TargetGrants.Grants.Should().BeEmpty();

        // Parameterized constructor with targetBucket only
        var le2 = new LoggingEnabled("target-bucket");
        le2.TargetBucket.Should().Be("target-bucket");
        le2.TargetPrefix.Should().BeNull();
        le2.TargetGrants.Should().NotBeNull();

        // Parameterized constructor with null grants
        var le3 = new LoggingEnabled("target-bucket", "prefix/", null);
        le3.TargetBucket.Should().Be("target-bucket");
        le3.TargetPrefix.Should().Be("prefix/");
        le3.TargetGrants.Should().NotBeNull();

        // Parameterized constructor with non-null grants
        var grant = new Grant(new Grantee("gid", "disp", "uri", "CanonicalUser", "email"), PermissionEnum.Read);
        var targetGrants = new TargetGrants(new List<Grant> { grant });
        var le4 = new LoggingEnabled("target-bucket", "prefix/", targetGrants);
        le4.TargetGrants.Should().BeSameAs(targetGrants);

        // Validation in constructor
        Action actCtorNull = () => new LoggingEnabled(null!);
        actCtorNull.Should().Throw<ArgumentNullException>();

        Action actCtorEmpty = () => new LoggingEnabled("");
        actCtorEmpty.Should().Throw<ArgumentNullException>();
    }

    [TestMethod]
    public void LocationConstraint_Constructors_And_DefaultHandling()
    {
        // Parameterless constructor defaults to us-east-1
        var lc1 = new LocationConstraint();
        lc1.Text.Should().Be("us-east-1");

        // Parameterized constructor with region
        var lc2 = new LocationConstraint("us-west-2");
        lc2.Text.Should().Be("us-west-2");

        // Parameterized constructor with null falls back to empty string
        var lc3 = new LocationConstraint(null);
        lc3.Text.Should().BeEmpty();

        // Property setter with null falls back to empty string
        lc2.Text = null!;
        lc2.Text.Should().BeEmpty();

        // Property setter with region
        lc2.Text = "eu-west-1";
        lc2.Text.Should().Be("eu-west-1");
    }

    [TestMethod]
    public void LegalHold_Constructors_Validation_And_Properties()
    {
        // Parameterless constructor defaults Status to OFF
        var lh1 = new LegalHold();
        lh1.Status.Should().Be("OFF");

        // Parameterized constructor with valid values
        var lh2 = new LegalHold("ON");
        lh2.Status.Should().Be("ON");

        var lh3 = new LegalHold("OFF");
        lh3.Status.Should().Be("OFF");

        // Parameterized constructor with null or empty
        var lh4 = new LegalHold(null!);
        lh4.Status.Should().BeNull();

        var lh5 = new LegalHold(string.Empty);
        lh5.Status.Should().BeEmpty();

        // Parameterized constructor with invalid value throws ArgumentException
        Action actCtorInvalid = () => new LegalHold("INVALID");
        actCtorInvalid.Should().Throw<ArgumentException>().WithMessage("*Unknown Status 'INVALID'*");

        // Status setter with valid values
        lh1.Status = "ON";
        lh1.Status.Should().Be("ON");

        lh1.Status = "OFF";
        lh1.Status.Should().Be("OFF");

        // Status setter with null and empty string (covers line 29 / null & empty branches)
        lh1.Status = null!;
        lh1.Status.Should().BeNull();

        lh1.Status = string.Empty;
        lh1.Status.Should().BeEmpty();

        // Status setter with invalid value throws ArgumentException
        Action actSetInvalid = () => lh1.Status = "UNKNOWN";
        actSetInvalid.Should().Throw<ArgumentException>().WithMessage("*Unknown Status 'UNKNOWN'*");
    }

    [TestMethod]
    public void ErrorDocument_Constructors_And_Validation()
    {
        // Parameterless constructor
        var doc1 = new ErrorDocument();
        doc1.Key.Should().BeNull();

        // Parameterized constructor with valid key
        var doc2 = new ErrorDocument("error.html");
        doc2.Key.Should().Be("error.html");

        // Property setter
        doc2.Key = "custom-error.html";
        doc2.Key.Should().Be("custom-error.html");

        // Parameterized constructor with null or empty throws ArgumentNullException (covers line 43)
        Action actCtorNull = () => new ErrorDocument(null!);
        actCtorNull.Should().Throw<ArgumentNullException>();

        Action actCtorEmpty = () => new ErrorDocument(string.Empty);
        actCtorEmpty.Should().Throw<ArgumentNullException>();
    }

    [TestMethod]
    public void Error_ActualObjectSize_Validation_And_Branches()
    {
        var err = new Error();
        err.ActualObjectSize.Should().BeNull();
        err.ShouldSerializeActualObjectSize().Should().BeFalse();

        // Valid non-negative values (0 and positive)
        err.ActualObjectSize = 0;
        err.ActualObjectSize.Should().Be(0);
        err.ShouldSerializeActualObjectSize().Should().BeTrue();

        err.ActualObjectSize = 1048576;
        err.ActualObjectSize.Should().Be(1048576);
        err.ShouldSerializeActualObjectSize().Should().BeTrue();

        // Setting back to null (covers line 281 null branch)
        err.ActualObjectSize = null;
        err.ActualObjectSize.Should().BeNull();
        err.ShouldSerializeActualObjectSize().Should().BeFalse();

        // Negative values throw ArgumentOutOfRangeException
        Action actNegative1 = () => err.ActualObjectSize = -1;
        actNegative1.Should().Throw<ArgumentOutOfRangeException>();

        Action actNegativeLarge = () => err.ActualObjectSize = -1048576;
        actNegativeLarge.Should().Throw<ArgumentOutOfRangeException>();
    }

    [TestMethod]
    public void DeleteMultiple_Constructors_And_Validation()
    {
        // Parameterless constructor
        var dm1 = new DeleteMultiple();
        dm1.Quiet.Should().BeFalse();
        dm1.Objects.Should().NotBeNull();
        dm1.Objects.Should().BeEmpty();

        // Parameterized constructor with valid parameters
        var objects = new List<SharpS3.Models.Object>
        {
            new SharpS3.Models.Object("key1"),
            new SharpS3.Models.Object("key2", "v2")
        };
        var dm2 = new DeleteMultiple(true, objects);
        dm2.Quiet.Should().BeTrue();
        dm2.Objects.Should().BeSameAs(objects);

        // Parameterized constructor with null objects throws ArgumentNullException (covers line 51)
        Action actCtorNull = () => new DeleteMultiple(false, null!);
        actCtorNull.Should().Throw<ArgumentNullException>();

        // Property setters
        dm1.Quiet = true;
        dm1.Quiet.Should().BeTrue();
        dm1.Objects = objects;
        dm1.Objects.Should().BeSameAs(objects);
    }

    [TestMethod]
    public void Deleted_Constructors_And_Validation()
    {
        // Parameterless constructor
        var d1 = new Deleted();
        d1.Key.Should().BeNull();
        d1.VersionId.Should().BeNull();
        d1.DeleteMarker.Should().BeNull();
        d1.DeleteMarkerVersionId.Should().BeNull();

        // Parameterized constructor with all parameters
        var d2 = new Deleted("file.txt", "v123", true, "dm-v123");
        d2.Key.Should().Be("file.txt");
        d2.VersionId.Should().Be("v123");
        d2.DeleteMarker.Should().BeTrue();
        d2.DeleteMarkerVersionId.Should().Be("dm-v123");

        // Parameterized constructor with key only (defaults for optional params)
        var d3 = new Deleted("file.txt");
        d3.Key.Should().Be("file.txt");
        d3.VersionId.Should().BeNull();
        d3.DeleteMarker.Should().BeNull();
        d3.DeleteMarkerVersionId.Should().BeNull();

        // Parameterized constructor with null or empty key throws ArgumentNullException (covers line 67)
        Action actCtorNull = () => new Deleted(null!);
        actCtorNull.Should().Throw<ArgumentNullException>();

        Action actCtorEmpty = () => new Deleted(string.Empty);
        actCtorEmpty.Should().Throw<ArgumentNullException>();

        // Property setters and helper methods
        d1.Key = "new-key";
        d1.VersionId = "v2";
        d1.DeleteMarker = false;
        d1.DeleteMarkerVersionId = "dm2";

        d1.Key.Should().Be("new-key");
        d1.VersionId.Should().Be("v2");
        d1.DeleteMarker.Should().BeFalse();
        d1.DeleteMarkerVersionId.Should().Be("dm2");

        d1.ShouldSerializeVersionId().Should().BeTrue();
        d1.ShouldSerializeDeleteMarkerVersionId().Should().BeTrue();

        d1.VersionId = null!;
        d1.DeleteMarkerVersionId = null!;
        d1.ShouldSerializeVersionId().Should().BeFalse();
        d1.ShouldSerializeDeleteMarkerVersionId().Should().BeFalse();
    }

    [TestMethod]
    public void CompleteMultipartUpload_Constructors_And_Properties()
    {
        // Parameterless constructor
        var cmu1 = new CompleteMultipartUpload();
        cmu1.Parts.Should().NotBeNull();
        cmu1.Parts.Should().BeEmpty();

        // Parameterized constructor with list
        var parts = new List<Part>
        {
            new Part { PartNumber = 1, ETag = "\"etag1\"" },
            new Part { PartNumber = 2, ETag = "\"etag2\"" }
        };
        var cmu2 = new CompleteMultipartUpload(parts);
        cmu2.Parts.Should().BeSameAs(parts);
        cmu2.Parts.Should().HaveCount(2);

        // Parameterized constructor with null defaults to empty list
        var cmu3 = new CompleteMultipartUpload(null);
        cmu3.Parts.Should().NotBeNull();
        cmu3.Parts.Should().BeEmpty();

        // Setting Parts property to a new list
        cmu2.Parts = parts;
        cmu2.Parts.Should().BeSameAs(parts);
    }

    [TestMethod]
    public void Bucket_Constructors_And_Validation()
    {
        // Parameterless constructor
        var b1 = new Bucket();
        b1.Name.Should().BeNull();
        b1.CreationDate.Kind.Should().Be(DateTimeKind.Utc);

        // Parameterized constructor with valid parameters
        var now = DateTime.UtcNow;
        var b2 = new Bucket("my-bucket", now);
        b2.Name.Should().Be("my-bucket");
        b2.CreationDate.Should().Be(now);

        // Parameterized constructor with null or empty name throws ArgumentNullException (covers line 56)
        Action actCtorNull = () => new Bucket(null!, now);
        actCtorNull.Should().Throw<ArgumentNullException>();

        Action actCtorEmpty = () => new Bucket(string.Empty, now);
        actCtorEmpty.Should().Throw<ArgumentNullException>();

        // Property setters
        b1.Name = "custom-bucket";
        b1.Name.Should().Be("custom-bucket");

        var localTime = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Local);
        b1.CreationDate = localTime;
        b1.CreationDate.Kind.Should().Be(DateTimeKind.Utc);
    }

    #region Security-Remediation-Models-Tests

    [TestMethod]
    public void Models_Coverage_Properties()
    {
        var logging = new LoggingSettings
        {
            HttpRequests = true,
            S3Requests = true,
            SignatureV4Validation = true
        };
        logging.HttpRequests.Should().BeTrue();
        logging.S3Requests.Should().BeTrue();
        logging.SignatureV4Validation.Should().BeTrue();

        var metadata = new ObjectMetadata
        {
            RestoreStatus = new RestoreStatus { OngoingRequest = false, ExpiryDate = DateTime.UtcNow }
        };
        metadata.RestoreStatus.Should().NotBeNull();
        metadata.RestoreStatus.OngoingRequest.Should().BeFalse();
    }

    #endregion



    #region Relocated-CoverageCompletion-Models-Tests

    [TestMethod]
    public void RestoreRequest_EffectiveTier_And_UnsupportedSelectFields()
    {
        var req = new RestoreRequest();
        req.EffectiveTier.Should().BeNull();

        req.Tier = RestoreTierEnum.Expedited;
        req.EffectiveTier.Should().Be(RestoreTierEnum.Expedited);

        req.Tier = null;
        req.GlacierJobParameters = new GlacierJobParameters { Tier = RestoreTierEnum.Bulk };
        req.EffectiveTier.Should().Be(RestoreTierEnum.Bulk);

        // Unsupported restore select fields
        req.AdditionalElements = null;
        req.HasUnsupportedRestoreSelectFields.Should().BeFalse();

        req.AdditionalElements = Array.Empty<XmlElement>();
        req.HasUnsupportedRestoreSelectFields.Should().BeFalse();

        var doc = new XmlDocument();
        req.AdditionalElements = new[] { doc.CreateElement("OutputLocation") };
        req.HasUnsupportedRestoreSelectFields.Should().BeTrue();

        req.AdditionalElements = new[] { doc.CreateElement("SelectParameters") };
        req.HasUnsupportedRestoreSelectFields.Should().BeTrue();

        req.AdditionalElements = new[] { doc.CreateElement("Type") };
        req.HasUnsupportedRestoreSelectFields.Should().BeTrue();

        req.AdditionalElements = new XmlElement[] { null!, doc.CreateElement("OtherElement") };
        req.HasUnsupportedRestoreSelectFields.Should().BeFalse();
    }

    [TestMethod]
    public void DeleteError_Properties_And_SerializationHelpers()
    {
        var err = new DeleteError();
        err.VersionId = "v1";
        err.VersionId.Should().Be("v1");
        err.Code = ErrorCode.NoSuchKey;
        err.Code.Should().Be(ErrorCode.NoSuchKey);
        err.Message = "Key not found";
        err.Message.Should().Be("Key not found");
        err.Error.Should().NotBeNull();

        err.Key = "";
        err.ShouldSerializeKey().Should().BeFalse();
        err.Key = "my-key";
        err.ShouldSerializeKey().Should().BeTrue();

        err.VersionId = "";
        err.ShouldSerializeVersionId().Should().BeFalse();
        err.VersionId = "v2";
        err.ShouldSerializeVersionId().Should().BeTrue();
    }

    [TestMethod]
    public void VersionedEntity_SerializationHelpers()
    {
        var entity = new VersionedEntity();
        entity.ETag = null;
        entity.ShouldSerializeETag().Should().BeFalse();
        entity.ETag = "";
        entity.ShouldSerializeETag().Should().BeFalse();
        entity.ETag = "\"12345\"";
        entity.ShouldSerializeETag().Should().BeTrue();

        entity.Size = null;
        entity.ShouldSerializeSize().Should().BeFalse();
        entity.Size = 42;
        entity.ShouldSerializeSize().Should().BeTrue();

        entity.ShouldSerializeStorageClass().Should().BeTrue();
    }

    [TestMethod]
    public void ListVersionsResult_And_EntryCollection()
    {
        var result = new ListVersionsResult();
        result.Entries = null!;
        result.Entries.Should().NotBeNull();

        var list = new List<VersionedEntity> { new ObjectVersion { Key = "k1", VersionId = "v1" } };
        result.Entries = list;
        result.Entries.Should().HaveCount(1);

        // XmlEntries getter when Entries.Count > 0
        var xmlEntries = result.XmlEntries;
        xmlEntries.Should().HaveCount(1);

        // XmlEntries getter when Entries.Count == 0
        var emptyResult = new ListVersionsResult();
        emptyResult.Versions.Add(new ObjectVersion { Key = "k2", VersionId = "v2" });
        emptyResult.DeleteMarkers.Add(new DeleteMarker { Key = "k3", VersionId = "v3" });
        var xmlEntries2 = emptyResult.XmlEntries;
        xmlEntries2.Should().HaveCount(2);

        // ListVersionsEntryCollection.InsertItem ObjectVersion branch
        var coll = new ListVersionsEntryCollection(emptyResult, new List<VersionedEntity>());
        coll.Add(new ObjectVersion { Key = "k4", VersionId = "v4" });
        emptyResult.Versions.Should().Contain(v => v.Key == "k4");
    }

    [TestMethod]
    public void ListAllMyBucketsResult_Constructor()
    {
        var owner = new Owner("owner-1", "Owner One");
        var buckets = new Buckets();
        var res = new ListAllMyBucketsResult(owner, buckets);
        res.Owner.Should().Be(owner);
        res.Buckets.Should().Be(buckets);
    }

    [TestMethod]
    public void SharpS3Settings_GetMatchedBaseDomain_And_Logger()
    {
        var settings = new SharpS3Settings();
        settings.BaseDomains = new List<string> { "s3.amazonaws.com" };

        // Hostname without dot
        settings.GetMatchingBaseDomain("localhost").Should().BeNull();

        // Hostname ending with dot
        settings.GetMatchingBaseDomain("localhost.").Should().BeNull();

        // Hostname with segments not matching base domains is path-style by default; the fallback is opt-in.
        settings.GetMatchingBaseDomain("mybucket.customdomain.org").Should().BeNull();
        settings.RestrictVirtualHostingToBaseDomains = false;
        settings.GetMatchingBaseDomain("mybucket.customdomain.org").Should().Be("customdomain.org");

        // Logger getter/setter
        Action<string> logAction = msg => { };
        settings.Logger = logAction;
        settings.Logger.Should().BeSameAs(logAction);

        // Null or whitespace hostname (line 64)
        settings.GetMatchingBaseDomain(null!).Should().BeNull();
        settings.GetMatchingBaseDomain("").Should().BeNull();
        settings.GetMatchingBaseDomain("   ").Should().BeNull();

        // Null, empty or whitespace entries in BaseDomains (lines 70 and 82)
        settings.BaseDomains = new List<string> { null!, "", "  ", "s3.amazonaws.com" };
        settings.GetMatchingBaseDomain("mybucket.s3.amazonaws.com").Should().Be("s3.amazonaws.com");
        settings.GetMatchingBaseDomain("localhost").Should().BeNull();
    }

    [TestMethod]
    public void ModelEdgeProperties_Retention_S3ObjectResponse_S3Exception_AwsChunkSigner()
    {
        // Retention.RetainUntilDate null branch
        var ret = new Retention();
        ret.RetainUntilDate = DateTime.UtcNow;
        ret.RetainUntilDate.Should().NotBeNull();
        ret.RetainUntilDate = null;
        ret.RetainUntilDate.Should().BeNull();

        // S3ObjectResponse LastModified getter
        using var httpMsg = new HttpResponseMessage(HttpStatusCode.OK);
        var s3Resp = new S3ObjectResponse(httpMsg, Stream.Null, 0, "text/plain", "\"123\"", DateTimeOffset.UtcNow, new Dictionary<string, string>());
        s3Resp.LastModified.Should().NotBeNull();

        // S3Exception with Error = null
        var s3Ex = new S3Exception();
        s3Ex.Error = null;
        s3Ex.HttpStatusCode.Should().Be(500);

        // AwsChunkSigner CurrentSignature getter
        var signer = new AwsChunkSigner("20261117T000000Z", "us-east-1", "s3", new byte[32], "seed123");
        signer.CurrentSignature.Should().Be("seed123");
    }

    #endregion


    #region Relocated-From-ETagHelperCoverage-Tests

    [TestMethod]
    public void S3ObjectResponse_Constructor_NullArgumentChecks()
    {
        using var validHttp = new HttpResponseMessage(HttpStatusCode.OK);
        using var validStream = new MemoryStream();

        // httpResponse is null
        Action actNullHttp = () => new S3ObjectResponse(
            null!,
            validStream,
            0,
            "text/plain",
            "\"123\"",
            DateTimeOffset.UtcNow,
            new Dictionary<string, string>());
        actNullHttp.Should().Throw<ArgumentNullException>().WithParameterName("httpResponse");

        // stream is null
        Action actNullStream = () => new S3ObjectResponse(
            validHttp,
            null!,
            0,
            "text/plain",
            "\"123\"",
            DateTimeOffset.UtcNow,
            new Dictionary<string, string>());
        actNullStream.Should().Throw<ArgumentNullException>().WithParameterName("stream");
    }

    [TestMethod]
    public async Task S3ObjectResponse_MultipleDispose_DoesNotThrow()
    {
        var http = new HttpResponseMessage(HttpStatusCode.OK);
        var stream = new MemoryStream();
        var resp = new S3ObjectResponse(http, stream, 0, null, null, null, null!);

        resp.Dispose();
        resp.Dispose(); // second call when already disposed

        var http2 = new HttpResponseMessage(HttpStatusCode.OK);
        var stream2 = new MemoryStream();
        var resp2 = new S3ObjectResponse(http2, stream2, 0, null, null, null, null!);

        await resp2.DisposeAsync();
        await resp2.DisposeAsync(); // second call when already disposed
    }

    [TestMethod]
    public void CopyPartResult_Constructors_Properties_And_SerializationHelpers()
    {
        // Default constructor
        var res = new CopyPartResult();
        res.ETag.Should().BeNull();
        res.LastModified.Kind.Should().Be(DateTimeKind.Utc);
        res.ChecksumCRC32.Should().BeNull();
        res.ChecksumCRC32C.Should().BeNull();
        res.ChecksumCRC64NVME.Should().BeNull();
        res.ChecksumSHA1.Should().BeNull();
        res.ChecksumSHA256.Should().BeNull();
        res.ChecksumType.Should().BeNull();

        res.ShouldSerializeETag().Should().BeFalse();
        res.ShouldSerializeChecksumCRC32().Should().BeFalse();
        res.ShouldSerializeChecksumCRC32C().Should().BeFalse();
        res.ShouldSerializeChecksumCRC64NVME().Should().BeFalse();
        res.ShouldSerializeChecksumSHA1().Should().BeFalse();
        res.ShouldSerializeChecksumSHA256().Should().BeFalse();
        res.ShouldSerializeChecksumType().Should().BeFalse();

        // Parameterized constructor
        var dt = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Unspecified);
        var resParam = new CopyPartResult("unquoted-etag", dt);
        resParam.ETag.Should().Be("\"unquoted-etag\"");
        resParam.LastModified.Kind.Should().Be(DateTimeKind.Utc);
        resParam.ShouldSerializeETag().Should().BeTrue();

        // ETag formatting branches on model
        res.ETag = null!;
        res.ETag.Should().BeNull();
        res.ShouldSerializeETag().Should().BeFalse();

        res.ETag = "";
        res.ETag.Should().Be("");
        res.ShouldSerializeETag().Should().BeFalse();

        res.ETag = "raw-part";
        res.ETag.Should().Be("\"raw-part\"");
        res.ShouldSerializeETag().Should().BeTrue();

        res.ETag = "\"missing-end";
        res.ETag.Should().Be("\"missing-end\"");

        res.ETag = "missing-start\"";
        res.ETag.Should().Be("\"missing-start\"");

        res.ETag = "\"already-quoted\"";
        res.ETag.Should().Be("\"already-quoted\"");

        // LastModified specify kind
        res.LastModified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local);
        res.LastModified.Kind.Should().Be(DateTimeKind.Utc);

        // Checksums and ShouldSerialize
        res.ChecksumCRC32 = "crc32";
        res.ChecksumCRC32.Should().Be("crc32");
        res.ShouldSerializeChecksumCRC32().Should().BeTrue();

        res.ChecksumCRC32C = "crc32c";
        res.ChecksumCRC32C.Should().Be("crc32c");
        res.ShouldSerializeChecksumCRC32C().Should().BeTrue();

        res.ChecksumCRC64NVME = "crc64";
        res.ChecksumCRC64NVME.Should().Be("crc64");
        res.ShouldSerializeChecksumCRC64NVME().Should().BeTrue();

        res.ChecksumSHA1 = "sha1";
        res.ChecksumSHA1.Should().Be("sha1");
        res.ShouldSerializeChecksumSHA1().Should().BeTrue();

        res.ChecksumSHA256 = "sha256";
        res.ChecksumSHA256.Should().Be("sha256");
        res.ShouldSerializeChecksumSHA256().Should().BeTrue();

        res.ChecksumType = "FULL_OBJECT";
        res.ChecksumType.Should().Be("FULL_OBJECT");
        res.ShouldSerializeChecksumType().Should().BeTrue();
    }

    [TestMethod]
    public void CopyObjectResult_Constructors_Properties_And_SerializationHelpers()
    {
        // Default constructor
        var res = new CopyObjectResult();
        res.ETag.Should().BeNull();
        res.LastModified.Kind.Should().Be(DateTimeKind.Utc);
        res.ChecksumCRC32.Should().BeNull();
        res.ChecksumCRC32C.Should().BeNull();
        res.ChecksumCRC64NVME.Should().BeNull();
        res.ChecksumSHA1.Should().BeNull();
        res.ChecksumSHA256.Should().BeNull();
        res.ChecksumType.Should().BeNull();

        res.ShouldSerializeETag().Should().BeFalse();
        res.ShouldSerializeChecksumCRC32().Should().BeFalse();
        res.ShouldSerializeChecksumCRC32C().Should().BeFalse();
        res.ShouldSerializeChecksumCRC64NVME().Should().BeFalse();
        res.ShouldSerializeChecksumSHA1().Should().BeFalse();
        res.ShouldSerializeChecksumSHA256().Should().BeFalse();
        res.ShouldSerializeChecksumType().Should().BeFalse();

        // Parameterized constructor
        var dt = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Unspecified);
        var resParam = new CopyObjectResult("unquoted-etag", dt);
        resParam.ETag.Should().Be("\"unquoted-etag\"");
        resParam.LastModified.Kind.Should().Be(DateTimeKind.Utc);
        resParam.ShouldSerializeETag().Should().BeTrue();

        // ETag formatting branches on model
        res.ETag = null!;
        res.ETag.Should().BeNull();
        res.ShouldSerializeETag().Should().BeFalse();

        res.ETag = "";
        res.ETag.Should().Be("");
        res.ShouldSerializeETag().Should().BeFalse();

        res.ETag = "raw-obj";
        res.ETag.Should().Be("\"raw-obj\"");
        res.ShouldSerializeETag().Should().BeTrue();

        res.ETag = "\"missing-end";
        res.ETag.Should().Be("\"missing-end\"");

        res.ETag = "missing-start\"";
        res.ETag.Should().Be("\"missing-start\"");

        res.ETag = "\"already-quoted\"";
        res.ETag.Should().Be("\"already-quoted\"");

        // LastModified specify kind
        res.LastModified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local);
        res.LastModified.Kind.Should().Be(DateTimeKind.Utc);

        // Checksums and ShouldSerialize
        res.ChecksumCRC32 = "crc32";
        res.ChecksumCRC32.Should().Be("crc32");
        res.ShouldSerializeChecksumCRC32().Should().BeTrue();

        res.ChecksumCRC32C = "crc32c";
        res.ChecksumCRC32C.Should().Be("crc32c");
        res.ShouldSerializeChecksumCRC32C().Should().BeTrue();

        res.ChecksumCRC64NVME = "crc64";
        res.ChecksumCRC64NVME.Should().Be("crc64");
        res.ShouldSerializeChecksumCRC64NVME().Should().BeTrue();

        res.ChecksumSHA1 = "sha1";
        res.ChecksumSHA1.Should().Be("sha1");
        res.ShouldSerializeChecksumSHA1().Should().BeTrue();

        res.ChecksumSHA256 = "sha256";
        res.ChecksumSHA256.Should().Be("sha256");
        res.ShouldSerializeChecksumSHA256().Should().BeTrue();

        res.ChecksumType = "FULL_OBJECT";
        res.ChecksumType.Should().Be("FULL_OBJECT");
        res.ShouldSerializeChecksumType().Should().BeTrue();
    }

    [TestMethod]
    public void VersionedEntity_NegativeSize_ThrowsArgumentOutOfRangeException()
    {
        var entity = new VersionedEntity();
        Action act = () => entity.Size = -1;
        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("Size");

        entity.Size = null;
        entity.Size.Should().BeNull();

        entity.Size = 100;
        entity.Size.Should().Be(100);
    }

    [TestMethod]
    public void Part_NegativePartNumber_Or_Size_ThrowsArgumentOutOfRangeException()
    {
        var part = new Part();
        Action actPartNumber = () => part.PartNumber = -1;
        actPartNumber.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("PartNumber");

        Action actSize = () => part.Size = -1;
        actSize.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("Size");

        part.PartNumber = 1;
        part.PartNumber.Should().Be(1);

        part.Size = 100;
        part.Size.Should().Be(100);
    }

    [TestMethod]
    public void ObjectMetadata_NegativeSize_ThrowsArgumentOutOfRangeException()
    {
        var meta = new ObjectMetadata();
        Action act = () => meta.Size = -1;
        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("Size");

        meta.Size = 100;
        meta.Size.Should().Be(100);
    }

    [TestMethod]
    public void ObjectMetadata_ShouldSerializeOwner_AllBranchesCovered()
    {
        var meta = new ObjectMetadata();

        // Branch 1: Owner == null -> returns false
        meta.Owner = null!;
        meta.ShouldSerializeOwner().Should().BeFalse();

        // Branch 2: Owner != null and SuppressListOwner == true -> returns false
        meta.Owner = new Owner("owner-id", "owner-name");
        ResponseSerializationContext.Run(1, suppressListOwner: true, false, () =>
        {
            meta.ShouldSerializeOwner().Should().BeFalse();
            return "ok";
        });

        // Branch 3: Owner != null and SuppressListOwner == false -> returns true
        meta.ShouldSerializeOwner().Should().BeTrue();
    }

    [TestMethod]
    public void SelectObjectContentRequest_AutoProperties_AllowNull_And_DefaultValues()
    {
        var req = new SelectObjectContentRequest();
        req.RequestProgress.Should().NotBeNull();
        req.InputSerialization.Should().NotBeNull();
        req.OutputSerialization.Should().NotBeNull();
        req.ScanRange.Should().NotBeNull();

        req.RequestProgress = null;
        req.RequestProgress.Should().BeNull();

        req.InputSerialization = null!;
        req.InputSerialization.Should().BeNull();

        req.OutputSerialization = null!;
        req.OutputSerialization.Should().BeNull();

        req.ScanRange = null;
        req.ScanRange.Should().BeNull();
    }

    [TestMethod]
    public void ListVersionsResult_Constructors_Validation_And_ShouldSerialize()
    {
        // Parameterized constructor validations
        Action actNullName = () => new ListVersionsResult(null!, new List<ObjectVersion>(), new List<DeleteMarker>(), 100);
        actNullName.Should().Throw<ArgumentNullException>().WithParameterName("name");

        Action actEmptyName = () => new ListVersionsResult("", new List<ObjectVersion>(), new List<DeleteMarker>(), 100);
        actEmptyName.Should().Throw<ArgumentNullException>().WithParameterName("name");

        var versions = new List<ObjectVersion> { new ObjectVersion { Key = "v-key", VersionId = "v1" } };
        var deleteMarkers = new List<DeleteMarker> { new DeleteMarker { Key = "dm-key", VersionId = "dm1" } };
        var commonPrefixes = new List<CommonPrefixes> { new CommonPrefixes("sub/") };

        var full = new ListVersionsResult(
            name: "test-bucket",
            versions: versions,
            deleteMarkers: deleteMarkers,
            maxKeys: 50,
            prefix: "folder/",
            keyMarker: "km",
            versionIdMarker: "vm",
            isTruncated: true,
            nextKeyMarker: "nkm",
            nextVersionIdMarker: "nvm",
            delimiter: "/",
            commonPrefixes: commonPrefixes,
            encodingType: "url",
            bucketRegion: "us-east-1");

        full.Name.Should().Be("test-bucket");
        full.Versions.Should().HaveCount(1);
        full.DeleteMarkers.Should().HaveCount(1);
        full.MaxKeys.Should().Be(50);
        full.Prefix.Should().Be("folder/");
        full.KeyMarker.Should().Be("km");
        full.VersionIdMarker.Should().Be("vm");
        full.IsTruncated.Should().BeTrue();
        full.NextKeyMarker.Should().Be("nkm");
        full.NextVersionIdMarker.Should().Be("nvm");
        full.Delimiter.Should().Be("/");
        full.CommonPrefixes.Should().HaveCount(1);
        full.EncodingType.Should().Be("url");
        full.BucketRegion.Should().Be("us-east-1");

        // Negative MaxKeys
        var lvr = new ListVersionsResult();
        Action actNegMaxKeys = () => lvr.MaxKeys = -1;
        actNegMaxKeys.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("MaxKeys");
        lvr.MaxKeys = 10;
        lvr.MaxKeys.Should().Be(10);

        // Prefix null vs non-empty
        lvr.Prefix = null!;
        lvr.Prefix.Should().Be("");
        lvr.Prefix = "pfx";
        lvr.Prefix.Should().Be("pfx");

        // Versions & ShouldSerializeVersions
        lvr.Versions = null!;
        lvr.Versions.Should().NotBeNull().And.BeEmpty();
        lvr.ShouldSerializeVersions().Should().BeFalse();
        lvr.Versions = new List<ObjectVersion> { new ObjectVersion { Key = "k1" } };
        lvr.ShouldSerializeVersions().Should().BeTrue();

        // DeleteMarkers & ShouldSerializeDeleteMarkers
        lvr.DeleteMarkers = null!;
        lvr.DeleteMarkers.Should().NotBeNull().And.BeEmpty();
        lvr.ShouldSerializeDeleteMarkers().Should().BeFalse();
        lvr.DeleteMarkers = new List<DeleteMarker> { new DeleteMarker { Key = "dm1" } };
        lvr.ShouldSerializeDeleteMarkers().Should().BeTrue();

        // NextKeyMarker & ShouldSerializeNextKeyMarker
        lvr.NextKeyMarker = null!;
        lvr.ShouldSerializeNextKeyMarker().Should().BeFalse();
        lvr.NextKeyMarker = "";
        lvr.ShouldSerializeNextKeyMarker().Should().BeFalse();
        lvr.NextKeyMarker = "key-marker-val";
        lvr.ShouldSerializeNextKeyMarker().Should().BeTrue();

        // NextVersionIdMarker & ShouldSerializeNextVersionIdMarker
        lvr.NextVersionIdMarker = null!;
        lvr.ShouldSerializeNextVersionIdMarker().Should().BeFalse();
        lvr.NextVersionIdMarker = "";
        lvr.ShouldSerializeNextVersionIdMarker().Should().BeFalse();
        lvr.NextVersionIdMarker = "vid-marker-val";
        lvr.ShouldSerializeNextVersionIdMarker().Should().BeTrue();

        // Delimiter & ShouldSerializeDelimiter
        lvr.Delimiter = null!;
        lvr.ShouldSerializeDelimiter().Should().BeFalse();
        lvr.Delimiter = "";
        lvr.ShouldSerializeDelimiter().Should().BeFalse();
        lvr.Delimiter = "/";
        lvr.ShouldSerializeDelimiter().Should().BeTrue();

        // EncodingType & ShouldSerializeEncodingType
        lvr.EncodingType = null!;
        lvr.ShouldSerializeEncodingType().Should().BeFalse();
        lvr.EncodingType = "";
        lvr.ShouldSerializeEncodingType().Should().BeFalse();
        lvr.EncodingType = "url";
        lvr.ShouldSerializeEncodingType().Should().BeTrue();

        // CommonPrefixes & ShouldSerializeCommonPrefixes (null, empty, populated)
        lvr.CommonPrefixes = null!;
        lvr.ShouldSerializeCommonPrefixes().Should().BeFalse();
        lvr.CommonPrefixes = new List<CommonPrefixes>();
        lvr.ShouldSerializeCommonPrefixes().Should().BeFalse();
        lvr.CommonPrefixes = new List<CommonPrefixes> { new CommonPrefixes("prefix/") };
        lvr.ShouldSerializeCommonPrefixes().Should().BeTrue();
    }

    [TestMethod]
    public void ListBucketResult_NegativeProperties_And_ShouldSerializeCoverage()
    {
        var lbr = new ListBucketResult();

        // Negative KeyCount
        Action actNegKeyCount = () => lbr.KeyCount = -1;
        actNegKeyCount.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("KeyCount");
        lbr.KeyCount = 5;
        lbr.KeyCount.Should().Be(5);

        // Negative MaxKeys
        Action actNegMaxKeys = () => lbr.MaxKeys = -1;
        actNegMaxKeys.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("MaxKeys");
        lbr.MaxKeys = 200;
        lbr.MaxKeys.Should().Be(200);

        // Prefix null vs non-empty
        lbr.Prefix = null!;
        lbr.Prefix.Should().Be("");
        lbr.Prefix = "pfx";
        lbr.Prefix.Should().Be("pfx");

        // CommonPrefixes & ShouldSerializeCommonPrefixes (null, empty, populated)
        lbr.CommonPrefixes = null!;
        lbr.ShouldSerializeCommonPrefixes().Should().BeFalse();
        lbr.CommonPrefixes = new List<CommonPrefixes>();
        lbr.ShouldSerializeCommonPrefixes().Should().BeFalse();
        lbr.CommonPrefixes = new List<CommonPrefixes> { new CommonPrefixes("folder/") };
        lbr.ShouldSerializeCommonPrefixes().Should().BeTrue();

        // Delimiter & ShouldSerializeDelimiter
        lbr.Delimiter = null!;
        lbr.ShouldSerializeDelimiter().Should().BeFalse();
        lbr.Delimiter = "";
        lbr.ShouldSerializeDelimiter().Should().BeFalse();
        lbr.Delimiter = "/";
        lbr.ShouldSerializeDelimiter().Should().BeTrue();

        // EncodingType & ShouldSerializeEncodingType
        lbr.EncodingType = null!;
        lbr.ShouldSerializeEncodingType().Should().BeFalse();
        lbr.EncodingType = "";
        lbr.ShouldSerializeEncodingType().Should().BeFalse();
        lbr.EncodingType = "url";
        lbr.ShouldSerializeEncodingType().Should().BeTrue();

        // KeyCount ShouldSerializeKeyCount
        ResponseSerializationContext.Run(1, false, false, () =>
        {
            lbr.ShouldSerializeKeyCount().Should().BeFalse();
            return "";
        });
        ResponseSerializationContext.Run(2, false, false, () =>
        {
            lbr.ShouldSerializeKeyCount().Should().BeTrue();
            return "";
        });

        // NextContinuationToken ShouldSerializeNextContinuationToken
        lbr.NextContinuationToken = null!;
        lbr.ShouldSerializeNextContinuationToken().Should().BeFalse();
        lbr.NextContinuationToken = "next-token";
        ResponseSerializationContext.Run(1, false, false, () =>
        {
            lbr.ShouldSerializeNextContinuationToken().Should().BeFalse();
            return "";
        });
        ResponseSerializationContext.Run(2, false, false, () =>
        {
            lbr.ShouldSerializeNextContinuationToken().Should().BeTrue();
            return "";
        });

        // NextMarker ShouldSerializeNextMarker
        lbr.NextMarker = null!;
        lbr.ShouldSerializeNextMarker().Should().BeFalse();
        lbr.NextMarker = "nm";
        ResponseSerializationContext.Run(2, false, false, () =>
        {
            lbr.ShouldSerializeNextMarker().Should().BeFalse();
            return "";
        });
        ResponseSerializationContext.Run(1, false, false, () =>
        {
            lbr.ShouldSerializeNextMarker().Should().BeTrue();
            return "";
        });

        // ContinuationToken ShouldSerializeContinuationToken
        lbr.ContinuationToken = null!;
        lbr.ShouldSerializeContinuationToken().Should().BeFalse();
        lbr.ContinuationToken = "ct";
        ResponseSerializationContext.Run(1, false, false, () =>
        {
            lbr.ShouldSerializeContinuationToken().Should().BeFalse();
            return "";
        });
        ResponseSerializationContext.Run(2, false, false, () =>
        {
            lbr.ShouldSerializeContinuationToken().Should().BeTrue();
            return "";
        });

        // StartAfter ShouldSerializeStartAfter
        lbr.StartAfter = null!;
        lbr.ShouldSerializeStartAfter().Should().BeFalse();
        lbr.StartAfter = "start";
        ResponseSerializationContext.Run(1, false, false, () =>
        {
            lbr.ShouldSerializeStartAfter().Should().BeFalse();
            return "";
        });
        ResponseSerializationContext.Run(2, false, false, () =>
        {
            lbr.ShouldSerializeStartAfter().Should().BeTrue();
            return "";
        });
    }

    [TestMethod]
    public void InitiateMultipartUploadResult_Constructors_And_ArgumentValidation()
    {
        // Default constructor
        var res = new InitiateMultipartUploadResult();
        res.Bucket = "b";
        res.Key = "k";
        res.UploadId = "u";
        res.Bucket.Should().Be("b");
        res.Key.Should().Be("k");
        res.UploadId.Should().Be("u");

        // Parameterized constructor valid
        var paramRes = new InitiateMultipartUploadResult("my-bucket", "my-key", "my-upload-id");
        paramRes.Bucket.Should().Be("my-bucket");
        paramRes.Key.Should().Be("my-key");
        paramRes.UploadId.Should().Be("my-upload-id");

        // Null / empty bucket
        Action actNullBucket = () => new InitiateMultipartUploadResult(null!, "k", "u");
        actNullBucket.Should().Throw<ArgumentNullException>().WithParameterName("bucket");
        Action actEmptyBucket = () => new InitiateMultipartUploadResult("", "k", "u");
        actEmptyBucket.Should().Throw<ArgumentNullException>().WithParameterName("bucket");

        // Null / empty key
        Action actNullKey = () => new InitiateMultipartUploadResult("b", null!, "u");
        actNullKey.Should().Throw<ArgumentNullException>().WithParameterName("key");
        Action actEmptyKey = () => new InitiateMultipartUploadResult("b", "", "u");
        actEmptyKey.Should().Throw<ArgumentNullException>().WithParameterName("key");

        // Null / empty uploadId
        Action actNullUploadId = () => new InitiateMultipartUploadResult("b", "k", null!);
        actNullUploadId.Should().Throw<ArgumentNullException>().WithParameterName("uploadId");
        Action actEmptyUploadId = () => new InitiateMultipartUploadResult("b", "k", "");
        actEmptyUploadId.Should().Throw<ArgumentNullException>().WithParameterName("uploadId");
    }

    [TestMethod]
    public void ListPartsResult_Properties_Validation_And_SerializationHelper()
    {
        var res = new ListPartsResult();

        // Default property values
        res.PartNumberMarker.Should().Be(0);
        res.NextPartNumberMarker.Should().Be(0);
        res.MaxParts.Should().Be(1000);
        res.IsTruncated.Should().BeFalse();
        res.StorageClass.Should().Be(StorageClassEnum.STANDARD);
        res.ChecksumAlgorithm.Should().Be(ChecksumAlgorithmEnum.CRC32);
        res.IncludeChecksumAlgorithm.Should().BeFalse();
        res.Parts.Should().NotBeNull().And.BeEmpty();

        // Negative PartNumberMarker
        Action actNegPartNumber = () => res.PartNumberMarker = -1;
        actNegPartNumber.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("PartNumberMarker");
        res.PartNumberMarker = 5;
        res.PartNumberMarker.Should().Be(5);

        // Negative NextPartNumberMarker
        Action actNegNextPartNumber = () => res.NextPartNumberMarker = -1;
        actNegNextPartNumber.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("NextPartNumberMarker");
        res.NextPartNumberMarker = 10;
        res.NextPartNumberMarker.Should().Be(10);

        // Negative MaxParts
        Action actNegMaxParts = () => res.MaxParts = -1;
        actNegMaxParts.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("MaxParts");
        res.MaxParts = 50;
        res.MaxParts.Should().Be(50);

        // Other properties
        res.Bucket = "b";
        res.Key = "k";
        res.UploadId = "u";
        res.IsTruncated = true;
        res.Initiator = new Owner("init-id", "init-name");
        res.Owner = new Owner("owner-id", "owner-name");
        res.StorageClass = StorageClassEnum.GLACIER;
        res.ChecksumAlgorithm = ChecksumAlgorithmEnum.SHA256;

        res.Bucket.Should().Be("b");
        res.Key.Should().Be("k");
        res.UploadId.Should().Be("u");
        res.IsTruncated.Should().BeTrue();
        res.Initiator.ID.Should().Be("init-id");
        res.Owner.ID.Should().Be("owner-id");
        res.StorageClass.Should().Be(StorageClassEnum.GLACIER);
        res.ChecksumAlgorithm.Should().Be(ChecksumAlgorithmEnum.SHA256);

        // ChecksumAlgorithm ShouldSerialize
        res.IncludeChecksumAlgorithm = false;
        res.ShouldSerializeChecksumAlgorithm().Should().BeFalse();
        res.IncludeChecksumAlgorithm = true;
        res.ShouldSerializeChecksumAlgorithm().Should().BeTrue();

        // Parts property
        var partsList = new List<Part> { new Part { PartNumber = 1, ETag = "\"etag\"", Size = 100 } };
        res.Parts = partsList;
        res.Parts.Should().HaveCount(1);
    }

    [TestMethod]
    public void ListMultipartUploadsResult_Constructors_Properties_And_SerializationHelpers()
    {
        // Default constructor
        var res = new ListMultipartUploadsResult();
        res.MaxUploads.Should().Be(1000);
        res.IsTruncated.Should().BeFalse();
        res.Uploads.Should().NotBeNull().And.BeEmpty();
        res.CommonPrefixes.Should().NotBeNull().And.BeEmpty();

        // Parameterized constructor valid
        var paramRes = new ListMultipartUploadsResult("my-bucket", "my-key", "my-upload-id");
        paramRes.Bucket.Should().Be("my-bucket");
        paramRes.KeyMarker.Should().Be("my-key");
        paramRes.UploadIdMarker.Should().Be("my-upload-id");

        // Null / empty bucket
        Action actNullBucket = () => new ListMultipartUploadsResult(null!, "k", "u");
        actNullBucket.Should().Throw<ArgumentNullException>().WithParameterName("bucket");
        Action actEmptyBucket = () => new ListMultipartUploadsResult("", "k", "u");
        actEmptyBucket.Should().Throw<ArgumentNullException>().WithParameterName("bucket");

        // Null / empty key
        Action actNullKey = () => new ListMultipartUploadsResult("b", null!, "u");
        actNullKey.Should().Throw<ArgumentNullException>().WithParameterName("key");
        Action actEmptyKey = () => new ListMultipartUploadsResult("b", "", "u");
        actEmptyKey.Should().Throw<ArgumentNullException>().WithParameterName("key");

        // Null / empty uploadId
        Action actNullUploadId = () => new ListMultipartUploadsResult("b", "k", null!);
        actNullUploadId.Should().Throw<ArgumentNullException>().WithParameterName("uploadId");
        Action actEmptyUploadId = () => new ListMultipartUploadsResult("b", "k", "");
        actEmptyUploadId.Should().Throw<ArgumentNullException>().WithParameterName("uploadId");

        // Negative MaxUploads
        Action actNegMaxUploads = () => res.MaxUploads = -1;
        actNegMaxUploads.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("MaxUploads");
        res.MaxUploads = 25;
        res.MaxUploads.Should().Be(25);

        // Uploads & ShouldSerializeUploads (null, empty, populated)
        res.Uploads = null!;
        res.ShouldSerializeUploads().Should().BeFalse();
        res.Uploads = new List<Upload>();
        res.ShouldSerializeUploads().Should().BeFalse();
        res.Uploads = new List<Upload> { new Upload { Key = "k1", UploadId = "u1" } };
        res.ShouldSerializeUploads().Should().BeTrue();

        // CommonPrefixes & ShouldSerializeCommonPrefixes (null, empty, populated)
        res.CommonPrefixes = null!;
        res.ShouldSerializeCommonPrefixes().Should().BeFalse();
        res.CommonPrefixes = new List<CommonPrefixes>();
        res.ShouldSerializeCommonPrefixes().Should().BeFalse();
        res.CommonPrefixes = new List<CommonPrefixes> { new CommonPrefixes("prefix/") };
        res.ShouldSerializeCommonPrefixes().Should().BeTrue();

        // EncodingType & ShouldSerializeEncodingType (null, empty, populated)
        res.EncodingType = null!;
        res.ShouldSerializeEncodingType().Should().BeFalse();
        res.EncodingType = "";
        res.ShouldSerializeEncodingType().Should().BeFalse();
        res.EncodingType = "url";
        res.ShouldSerializeEncodingType().Should().BeTrue();

        // Other properties
        res.Bucket = "b";
        res.Prefix = "pfx";
        res.Delimiter = "/";
        res.NextKeyMarker = "nkm";
        res.NextUploadIdMarker = "nuid";
        res.IsTruncated = true;

        res.Bucket.Should().Be("b");
        res.Prefix.Should().Be("pfx");
        res.Delimiter.Should().Be("/");
        res.NextKeyMarker.Should().Be("nkm");
        res.NextUploadIdMarker.Should().Be("nuid");
        res.IsTruncated.Should().BeTrue();
    }

    #endregion

    #region OperationLimitsSettings Coverage Tests

    [TestMethod]
    public void OperationLimitsSettings_MaxConcurrentRequests_Validation()
    {
        var limits = new OperationLimitsSettings();

        // Valid positive value
        limits.MaxConcurrentRequests = 10;
        limits.MaxConcurrentRequests.Should().Be(10);

        // Zero is valid (value.HasValue && value.Value < 0 is false for 0)
        limits.MaxConcurrentRequests = 0;
        limits.MaxConcurrentRequests.Should().Be(0);

        // Null is valid (disabled)
        limits.MaxConcurrentRequests = null;
        limits.MaxConcurrentRequests.Should().BeNull();

        // Negative value throws ArgumentOutOfRangeException (covers line 77)
        Action actNegative = () => limits.MaxConcurrentRequests = -1;
        actNegative.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("MaxConcurrentRequests");

        Action actNegativeLarge = () => limits.MaxConcurrentRequests = -100;
        actNegativeLarge.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("MaxConcurrentRequests");
    }

    [TestMethod]
    public void OperationLimitsSettings_MaxConcurrentRequestsPerClient_Validation()
    {
        var limits = new OperationLimitsSettings();

        // Valid positive value
        limits.MaxConcurrentRequestsPerClient = 5;
        limits.MaxConcurrentRequestsPerClient.Should().Be(5);

        // Zero is valid
        limits.MaxConcurrentRequestsPerClient = 0;
        limits.MaxConcurrentRequestsPerClient.Should().Be(0);

        // Null is valid (disabled)
        limits.MaxConcurrentRequestsPerClient = null;
        limits.MaxConcurrentRequestsPerClient.Should().BeNull();

        // Negative value throws ArgumentOutOfRangeException (covers line 94)
        Action actNegative = () => limits.MaxConcurrentRequestsPerClient = -1;
        actNegative.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("MaxConcurrentRequestsPerClient");

        Action actNegativeLarge = () => limits.MaxConcurrentRequestsPerClient = -50;
        actNegativeLarge.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("MaxConcurrentRequestsPerClient");
    }

    [TestMethod]
    public void OperationLimitsSettings_OtherValidationProperties()
    {
        var limits = new OperationLimitsSettings();

        // MaxPutObjectSize validation
        limits.MaxPutObjectSize = 1024;
        limits.MaxPutObjectSize.Should().Be(1024);

        Action actPutSizeNegative = () => limits.MaxPutObjectSize = 0;
        actPutSizeNegative.Should().Throw<ArgumentOutOfRangeException>();

        Action actPutSizeNegative2 = () => limits.MaxPutObjectSize = -1;
        actPutSizeNegative2.Should().Throw<ArgumentOutOfRangeException>();

        // MaxUploadPartSize validation
        limits.MaxUploadPartSize = 1024 * 1024;
        limits.MaxUploadPartSize.Should().Be(1024 * 1024);

        Action actPartSizeNegative = () => limits.MaxUploadPartSize = 0;
        actPartSizeNegative.Should().Throw<ArgumentOutOfRangeException>();

        Action actPartSizeNegative2 = () => limits.MaxUploadPartSize = -1;
        actPartSizeNegative2.Should().Throw<ArgumentOutOfRangeException>();

        // MaxXmlPayloadSize validation
        limits.MaxXmlPayloadSize = 1024 * 1024;
        limits.MaxXmlPayloadSize.Should().Be(1024 * 1024);

        Action actXmlSizeNegative = () => limits.MaxXmlPayloadSize = 0;
        actXmlSizeNegative.Should().Throw<ArgumentOutOfRangeException>();

        Action actXmlSizeNegative2 = () => limits.MaxXmlPayloadSize = -1;
        actXmlSizeNegative2.Should().Throw<ArgumentOutOfRangeException>();

        // MaxListObjectsEntries
        limits.MaxListObjectsEntries = 50000;
        limits.MaxListObjectsEntries.Should().Be(50000);

        limits.MaxListObjectsEntries = 0;
        limits.MaxListObjectsEntries.Should().Be(0);

        limits.MaxListObjectsEntries = -1;
        limits.MaxListObjectsEntries.Should().Be(-1);

        // MaxRequestBodySize (nullable, no validation)
        limits.MaxRequestBodySize = 1000000;
        limits.MaxRequestBodySize.Should().Be(1000000);

        limits.MaxRequestBodySize = null;
        limits.MaxRequestBodySize.Should().BeNull();
        Action invalidRequestBodySize = () => limits.MaxRequestBodySize = 0;
        invalidRequestBodySize.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("MaxRequestBodySize");
        Action negativeRequestBodySize = () => limits.MaxRequestBodySize = -1;
        negativeRequestBodySize.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("MaxRequestBodySize");

        // MaxRequestsPerClientPerMinute (nullable, no validation in setter)
        limits.MaxRequestsPerClientPerMinute = 100;
        limits.MaxRequestsPerClientPerMinute.Should().Be(100);

        limits.MaxRequestsPerClientPerMinute = null;
        limits.MaxRequestsPerClientPerMinute.Should().BeNull();
        Action invalidRateLimit = () => limits.MaxRequestsPerClientPerMinute = -1;
        invalidRateLimit.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("MaxRequestsPerClientPerMinute");
    }

    #endregion
}
