namespace SharpS3.Tests.Unit;

using SharpS3.Models;
using SharpS3.Protocol;

[TestClass]
public class S3RequestClassifierCoverageTests
{
    [TestMethod]
    public void Classify_ReturnsUnknownWhenKeyIsPresentWithoutBucket()
    {
        S3RequestClassifier.Classify("HEAD", null, "key", _ => false, _ => false, _ => null, _ => false, false, false)
            .Should().Be(S3RequestType.Unknown);
        S3RequestClassifier.Classify("GET", null, "key", _ => false, _ => false, _ => null, _ => false, false, false)
            .Should().Be(S3RequestType.Unknown);
        S3RequestClassifier.Classify("PUT", null, "key", _ => false, _ => false, _ => null, _ => false, false, false)
            .Should().Be(S3RequestType.Unknown);
    }

    [TestMethod]
    public void Classify_CoversPostDeleteAndOptionsRoutes()
    {
        S3RequestClassifier.Classify(
            "POST", "bucket", "key", q => q is "select" or "select-type", _ => false,
            q => q == "select-type" ? "2" : null, _ => false, false, false)
            .Should().Be(S3RequestType.ObjectSelectContent);
        S3RequestClassifier.Classify(
            "POST", "bucket", "key", q => q is "select" or "select-type", _ => false,
            _ => "1", _ => false, false, false)
            .Should().Be(S3RequestType.Unknown);
        S3RequestClassifier.Classify(
            "DELETE", "bucket", null, _ => false, _ => false, _ => null, _ => false, false, false)
            .Should().Be(S3RequestType.BucketDelete);
        S3RequestClassifier.Classify(
            "DELETE", "bucket", "key", _ => false, _ => false, _ => null, _ => false, false, false)
            .Should().Be(S3RequestType.ObjectDelete);
        S3RequestClassifier.Classify(
            "OPTIONS", "bucket", "key", _ => false, _ => false, _ => null, _ => false, false, false)
            .Should().Be(S3RequestType.Options);
        S3RequestClassifier.Classify(
            "TRACE", null, null, _ => false, _ => false, _ => null, _ => false, false, false)
            .Should().Be(S3RequestType.Unknown);
        S3RequestClassifier.Classify(
            null!, null, null, _ => false, _ => false, _ => null, _ => false, false, false)
            .Should().Be(S3RequestType.Unknown);
    }
}
