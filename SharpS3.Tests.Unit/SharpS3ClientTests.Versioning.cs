namespace SharpS3.Tests.Unit;

using System.Linq;
using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Models;

public partial class SharpS3ClientTests
{
    [TestMethod]
    public async Task VersionOperations_RejectMissingVersionIds()
    {
        var (client, _) = CreateMockClient();
        Action get = () => client.GetObjectVersionAsync("bucket", "key", "");
        Action head = () => client.HeadObjectVersionAsync("bucket", "key", "");
        Action delete = () => client.DeleteObjectVersionAsync("bucket", "key", "");
        get.Should().Throw<ArgumentNullException>();
        head.Should().Throw<ArgumentNullException>();
        delete.Should().Throw<ArgumentNullException>();
        Func<Task> list = () => client.ListObjectVersionsAsync("");
        await list.Should().ThrowAsync<ArgumentNullException>();

        // New version-specific overloads should also reject empty versionId
        Action getAcl = () => client.GetObjectAclAsync("bucket", "key", "");
        Action setAcl = () => client.SetObjectAclAsync("bucket", "key", "", new AccessControlPolicy());
        Action getTags = () => client.GetObjectTagsAsync("bucket", "key", "");
        Action setTags = () => client.SetObjectTagsAsync("bucket", "key", "", new Tagging(new TagSet()));
        Action deleteTags = () => client.DeleteObjectTagsAsync("bucket", "key", "");
        getAcl.Should().Throw<ArgumentNullException>();
        setAcl.Should().Throw<ArgumentNullException>();
        getTags.Should().Throw<ArgumentNullException>();
        setTags.Should().Throw<ArgumentNullException>();
        deleteTags.Should().Throw<ArgumentNullException>();
    }

    [TestMethod]
    public async Task CopyObjectAsync_WithSourceVersionId_SendsVersionInCopySourceHeader()
    {
        var (client, mock) = CreateMockClient();
        string copyXml = "<CopyObjectResult><ETag>\"copy-etag\"</ETag><LastModified>2026-01-01T00:00:00Z</LastModified></CopyObjectResult>";
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(copyXml, Encoding.UTF8, "application/xml") };

        await client.CopyObjectAsync("src-bucket", "src-key", "dst-bucket", "dst-key", "version-123");

        mock.LastRequest!.Headers.GetValues("x-amz-copy-source").Should().ContainSingle()
            .Which.Should().Be("/src-bucket/src-key?versionId=version-123");
    }

    [TestMethod]
    public async Task CopyObjectAsync_WithSourceVersionId_SpecialCharacters_AreEscaped()
    {
        var (client, mock) = CreateMockClient();
        string copyXml = "<CopyObjectResult><ETag>\"copy-etag\"</ETag><LastModified>2026-01-01T00:00:00Z</LastModified></CopyObjectResult>";
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(copyXml, Encoding.UTF8, "application/xml") };

        // Version ID with special characters that need escaping
        await client.CopyObjectAsync("src-bucket", "src-key", "dst-bucket", "dst-key", "ver/sion+id");

        mock.LastRequest!.Headers.GetValues("x-amz-copy-source").Should().ContainSingle()
            .Which.Should().Be("/src-bucket/src-key?versionId=ver%2Fsion%2Bid");
    }

    [TestMethod]
    public async Task CopyObjectAsync_WithoutSourceVersionId_DoesNotAddVersionQuery()
    {
        var (client, mock) = CreateMockClient();
        string copyXml = "<CopyObjectResult><ETag>\"copy-etag\"</ETag><LastModified>2026-01-01T00:00:00Z</LastModified></CopyObjectResult>";
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(copyXml, Encoding.UTF8, "application/xml") };

        await client.CopyObjectAsync("src-bucket", "src-key", "dst-bucket", "dst-key", null);

        mock.LastRequest!.Headers.GetValues("x-amz-copy-source").Should().ContainSingle()
            .Which.Should().Be("/src-bucket/src-key");
    }

    [TestMethod]
    public async Task GetObjectAclAsync_WithVersionId_AddsVersionQueryParam()
    {
        var (client, mock) = CreateMockClient();
        string aclXml = "<AccessControlPolicy><Owner><ID>owner</ID></Owner><AccessControlList><Grant><Grantee><ID>owner</ID></Grantee><Permission>FULL_CONTROL</Permission></Grant></AccessControlList></AccessControlPolicy>";
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(aclXml, Encoding.UTF8, "application/xml") };

        await client.GetObjectAclAsync("bucket", "key", "version-123");

        // Query string for empty value is "?acl&versionId=version-123" (no "=" for empty value)
        mock.LastRequest!.RequestUri!.Query.Should().Contain("acl").And.Contain("versionId=version-123");
    }

    [TestMethod]
    public async Task SetObjectAclAsync_WithVersionId_AddsVersionQueryParam()
    {
        var (client, mock) = CreateMockClient();
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK);

        await client.SetObjectAclAsync("bucket", "key", "version-123", new AccessControlPolicy());

        mock.LastRequest!.RequestUri!.Query.Should().Contain("acl").And.Contain("versionId=version-123");
        mock.LastRequest.Method.Should().Be(HttpMethod.Put);
    }

    [TestMethod]
    public async Task GetObjectTagsAsync_WithVersionId_AddsVersionQueryParam()
    {
        var (client, mock) = CreateMockClient();
        string tagsXml = "<Tagging><TagSet><Tag><Key>k</Key><Value>v</Value></Tag></TagSet></Tagging>";
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(tagsXml, Encoding.UTF8, "application/xml") };

        await client.GetObjectTagsAsync("bucket", "key", "version-123");

        mock.LastRequest!.RequestUri!.Query.Should().Contain("tagging").And.Contain("versionId=version-123");
    }

    [TestMethod]
    public async Task SetObjectTagsAsync_WithVersionId_AddsVersionQueryParam()
    {
        var (client, mock) = CreateMockClient();
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK);

        await client.SetObjectTagsAsync("bucket", "key", "version-123", new Tagging(new TagSet()));

        mock.LastRequest!.RequestUri!.Query.Should().Contain("tagging").And.Contain("versionId=version-123");
        mock.LastRequest.Method.Should().Be(HttpMethod.Put);
    }

    [TestMethod]
    public async Task DeleteObjectTagsAsync_WithVersionId_AddsVersionQueryParam()
    {
        var (client, mock) = CreateMockClient();
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK);

        await client.DeleteObjectTagsAsync("bucket", "key", "version-123");

        mock.LastRequest!.RequestUri!.Query.Should().Contain("tagging").And.Contain("versionId=version-123");
        mock.LastRequest.Method.Should().Be(HttpMethod.Delete);
    }

    [TestMethod]
    public async Task VersionSpecificOverloads_UnversionedCalls_DoNotAddVersionQuery()
    {
        var (client, mock) = CreateMockClient();

        string aclXml = "<AccessControlPolicy><Owner><ID>owner</ID></Owner><AccessControlList /></AccessControlPolicy>";
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(aclXml, Encoding.UTF8, "application/xml") };
        await client.GetObjectAclAsync("bucket", "key", null);
        mock.LastRequest!.RequestUri!.Query.Should().NotContain("versionId");

        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK);
        await client.SetObjectAclAsync("bucket", "key", null, new AccessControlPolicy());
        mock.LastRequest!.RequestUri!.Query.Should().NotContain("versionId");

        string tagsXml = "<Tagging><TagSet /></Tagging>";
        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(tagsXml, Encoding.UTF8, "application/xml") };
        await client.GetObjectTagsAsync("bucket", "key", null);
        mock.LastRequest!.RequestUri!.Query.Should().NotContain("versionId");

        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK);
        await client.SetObjectTagsAsync("bucket", "key", null, new Tagging(new TagSet()));
        mock.LastRequest!.RequestUri!.Query.Should().NotContain("versionId");

        mock.Handler = req => new HttpResponseMessage(HttpStatusCode.OK);
        await client.DeleteObjectTagsAsync("bucket", "key", null);
        mock.LastRequest!.RequestUri!.Query.Should().NotContain("versionId");
    }

    [TestMethod]
    public async Task ListObjectVersions_IncludesRequestedDelimiterAndEncoding()
    {
        var (client, mock) = CreateMockClient();
        mock.Handler = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<ListVersionsResult><Name>bucket</Name></ListVersionsResult>", Encoding.UTF8, "application/xml")
        };

        await client.ListObjectVersionsAsync("bucket", delimiter: "/", encodingType: "url");

        mock.LastRequest!.RequestUri!.Query.Should().Contain("delimiter=%2F").And.Contain("encoding-type=url");
    }

    [TestMethod]
    public async Task Client_Can_List_Read_Head_And_Delete_Object_Versions()
    {
        const string bucket = "versioned-client-bucket";
        const string key = "versioned.txt";
        await _Client!.CreateBucketAsync(bucket);
        await _Client.SetBucketVersioningAsync(
            bucket,
            new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });

        await _Client.PutObjectAsync(bucket, key, "one");
        await _Client.PutObjectAsync(bucket, key, "second");
        await _Client.PutObjectAsync(bucket, key, "third!");

        var firstPage = await _Client.ListObjectVersionsAsync(bucket, prefix: key, maxKeys: 1);
        firstPage.IsTruncated.Should().BeTrue();
        firstPage.Versions.Should().ContainSingle();
        firstPage.NextKeyMarker.Should().Be(key);
        firstPage.NextVersionIdMarker.Should().NotBeNullOrEmpty();

        var nextPage = await _Client.ListObjectVersionsAsync(
            bucket,
            prefix: key,
            keyMarker: firstPage.NextKeyMarker,
            versionIdMarker: firstPage.NextVersionIdMarker,
            maxKeys: 1);
        nextPage.Versions.Should().ContainSingle();
        nextPage.Versions[0].VersionId.Should().NotBe(firstPage.Versions[0].VersionId);

        var allVersions = await _Client.ListObjectVersionsAsync(bucket, prefix: key);
        allVersions.Versions.Should().HaveCount(3);
        ObjectVersion oldest = allVersions.Versions.Single(version => version.Size == 3);

        using var oldObject = await _Client.GetObjectVersionAsync(bucket, key, oldest.VersionId);
        (await oldObject.ReadAsStringAsync()).Should().Be("one");
        oldObject.VersionId.Should().Be(oldest.VersionId);

        var oldMetadata = await _Client.HeadObjectVersionAsync(bucket, key, oldest.VersionId);
        oldMetadata.Should().NotBeNull();
        oldMetadata!.ContentLength.Should().Be(3);
        oldMetadata.VersionId.Should().Be(oldest.VersionId);

        await _Client.DeleteObjectVersionAsync(bucket, key, oldest.VersionId);
        var remainingVersions = await _Client.ListObjectVersionsAsync(bucket, prefix: key);
        remainingVersions.Versions.Should().HaveCount(2);
        remainingVersions.Versions.Should().NotContain(version => version.VersionId == oldest.VersionId);
    }

    [TestMethod]
    public async Task Client_Can_Manage_ObjectLockOnSpecificVersions()
    {
        const string bucket = "versioned-lock-client";
        const string key = "locked";
        await _Client!.CreateBucketAsync(bucket);
        await _Client.SetBucketObjectLockConfigurationAsync(bucket, new ObjectLockConfiguration { ObjectLockEnabled = "Enabled" });
        (await _Client.GetBucketObjectLockConfigurationAsync(bucket)).ObjectLockEnabled.Should().Be("Enabled");
        await _Client.PutObjectAsync(bucket, key, "first");
        string version = (await _Client.ListObjectVersionsAsync(bucket)).Versions.Single().VersionId;
        await _Client.SetObjectLegalHoldAsync(bucket, key, version, new LegalHold("ON"));
        await _Client.PutObjectAsync(bucket, key, "second");
        (await _Client.GetObjectLegalHoldAsync(bucket, key, version)).Status.Should().Be("ON");
        await _Client.SetObjectRetentionAsync(bucket, key, version, new Retention(RetentionModeEnum.Compliance, DateTime.UtcNow.AddDays(1)));
        (await _Client.GetObjectRetentionAsync(bucket, key, version)).Mode.Should().Be(RetentionModeEnum.Compliance);
        var delete = () => _Client.DeleteObjectVersionAsync(bucket, key, version);
        await delete.Should().ThrowAsync<SharpS3.Exceptions.SharpS3ClientException>();
    }
}
