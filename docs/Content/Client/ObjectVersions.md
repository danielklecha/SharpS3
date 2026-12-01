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

## Version-Specific Copy Operations

When bucket versioning is enabled, you can copy a specific version of an object using the `sourceVersionId` parameter on `CopyObjectAsync`:

```csharp
// Copy a specific version (e.g., the second version)
var versions = await client.ListObjectVersionsAsync(bucket, prefix: key);
string versionToCopy = versions.Versions[1].VersionId;

CopyObjectResult result = await client.CopyObjectAsync(
    sourceBucket: bucket,
    sourceKey: key,
    destinationBucket: bucket,
    destinationKey: "document-copy.txt",
    sourceVersionId: versionToCopy);
```

## Version-Specific ACL Operations

You can get or set the ACL for a specific object version by providing the `versionId` parameter:

```csharp
// Get ACL for a specific version
AccessControlPolicy acl = await client.GetObjectAclAsync(bucket, key, versionId);

// Set ACL for a specific version
var newAcl = new AccessControlPolicy
{
    Owner = new Owner("owner-id", "Owner Name"),
    Acl = new AccessControlList
    {
        Grants = new List<Grant>
        {
            new Grant { Grantee = new Grantee { ID = "owner-id", GranteeType = "CanonicalUser" }, Permission = PermissionEnum.FullControl }
        }
    }
};
await client.SetObjectAclAsync(bucket, key, versionId, newAcl);
```

## Version-Specific Tag Operations

You can get, set, or delete tags for a specific object version by providing the `versionId` parameter:

```csharp
// Get tags for a specific version
Tagging tags = await client.GetObjectTagsAsync(bucket, key, versionId);

// Set tags for a specific version
var newTags = new Tagging(new TagSet(new List<Tag> { new Tag("version", "v1") }));
await client.SetObjectTagsAsync(bucket, key, versionId, newTags);

// Delete tags for a specific version
await client.DeleteObjectTagsAsync(bucket, key, versionId);
```
