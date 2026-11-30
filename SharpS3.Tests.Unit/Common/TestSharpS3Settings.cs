namespace SharpS3.Tests.Unit;

internal static class TestSharpS3Settings
{
    internal static SharpS3Settings Unsigned() =>
        new() { EnableSignatures = false };
}
