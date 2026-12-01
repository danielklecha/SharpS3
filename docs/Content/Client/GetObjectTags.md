# Get-Object-Tags Example

Demonstrates how to retrieve key-value tags associated with an S3 object using `ISharpS3Client.GetObjectTagsAsync`.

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

Tagging tagging = await client.GetObjectTagsAsync("my-bucket", "documents/report.pdf");

foreach (var tag in tagging.TagSet.Tags)
{
    Console.WriteLine($"Tag: {tag.Key} = {tag.Value}");
}
```

## Get Tags for a Specific Object Version

When bucket versioning is enabled, you can retrieve tags for a specific version of an object by providing the `versionId` parameter:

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

// Get tags for the first version
var retrievedTags = await client.GetObjectTagsAsync(bucket, key, firstVersionId);
foreach (var tag in retrievedTags.TagSet.Tags)
{
    Console.WriteLine($"Tag (v1): {tag.Key} = {tag.Value}");
}
// Output: Tag (v1): version = v1

// Get tags for the latest version (no versionId)
var latestTags = await client.GetObjectTagsAsync(bucket, key);
foreach (var tag in latestTags.TagSet.Tags)
{
    Console.WriteLine($"Tag (latest): {tag.Key} = {tag.Value}");
}
// Output: Tag (latest): version = v2
```
