namespace SharpS3.Storage.FileStorage;

using System;

internal sealed class ActiveWriteState
{
    public string FilePath { get; set; } = string.Empty;
    public DateTime Started { get; set; } = DateTime.UtcNow;
}
