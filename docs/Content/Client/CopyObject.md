# Copy-Object Example

Demonstrates how to copy an object from a source bucket and key to a destination bucket and key without downloading the payload locally using `ISharpS3Client.CopyObjectAsync`.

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

CopyObjectResult result = await client.CopyObjectAsync(
    sourceBucket: "source-bucket",
    sourceKey: "templates/contract.pdf",
    destinationBucket: "client-bucket",
    destinationKey: "contracts/2026/signed-contract.pdf");

Console.WriteLine($"Object copied successfully!");
Console.WriteLine($"Destination ETag: {result.ETag}");
Console.WriteLine($"Last Modified: {result.LastModified}");
```

## Copy a Specific Object Version

When bucket versioning is enabled, you can copy a specific version of the source object by providing the `sourceVersionId` parameter:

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
await client.PutObjectAsync(bucket, key, "second version");
await client.PutObjectAsync(bucket, key, "third version");

// List versions to find the version ID you want to copy
var versions = await client.ListObjectVersionsAsync(bucket, prefix: key);
string versionToCopy = versions.Versions[1].VersionId; // Copy the second version

// Copy the specific version
CopyObjectResult result = await client.CopyObjectAsync(
    sourceBucket: bucket,
    sourceKey: key,
    destinationBucket: bucket,
    destinationKey: "document-copy.txt",
    sourceVersionId: versionToCopy);

Console.WriteLine($"Object version copied successfully!");
Console.WriteLine($"Destination ETag: {result.ETag}");
```
