namespace SharpS3.Tests.Unit;

using System;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Protocol;

[TestClass]
public class BucketNameValidatorTests
{
    [TestMethod]
    public void Validate_AcceptsDnsCompatibleBucketNames()
    {
        BucketNameValidator.Validate("abc");
        BucketNameValidator.Validate("a-b.c9");
        BucketNameValidator.Validate(new string('a', 63));

        BucketNameValidator.IsValid("abc").Should().BeTrue();
        BucketNameValidator.IsValid("a-b.c9").Should().BeTrue();
    }

    [TestMethod]
    public void Validate_RejectsEachInvalidNameCategory()
    {
        foreach (string? name in new[] { null, "", "  " })
        {
            Action act = () => BucketNameValidator.Validate(name!);
            act.Should().Throw<S3Exception>();
            BucketNameValidator.IsValid(name!).Should().BeFalse();
        }

        foreach (string name in new[]
        {
            "ab",
            new string('a', 64),
            "MyBucket",
            "bad_name",
            "bad..name",
            "192.168.1.1",
            "-bad",
            "bad-",
            ".bad",
            "bad.",
            "bad/name",
            "xn--bucket",
            "bucket-s3alias",
            "sthree-bucket",
            "amzn-s3-demo-bucket",
            "bucket--ol-s3",
            "bucket.mrap",
            "bucket--x-s3",
            "bucket--table-s3"
        })
        {
            Action act = () => BucketNameValidator.Validate(name);
            act.Should().Throw<S3Exception>();
            BucketNameValidator.IsValid(name).Should().BeFalse();
        }
    }
}
