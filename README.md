# SharpS3

[![NuGet](https://img.shields.io/nuget/v/SharpS3.svg)](https://www.nuget.org/packages/SharpS3)
[![NuGet downloads](https://img.shields.io/nuget/dt/SharpS3.svg)](https://www.nuget.org/packages/SharpS3)
[![Docs](https://img.shields.io/badge/project-docs-blue)](https://danielklecha.github.io/SharpS3/)
[![License](https://img.shields.io/badge/license-MIT-green.svg)](https://github.com/danielklecha/SharpS3/blob/master/LICENSE)
[![Coverage Status](https://coveralls.io/repos/github/danielklecha/SharpS3/badge.svg?branch=main)](https://coveralls.io/github/danielklecha/SharpS3?branch=main)

A transport-agnostic .NET library for building Amazon S3 compatible clients, servers, and storage backends.

## Features

- **Single-Port In-Process Server**: Zero subprocesses or separate server ports. Mounts directly into any web framework pipeline or custom endpoints on the same port as your application.
- **Transport-Agnostic Protocol Engine**: Operates entirely on raw HTTP metadata (`method`, `path`, `headers`, `query`) and standard `System.IO.Stream`, with zero coupling to any web server or socket layer.
- **Client & Server SDK**: Strongly-typed interfaces to build S3 client applications (`ISharpS3Client`) and S3-compatible service hosts (`ISharpS3Server`).
- **Common S3 API Operations**:
  - Service operations (`ListBuckets`)
  - Bucket operations (`CreateBucket`, `DeleteBucket`, `BucketExists`, `GetBucketLocation`, `Get/PutBucketAcl`, `Get/PutBucketTagging`)
  - Object operations (`GetObject`, `GetObjectVersion`, `PutObject`, `DeleteObject`, `DeleteObjectVersion`, `DeleteObjects`, `HeadObject`, `HeadObjectVersion`, `CopyObject`, `ListObjectVersions`, `Get/PutObjectAcl`, `Get/PutObjectTagging`, `Get/PutObjectLegalHold`, `Get/PutObjectRetention`).
  - Multipart upload workflow (`CreateMultipartUpload`, `UploadPart`, `UploadPartCopy`, `CompleteMultipartUpload`, `AbortMultipartUpload`, `ListParts`, `ListMultipartUploads`), preserving content type, metadata, standard headers, tags and ACL from creation
  - Byte-range streaming (`Range: bytes=start-end` and suffix ranges) and `GET`/`HEAD ?partNumber=N`
  - Standard object headers (`Cache-Control`, `Content-Disposition`, `Content-Encoding`, `Content-Language`, `Expires`, `x-amz-website-redirect-location`, `x-amz-storage-class`), `x-amz-tagging`, and `response-*` overrides
- **S3 ACL Authorization**: Owner-based access control with canned ACLs (`x-amz-acl`) and grant headers (`x-amz-grant-*`), pluggable through `IS3Authorizer`.
- **AOT & Trimming**: Full support for Native AOT compilation and assembly trimming.
- **No Reflection**: Uses compile-time Roslyn source generators (`SharpS3.Generators`) for XML serialization and deserialization with zero runtime reflection for optimal performance and trim safety.
- **AWS SDK Interoperability Smoke Tests**: Selected core operations are exercised through the official Amazon AWS SDK for .NET (`AWSSDK.S3`); this is not full S3 conformance coverage.
- **Streaming AWS-Chunked Decoding & SigV4 Verification**: Native streaming decode for `STREAMING-AWS4-HMAC-SHA256-PAYLOAD` payloads with on-the-fly chunk and trailer HMAC verification via `AwsChunkedDecodingStream`.
- **Presigned URLs**: Built-in support for generating and validating SigV4 presigned URLs with custom expirations.
- **Pluggable Storage Backends (`IS3StorageBackend`)**:
  - `InMemoryStorageBackend`: Fast, thread-safe in-memory backend for unit tests and local development.
  - `FileSystemStorageBackend`: Production-grade disk storage with directory-based buckets, file-based objects, atomic streaming writes, XML sidecar metadata (`.s3meta.xml`), path-traversal protection, and directory pruning.
  - `CallbackStorageBackend`: Delegate-driven backend for callback-based integrations, migration adapters, and test/mocking scenarios.
- **Verb-Specific & Catch-All Routing**: Clean `ReceiveGetRequestAsync`, `ReceiveHeadRequestAsync`, `ReceivePutRequestAsync`, `ReceivePostRequestAsync`, and `ReceiveDeleteRequestAsync` methods alongside catch-all `ReceiveRequestAsync`.
- **Built-in Observability & OpenTelemetry**: Instruments metric counters, histograms, and distributed tracing spans via `System.Diagnostics.Metrics` and `System.Diagnostics.ActivitySource`.
- **Target Frameworks**: Targets **`.NET Standard 2.0`** and **`.NET 10.0`** for broad cross-platform and runtime support.

### Compatibility and backend limits

SharpS3 implements a documented S3 subset; it is not a complete replacement for every Amazon S3 feature. This
matrix describes built-in backend support:

| Operation / feature | In-memory | Filesystem | Notes |
| --- | --- | --- | --- |
| Core bucket/object operations, ranges, multipart uploads | Supported | Supported | See the operation list above for the implemented subset. The filesystem backend cannot store a key below an existing object (`a/b` with `a`) or keys differing only by case on case-insensitive filesystems; such writes are rejected. |
| ACLs, tags, website/logging | Supported | Supported | New buckets and objects are private to their creator. |
| Object Lock, legal hold and fixed retention | Supported with limitations | Not implemented | The in-memory backend protects versions and supports bucket defaults. Governance bypass and event holds are rejected. The filesystem backend rejects Object Lock; legacy sidecar values were never enforced. |
| Bucket/object versioning and version listing | Supported | Not implemented | The filesystem backend rejects enabling versioning and using non-null version IDs; version listings contain only unversioned objects with the `null` version ID. |
| SSE-S3, SSE-KMS and SSE-C | Not implemented | Not implemented | SSE headers return `NotImplemented`; non-default `SharpS3Settings.Sse` options fail fast. |
| Object restore and `SelectObjectContent` | Not implemented | Not implemented | |
| Bucket policy document operations (get, put, delete) | Supported | Supported | Policy text is stored and returned, but is not evaluated for authorization; ACLs govern access. |
| Bucket policy evaluation, lifecycle, bucket-level CORS configuration, replication and event notifications | Not implemented | Not implemented | Unsupported sub-resources return `NotImplemented` (or reach `DefaultRequestHandler`). Global CORS response headers are available, but are not bucket CORS configuration. |

Object Lock in the in-memory backend is **not durable or a compliance-grade WORM store**: all objects and protections
are lost when the process exits. SharpS3 uses its existing ACL permissions, not separate AWS IAM Object Lock
permissions; a principal with object write access can change legal holds. Restrict access accordingly.
The Object Lock upload-checksum requirement is not enforced; `Content-MD5`, when supplied, is verified.
PUT and upload-part checksum headers and AWS-chunked trailers are verified for CRC32, CRC32C, CRC64NVME, SHA1
and SHA256. Built-in backends persist verified PUT checksums and return them when checksum mode is enabled.
Multipart checksum configuration, part validation and completion checksums are supported with algorithm-specific
full-object and composite rules; unsupported algorithms and configurations are rejected.

List versions, multipart uploads, and upload parts honor their S3 markers and page-size parameters.
The AWS SDK compatibility tests include signed and unsigned smoke tests for selected operations; they are not a
full S3 conformance suite.

## Installation

Install the library via NuGet:

```bash
dotnet add package SharpS3
```

## Getting Started

### 1. S3 Client Quick Start

Initialize `SharpS3Client` and perform standard S3 operations:

```csharp
using SharpS3;
using SharpS3.Models;

// 1. Initialize client
var options = new SharpS3ClientOptions
{
    Endpoint = new Uri("http://localhost:8000"),
    AccessKey = "test-access-key",
    SecretKey = "test-secret-key",
    ForcePathStyle = true
};

using ISharpS3Client client = new SharpS3Client(options);

// 2. Create a bucket
await client.CreateBucketAsync("my-bucket");

// 3. Upload an object
await client.PutObjectAsync("my-bucket", "documents/sample.txt", "Hello S3 from SharpS3!");

// 4. Download an object
using var response = await client.GetObjectAsync("my-bucket", "documents/sample.txt");
string content = await response.ReadAsStringAsync();
Console.WriteLine($"Downloaded: {content}");

// 5. Generate a presigned URL (valid for 1 hour)
Uri presignedUrl = client.GeneratePresignedUrl("my-bucket", "documents/sample.txt", HttpMethod.Get, TimeSpan.FromHours(1));
Console.WriteLine($"Presigned URL: {presignedUrl}");
```

### 2. S3 Server & Protocol Engine

SharpS3 is transport-agnostic and decoupled from any web server. Receive and dispatch requests in any framework using `ISharpS3Server` and `S3RequestDispatcher`:

```csharp
using SharpS3;
using SharpS3.Dispatch;
using SharpS3.Storage;
using SharpS3.Storage.MemoryStorage;
using SharpS3.Storage.FileStorage;

// 1. Initialize a server with authentication and a storage backend.
// Parameterless SharpS3Server/S3RequestDispatcher instances fail closed.
var settings = new SharpS3Settings { EnableSignatures = true };
settings.Credentials["test-access-key"] = "test-secret-key";
ISharpS3Server s3Server = new SharpS3Server(settings);
IS3StorageBackend backend = new FileSystemStorageBackend(@"C:\Data\S3Storage", @"C:\Data\S3Staging");
var dispatcher = new S3RequestDispatcher(backend, settings);

// 2. Parse incoming HTTP request metadata and body stream
var s3Request = await s3Server.ReceiveRequestAsync(
    httpMethod: "GET",
    path: "/my-bucket/documents/sample.txt",
    queryParameters: queryDictionary,
    headers: headerDictionary,
    bodyStream: requestStream);

// 3. Dispatch to storage backend and obtain response stream
using var s3Response = await dispatcher.DispatchAsync(s3Request);
Console.WriteLine($"Status: {s3Response.StatusCode}, Content-Type: {s3Response.ContentType}");
```

### 3. Using Official AWS SDK (`AWSSDK.S3`)

Any standard AWS SDK client can connect directly to your SharpS3 server. Configure the same
access key and secret in `SharpS3Settings.Credentials`.

```csharp
using Amazon.S3;
using Amazon.S3.Model;

var s3Config = new AmazonS3Config
{
    ServiceURL = "http://localhost:8000",
    ForcePathStyle = true,
    UseHttp = true
};

using var awsClient = new AmazonS3Client("test-key", "test-secret", s3Config);

// List buckets using AWS SDK
var response = await awsClient.ListBucketsAsync();
foreach (var b in response.Buckets)
{
    Console.WriteLine($"Bucket: {b.BucketName}");
}
```

## Storage Backends

SharpS3 separates the S3 wire protocol from persistence through the `IS3StorageBackend` interface:

| Backend | Implementation | Best Used For |
|---|---|---|
| **In-Memory** | `InMemoryStorageBackend` | Unit testing, integration tests, mock services, ephemeral cache |
| **File System** | `FileSystemStorageBackend` | Local S3 storage, edge appliances, NAS/SAN storage, on-prem S3 |
| **Callback** | `CallbackStorageBackend` | Callback-based integrations, migration adapters, testing and mocking |
| **Custom** | `IS3StorageBackend` | Azure Blob, Google Cloud Storage, SQLite, or database backends |

### Custom Storage Backend Example

Implement the operation services needed by your store. `S3StorageBackendBase` leaves other services unsupported:

```csharp
public class CustomStorageBackend : S3StorageBackendBase, IS3ListBucketsService
{
    private readonly Func<IS3Request, CancellationToken, Task<ListAllMyBucketsResult>> _listBuckets;

    public CustomStorageBackend(Func<IS3Request, CancellationToken, Task<ListAllMyBucketsResult>> listBuckets)
        => _listBuckets = listBuckets ?? throw new ArgumentNullException(nameof(listBuckets));

    public override IS3ListBucketsService? ListBucketsService => this;

    public Task<ListAllMyBucketsResult> ListBucketsAsync(IS3Request request, CancellationToken ct = default)
        => _listBuckets(request, ct);
}
```

## Contributing

Contributions are welcome! Please feel free to submit issues, pull requests, or feature proposals.

## License

`SharpS3` is provided as-is under the [MIT license](LICENSE).
