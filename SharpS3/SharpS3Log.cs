namespace SharpS3;

using System;

/// <summary>
/// Writes opt-in diagnostic messages to <see cref="SharpS3Settings.Logger"/>. Secrets are never logged.
/// </summary>
internal static class SharpS3Log
{
    internal static void Write(SharpS3Settings? settings, Func<LoggingSettings, bool> category, Func<string> message)
    {
        Action<string>? logger = settings?.Logger;
        LoggingSettings? logging = settings?.Logging;
        if (logger == null || logging == null || !category(logging))
            return;

        try
        {
            logger("[SharpS3] " + message());
        }
        catch
        {
            // Diagnostics must never change request outcomes.
        }
    }
}
