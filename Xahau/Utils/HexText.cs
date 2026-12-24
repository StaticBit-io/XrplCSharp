using System;
using System.Text;

namespace Xahau.Utils;

/// <summary>Text in bytes that nobody promised to be text.</summary>
internal static class HexText
{
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The text of bytes in hex; <c>null</c> when they are not hex or not valid UTF-8.</summary>
    internal static string? Decode(string? hex)
    {
        try
        {
            return hex is null ? null : Decode(Convert.FromHexString(hex));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The text of bytes; <c>null</c> when they are not valid UTF-8.</summary>
    internal static string? Decode(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}
