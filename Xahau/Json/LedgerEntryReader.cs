using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xahau.Models.Ledger;
using Xahau.Utils;

namespace Xahau.Json;

/// <summary>
/// Reads a ledger object in any form that a node sends one in, and never fails because of what is in it: what cannot be
/// read becomes a <see cref="XahauLedgerEntryUnknown"/>, so that the rest of a page stays readable.
/// </summary>
internal sealed class LedgerEntryReader
{
    private const string TypeMember = "LedgerEntryType";

    private const string IdMember = "index";

    /// <summary>
    /// The members that hold the bytes in hex: of <c>ledger_data</c>, <c>ledger</c> and <c>ledger_entry</c> with
    /// <c>binary</c>.
    /// </summary>
    private static readonly string[] BlobHolders = { "data", "tx_blob", "node_binary" };

    private readonly IReadOnlyDictionary<XahauLedgerEntryType, Type> _models;

    internal LedgerEntryReader(IReadOnlyDictionary<XahauLedgerEntryType, Type> models) => _models = models;

    /// <summary>The reader with the classes of this library.</summary>
    internal static LedgerEntryReader Default { get; } = new(LedgerEntryModels.All);

    /// <summary>Whether objects of the type with this name are read into a class of their own.</summary>
    internal bool HasClass(string typeName) => _models.ContainsKey(XahauLedgerEntryTypes.Parse(typeName));

    internal XahauLedgerEntry Read(JsonElement received, JsonSerializerOptions options)
    {
        try
        {
            return ReadForm(received, options);
        }
        catch (Exception e) when (MemberReader.IsContent(e))
        {
            // Such as a member whose name is not text, which cannot be copied.
            return received.ValueKind == JsonValueKind.Object
                ? Unknown(received, options, e.Message)
                : new XahauLedgerEntryUnknown { Raw = received, DecodeError = e.Message };
        }
    }

    private XahauLedgerEntry ReadForm(JsonElement received, JsonSerializerOptions options)
    {
        if (received.ValueKind == JsonValueKind.String && IsId(received.GetString()!))
        {
            return new XahauLedgerEntryUnknown
            {
                Index = received.GetString(),
                Raw = received,
                DecodeError = "The node sent only the id of the object.",
            };
        }
        if (received.ValueKind != JsonValueKind.Object)
        {
            return new XahauLedgerEntryUnknown
            {
                Raw = received,
                DecodeError = $"A ledger object is an object, not a {received.ValueKind}.",
            };
        }
        if (!received.TryGetProperty(TypeMember, out _))
        {
            foreach (string holder in BlobHolders)
            {
                if (received.TryGetProperty(holder, out JsonElement held) && held.ValueKind == JsonValueKind.String)
                {
                    // ledger calls the id "hash" next to the bytes.
                    string? id = Text(received, IdMember) ?? Text(received, "hash");
                    return ReadBlob(held.GetString()!, id, options);
                }
            }
        }
        return ReadFields(received, options);
    }

    /// <summary>Reads the bytes of a ledger object.</summary>
    /// <param name="blob">The bytes in hex.</param>
    /// <param name="index">The id that the node gave with them, if it did.</param>
    /// <param name="options">The options to read with.</param>
    internal XahauLedgerEntry ReadBlob(string blob, string? index, JsonSerializerOptions options)
    {
        JsonObject? fields = XahauBinary.Decode(blob, out string? error);
        if (fields is not null && !fields.ContainsKey(TypeMember))
            error = $"The bytes are not a ledger object: there is no {TypeMember}.";

        JsonObject known = fields ?? new JsonObject();
        if (index is not null)
            known[IdMember] = index;
        JsonElement entry = JsonSerializer.SerializeToElement(known);
        XahauLedgerEntry result = error is null ? ReadFields(entry, options) : Unknown(entry, options, error);
        if (result is XahauLedgerEntryUnknown unknown)
        {
            unknown.Blob = blob;
            if (fields is null)
                unknown.Raw = null;
        }
        return result;
    }

    /// <summary>
    /// Reads the fields that metadata has of an object. The type and the id are next to them there, and are put in.
    /// </summary>
    /// <param name="fields">A JSON object.</param>
    /// <param name="typeName">The <c>LedgerEntryType</c> of the node.</param>
    /// <param name="index">The id of the object.</param>
    /// <param name="options">The options to read with.</param>
    internal XahauLedgerEntry ReadPart(JsonElement fields, string? typeName, string? index, JsonSerializerOptions options)
    {
        try
        {
            JsonElement entry = MemberReader.Object(writer =>
            {
                if (typeName is not null && !fields.TryGetProperty(TypeMember, out _))
                    writer.WriteString(TypeMember, typeName);
                if (index is not null && !fields.TryGetProperty(IdMember, out _))
                    writer.WriteString(IdMember, index);
                foreach (JsonProperty member in fields.EnumerateObject())
                    member.WriteTo(writer);
            });
            return ReadFields(entry, options);
        }
        catch (Exception e) when (MemberReader.IsContent(e))
        {
            return Unknown(fields, options, e.Message);
        }
    }

    /// <summary>Reads an object that has the fields and what the node adds side by side.</summary>
    private XahauLedgerEntry ReadFields(JsonElement entry, JsonSerializerOptions options)
    {
        if (!entry.TryGetProperty(TypeMember, out JsonElement type))
            return Unknown(entry, options, "There is no ledger entry type.");
        string? name = type.ValueKind == JsonValueKind.String ? type.GetString() : null;
        if (!_models.TryGetValue(XahauLedgerEntryTypes.Parse(name), out Type? model))
            return Unknown(entry, options, null);
        try
        {
            XahauLedgerEntry known = (XahauLedgerEntry)entry.Deserialize(model, options)!;
            known.Raw = entry;
            return known;
        }
        catch (Exception e) when (MemberReader.IsContent(e))
        {
            return Unknown(entry, options, e.Message);
        }
    }

    private static XahauLedgerEntryUnknown Unknown(JsonElement entry, JsonSerializerOptions options, string? error)
    {
        XahauLedgerEntryUnknown unknown =
            MemberReader.Read<XahauLedgerEntryUnknown>(entry, options, out string? commonError);
        unknown.Raw = entry;
        unknown.DecodeError = error ?? commonError;
        return unknown;
    }

    private static string? Text(JsonElement entry, string name)
        => entry.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool IsId(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigit);
}
