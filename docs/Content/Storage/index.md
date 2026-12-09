# SharpS3 Storage Backends

SharpS3 separates the Amazon S3 wire protocol engine (`ISharpS3Server` and `S3RequestDispatcher`) from actual physical data storage through the `IS3StorageBackend` interface.

This architectural decoupling provides total flexibility: you can run the exact same S3 REST API in front of local disk directories, an in-memory test store, relational/NoSQL databases, or hybrid cloud object stores.

---

## 1. Storage Architecture

When a request arrives, `SharpS3Server` decodes the HTTP verb, headers, query string, and payload into a strongly-typed `S3Request`. The `S3RequestDispatcher` validates authentication and route constraints, and then invokes the corresponding service exposed by `IS3StorageBackend`.

```
                    ┌───────────────────────────────────────────┐
                    │            HTTP Client / AWS SDK          │
                    └─────────────────────┬─────────────────────┘
                                          │ HTTP REST Request
                                          ▼
                    ┌───────────────────────────────────────────┐
                    │               SharpS3Server               │
                    │  (SigV4 / Headers / Query / Stream Parse) │
                    └─────────────────────┬─────────────────────┘
                                          │ S3Request
                                          ▼
                    ┌───────────────────────────────────────────┐
                    │            S3RequestDispatcher            │
                    │      (Auth, Hooks, Routing Engine)        │
                    └─────────────────────┬─────────────────────┘
                                          │ Operation Dispatch
                                          ▼
                    ┌───────────────────────────────────────────┐
                    │             IS3StorageBackend             │
                    └──────┬──────────────┬──────────────┬──────┘
                           │              │              │
                           ▼              ▼              ▼
                 ┌──────────────────┐ ┌─────────┐ ┌───────────────┐
                 │FileSystemBackend │ │InMemory │ │ Custom Backend│
                 │ (Disk / Sidecars)│ │ (Tests) │ │ (Azure / DB)  │
                 └──────────────────┘ └─────────┘ └───────────────┘
```

---

## 2. The `IS3StorageBackend` Interface

`IS3StorageBackend` exposes a nullable service for each operation. Each service defines the corresponding
method below; null means that operation is unavailable. Use `S3StorageBackendBase` to leave unsupported
services null without implementing every property. Some advanced services can also implement an operation
as part of a larger contract, such as bounded listing or checksummed multipart uploads.
`CopyObjectService` supports ordinary copies; `CopyObjectWithMetadataService` supports metadata replacement
and can also handle ordinary copies. A provider can expose either independently.
The built-in backends group related operations into stable service instances. Their services share provider
state; filesystem and in-memory services also share coordination locks. Settings such as the default owner
and part ETag validation remain configurable on the backend. Access operations through the corresponding
service properties.

### Service Operations
* `ListBucketsAsync`: Lists all buckets owned by the caller.

### Bucket Operations
* `BucketExistsAsync`: Checks whether a bucket exists.
* `CreateBucketAsync`: Creates a new bucket with optional location constraint.
* `DeleteBucketAsync`: Deletes an empty bucket.
* `GetBucketLocationAsync`: Returns the region where the bucket resides.
* `ListObjectsAsync`: Lists objects in a bucket (supporting ListObjects v1 and v2 pagination, prefix, delimiter, and continuation tokens).
* `ListObjectVersionsAsync`: Lists versioned objects and delete markers.
* `ListMultipartUploadsAsync`: Lists in-progress multipart upload sessions.
* `GetBucketAclAsync`, `SetBucketAclAsync`, `DeleteBucketAclAsync`: Manages bucket access control policies.
* `GetBucketTagsAsync`, `SetBucketTagsAsync`, `DeleteBucketTagsAsync`: Manages bucket key-value tags.
* `GetBucketVersioningAsync`, `SetBucketVersioningAsync`: Configures bucket versioning status.
* `GetBucketPolicyAsync`, `PutBucketPolicyAsync`, `DeleteBucketPolicyAsync`: Stores and retrieves bucket policy text. The built-in backends do not evaluate policy documents for authorization.
* `GetBucketWebsiteAsync`, `SetBucketWebsiteAsync`, `DeleteBucketWebsiteAsync`: Manages static website hosting configuration.
* `GetBucketLoggingAsync`, `SetBucketLoggingAsync`: Manages server access logging status.

### Object Operations
* `GetObjectMetadataAsync`: Retrieves metadata without body content (`HEAD` request).
* `GetObjectAsync`: Downloads object content with optional byte-range streaming (`GET` request).
* `PutObjectAsync`: Stores an object stream along with metadata, returning the calculated ETag (`PUT` request).
* `DeleteObjectAsync`: Removes an object from storage.
* `DeleteMultipleObjectsAsync`: Deletes multiple objects in a single batch request.
* `CopyObjectAsync`: Performs a server-side copy between keys and buckets.

### Multipart Upload Operations
* `CreateMultipartUploadAsync`: Initiates a new multipart session and returns an `UploadId`.
* `UploadPartAsync`: Stores an individual numbered chunk for a multipart session.
* `UploadPartCopyAsync`: Stores a part by copying byte ranges from an existing object.
* `ListPartsAsync`: Lists parts successfully uploaded for an active session.
* `CompleteMultipartUploadAsync`: Assembles all parts in sequential order into the final object.
* `AbortMultipartUploadAsync`: Cancels the upload session and cleans up all temporary part files.

### Metadata, Locking & ACL Operations
* `GetObjectTagsAsync`, `SetObjectTagsAsync`, `DeleteObjectTagsAsync`: Object tagging.
* `GetLegalHoldAsync`, `SetLegalHoldAsync`: Legal hold operations.
* `GetRetentionAsync`, `SetRetentionAsync`: Fixed retention operations.
* `GetObjectAclAsync`, `SetObjectAclAsync`, `DeleteObjectAclAsync`: Object access control policies.

The in-memory backend supports version-specific legal hold and fixed retention with bucket defaults; it is
ephemeral and does not provide AWS IAM Object Lock permissions. Governance bypass and event holds are rejected.
The filesystem backend rejects Object Lock operations; legacy filesystem values were never enforced. Custom
backends must enforce Object Lock protections themselves.

---

## 3. Built-In Implementations

| Backend | Class | Recommended Use Case |
|---|---|---|
| **File System** | `FileSystemStorageBackend` | Production standalone servers, edge appliances, NAS/SAN storage, on-prem S3 storage. |
| **In-Memory** | `InMemoryStorageBackend` | Unit tests, integration tests, CI pipelines, local development, ephemeral mock servers. |
| **Callback** | `CallbackStorageBackend` | Callback-based integrations, migration adapters, testing and mocking. |
| **Custom** | Custom implementation | Azure Blob Storage, Google Cloud Storage, PostgreSQL/SQLite large object stores. |

### Capabilities and callback defaults

Optional backend services are exposed through `ObjectLock`, `ObjectRestore`, `ChecksumPut`, `MultipartChecksums`, and
`ListingLimits`; a null service means that service is unavailable. `StorageCapabilities` describes
cross-cutting guarantees such as versioning. The in-memory backend provides versioning, Object Lock,
and verified PUT and multipart checksum storage. The filesystem backend provides PUT and multipart
checksum storage. Server-side encryption is unsupported. Object restore is unavailable in the in-memory and filesystem backends, but custom and callback backends can expose `ObjectRestore`.
Upload verification in the dispatcher is separate from durable checksum storage.

`CallbackStorageBackend` exposes each operation only when its callback is configured and rejects missing
callbacks with `NotImplemented`. Configure callbacks before using the backend; callback implementations are
responsible for declaring only capabilities they actually enforce. Providers must keep service availability
and capability guarantees stable while the backend is in use, including across multipart upload requests.

`ObjectLockPolicy` provides reusable validation rules, not storage protection by itself. A lock-capable backend
must enforce the rules atomically with version mutations and persist lock state durably where required.

For detailed implementation guides, see:
* [FileSystem Backend](FileSystemBackend.md)
* [InMemory Backend](InMemoryBackend.md)
* [Custom Storage Backend](CustomBackend.md)
