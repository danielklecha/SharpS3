# InMemory Storage Backend

`InMemoryStorageBackend` is a fast, thread-safe, in-memory implementation of `IS3StorageBackend`. It is designed specifically for automated testing, integration tests, mock services, and ephemeral caching where persistence to physical disk is not required.

---

## 1. Key Benefits

* **Zero Disk I/O:** Operates entirely within memory, ensuring rapid test execution.
* **Thread-Safe:** Uses thread-safe collections (`ConcurrentDictionary`) to support concurrent client requests and parallel test runners.
* **Full `IS3StorageBackend` Contract:** Implements the contract's supported operations, including:
  * Bucket creation, deletion, existence checks, tagging, versioning, website, and ACLs.
  * Object reading, streaming, writing, byte ranges, copying, and batch deletions.
  * Full multipart upload workflow (initiation, part uploading, completion, and abort).
  * Object tagging and version-specific legal holds and fixed retention.
* **No Cleanup Required:** When the test process ends or the backend is disposed, all allocated data is instantly garbage-collected with no leftover temporary files on disk.
* **Bounded Memory:** `MaxObjectSize` caps a single object or part and `MaxTotalBytes` caps all stored versions and
  pending parts; writes beyond the cap fail with `ServiceUnavailable`. Completing a multipart upload briefly holds both
  the parts and the assembled object. Stored ACLs and tags are copied on read and write, so callers cannot change
  stored state through shared instances.

The in-memory backend supports bucket versioning and Object Lock. Server-side encryption, object restore, and `SelectObjectContent`
are not implemented; requests that require unsupported encryption or restore behavior fail rather than reporting
success. Listing versions, multipart uploads, and upload parts supports S3 markers and page-size limits.
Deleting a versioned object makes its delete marker current; suspending versioning preserves existing versioned
history while subsequent writes and deletes replace the null version.

### Object Lock

Enable Object Lock when creating a bucket with `x-amz-bucket-object-lock-enabled: true`, or set its
`?object-lock` configuration. This enables versioning, which cannot subsequently be suspended. Bucket defaults
and explicit legal-hold and fixed-retention headers apply to new PUT, copy, and multipart versions. Legal holds
and unexpired governance or compliance retention prevent deletion of the protected version; a delete without a
version ID can still create a delete marker. Retention can be extended but active retention cannot be shortened,
and active compliance retention cannot be changed to governance. Governance bypass and event holds are rejected.

This backend is ephemeral: process exit loses both data and lock state. It is not a compliance-grade WORM store.
SharpS3 uses its existing ACL authorization rather than AWS's separate Object Lock IAM permissions; a principal
with object write access can change legal holds. Protect these operations with application-level authorization.
The server does not enforce S3's Object Lock upload-checksum requirement. Supplied `Content-MD5` and supported
SDK checksums on PUT and upload-part requests are verified before the backend write. See
[Authentication](../Server/Authentication.md) for supported algorithms and multipart limitations.
Verified PUT checksums are stored per version, preserved on copy, and returned on GET/HEAD when checksum mode is
enabled. Multipart uploads initiated with a checksum algorithm retain part checksums and validate supplied
part and completion checksums. CRC32 and CRC32C support full-object and composite checksums, CRC64NVME
supports full-object, and SHA1 and SHA256 support composite checksums. Composite part numbers must start at 1
and be consecutive. Part-copy and list-parts return part checksums; copying a completed composite object
recalculates a full-object checksum. Uploads initiated without an algorithm do not retain part checksums
and reject completion checksum fields.

---

## 2. Using the Backend

Initialize the backend, create a bucket, and store or retrieve objects directly:

```csharp
using System.Text;
using SharpS3.Storage;
using SharpS3.Storage.MemoryStorage;

IS3StorageBackend backend = new InMemoryStorageBackend();

await backend.CreateBucketService!.CreateBucketAsync("test-bucket", null);

byte[] payload = Encoding.UTF8.GetBytes("Hello In-Memory S3!");
using var uploadStream = new MemoryStream(payload);

await backend.PutObjectService!.PutObjectAsync(
    "test-bucket",
    "notes/sample.txt",
    uploadStream,
    payload.Length,
    "text/plain");

using S3ObjectPayload result =
    await backend.GetObjectService!.GetObjectAsync("test-bucket", "notes/sample.txt");

using var reader = new StreamReader(result.Stream);
string content = await reader.ReadToEndAsync();
```

---

## 3. Dependency Injection Setup

To use `InMemoryStorageBackend` in ASP.NET Core for local development or mock environments:

```csharp
builder.Services.AddSingleton<IS3StorageBackend, InMemoryStorageBackend>();
```
