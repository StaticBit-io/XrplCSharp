using System;
using System.Buffers;
using System.Text;
using System.Text.Unicode;

namespace Xahau.Utils;

/// <summary>Bytes in hex, and text in bytes that nobody promised to be text. Reading never throws for content.</summary>
internal static class HexText
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The bytes of hex digits; <c>null</c> when the text is not whole bytes in hex.</summary>
    internal static byte[]? Bytes(string hex)
    {
        byte[] bytes = new byte[hex.Length / 2];
        return hex.Length % 2 == 0 && Convert.FromHexString(hex, bytes, out _, out _) == OperationStatus.Done
            ? bytes
            : null;
    }

    /// <summary>The bytes of a text in UTF-8, as hex.</summary>
    /// <exception cref="ArgumentException">The text has half of a surrogate pair, which other bytes would replace silently.</exception>
    internal static string Encode(string text) => Convert.ToHexString(StrictUtf8.GetBytes(text));

    /// <summary>The text of bytes in hex; <c>null</c> when they are not hex or not valid UTF-8.</summary>
    internal static string? Decode(string? hex)
        => hex is not null && Bytes(hex) is byte[] bytes ? Decode(bytes) : null;

    /// <summary>The text of bytes; <c>null</c> when they are not valid UTF-8.</summary>
    internal static string? Decode(ReadOnlySpan<byte> bytes) => Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : null;
}
