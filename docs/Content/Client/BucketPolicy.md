# Bucket Policy Operations

`ISharpS3Client` can store, retrieve, and delete a bucket policy document:

```csharp
string policy = "{ \"Version\": \"2012-10-17\", \"Statement\": [] }";

await client.PutBucketPolicyAsync("my-bucket", policy);
string storedPolicy = await client.GetBucketPolicyAsync("my-bucket");
await client.DeleteBucketPolicyAsync("my-bucket");
```

The in-memory and filesystem backends persist the supplied policy text. They do not validate or evaluate policy
statements for authorization. SharpS3's built-in ACL authorizer uses bucket and object ACLs to determine access;
storing a policy document does not grant or deny access. Under the built-in authorizer, reading a policy requires
full control of the bucket; writing or deleting one requires bucket ownership.
