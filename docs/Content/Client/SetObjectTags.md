# Set-Object-Tags Example

Demonstrates how to assign key-value tags to an existing object using `ISharpS3Client.SetObjectTagsAsync`.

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

var tagging = new Tagging();
tagging.TagSet.Tags.Add(new Tag("Status", "Approved"));
tagging.TagSet.Tags.Add(new Tag("RetentionPolicy", "3-Years"));

await client.SetObjectTagsAsync("my-bucket", "documents/report.pdf", tagging);
Console.WriteLine("Object tags set successfully.");
```

## Set Tags for a Specific Object Version

When bucket versioning is enabled, you can set tags for a specific version of an object by providing the `versionId` parameter:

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

// Verify tags are version-specific
var v1Tags = await client.GetObjectTagsAsync(bucket, key, firstVersionId);
var v2Tags = await client.GetObjectTagsAsync(bucket, key, secondVersionId);

Console.WriteLine($"First version tag: {v1Tags.TagSet.Tags[0].Value}"); // v1
Console.WriteLine($"Second version tag: {v2Tags.TagSet.Tags[0].Value}"); // v2
```
