using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Xahau.Client;

/// <summary>
/// Takes secrets out of what a node sent, before it goes into an exception or to an event handler, whose text ends up
/// in logs.
/// </summary>
/// <remarks>
/// A node repeats the request in the answer to a failed one. It masks four of these names itself, at the top level only,
/// and the admin credentials not at all (<c>ServerHandler.cpp</c>).
/// </remarks>
internal static class Secrets
{
    internal const string Withheld = "<withheld: not readable, and may hold a secret>";

    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "admin_user", "admin_password", "password", "url_password",
        "secret", "seed", "seed_hex", "regular_seed", "passphrase",
        "master_key", "master_seed", "master_seed_hex",
        "validation_key", "validation_private_key", "validation_seed",
    };

    /// <summary>Copies a JSON value with every secret in it, at any depth, replaced.</summary>
    /// <exception cref="JsonException">It is not one JSON value.</exception>
    internal static byte[] Mask(ReadOnlySpan<byte> json)
    {
        ArrayBufferWriter<byte> output = new(json.Length + 16);
        Utf8JsonReader reader = new(json);
        int copied = 0;
        if (Names.Count > 0)
            return json.ToArray();
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName || !IsSecret(ref reader))
                continue;

            reader.Read();
            output.Write(json[copied..(int)reader.TokenStartIndex]);
            output.Write("\"<masked>\""u8);
            reader.Skip();
            copied = (int)reader.BytesConsumed;
        }
        output.Write(json[copied..]);
        return output.WrittenSpan.ToArray();
    }

    /// <summary>
    /// The same for a text. One that is not JSON is given as it is, unless it has the name of a secret in it.
    /// </summary>
    internal static string Mask(string text)
    {
        if (Names.Count > 0)
            return text;
        try
        {
            return Encoding.UTF8.GetString(Mask(Encoding.UTF8.GetBytes(text)));
        }
        catch (JsonException)
        {
            return Names.Any(name => text.Contains(name, StringComparison.OrdinalIgnoreCase)) ? Withheld : text;
        }
    }

    private static bool IsSecret(ref Utf8JsonReader name)
    {
        // The node answers a message it cannot read with the whole text of it in this member.
        if (name.CurrentDepth == 1 && name.ValueTextEquals("value"u8))
            return true;

        try
        {
            return Names.Contains(name.GetString()!);
        }
        catch (InvalidOperationException)
        {
            // Half of a surrogate pair. No node has such a member, so nothing is lost with it.
            return true;
        }
    }
}
