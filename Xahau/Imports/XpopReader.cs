using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xahau.Utils;

using Xrpl.BinaryCodec;

namespace Xahau.Imports;

/// <summary>Reads a proof (XPOP). It checks no signature and no hash, so it never says that a proof is genuine.</summary>
/// <remarks>
/// <para>
/// <b>What is checked</b> is the form that the node asks for before it looks at any signature: <c>syntaxCheckXPOP</c> in
/// <c>Import.h</c>, the list of validators in <c>Import.cpp:397-452</c>, and that the transaction and its metadata are bytes of
/// the XRP Ledger. They are read with its definitions, because that is what they are.
/// </para>
/// <para>
/// <b>Not checked:</b> the signatures of the publisher, of the validators and of the transaction, the manifests, the hashes that
/// join the transaction to the ledger, and whether enough validators signed.
/// </para>
/// <para>
/// <b>A newer XRP Ledger.</b> Fields, types and result codes are those that this version of the library knows. A proof of a
/// transaction with a <c>tec</c> code, a field or a type that is newer is refused here, although the node may take it.
/// </para>
/// </remarks>
public static class XpopReader
{
    /// <summary>
    /// The largest proof the node takes, in bytes of the <c>Blob</c> (<c>Import.cpp:167</c>). A request holds less, see
    /// <see cref="Models.Transactions.Import"/>.
    /// </summary>
    public const int MaxBytes = 512 * 1024;

    /// <summary><c>Json::Reader::nest_limit</c> is 25 below the outermost value (<c>json_reader.h:90</c>).</summary>
    private const int MaxDepth = 26;

    private const string Base58Characters = "rpshnaf39wBUDNEGHJKLM4PQRST7VWXYZ2bcdeCg65jkm8oFqi1tuvAxyz";

    private static readonly DateTimeOffset LedgerEpoch = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly ProtocolCodec XrplLedger = new(ProtocolDefinitions.Xrpl);

    private static readonly JsonDocumentOptions Options =
        new() { MaxDepth = MaxDepth, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Reads a proof.</summary>
    /// <param name="jsonOrHex">
    /// The proof as its JSON text, or as the hex of the bytes of that text, which is the <c>Blob</c> of an <c>Import</c>. A text
    /// that begins with <c>{</c> or with a comment is taken as JSON.
    /// </param>
    /// <returns>What the proof says. Nothing of it is verified.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="jsonOrHex"/> is <c>null</c>.</exception>
    /// <exception cref="XpopException">
    /// The text is no proof of the form that the node takes. <see cref="XpopException.Place"/> says where. No other exception
    /// comes from what is in the text.
    /// </exception>
    public static Xpop Read(string jsonOrHex)
    {
        ArgumentNullException.ThrowIfNull(jsonOrHex);
        try
        {
            byte[] bytes = Bytes(jsonOrHex);
            string json = HexText.Decode((ReadOnlySpan<byte>)bytes) ?? throw At("", "The bytes are not UTF-8.");
            using JsonDocument document = Parse("", json);
            return Read(document.RootElement, Convert.ToHexString(bytes));
        }
        catch (Exception e) when (e is not (XpopException or OutOfMemoryException))
        {
            // A string with half of a surrogate pair, for example, is found only when it is read.
            throw new XpopException("", "The text cannot be read.", e);
        }
    }

    /// <summary>
    /// The bytes of the metadata with a result and types of objects that both networks have a name for. The node reads both as
    /// numbers, so one that only the XRP Ledger names is no reason to refuse.
    /// </summary>
    internal static string WithCommonCodes(JsonObject metadata)
    {
        Replace(metadata);
        return XrplLedger.Encode(metadata);

        static void Replace(JsonNode? node)
        {
            if (node is JsonArray items)
            {
                foreach (JsonNode? item in items)
                    Replace(item);
            }
            else if (node is JsonObject members)
            {
                foreach ((string name, JsonNode? value) in members.ToList())
                {
                    if (name == "TransactionResult")
                        members[name] = "tesSUCCESS";
                    else if (name == "LedgerEntryType")
                        members[name] = "AccountRoot";
                    else
                        Replace(value);
                }
            }
        }
    }

    private static XpopException At(string place, string problem) => new(place, problem);

    private static byte[] Bytes(string text)
    {
        ReadOnlySpan<char> start = text.AsSpan().TrimStart();
        if (start.StartsWith("{") || start.StartsWith("/"))
        {
            // The length first, so that a huge text is not copied.
            if (text.Length > MaxBytes || System.Text.Encoding.UTF8.GetByteCount(text) > MaxBytes)
                throw At("", $"The node takes at most {MaxBytes} bytes.");
            return Convert.FromHexString(HexText.Encode(text));
        }
        if (text.Length > 2 * MaxBytes)
            throw At("", $"The node takes at most {MaxBytes} bytes.");
        return text.Length > 0 && HexText.Bytes(text) is byte[] bytes
            ? bytes
            : throw At("", "The text is neither JSON nor bytes in hex.");
    }

    /// <summary>JSON as the node reads it: a name that is there twice is refused (<c>json_reader.cpp:452</c>).</summary>
    private static JsonDocument Parse(string place, string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, Options);
        }
        catch (JsonException e)
        {
            throw new XpopException(
                place,
                $"It is no JSON that the node reads, at line {e.LineNumber + 1}, byte {e.BytePositionInLine + 1}. It may be "
                + "nested too deeply.",
                e);
        }
        try
        {
            RefuseRepeatedNames(place, document.RootElement);
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private static void RefuseRepeatedNames(string place, JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                RefuseRepeatedNames(place, item);
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (JsonProperty member in element.EnumerateObject())
            {
                if (!names.Add(member.Name))
                    throw At(place, "A name is there twice in one object.");
                RefuseRepeatedNames(place, member.Value);
            }
        }
    }

    private static Xpop Read(JsonElement root, string blob)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw At("", "A proof is a JSON object.");
        JsonElement ledger = Object(root, "", "ledger");
        JsonElement transaction = Object(root, "", "transaction");
        JsonElement validation = Object(root, "", "validation");
        CheckLedger(ledger);

        string innerBlob = Hex(transaction, "transaction", "blob");
        string metaBlob = Hex(transaction, "transaction", "meta");
        CheckProof(Member(transaction, "transaction", "proof"), "transaction.proof", isRoot: true);

        CheckValidations(Object(validation, "validation", "data"));
        (JsonElement unl, string publisher) = CheckPublisher(Object(validation, "validation", "unl"));
        (DateTimeOffset validFrom, DateTimeOffset expires, uint sequence) = ReadList(unl);

        JsonObject inner = Decode("transaction.blob", innerBlob);
        RequireText(inner, "transaction.blob", "TransactionType");
        RequireText(inner, "transaction.blob", "Account");
        JsonObject meta = Decode("transaction.meta", metaBlob);
        string result = RequireText(meta, "transaction.meta", "TransactionResult");

        return new Xpop(blob, innerBlob, metaBlob, inner, meta, result, validFrom, expires, sequence, publisher);
    }

    /// <summary><c>Import.h</c>, the <c>ledger</c> part of <c>syntaxCheckXPOP</c>.</summary>
    private static void CheckLedger(JsonElement ledger)
    {
        foreach (string name in new[] { "acroot", "txroot", "phash" })
            Hash(Member(ledger, "ledger", name), $"ledger.{name}");
        foreach (string name in new[] { "close", "index", "pclose" })
            Number(ledger, "ledger", name, int.MaxValue);
        // The node puts each into one byte of the header of the ledger.
        Number(ledger, "ledger", "cres", byte.MaxValue);
        Number(ledger, "ledger", "flags", byte.MaxValue);

        JsonElement coins = Member(ledger, "ledger", "coins");
        bool isNumber = coins.ValueKind == JsonValueKind.Number && coins.TryGetInt32(out int drops) && drops >= 0;
        bool isText = coins.ValueKind == JsonValueKind.String
            && coins.GetString() is { Length: > 0 } text
            && text.All(char.IsAsciiDigit)
            && ulong.TryParse(text, out _);
        if (!isNumber && !isText)
            throw At("ledger.coins", "It is a number of drops, as a whole number or as text.");
    }

    /// <summary><c>syntaxCheckProof</c> in <c>Import.h</c>. The depth is limited by that of the JSON.</summary>
    private static void CheckProof(JsonElement proof, string place, bool isRoot)
    {
        if (proof.ValueKind == JsonValueKind.Array)
        {
            if (proof.GetArrayLength() != 16)
                throw At(place, "A list of a proof has 16 entries.");
            int position = 0;
            foreach (JsonElement entry in proof.EnumerateArray())
            {
                string at = $"{place}[{position++}]";
                if (entry.ValueKind == JsonValueKind.Array)
                    CheckProof(entry, at, isRoot: false);
                else
                    Hash(entry, at);
            }
        }
        else if (proof.ValueKind != JsonValueKind.Object)
        {
            throw At(place, "A proof is a list or a tree.");
        }
        else if (isRoot)
        {
            Node(proof, place, isRoot: true);
        }
        else
        {
            foreach (JsonProperty branch in proof.EnumerateObject())
            {
                if (branch.Name.Length != 1 || !"0123456789ABCDEF".Contains(branch.Name[0]))
                    throw At(place, "A branch is named by one hex digit, in upper case.");
                Node(branch.Value, $"{place}.{branch.Name}", isRoot: false);
            }
        }

        static void Node(JsonElement node, string place, bool isRoot)
        {
            if (node.ValueKind != JsonValueKind.Object)
                throw At(place, "A node of a proof is an object.");
            Hash(Member(node, place, "hash"), $"{place}.hash");
            Hash(Member(node, place, "key"), $"{place}.key");
            JsonElement children = Object(node, place, "children");
            CheckProof(children, $"{place}.children", isRoot: false);
        }
    }

    private static void CheckValidations(JsonElement data)
    {
        foreach (JsonProperty entry in data.EnumerateObject())
        {
            // The name is not repeated in the error: it is whatever the text has there.
            if (!entry.Name.All(Base58Characters.Contains))
                throw At("validation.data", "A name is not the key of a validator in base58.");
            if (entry.Value.ValueKind != JsonValueKind.String || !entry.Value.GetString()!.All(char.IsAsciiHexDigit))
                throw At($"validation.data.{entry.Name}", "A validation is bytes in hex.");
        }
    }

    private static (JsonElement Unl, string PublisherKey) CheckPublisher(JsonElement unl)
    {
        const string place = "validation.unl";
        string publisher = Hex(unl, place, "public_key");
        byte[] key = HexText.Bytes(publisher) ?? [];
        if (key.Length != 33 || key[0] is not (0x02 or 0x03 or 0xED))
            throw At($"{place}.public_key", "It is a public key: 33 bytes that start with ED, 02 or 03.");
        Base64(unl, place, "manifest");
        Base64(unl, place, "blob");
        Hex(unl, place, "signature");
        Number(unl, place, "version", int.MaxValue);
        foreach (JsonProperty member in unl.EnumerateObject())
        {
            if (member.Name is not ("public_key" or "manifest" or "blob" or "signature" or "version")
                && member.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.String))
            {
                throw At(place, "Every other member is an object or a text.");
            }
        }
        return (unl, publisher);
    }

    /// <summary>The signed list of validators, <c>Import.cpp:397-452</c>.</summary>
    private static (DateTimeOffset ValidFrom, DateTimeOffset Expires, uint Sequence) ReadList(JsonElement unl)
    {
        const string place = "validation.unl.blob";
        byte[] bytes = Base64(unl, "validation.unl", "blob");
        string json = HexText.Decode((ReadOnlySpan<byte>)bytes) ?? throw At(place, "The list is not UTF-8.");
        using JsonDocument document = Parse(place, json);
        JsonElement list = document.RootElement;
        if (list.ValueKind != JsonValueKind.Object)
            throw At(place, "The list is a JSON object.");

        uint sequence = Number(list, place, "sequence", int.MaxValue);
        uint expiration = Number(list, place, "expiration", int.MaxValue);
        uint effective = list.TryGetProperty("effective", out _) ? Number(list, place, "effective", int.MaxValue) : 0;
        if (Member(list, place, "validators").ValueKind != JsonValueKind.Array)
            throw At($"{place}.validators", "It is a list.");
        if (expiration <= effective)
            throw At($"{place}.expiration", "The list expires before it becomes valid.");
        return (LedgerEpoch.AddSeconds(effective), LedgerEpoch.AddSeconds(expiration), sequence);
    }

    private static JsonObject Decode(string place, string hex)
    {
        try
        {
            if (hex.Length > 0
                && XrplLedger.Decode(hex) is JsonObject result
                // The codec of the XRP Ledger passes over bytes after the end and over a field that is there twice. Writing
                // the object again shows both.
                && XrplLedger.Encode(result).Length == hex.Length)
            {
                return result;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new XpopException(place, "The bytes are not an object of the XRP Ledger.", e);
        }
        throw At(place, "The bytes are not exactly one object of the XRP Ledger.");
    }

    private static string RequireText(JsonObject json, string place, string name)
        => json[name] is JsonValue value && value.TryGetValue(out string? text) && text.Length > 0
            ? text
            : throw At(place, $"There is no {name}.");

    private static JsonElement Member(JsonElement parent, string place, string name)
        => parent.TryGetProperty(name, out JsonElement member)
            ? member
            : throw At(Join(place, name), "The member is missing.");

    private static JsonElement Object(JsonElement parent, string place, string name)
    {
        JsonElement member = Member(parent, place, name);
        return member.ValueKind == JsonValueKind.Object ? member : throw At(Join(place, name), "It is a JSON object.");
    }

    private static string Join(string place, string name) => place.Length == 0 ? name : $"{place}.{name}";

    /// <summary>A text of hex digits. The node does not ask here whether they are whole bytes.</summary>
    private static string Hex(JsonElement parent, string place, string name)
    {
        JsonElement member = Member(parent, place, name);
        return member.ValueKind == JsonValueKind.String && member.GetString() is string text
            && text.Length % 2 == 0 && text.All(char.IsAsciiHexDigit)
                ? text
                : throw At(Join(place, name), "It is bytes in hex.");
    }

    private static void Hash(JsonElement element, string place)
    {
        if (element.ValueKind != JsonValueKind.String || element.GetString() is not { Length: 64 } text
            || !text.All(char.IsAsciiHexDigit))
        {
            throw At(place, "It is a hash: 64 hex digits.");
        }
    }

    private static uint Number(JsonElement parent, string place, string name, int most)
    {
        JsonElement member = Member(parent, place, name);
        return member.ValueKind == JsonValueKind.Number && member.TryGetInt32(out int number) && number >= 0 && number <= most
            ? (uint)number
            : throw At(Join(place, name), $"It is a whole number from 0 to {most}.");
    }

    /// <summary>The node's decoder does not ask for the padding (<c>base64.cpp</c>), so it is not asked for here.</summary>
    private static byte[] Base64(JsonElement parent, string place, string name)
    {
        JsonElement member = Member(parent, place, name);
        if (member.ValueKind == JsonValueKind.String && member.GetString() is string text)
        {
            string digits = text.TrimEnd('=');
            string padded = digits.PadRight((digits.Length + 3) / 4 * 4, '=');
            byte[] bytes = new byte[padded.Length / 4 * 3];
            if (!digits.Any(char.IsWhiteSpace) && Convert.TryFromBase64String(padded, bytes, out int written))
                return bytes[..written];
        }
        throw At(Join(place, name), "It is base64.");
    }
}
