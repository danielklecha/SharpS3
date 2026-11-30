namespace SharpS3.Storage;

using System.Threading;
using System.Threading.Tasks;
using SharpS3.Models;

/// <summary>
/// Optional storage-backend capability for bounding version and multipart-upload enumeration.
/// </summary>
/// <remarks>
/// Implement this interface to enforce limits while enumerating results, before large collections
/// are materialized. A non-positive limit disables the bound.
/// </remarks>
public interface IS3StorageBackendListingLimits
{
    /// <summary>
    /// Lists object versions, stopping with SlowDown if the enumeration exceeds <paramref name="maxEntries"/>.
    /// </summary>
    Task<ListVersionsResult> ListObjectVersionsAsync(
        string bucket,
        long maxEntries,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists multipart uploads, stopping with SlowDown if the enumeration exceeds <paramref name="maxEntries"/>.
    /// </summary>
    Task<ListMultipartUploadsResult> ListMultipartUploadsAsync(
        string bucket,
        long maxEntries,
        CancellationToken cancellationToken = default);
}
