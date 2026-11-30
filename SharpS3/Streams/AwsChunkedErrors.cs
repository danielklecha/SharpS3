namespace SharpS3.Streams;

using System;
using System.IO;

/// <summary>
/// Creates aws-chunked framing exceptions tagged so the dispatcher can report them as client errors (HTTP 400)
/// instead of internal errors.
/// </summary>
internal static class AwsChunkedErrors
{
    /// <summary>Exception data key marking a malformed aws-chunked request body.</summary>
    internal const string MarkerKey = "SharpS3.AwsChunkedRequestError";

    internal static InvalidDataException Malformed(string message) => Mark(new InvalidDataException(message));

    internal static EndOfStreamException Truncated(string message) => Mark(new EndOfStreamException(message));

    internal static bool IsRequestError(Exception exception) =>
        exception is InvalidDataException or EndOfStreamException && exception.Data.Contains(MarkerKey);

    private static T Mark<T>(T exception) where T : Exception
    {
        exception.Data[MarkerKey] = true;
        return exception;
    }
}
