namespace SharpS3.Storage.FileStorage;

using System;

internal sealed class UploadState
{
    public string UploadId { get; set; } = string.Empty;
    public string Bucket { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public DateTime Initiated { get; set; } = DateTime.UtcNow;
    public MultipartChecksumOptions? ChecksumOptions { get; set; }
}
