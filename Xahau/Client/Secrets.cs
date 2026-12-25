using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

using Xrpl.AddressCodec;

namespace Xahau.Client;

/// <summary>
/// Says which members hold a secret: they are not sent (<see cref="OutgoingRequest"/>), and they are taken out of what a node sent
/// before it goes into an exception or to an event handler, whose text ends up in logs.
/// </summary>
/// <remarks>
/// A node repeats the request in the answer to a failed one. It masks four of these names itself, at the top level only,
/// and the admin credentials not at all (<c>ServerHandler.cpp</c>).
/// </remarks>
internal static class Secrets
{
    internal const string Withheld = "<withheld: not readable, and may hold a secret>";

    /// <summary>In small letters and without separators: a name counts in any spelling.</summary>
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "adminuser", "adminpassword", "username", "password", "urlusername", "urlpassword",
        "secret", "secretkey", "seed", "seedhex", "regularseed", "passphrase", "mnemonic", "privatekey", "privatekeyhex",
        "masterkey", "masterseed", "masterseedhex",
        "validationkey", "validationprivatekey", "validationseed",
    };

    private static readonly byte[] Masked = "\"<masked>\""u8.ToArray();

    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Whether a member of this name holds a secret.</summary>
    internal static bool IsName(string name) => Names.Contains(Plain(name));

    /// <summary>Whether a text is a family seed. The checksum decides, so nothing else is taken for one.</summary>
    internal static bool IsSeed(string text)
    {
        // 16 bytes with a prefix of one or three and a checksum. Without this every text would be decoded to find out.
        string seed = text.Trim();
        if (seed.Length is < 25 or > 35 || seed[0] != 's')
            return false;
        try
        {
            XrplCodec.DecodeSeed(seed);
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return false;
        }
    }

    private static string Plain(string text)
        => string.Concat(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));

    /// <summary>Copies a JSON value with every secret in it, at any depth, replaced.</summary>
    /// <exception cref="JsonException">It is not one JSON value.</exception>
    internal static byte[] Mask(ReadOnlySpan<byte> json)
    {
        ArrayBufferWriter<byte> output = new(json.Length + 16);
        Utf8JsonReader reader = new(json);
        int copied = 0;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName)
                continue;

            bool isSecret = IsSecret(ref reader);
            bool isUrl = !isSecret && reader.ValueTextEquals("url"u8);
            reader.Read();
            byte[]? replacement = isSecret ? Masked : isUrl ? MaskUrl(ref reader) : null;
            if (replacement is null)
                continue;

            output.Write(json[copied..(int)reader.TokenStartIndex]);
            output.Write(replacement);
            reader.Skip();
            copied = (int)reader.BytesConsumed;
        }
        output.Write(json[copied..]);
        return output.WrittenSpan.ToArray();
    }

    /// <summary>
    /// The same for a text. One that is not JSON is given as it is, unless it has the name of a secret in it, or escaped
    /// characters, behind which such a name can hide.
    /// </summary>
    internal static string Mask(string text)
    {
        try
        {
            return Encoding.UTF8.GetString(Mask(Encoding.UTF8.GetBytes(text)));
        }
        catch (JsonException)
        {
            return HasLogin(text) || text.Contains("\\u", StringComparison.Ordinal)
                || Plain(text) is string plain && Names.Any(name => plain.Contains(name, StringComparison.Ordinal))
                ? Withheld
                : text;
        }
    }

    /// <summary>
    /// What to write instead of an address with a login, such as the <c>url</c> of a <c>subscribe</c>; null to keep it.
    /// </summary>
    private static byte[]? MaskUrl(ref Utf8JsonReader value)
    {
        if (value.TokenType != JsonTokenType.String)
            return null;

        string url;
        try
        {
            url = value.GetString()!;
        }
        catch (InvalidOperationException)
        {
            return Masked;
        }
        if (!HasLogin(url))
            return null;

        // Up to the last @: a password that is not escaped can hold every other separator. An @ behind the host costs
        // the host in the text, and no secret is shown.
        string masked = $"{url[..(url.IndexOf("://", StringComparison.Ordinal) + 3)]}<masked>{url[url.LastIndexOf('@')..]}";
        return JsonSerializer.SerializeToUtf8Bytes(masked, Readable);
    }

    private static bool HasLogin(string text) =>
        text.IndexOf("://", StringComparison.Ordinal) is >= 0 and int start && text.IndexOf('@', start) >= 0;

    private static bool IsSecret(ref Utf8JsonReader name)
    {
        // The node answers a message it cannot read with the whole text of it in this member.
        if (name.CurrentDepth == 1 && name.ValueTextEquals("value"u8))
            return true;

        try
        {
            return IsName(name.GetString()!);
        }
        catch (InvalidOperationException)
        {
            // Half of a surrogate pair. No node has such a member, so nothing is lost with it.
            return true;
        }
    }
}
