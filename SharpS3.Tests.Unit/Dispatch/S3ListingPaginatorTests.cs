namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Dispatch;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;

[TestClass]
public sealed class S3ListingPaginatorTests
{
    [TestMethod]
    public void CommonPrefixMarkers_AdvanceVersionsAndUploads()
    {
        var versions = new ListVersionsResult
        {
            Entries = new List<VersionedEntity>
            {
                Version("logs/a", "1", true, 1),
                Version("logs/b", "2", true, 1),
                Version("next", "3", true, 1)
            }
        };
        var uploads = new ListMultipartUploadsResult
        {
            Uploads = new List<Upload> { Upload("logs/a", "1"), Upload("logs/b", "2"), Upload("next", "3") }
        };
        var request = Request("/bucket", ("delimiter", "/"), ("key-marker", "logs/"),
            ("max-keys", "1"), ("max-uploads", "1"));
        var versionPage = S3ListingPaginator.PaginateVersions(versions, request);
        versionPage.CommonPrefixes.Should().BeEmpty();
        versionPage.Entries.Should().ContainSingle().Which.Key.Should().Be("next");
        versionPage.IsTruncated.Should().BeFalse();
        var uploadPage = S3ListingPaginator.PaginateUploads(uploads, request);
        uploadPage.CommonPrefixes.Should().BeEmpty();
        uploadPage.Uploads.Should().ContainSingle().Which.Key.Should().Be("next");
        uploadPage.IsTruncated.Should().BeFalse();
    }

    [TestMethod]
    public void PaginateVersions_UsesVersionMarkerAndSetsNextMarkers()
    {
        var result = new ListVersionsResult
        {
            Name = "bucket",
            Versions = new List<ObjectVersion>
            {
                Version("a", "newest", true, 3),
                Version("a", "marker", false, 2),
                Version("a", "older", false, 1),
                Version("b", "b-version", true, 1)
            }
        };
        var request = Request(
            "/bucket",
            ("versions", ""),
            ("key-marker", "a"),
            ("version-id-marker", "marker"),
            ("max-keys", "1"));

        S3ListingPaginator.PaginateVersions(result, request);

        result.Entries.Should().ContainSingle()
            .Which.VersionId.Should().Be("older");
        result.IsTruncated.Should().BeTrue();
        result.NextKeyMarker.Should().Be("a");
        result.NextVersionIdMarker.Should().Be("older");
        result.KeyMarker.Should().Be("a");
        result.VersionIdMarker.Should().Be("marker");
        result.MaxKeys.Should().Be(1);
    }

    [TestMethod]
    public void PaginateVersions_GroupsAndDeduplicatesPrefixesFromOrderedEntries()
    {
        var result = new ListVersionsResult
        {
            Entries = new List<VersionedEntity>
            {
                Version("logs/a", "1", true, 1),
                Version("logs/b", "2", true, 1),
                Version("other", "3", true, 1)
            }
        };
        var request = Request("/bucket", ("delimiter", "/"), ("max-keys", "1"));

        S3ListingPaginator.PaginateVersions(result, request);

        result.CommonPrefixes.Should().ContainSingle().Which.Prefix.Should().Be("logs/");
        result.Entries.Should().BeEmpty();
        result.IsTruncated.Should().BeTrue();
        result.NextKeyMarker.Should().Be("logs/");
        result.NextVersionIdMarker.Should().BeEmpty();
    }

    [TestMethod]
    public void PaginateVersions_ValidatesAndAppliesMarkers()
    {
        var versions = new List<ObjectVersion>
        {
            Version("a", "1", true, 2),
            Version("a", "2", false, 1),
            Version("b", "3", true, 1)
        };
        ListVersionsResult Result() => new() { Versions = versions };
        Action markerWithoutKey = () => S3ListingPaginator.PaginateVersions(
            Result(), Request("/bucket", ("version-id-marker", "1")));
        Action missingVersion = () => S3ListingPaginator.PaginateVersions(
            Result(), Request("/bucket", ("key-marker", "a"), ("version-id-marker", "missing")));
        markerWithoutKey.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
        missingVersion.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);

        var afterKey = S3ListingPaginator.PaginateVersions(
            Result(), Request("/bucket", ("key-marker", "a"), ("prefix", "b")));
        afterKey.Entries.Should().ContainSingle().Which.Key.Should().Be("b");

        var afterWholeKey = S3ListingPaginator.PaginateVersions(
            Result(), Request("/bucket", ("key-marker", "a")));
        afterWholeKey.Entries.Should().ContainSingle().Which.Key.Should().Be("b");

        var afterLastKey = S3ListingPaginator.PaginateVersions(
            Result(), Request("/bucket", ("key-marker", "b")));
        afterLastKey.Entries.Should().BeEmpty();

        var afterVersion = S3ListingPaginator.PaginateVersions(
            Result(), Request("/bucket", ("key-marker", "a"), ("version-id-marker", "1")));
        afterVersion.Entries.Select(item => item.VersionId).Should().Equal("2", "3");
    }

    [TestMethod]
    public void PaginateUploads_AppliesPrefixMarkersAndZeroLimit()
    {
        var result = new ListMultipartUploadsResult
        {
            Bucket = "bucket",
            Uploads = new List<Upload>
            {
                Upload("other/file", "1"),
                Upload("prefix/a", "a"),
                Upload("prefix/b", "b")
            }
        };
        var request = Request(
            "/bucket",
            ("uploads", ""),
            ("prefix", "prefix/"),
            ("max-uploads", "0"));

        S3ListingPaginator.PaginateUploads(result, request);

        result.Uploads.Should().BeEmpty();
        result.MaxUploads.Should().Be(0);
        result.IsTruncated.Should().BeTrue();
    }

    [TestMethod]
    public void PaginateUploads_GroupsPrefixesAndReportsNextMarkers()
    {
        var result = new ListMultipartUploadsResult
        {
            Uploads = new List<Upload>
            {
                Upload("logs/a", "1"),
                Upload("logs/b", "2"),
                Upload("next", "3")
            }
        };

        S3ListingPaginator.PaginateUploads(result, Request("/bucket", ("delimiter", "/"), ("max-uploads", "1")));

        result.CommonPrefixes.Should().ContainSingle().Which.Prefix.Should().Be("logs/");
        result.Uploads.Should().BeEmpty();
        result.IsTruncated.Should().BeTrue();
        result.NextKeyMarker.Should().Be("logs/");
        result.NextUploadIdMarker.Should().BeEmpty();
    }

    [TestMethod]
    public void PaginateUploads_ValidatesAndAppliesMarkers()
    {
        ListMultipartUploadsResult Result() => new()
        {
            Uploads = new List<Upload>
            {
                Upload("0", "1"), Upload("a", "1"), Upload("a", "2"), Upload("b", "1"), Upload("c", "1")
            }
        };
        Action markerWithoutKey = () => S3ListingPaginator.PaginateUploads(
            Result(), Request("/bucket", ("upload-id-marker", "1")));
        markerWithoutKey.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);

        var afterKey = S3ListingPaginator.PaginateUploads(Result(), Request("/bucket", ("key-marker", "a")));
        afterKey.Uploads.Select(item => item.Key).Should().Equal("b", "c");

        var page = S3ListingPaginator.PaginateUploads(Result(),
            Request("/bucket", ("key-marker", "a"), ("upload-id-marker", "1"), ("max-uploads", "1")));
        page.Uploads.Should().ContainSingle().Which.UploadId.Should().Be("2");
        page.IsTruncated.Should().BeTrue();
        page.NextKeyMarker.Should().Be("a");
        page.NextUploadIdMarker.Should().Be("2");
    }

    [TestMethod]
    public void Paginators_RejectNegativeMaximums()
    {
        var request = Request("/bucket");
        request.MaxKeys = -1;
        request.MaxUploads = -1;
        request.MaxParts = -1;
        Action versions = () => S3ListingPaginator.PaginateVersions(new ListVersionsResult(), request);
        Action uploads = () => S3ListingPaginator.PaginateUploads(new ListMultipartUploadsResult(), request);
        Action parts = () => S3ListingPaginator.PaginateParts(new ListPartsResult(), request);
        versions.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
        uploads.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
        parts.Should().Throw<S3Exception>().Which.Error.Code.Should().Be(ErrorCode.InvalidArgument);
    }

    [TestMethod]
    public void Paginators_HandleExplicitPrefixAndEmptyPage()
    {
        var versions = new ListVersionsResult
        {
            Name = "fallback",
            Versions = new List<ObjectVersion> { Version("logs/a/file", "1", true, 1) }
        };
        var request = Request("/", ("prefix", "logs/"), ("delimiter", "/"));
        S3ListingPaginator.PaginateVersions(versions, request);
        versions.Name.Should().Be("fallback");
        versions.CommonPrefixes.Should().ContainSingle().Which.Prefix.Should().Be("logs/a/");

        var uploads = new ListMultipartUploadsResult { Bucket = "fallback" };
        S3ListingPaginator.PaginateUploads(uploads, request);
        uploads.Bucket.Should().Be("fallback");

        var parts = S3ListingPaginator.PaginateParts(new ListPartsResult(), Request("/bucket/key", ("part-number-marker", "7")));
        parts.NextPartNumberMarker.Should().Be(7);
        parts.IsTruncated.Should().BeFalse();
    }

    [TestMethod]
    public void PaginateParts_AppliesMarkerAndMaximum()
    {
        var result = new ListPartsResult
        {
            Bucket = "bucket",
            Key = "key",
            UploadId = "upload",
            Parts = new List<Part> { Part(1), Part(2), Part(3) }
        };
        var request = Request(
            "/bucket/key",
            ("uploadId", "upload"),
            ("part-number-marker", "1"),
            ("max-parts", "1"));

        S3ListingPaginator.PaginateParts(result, request);

        result.Parts.Should().ContainSingle().Which.PartNumber.Should().Be(2);
        result.PartNumberMarker.Should().Be(1);
        result.NextPartNumberMarker.Should().Be(2);
        result.MaxParts.Should().Be(1);
        result.IsTruncated.Should().BeTrue();
    }

    [TestMethod]
    public void S3Request_PreservesCaseSensitiveQueryKeysAndAcceptsZeroMaxKeys()
    {
        var query = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Param"] = "upper",
            ["param"] = "lower",
            ["max-keys"] = "0"
        };

        var request = new S3Request(
            "GET",
            "/bucket",
            query,
            new Dictionary<string, string[]>(),
            Stream.Null);

        request.QueryParameters.Should().HaveCount(3);
        request.MaxKeys.Should().Be(0);
    }

    [TestMethod]
    public void S3Request_RejectsNegativeOrMalformedMaximumValues()
    {
        foreach (string value in new[] { "-1", "invalid" })
        {
            Action act = () => Request("/bucket", ("max-keys", value));
            act.Should().Throw<S3Exception>()
                .Which.Error!.Code.Should().Be(ErrorCode.InvalidArgument);
        }
    }

    private static S3Request Request(string path, params (string Key, string Value)[] parameters) =>
        new(
            "GET",
            path,
            parameters.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal),
            new Dictionary<string, string[]>(),
            Stream.Null);

    private static ObjectVersion Version(string key, string id, bool isLatest, int minute) =>
        new(key, id, isLatest, new DateTime(2026, 1, 1, 0, minute, 0, DateTimeKind.Utc), "\"etag\"", 1, new Owner());

    private static Upload Upload(string key, string id) => new()
    {
        Key = key,
        UploadId = id
    };

    private static Part Part(int number) => new()
    {
        PartNumber = number,
        ETag = "\"etag\"",
        Size = 1
    };
}
