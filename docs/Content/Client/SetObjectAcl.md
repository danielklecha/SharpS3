# Set-Object-Acl Example

Demonstrates how to replace the access control policy of an S3 object using `ISharpS3Client.SetObjectAclAsync`.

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

var acl = new AccessControlPolicy
{
    Owner = new Owner("owner-id", "Owner Name"),
    Acl = new AccessControlList
    {
        Grants = new List<Grant>
        {
            new Grant
            {
                Grantee = new Grantee { ID = "owner-id", GranteeType = "CanonicalUser" },
                Permission = PermissionEnum.FullControl
            },
            new Grant
            {
                Grantee = new Grantee { URI = "http://acs.amazonaws.com/groups/global/AllUsers", GranteeType = "Group" },
                Permission = PermissionEnum.Read
            }
        }
    }
};

await client.SetObjectAclAsync("my-bucket", "documents/report.pdf", acl);
Console.WriteLine("Object ACL set successfully.");
```

## Set ACL for a Specific Object Version

When bucket versioning is enabled, you can set the ACL for a specific version of an object by providing the `versionId` parameter:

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

// Set ACL for the specific version
var acl = new AccessControlPolicy
{
    Owner = new Owner("owner-id", "Owner Name"),
    Acl = new AccessControlList
    {
        Grants = new List<Grant>
        {
            new Grant
            {
                Grantee = new Grantee { ID = "owner-id", GranteeType = "CanonicalUser" },
                Permission = PermissionEnum.FullControl
            }
        }
    }
};

await client.SetObjectAclAsync(bucket, key, versionId, acl);
Console.WriteLine("Object version ACL set successfully.");
```