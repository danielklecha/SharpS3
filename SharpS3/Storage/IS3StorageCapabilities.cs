namespace SharpS3.Storage;

using System;

/// <summary>Advanced storage capabilities implemented by a backend.</summary>
[Flags]
public enum S3StorageCapabilities
{
    /// <summary>No advanced capabilities are advertised.</summary>
    None = 0,
    /// <summary>Stores object versions and delete markers.</summary>
    Versioning = 1
}

/// <summary>
/// Declares cross-cutting guarantees not represented by an operation service.
/// </summary>
public interface IS3StorageCapabilities
{
    /// <summary>Capabilities actually implemented and enforced by the provider.</summary>
    S3StorageCapabilities Capabilities { get; }
}
