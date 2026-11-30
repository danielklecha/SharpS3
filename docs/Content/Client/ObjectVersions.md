# Object Versions

The client can list versions and delete markers, then read, inspect, or permanently delete a specific version. Object
versioning must be enabled on the bucket, and support depends on the storage backend.

```csharp
using System;
using SharpS3;
using SharpS3.Models;

using var client = new SharpS3Client(new SharpS3ClientOptions
{
    Endpoint = new Uri("http://localhost:8000"),
    AccessKey = "test-access-key",
    SecretKey = "test-secret-key"
});

const string bucket = "versioned-bucket";
const string key = "documents/report.txt";

// Assumes the bucket already exists.
await client.SetBucketVersioningAsync(
    bucket,
    new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });

var page = await client.ListObjectVersionsAsync(bucket, prefix: key, maxKeys: 100);
foreach (ObjectVersion version in page.Versions)
{
    Console.WriteLine($"{version.VersionId}: {version.Key}, latest={version.IsLatest}");
}

if (page.Versions.Count > 0)
{
    string versionId = page.Versions[0].VersionId;

    using S3ObjectResponse response = await client.GetObjectVersionAsync(bucket, key, versionId);
    Console.WriteLine($"Read version: {response.VersionId}");

    ObjectMetadataResponse? metadata = await client.HeadObjectVersionAsync(bucket, key, versionId);
    Console.WriteLine($"Version size: {metadata?.ContentLength}");

    await client.DeleteObjectVersionAsync(bucket, key, versionId);
}
```

For subsequent pages, pass the response's `NextKeyMarker` and `NextVersionIdMarker` as `keyMarker` and
`versionIdMarker` to `ListObjectVersionsAsync`. The filesystem backend does not support object versioning.
