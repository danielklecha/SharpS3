namespace SharpS3.Auth;

using System;
using System.Runtime.CompilerServices;

/// <summary>
/// Provides comparison methods that avoid content-dependent early exits for equal-length inputs.
/// </summary>
/// <remarks>
/// Null and length mismatches are handled before comparing contents, so execution can depend on input lengths.
/// Timing behavior may also vary by runtime and platform.
/// </remarks>
internal static class ConstantTimeHelper
{
    /// <summary>
    /// Compares equal-length, non-null byte arrays without content-dependent early exit.
    /// Null and length mismatches return before the content comparison.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    public static bool FixedTimeEquals(byte[]? left, byte[]? right)
    {
        if (left == null || right == null)
            return left == right;

        if (left.Length != right.Length)
            return false;

#if NETCOREAPP || NETSTANDARD2_1_OR_GREATER
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(left, right);
#else
        int diff = 0;
        for (int i = 0; i < left.Length; i++)
        {
            diff |= left[i] ^ right[i];
        }
        return diff == 0;
#endif
    }

    /// <summary>
    /// Compares equal-length, non-null hexadecimal strings without content-dependent early exit (case-insensitive).
    /// Null and length mismatches return before the content comparison.
    /// Rejects non-hexadecimal characters without truncating Unicode characters.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    public static bool FixedTimeEqualsHex(string? left, string? right)
    {
        if (left == null || right == null)
            return left == right;

        if (left.Length != right.Length)
            return false;

        int diff = 0;
        for (int i = 0; i < left.Length; i++)
        {
            int cl = left[i];
            int cr = right[i];
            diff |= InvalidHexCharacter(cl) | InvalidHexCharacter(cr);
            diff |= (cl | 0x20) ^ (cr | 0x20);
        }
        return diff == 0;
    }

    /// <summary>
    /// Compares equal-length, non-null strings without content-dependent early exit (case-sensitive).
    /// Null and length mismatches return before the content comparison.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    public static bool FixedTimeEqualsString(string? left, string? right)
    {
        if (left == null || right == null)
            return left == right;

        if (left.Length != right.Length)
            return false;

        int diff = 0;
        for (int i = 0; i < left.Length; i++)
            diff |= left[i] ^ right[i];
        return diff == 0;
    }

    /// <summary>
    /// Compares equal-length, non-null strings without content-dependent early exit (case-insensitive, ASCII only).
    /// Null and length mismatches return before the content comparison.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    public static bool FixedTimeEqualsStringOrdinalIgnoreCase(string? left, string? right)
    {
        if (left == null || right == null)
            return left == right;

        if (left.Length != right.Length)
            return false;

        int diff = 0;
        for (int i = 0; i < left.Length; i++)
        {
            int cl = left[i];
            int cr = right[i];
            // Fold only ASCII uppercase letters, without truncating other characters.
            int leftUppercase = ~(((cl - 'A') | ('Z' - cl)) >> 31);
            int rightUppercase = ~(((cr - 'A') | ('Z' - cr)) >> 31);
            diff |= (cl | (leftUppercase & 0x20)) ^ (cr | (rightUppercase & 0x20));
        }
        return diff == 0;
    }

    private static int InvalidHexCharacter(int value)
    {
        int lower = value | 0x20;
        int notDigit = ((value - '0') | ('9' - value)) >> 31;
        int notLetter = ((lower - 'a') | ('f' - lower)) >> 31;
        return notDigit & notLetter;
    }
}
