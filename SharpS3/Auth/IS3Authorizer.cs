namespace SharpS3.Auth;

using System.Threading;
using System.Threading.Tasks;
using SharpS3.Models;
using SharpS3.Protocol;

/// <summary>
/// Authorizes authenticated (or anonymously permitted) requests before they are dispatched to a storage backend.
/// </summary>
public interface IS3Authorizer
{
    /// <summary>
    /// Throws an <see cref="Exceptions.S3Exception"/> with <see cref="ErrorCode.AccessDenied"/> when the principal
    /// may not perform the request.
    /// </summary>
    /// <param name="request">Classified request.</param>
    /// <param name="principal">Principal established by signature validation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task AuthorizeAsync(S3Request request, S3Principal principal, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns whether the principal owns the bucket and therefore sees it in ListBuckets.
    /// </summary>
    /// <param name="bucket">Bucket name.</param>
    /// <param name="principal">Requesting principal.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<bool> IsBucketOwnerAsync(string bucket, S3Principal principal, CancellationToken cancellationToken = default);
}
