namespace SharpS3.Storage;

using System.Threading;
using System.Threading.Tasks;
using SharpS3.Models;

/// <summary>Restores archived objects.</summary>
public interface IS3ObjectRestoreBackend
{
    /// <summary>Starts or reports an object restore.</summary>
    Task<RestoreObjectResult> RestoreObjectAsync(
        string bucket, string key, RestoreRequest request, CancellationToken cancellationToken = default);
}
