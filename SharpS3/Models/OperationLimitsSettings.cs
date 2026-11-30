namespace SharpS3.Models;

using System;

/// <summary>
/// Boundary conditions for certain operations, e.g. PutObject, GetObject, etc.
/// </summary>
public class OperationLimitsSettings
{
        #region Public-Members

        /// <summary>
        /// Maximum content-length for object write (PutObject) before use of multi-part upload is required.
        /// </summary>
        public long MaxPutObjectSize
        {
            get
            {
                return _MaxPutObjectSize;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxPutObjectSize));
                else _MaxPutObjectSize = value;
            }
        }

        /// <summary>
        /// Maximum content-length for uploading a single part (UploadPart).
        /// Default is 5 GB (AWS S3 maximum part size).
        /// </summary>
        public long MaxUploadPartSize
        {
            get
            {
                return _MaxUploadPartSize;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxUploadPartSize));
                else _MaxUploadPartSize = value;
            }
        }

        /// <summary>
        /// Maximum allowed size (in bytes) for XML and control request bodies processed in memory (e.g. CompleteMultipartUpload, DeleteMultiple, ACL, Tagging, Policy, etc.).
        /// Default is 10 MB.
        /// </summary>
        public long MaxXmlPayloadSize
        {
            get
            {
                return _MaxXmlPayloadSize;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxXmlPayloadSize));
                else _MaxXmlPayloadSize = value;
            }
        }

        /// <summary>
        /// Maximum number of concurrent requests allowed across all clients.
        /// Additional requests will wait for a slot. Null means no concurrent request limiting.
        /// Default is null (disabled).
        /// </summary>
        public int? MaxConcurrentRequests
        {
            get
            {
                return _MaxConcurrentRequests;
            }
            set
            {
                if (value.HasValue && value.Value < 0) throw new ArgumentOutOfRangeException(nameof(MaxConcurrentRequests));
                else _MaxConcurrentRequests = value;
            }
        }

        /// <summary>
        /// Maximum number of concurrent requests allowed per client (keyed by access key, or "anonymous").
        /// Excess requests are rejected immediately with SlowDown (HTTP 503).
        /// Null means per-client concurrent request limiting is disabled.
        /// Default is null (disabled).
        /// </summary>
        public int? MaxConcurrentRequestsPerClient
        {
            get
            {
                return _MaxConcurrentRequestsPerClient;
            }
            set
            {
                if (value.HasValue && value.Value < 0) throw new ArgumentOutOfRangeException(nameof(MaxConcurrentRequestsPerClient));
                else _MaxConcurrentRequestsPerClient = value;
            }
        }

        /// <summary>
        /// Maximum allowed total request body size (in bytes) for a single request.
        /// Applies to PUT, POST, and other body-bearing operations.
        /// Null means no explicit limit beyond MaxPutObjectSize / MaxUploadPartSize.
        /// Default is null (disabled).
        /// </summary>
        public long? MaxRequestBodySize
        {
            get => _MaxRequestBodySize;
            set
            {
                if (value.HasValue && value.Value < 1)
                    throw new ArgumentOutOfRangeException(nameof(MaxRequestBodySize));
                _MaxRequestBodySize = value;
            }
        }

        /// <summary>
        /// Maximum number of requests allowed per client per minute for rate limiting.
        /// Null means rate limiting is disabled.
        /// Default is null (disabled).
        /// </summary>
        public int? MaxRequestsPerClientPerMinute
        {
            get => _MaxRequestsPerClientPerMinute;
            set
            {
                if (value.HasValue && value.Value < 0)
                    throw new ArgumentOutOfRangeException(nameof(MaxRequestsPerClientPerMinute));
                _MaxRequestsPerClientPerMinute = value;
            }
        }

        /// <summary>
        /// Maximum number of failed authentication attempts allowed per claimed access key per minute.
        /// Further attempts for that key are rejected with SlowDown (HTTP 503) before any signature is computed.
        /// Null disables failure throttling. Default is null.
        /// </summary>
        public int? MaxFailedAuthenticationsPerMinute
        {
            get => _MaxFailedAuthenticationsPerMinute;
            set
            {
                if (value.HasValue && value.Value < 1)
                    throw new ArgumentOutOfRangeException(nameof(MaxFailedAuthenticationsPerMinute));
                _MaxFailedAuthenticationsPerMinute = value;
            }
        }

        /// <summary>
        /// Maximum number of client identities retained for per-client request limiting.
        /// Inactive identities are evicted after their rate-limit window expires.
        /// Default is 10000. When the limit is reached, new client identities are rejected with SlowDown.
        /// </summary>
        public int MaxTrackedClients
        {
            get => _MaxTrackedClients;
            set
            {
                if (value < 1)
                    throw new ArgumentOutOfRangeException(nameof(MaxTrackedClients));
                _MaxTrackedClients = value;
            }
        }

        /// <summary>
        /// Maximum number of entries to enumerate during ListObjects/ListObjectsV2 before stopping.
        /// Prevents memory exhaustion on buckets with very large numbers of objects.
        /// Default is 100000. Set to 0 or less to disable.
        /// </summary>
        public long MaxListObjectsEntries { get; set; } = 100000;

        /// <summary>
        /// Maximum number of versions and delete markers to enumerate during ListObjectVersions.
        /// Default is 100000. Set to 0 or less to disable.
        /// </summary>
        public long MaxListObjectVersionsEntries { get; set; } = 100000;

        /// <summary>
        /// Maximum number of multipart uploads to enumerate during ListMultipartUploads.
        /// Default is 100000. Set to 0 or less to disable.
        /// </summary>
        public long MaxListMultipartUploadsEntries { get; set; } = 100000;

        #endregion

        #region Private-Members

        private long _MaxPutObjectSize = (1024 * 1024 * 128); // 128MB
        private long _MaxUploadPartSize = (5L * 1024 * 1024 * 1024); // 5GB
        private long _MaxXmlPayloadSize = (10 * 1024 * 1024); // 10MB
        private int? _MaxConcurrentRequests = null;
        private int? _MaxConcurrentRequestsPerClient = null;
        private long? _MaxRequestBodySize;
        private int? _MaxRequestsPerClientPerMinute;
        private int _MaxTrackedClients = 10000;
        private int? _MaxFailedAuthenticationsPerMinute;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiates the object.
        /// </summary>
        public OperationLimitsSettings()
        {

        }

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        #endregion
    }
