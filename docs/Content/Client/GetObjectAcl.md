# Get-Object-Acl Example

Demonstrates how to retrieve the access control policy of an S3 object using `ISharpS3Client.GetObjectAclAsync`.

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

AccessControlPolicy acl = await client.GetObjectAclAsync("my-bucket", "documents/report.pdf");

Console.WriteLine($"Owner: {acl.Owner.DisplayName} ({acl.Owner.ID})");
foreach (var grant in acl.Acl.Grants)
{
    Console.WriteLine($"  Grantee: {grant.Grantee.ID}, Permission: {grant.Permission}");
}
```

## Get ACL for a Specific Object Version

When bucket versioning is enabled, you can retrieve the ACL for a specific version of an object by providing the `versionId` parameter:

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

// List versions to find the version ID
var versions = await client.ListObjectVersionsAsync(bucket, prefix: key);
string versionId = versions.Versions[1].VersionId; // Second version

// Get ACL for the specific version
AccessControlPolicy acl = await client.GetObjectAclAsync(bucket, key, versionId);

Console.WriteLine($"Owner: {acl.Owner.DisplayName} ({acl.Owner.ID})");
foreach (var grant in acl.Acl.Grants)
{
    Console.WriteLine($"  Grantee: {grant.Grantee.ID}, Permission: {grant.Permission}");
}
```