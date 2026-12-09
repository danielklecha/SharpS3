# Authentication & AWS SigV4

SharpS3 supports AWS Signature Version 4 (SigV4), SigV4 presigned URLs, and streaming chunked signature verification. Legacy Signature Version 2 is not supported.

---

## 1. AWS Signature Version 4 (SigV4)

Parameterless `SharpS3Server` and `S3RequestDispatcher` construction enables SigV4 validation.
For an explicitly supplied `SharpS3Settings` instance, set `EnableSignatures = true` in production.
Disabling authentication must be an intentional development/test choice. SharpS3 then validates:

```
Authorization: AWS4-HMAC-SHA256 
Credential=AKIAIOSFODNN7EXAMPLE/20261121/us-east-1/s3/aws4_request, 
SignedHeaders=host;range;x-amz-date, 
Signature=fe5f80f77d5fa3beca038a248ff027d0445342fe2855ddc963176630326e1024
```

### Signature Derivation Pipeline
1. **Canonical Request Construction:** Normalized HTTP method, canonical URI, canonical query string, canonical headers, signed headers list, and SHA-256 payload hash.
2. **String-to-Sign:** Formed by concatenating `AWS4-HMAC-SHA256`, the ISO 8601 timestamp (`20261121T220000Z`), credential scope (`20261121/us-east-1/s3/aws4_request`), and the SHA-256 hash of the canonical request.
3. **Key Derivation:** Sequentially derives `kDate = HMAC(kSecret, Date)`, `kRegion = HMAC(kDate, Region)`, `kService = HMAC(kRegion, "s3")`, and `kSigning = HMAC(kService, "aws4_request")`.
4. **Verification:** Computes `HMAC(kSigning, StringToSign)` and compares equal-length signatures without content-dependent early exit using `ConstantTimeHelper`. Null or length mismatches are rejected earlier; this does not guarantee identical wall-clock timing across runtimes or platforms.

---

## 2. Presigned URLs

SigV4 presigned URLs encode the signature parameters inside the query string rather than HTTP headers:

* `X-Amz-Algorithm=AWS4-HMAC-SHA256`
* `X-Amz-Credential=<AccessKey>/<Date>/<Region>/s3/aws4_request`
* `X-Amz-Date=<Timestamp>`
* `X-Amz-Expires=<Seconds>`
* `X-Amz-SignedHeaders=<Headers>`
* `X-Amz-Signature=<HexSignature>`

SharpS3 validates the expiration window (`X-Amz-Date` + `X-Amz-Expires`) against the server clock, verifies the signed headers, and checks the signature.
The expiration must not exceed seven days, the credential scope date/region/service/terminator is validated, and
`host` must be signed. Dates beyond `MaxClockSkew` in the future are rejected, so a far-future timestamp cannot be
used to create an effectively long-lived URL.

Bucket policy documents can be stored and retrieved through the bucket-policy operations, but SharpS3 does not
evaluate them when authorizing requests. The built-in ACL authorizer uses bucket and object ACLs instead.

---

## 3. Streaming AWS-Chunked SigV4 Payloads

SharpS3 supports HMAC-signed streaming payloads using `STREAMING-AWS4-HMAC-SHA256-PAYLOAD` and `STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER`. ECDSA/SigV4a streaming payloads are not supported.

```
<chunk-size-hex>;chunk-signature=<chunk-signature>\r\n
<chunk-data>\r\n
...
0;chunk-signature=<final-signature>\r\n
\r\n
```

SharpS3 handles this transparently through `AwsChunkedDecodingStream`:
* Decodes chunks on the fly as data is consumed by the storage backend.
* Requires and validates the HMAC signature on every chunk and the final zero-length chunk.
* In trailer mode, validates the HMAC signature over the trailing headers.
* On PUT object, upload-part and supported XML body requests, verifies declared checksum trailers against the decoded
  payload before applying the operation. Header checksums are verified in the same way. Supported algorithms are CRC32, CRC32C,
  CRC64NVME, SHA1, and SHA256; mismatched, missing, malformed, duplicate, or unsupported checksums are rejected.
  The in-memory and filesystem backends persist verified PUT checksums for GET/HEAD with checksum mode enabled.
* For multipart uploads configured with a supported checksum algorithm, these backends retain part checksums,
  validate completion checksums, and store the completed checksum. Individual upload-part checksums are verified
  but not persisted when the upload was initiated without an algorithm. Other backends must explicitly implement
  the multipart checksum capability; unsupported configurations and completion checksums are rejected.

Authenticated ordinary PUT/POST requests are rejected by default when they use `UNSIGNED-PAYLOAD`.
Set `AllowUnsignedPayloads = true` only when a controlled transport provides an equivalent integrity guarantee.
The built-in `SharpS3Client` hashes ordinary request bodies before signing and spools non-seekable streams when necessary.

Presigned uploads follow Amazon S3: the URL signature authenticates the method, path, query and signed headers,
while the body defaults to `UNSIGNED-PAYLOAD`. They are accepted by default; set
`AllowUnsignedPresignedPayloads = false` to require a payload hash. Any `x-amz-*` header sent with a signed or
presigned request must be signed, so a presigned URL cannot be repurposed by adding headers such as
`x-amz-copy-source`.

---

## 4. Legacy Signature Version 2 (SigV2)

SigV2 is not supported. Requests using `Authorization: AWS <AccessKey>:<Signature>` or legacy presigned-query credentials are rejected. Use SigV4 for all authenticated requests.
