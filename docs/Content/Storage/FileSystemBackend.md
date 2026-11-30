# FileSystem Storage Backend

`FileSystemStorageBackend` is the production-grade disk storage engine included with SharpS3. It maps Amazon S3 buckets and object keys directly to directories and files on local or networked filesystems.

---

## 1. Directory Structure

Given separate storage and staging directories (e.g. `C:\Data\S3Storage` and `C:\Data\S3Staging`):

```
C:\Data\S3Storage\
├── bucket-alpha\
│   ├── documents\
│   │   ├── report.pdf
│   │   ├── report.pdf.s3meta.xml
│   │   └── invoice.xml
│   │   └── invoice.xml.s3meta.xml
│   └── .s3bucket.xml
└── bucket-beta\
    └── images\
        ├── photo.jpg
        └── photo.jpg.s3meta.xml

C:\Data\S3Staging\
├── <guid>.object.tmp
└── <upload-id>\
    ├── .uploadinfo
    ├── 1.part
    └── 2.part
```

* **Buckets**: Each bucket corresponds to a top-level directory under the storage root.
* **Objects**: Keys with forward slashes (e.g. `documents/2026/report.pdf`) map to native subdirectories on disk.
  Characters/segments that are unsafe on a target filesystem are reversibly percent-encoded, so keys such as
  `con`, `folder\\name`, `file:stream`, `.s3bucket.xml`, and literal `..` do not alias OS devices or internal files.
* **Sidecar Metadata (`.s3meta.xml`)**: Object and bucket metadata (Content-Type, ETag, user-defined `x-amz-meta-*` tags, and ACLs) are stored alongside object files in compact XML sidecars.
* **Multipart and Object Staging**: Temporary uploads and backups live in the configured staging directory,
  outside the storage root, and are not bucket objects.

Both paths are required. Neither directory may contain the other, and existing symbolic links or reparse points
in either path are rejected. The directories must support atomic file replacement on the same filesystem; the
backend checks this during construction. Bucket directories must also remain on that filesystem. Both directories
need read and write access. Use a staging directory dedicated to the storage root and protect it from untrusted
modification.

---

## 2. Key Features & Guarantees

### Atomic Streaming Writes
When writing an object via `PutObjectAsync`, data is first written to the staging directory. Declared body lengths are
verified, then the file is atomically moved to its permanent path. PUT, copy and multipart completion restore the
previous object if the sidecar commit fails; a failed multipart completion can be retried. Data and metadata are
separate files, so they are not a crash-atomic transaction and concurrent readers can observe an intermediate state.
If rollback also fails, the error identifies the remaining data backup in the staging directory for recovery.
Bucket creation/deletion, object writes and copies, and multipart completion are coordinated across backend
instances in the same process. This coordination does not extend to other processes or machines; do not share
the storage and staging directories between independently running SharpS3 servers. Object payloads are streamed to
staging before any lock is taken; the bucket lock is held only to create directories and atomically commit, so a
slow upload does not block other writers. Reads open the data file and read its sidecar under a per-object lock,
so a reader never pairs data from one write with metadata from another.

### Key layout limitations
Object keys map to directories and files, so a few key combinations cannot coexist. They are rejected with
`InvalidRequest` instead of failing with an I/O error:

* a key below an existing object (`a/b` when `a` exists) or an object over an existing prefix (`a` when `a/...` exists);
* on case-insensitive filesystems (Windows, default macOS), keys that differ only by letter case. Reads with the
  wrong case return `NoSuchKey` rather than another key's data.

Very long keys can exceed the platform path limit (enable long paths on Windows). Use a custom backend with an
index-based layout if your workload needs these combinations.

### Path Traversal Protection
All bucket names and resolved paths are contained under the configured root. Dot segments are encoded as literal
S3 key segments rather than normalized by the filesystem, and existing symlink/reparse-point components are
rejected. Invalid bucket names are rejected with `InvalidBucketName`.

### Automatic Directory Pruning
When an object is deleted via `DeleteObjectAsync` or `DeleteMultipleObjectsAsync`, empty parent directories are automatically removed recursively up to the bucket root. This prevents empty orphaned directory trees from cluttering the filesystem.

### Multipart Lifecycle
* Parts are uploaded to `<staging-directory>/<upload-id>/`.
* Content type, user metadata, standard headers (`Cache-Control`, `Content-Disposition`, ...), tags and the ACL
  supplied when the upload is created are persisted in the staging directory and applied on completion.
* Upon `CompleteMultipartUploadAsync`, the engine concatenates parts sequentially into the destination object file, writes the sidecar, and deletes the temporary upload directory. Part sizes are recorded so `GET`/`HEAD ?partNumber=N` can address individual parts.
* Calling `AbortMultipartUploadAsync` instantly purges all staging files for that upload session.
* Staging state must have a valid `.uploadinfo` binding; malformed or missing state is treated as `NoSuchUpload`.
  Bucket deletion and upload listings fail if recovered upload metadata is missing, malformed, or unreadable,
  rather than silently ignoring a potentially active upload.
* Completion validates part ETags and the 5 MiB minimum for every non-final part.
* Checksummed parts use immutable staging files and atomically replaced part manifests, so replacement
  and completion in the same process see a consistent part and checksum. Orphaned staging files can remain
  after a crash until the upload is completed or aborted.
* If staging cleanup fails after completion, the operation reports an error even though the object may already
  have been committed. Inspect the object and upload before retrying. Abort also reports cleanup failures.

### Checksums

The dispatcher verifies supported checksums supplied on PUT and UploadPart. For PUT, the verified checksum is
stored in the object sidecar and returned on GET/HEAD when `x-amz-checksum-mode: ENABLED` is requested; it
survives a restart and is preserved by copy. An ETag is not a substitute for this checksum.
When a multipart upload specifies a checksum algorithm, its part checksums and configuration survive restart.
Part upload, copy, and listing return the calculated checksums; completion validates supplied part and object
checksums and stores the result in the object sidecar. CRC32 and CRC32C support full-object and composite
checksums, CRC64NVME supports full-object, and SHA1 and SHA256 support composite checksums. Composite parts
must be consecutively numbered from 1. Copying a composite object recalculates a full-object checksum.
Uploads initiated without a checksum algorithm do not persist part checksums and reject completion checksum
fields. `Content-MD5` is verified but is not persisted as an object checksum.

When upgrading from the previous single-argument constructor, finish or abort in-progress multipart uploads before
switching paths, or move the existing `.uploads` contents to the new staging directory while the server is stopped.

### Explicitly Unsupported Features

Bucket versioning, Object Lock, legal holds, retention, restore, server-side encryption, and SelectObjectContent
are not implemented by the filesystem backend. Legal-hold and retention requests return `NotImplemented`.
Values stored in sidecars by older releases were never enforced and do not protect objects from overwrite or deletion.
Enable-versioning and SSE operations return `NotImplemented`; callers should not infer successful
versioning or encryption from a persisted configuration value. Version listings represent unversioned objects
with the `null` version ID; they are not historical versions. Reads, deletes and copies reject version IDs other
than `null`.

---

## 3. Usage Example

Register `FileSystemStorageBackend` in your ASP.NET Core `Program.cs`:

```csharp
using SharpS3;
using SharpS3.Dispatch;
using SharpS3.Storage;
using SharpS3.Storage.FileStorage;

var builder = WebApplication.CreateBuilder(args);

// Register FileSystemStorageBackend pointing to a storage path
string storageRoot = builder.Configuration["SharpS3:StoragePath"] ?? @"C:\Data\S3Storage";
string uploadsRoot = builder.Configuration["SharpS3:UploadsPath"] ?? @"C:\Data\S3Staging";
builder.Services.AddSingleton<IS3StorageBackend>(_ => new FileSystemStorageBackend(storageRoot, uploadsRoot));

var settings = new SharpS3Settings { EnableSignatures = true };
settings.Credentials["test-access-key"] = "test-secret-key";
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton<ISharpS3Server>(sp => new SharpS3Server(sp.GetRequiredService<SharpS3Settings>()));
builder.Services.AddSingleton(sp => new S3RequestDispatcher(
    sp.GetRequiredService<IS3StorageBackend>(),
    sp.GetRequiredService<SharpS3Settings>()));

var app = builder.Build();

// Map S3 endpoint (see ASP.NET Core Integration guide for MapSharpS3 extension)
app.MapSharpS3("{**path}");

app.Run();
```
