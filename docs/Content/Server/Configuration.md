# Server Configuration & Settings

`SharpS3Settings` controls protocol features, signature validation, routing rules, request pipeline hooks, operation limits, and telemetry.

---

## 1. Authentication & Signatures

```csharp
var settings = new SharpS3Settings
{
    // Signature verification is enabled by default for parameterless
    // SharpS3Server and S3RequestDispatcher construction.
    // Set false explicitly only for isolated development/test scenarios.
    EnableSignatures = true,

    // Validate request timestamps to prevent replay attacks (default: true)
    ValidateTimestampSkew = true,

    // Maximum allowed clock skew (default: 15 minutes per AWS S3 specification)
    MaxClockSkew = TimeSpan.FromMinutes(15),

    // Header-signed uploads must hash or sign their payload (default: false)
    AllowUnsignedPayloads = false,

    // Presigned PUT/POST URLs never sign the body in Amazon S3, so UNSIGNED-PAYLOAD is accepted for them
    // by default. Set false to require a payload hash on presigned uploads.
    AllowUnsignedPresignedPayloads = true
};
```

Signature validation rules:

- Every `x-amz-*` header on a signed or presigned request must be listed in `SignedHeaders`; unsigned
  `x-amz-*` headers are rejected with `AccessDenied` so they cannot be injected into presigned URLs.
- Unknown access keys are rejected with `InvalidAccessKeyId`.
- Presigned requests are validated against `X-Amz-Date` from the query string, never a transport `Date` header.
- Identity claims on unsigned requests (for example `X-Amz-Credential` without a signature) are discarded.
  Requests allowed by `IsAnonymousRequestAllowedAsync` are always processed as the anonymous principal.

### Static Credentials vs. Dynamic Secret Key Retrieval

You can populate known credentials statically via the `Credentials` dictionary or retrieve them dynamically (e.g. from a database or secret vault) using `GetSecretKeyAsync`:

```csharp
// Static dictionary: AccessKey -> SecretKey
settings.Credentials["AKIAIOSFODNN7EXAMPLE"] = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";

// Dynamic lookup callback
settings.GetSecretKeyAsync = async (string accessKey) =>
{
    return await mySecretStore.FindSecretAsync(accessKey);
};

// Anonymous requests policy
settings.IsAnonymousRequestAllowedAsync = async (IS3Request req) =>
{
    // Allow unauthenticated GET requests to public assets
    return req.Method == "GET" && req.Key?.StartsWith("public/") == true;
};
```

Anonymous requests must still be permitted by the resource ACL (for example a `public-read` object); allowing
anonymous requests does not bypass authorization.

### Authorization and ownership

When signatures are enabled, every request is authorized by an `IS3Authorizer` after authentication. The default
`S3AclAuthorizer` follows Amazon S3 ACL semantics, using the access key as the canonical user ID:

- The principal that creates a bucket or writes an object becomes its owner. New resources are private unless
  `x-amz-acl` (canned ACL) or `x-amz-grant-*` headers are supplied.
- Object creation, overwrite, deletion and multipart operations require bucket `WRITE`; object reads require
  object `READ`. The bucket owner has implicit full control of the objects in its bucket.
- Reading a missing object without bucket `READ` returns `AccessDenied` instead of revealing its absence.
- Bucket deletion and bucket configuration writes are restricted to the bucket owner.
- `ListBuckets` returns only the buckets owned by the caller.
- An ACL upload cannot change the owner, and an ACL `PUT` must carry either a body or ACL headers.
- Resources without a stored ACL (for example objects created directly through the backend API) are private to the
  backend's `DefaultOwner`.
- Version-specific reads and metadata operations authorize against the requested version. Supported canned ACLs are
  `private`, `public-read`, `public-read-write`, `authenticated-read`, `bucket-owner-read`, and
  `bucket-owner-full-control`; `aws-exec-read`, `log-delivery-write`, and LogDelivery grants are rejected explicitly.

Supply a custom authorizer to integrate another policy model:

```csharp
var dispatcher = new S3RequestDispatcher(backend, settings, new MyPolicyAuthorizer());
```

### Logging

`Logger` receives opt-in diagnostics selected by `Logging`. Secrets are never written.

```csharp
settings.Logger = Console.WriteLine;
settings.Logging.HttpRequests = true;         // one line per dispatched request with outcome and duration
settings.Logging.S3Requests = true;           // parsed request type, style, bucket and key
settings.Logging.SignatureV4Validation = true; // authentication outcomes; canonical request on mismatch
```

---

## 2. Virtual-Hosted vs. Path-Style Routing

SharpS3 automatically supports both path-style (`http://localhost:8000/my-bucket/key`) and virtual-hosted style (`http://my-bucket.s3.company.com/key`) requests.

```csharp
// Configure base domains for virtual-hosted requests
settings.BaseDomains.Add("s3.company.com");
settings.BaseDomains.Add("s3.amazonaws.com");

// Virtual-hosted routing is restricted to BaseDomains by default, so application hostnames such as
// api.example.com stay path-style. "bucket.localhost" is always treated as virtual-hosted.
// Setting this to false splits any unknown hostname at its first dot and uses the first label as the bucket.
settings.RestrictVirtualHostingToBaseDomains = true;
```

Requests for S3 sub-resources that SharpS3 does not implement (for example `?policy`, `?cors`, `?lifecycle`)
are classified as `Unsupported`. They are passed to `DefaultRequestHandler` and otherwise answered with
`NotImplemented`; they never fall through to the base bucket or object operation.

---

## 3. Pipeline Hooks

SharpS3 provides four lifecycle hooks to customize request processing:

```csharp
// 1. PreRequestHandler: runs before signature validation (or after if ValidateSignaturesBeforePreRequestHandler is true)
settings.PreRequestHandler = async (IS3Request req) =>
{
    if (req.Headers.ContainsKey("X-Blocked-Client"))
    {
        return new S3ServerResponse(403, "Client blocked", "text/plain");
    }
    return null; // Continue routing
};

// 2. AuthenticatedRequestHandler: runs after successful signature validation
settings.AuthenticatedRequestHandler = async (IS3Request req) =>
{
    Console.WriteLine($"Authenticated request from AccessKey: {req.AccessKey}");
    return null; // Continue routing
};

// 3. DefaultRequestHandler: fallback when no matching S3 API handler exists
settings.DefaultRequestHandler = async (IS3Request req) =>
{
    return new S3ServerResponse(404, "Custom not found handler", "text/plain");
};

// 4. PostRequestHandler: invoked after the response has been generated
settings.PostRequestHandler = async (IS3Request req, S3ServerResponse resp) =>
{
    Console.WriteLine($"Handled {req.Method} {req.Path} -> {resp.StatusCode}");
};
```

---

## 4. CORS (Cross-Origin Resource Sharing)

```csharp
settings.EmitCorsHeaders = true;
settings.AllowedCorsOrigins.Add("https://app.example.com");
settings.AllowedCorsOrigins.Add("https://admin.example.com");
```

---

## 5. Operation Limits

`OperationLimitsSettings` guards the server against denial-of-service and memory exhaustion:

```csharp
settings.OperationLimits = new OperationLimitsSettings
{
    MaxPutObjectSize = 5L * 1024 * 1024 * 1024, // 5 GB max single PUT
    MaxUploadPartSize = 5L * 1024 * 1024 * 1024, // 5 GB max part size
    MaxXmlPayloadSize = 10 * 1024 * 1024,         // 10 MB max XML/control body
    MaxRequestBodySize = 5L * 1024 * 1024 * 1024, // Optional overall request cap
    MaxConcurrentRequests = 100,
    MaxConcurrentRequestsPerClient = 10,
    MaxRequestsPerClientPerMinute = 1000,
    MaxTrackedClients = 10000,
    MaxFailedAuthenticationsPerMinute = 20,          // Throttle failed authentication per access key
    MaxListObjectsEntries = 100000,                  // Enumeration safety limits
    MaxListObjectVersionsEntries = 100000,
    MaxListMultipartUploadsEntries = 100000
};
```

The version and multipart-upload limits are enforced during enumeration by the built-in backends.
Custom backends can expose `IS3StorageBackendListingLimits` through `ListingLimits` to enforce the same limits
before materializing their results; other backends are checked after returning their listing.

### Payload staging

Bodies whose signature, `Content-MD5` or checksum must be verified are staged before the backend sees them.
Payloads up to `PayloadMemoryStagingThreshold` (default 1 MiB) are staged in memory; larger ones are written to a
private, delete-on-close file in `PayloadStagingDirectory` (default: the system temporary directory). Point the
staging directory at a private location with enough capacity in production.

```csharp
settings.PayloadStagingDirectory = @"D:\SharpS3\staging";
settings.PayloadMemoryStagingThreshold = 256 * 1024;
```

---

## 6. Server-Side Encryption

Server-side encryption is currently unsupported. The dispatcher returns `NotImplemented` when SSE, SSE-C,
SSE-KMS, or copy-source SSE-C request headers are present, including on multipart operations. This applies
before request handlers and to all backends, including custom backends; it cannot be used to configure encryption.
The built-in backends also reject encryption parameters passed directly to their put and copy methods.
Objects stored by the built-in backends are not encrypted at rest.
`SharpS3Settings.Sse` is reserved: any non-default SSE option causes `SharpS3Server` or `S3RequestDispatcher`
construction to throw `NotSupportedException`. The settings are also validated when requests are processed, so
enabling them after construction fails rather than silently doing nothing.

`NoOpKmsKeyProvider` is a test-only placeholder and provides no encryption.

### Concurrent Request Limits

Concurrency slots are held until the host disposes the response body, so limits cover the whole response transfer.

| Setting | Type | Default | Description |
|---------|------|---------|-------------|
| `MaxConcurrentRequests` | `int?` | `null` | Maximum concurrent requests across all clients. Additional requests wait for a slot. `null` disables limiting. |
| `MaxConcurrentRequestsPerClient` | `int?` | `null` | Maximum concurrent requests per client (keyed by access key, or `"anonymous"` for unsigned requests). Excess requests are rejected immediately with `SlowDown` (HTTP 503). `null` disables per-client limiting. |
| `MaxRequestsPerClientPerMinute` | `int?` | `null` | Maximum requests per client in a rolling minute. `null` disables rate limiting. |
| `MaxTrackedClients` | `int` | `10000` | Maximum client identities retained by per-client limits. Idle identities are evicted after their rate window expires; new identities receive `SlowDown` when the cap is full. |
| `MaxFailedAuthenticationsPerMinute` | `int?` | `null` | Failed authentications allowed per claimed access key per minute before further attempts for that key receive `SlowDown`. Requests without an access key are not counted (throttle those by client address in the host). This slows credential guessing but also lets an attacker who knows an access key temporarily block it; combine with network-level limits keyed by client address. |

Example:

```csharp
settings.OperationLimits = new OperationLimitsSettings
{
    // Limit the server to 100 concurrent requests total
    MaxConcurrentRequests = 100,

    // Limit each client to 5 concurrent requests; excess gets SlowDown (503)
    MaxConcurrentRequestsPerClient = 5
};
```
