# Delete-Object-Tags Example

Demonstrates how to remove all tags from an S3 object using `ISharpS3Client.DeleteObjectTagsAsync`.

```csharp
using System;
using System.Threading.Tasks;
using SharpS3;

var client = new SharpS3Client(new SharpS3ClientOptions
{
    Endpoint = new Uri("http://localhost:8000"),
    AccessKey = "AKIAIOSFODNN7EXAMPLE",
    SecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY"
});

await client.DeleteObjectTagsAsync("my-bucket", "documents/report.pdf");
Console.WriteLine("Object tags deleted.");
```

## Delete Tags for a Specific Object Version

When bucket versioning is enabled, you can delete tags for a specific version of an object by providing the `versionId` parameter. This only affects the specified version; other versions retain their tags.

```csharp
using System;
using System.Threading.Tasks;
using SharpS3;
using SharpS3.Models;

var client = new SharpS3Client(new SharpS3ClientOptions
{
    Endpoint = new Uri("http://localhost:8000"),
    AccessKey = "AKIAIOSFODNN7EXAMPLE",
    SecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY"
});

const string bucket = "versioned-bucket";
const string key = "document.txt";

// Enable versioning on the bucket
await client.SetBucketVersioningAsync(
    bucket,
    new VersioningConfiguration { Status = VersioningStatusEnum.Enabled });

// Upload multiple versions
await client.PutObjectAsync(bucket, key, "first version");
var versions1 = await client.ListObjectVersionsAsync(bucket, prefix: key);
string firstVersionId = versions1.Versions[0].VersionId;

// Set tags on first version
var tags1 = new Tagging(new TagSet(new List<Tag> { new Tag("version", "v1") }));
await client.SetObjectTagsAsync(bucket, key, firstVersionId, tags1);

// Upload second version
await client.PutObjectAsync(bucket, key, "second version");
var versions2 = await client.ListObjectVersionsAsync(bucket, prefix: key);
string secondVersionId = versions2.Versions[0].VersionId;

// Set different tags on second version
var tags2 = new Tagging(new TagSet(new List<Tag> { new Tag("version", "v2") }));
await client.SetObjectTagsAsync(bucket, key, secondVersionId, tags2);

// Delete tags for the first version only
await client.DeleteObjectTagsAsync(bucket, key, firstVersionId);

// First version tags are gone
var v1Tags = await client.GetObjectTagsAsync(bucket, key, firstVersionId);
Console.WriteLine($"First version tags after delete: {(v1Tags.TagSet == null ? "none" : v1Tags.TagSet.Tags.Count)}"); // none

// Second version tags are unaffected
var v2Tags = await client.GetObjectTagsAsync(bucket, key, secondVersionId);
Console.WriteLine($"Second version tags: {v2Tags.TagSet.Tags[0].Value}"); // v2
```
