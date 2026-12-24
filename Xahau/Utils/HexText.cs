using System;
using System.Buffers;
using System.Text;
using System.Text.Unicode;

namespace Xahau.Utils;

/// <summary>Bytes in hex, and text in bytes that nobody promised to be text. Nothing here throws for content.</summary>
internal static class HexText
{
    /// <summary>The bytes of hex digits; <c>null</c> when the text is not whole bytes in hex.</summary>
    internal static byte[]? Bytes(string hex)
    {
        byte[] bytes = new byte[hex.Length / 2];
        return hex.Length % 2 == 0 && Convert.FromHexString(hex, bytes, out _, out _) == OperationStatus.Done
            ? bytes
            : null;
    }

    /// <summary>The text of bytes in hex; <c>null</c> when they are not hex or not valid UTF-8.</summary>
    internal static string? Decode(string? hex)
        => hex is not null && Bytes(hex) is byte[] bytes ? Decode(bytes) : null;

    /// <summary>The text of bytes; <c>null</c> when they are not valid UTF-8.</summary>
    internal static string? Decode(ReadOnlySpan<byte> bytes) => Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : null;
}
