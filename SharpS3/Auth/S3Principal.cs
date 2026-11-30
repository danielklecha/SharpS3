namespace SharpS3.Auth;

using System;

/// <summary>
/// Identity established for a request by signature validation.
/// </summary>
public sealed class S3Principal
{
    /// <summary>
    /// Principal used for requests permitted without credentials.
    /// </summary>
    public static S3Principal Anonymous { get; } = new(null);

    private S3Principal(string? accessKey)
    {
        AccessKey = accessKey;
    }

    /// <summary>
    /// Verified access key, or null for anonymous requests.
    /// </summary>
    public string? AccessKey { get; }

    /// <summary>
    /// Gets whether the principal was established without credentials.
    /// </summary>
    public bool IsAnonymous => AccessKey == null;

    /// <summary>
    /// Creates a principal for an access key whose signature has been verified.
    /// </summary>
    /// <param name="accessKey">Verified access key.</param>
    /// <returns>The principal.</returns>
    public static S3Principal ForAccessKey(string accessKey)
    {
        if (string.IsNullOrEmpty(accessKey)) throw new ArgumentException("Access key is required.", nameof(accessKey));
        return new S3Principal(accessKey);
    }
}
