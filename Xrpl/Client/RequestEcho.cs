#nullable enable
using System;
using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Xrpl.Client;

/// <summary>
/// Takes <c>admin_password</c> out of the text of a message of the node before it goes to an event handler, whose text ends
/// up in logs. rippled repeats the request beside an error: it masks <c>passphrase</c>, <c>secret</c>, <c>seed</c> and
/// <c>seed_hex</c> there, but not the admin password (<c>ServerHandler.cpp</c>).
/// </summary>
internal static class RequestEcho
{
    private static readonly byte[] Masked = "\"<masked>\""u8.ToArray();

    private static ReadOnlySpan<byte> Name => "admin_password"u8;

    /// <summary>
    /// The frame as text, with the value of every member <c>admin_password</c> replaced, at any depth; so is a text that
    /// quotes such a member. The rest of the text is as the node sent it.
    /// </summary>
    /// <param name="frame">One JSON value.</param>
    internal static string Text(byte[] frame)
    {
        // Almost every message: nothing to look for, and nothing is copied twice.
        if (frame.AsSpan().IndexOf(Name) < 0)
            return Encoding.UTF8.GetString(frame);

        try
        {
            return Encoding.UTF8.GetString(Mask(frame));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return "<withheld: not readable, and may hold the admin password>";
        }
    }

    private static byte[] Mask(ReadOnlySpan<byte> json)
    {
        ArrayBufferWriter<byte> output = new(json.Length);
        Utf8JsonReader reader = new(json);
        int copied = 0;
        while (reader.Read())
        {
            bool isPassword = false;
            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                isPassword = reader.ValueTextEquals(Name);
                reader.Read();
            }

            // A node that cannot read a message answers with the whole text of it, in one string.
            bool quotesIt = !isPassword && reader.TokenType == JsonTokenType.String
                && reader.GetString()!.Contains("\"admin_password\"", StringComparison.Ordinal);
            if (!isPassword && !quotesIt)
                continue;

            output.Write(json[copied..(int)reader.TokenStartIndex]);
            output.Write(Masked);
            reader.Skip();
            copied = (int)reader.BytesConsumed;
        }

        output.Write(json[copied..]);
        return output.WrittenSpan.ToArray();
    }
}
