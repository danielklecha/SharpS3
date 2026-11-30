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
