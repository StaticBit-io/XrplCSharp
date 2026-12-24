using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xahau.Models.Transactions;
using Xahau.Utils;

namespace Xahau.Json;

/// <summary>
/// Reads a transaction in any form that a node sends one in, and never fails because of what is in it: what cannot be
/// read becomes a <see cref="XahauTransactionUnknown"/>, so that the rest of a ledger or page stays readable.
/// </summary>
internal sealed class TransactionReader
{
    /// <summary>The members in which a node puts a transaction, with what belongs to it around them.</summary>
    private static readonly string[] Holders = { "tx_json", "tx_blob", "tx", "transaction" };

    private const string TypeMember = "TransactionType";

    private readonly IReadOnlyDictionary<XahauTransactionType, Type> _models;

    internal TransactionReader(IReadOnlyDictionary<XahauTransactionType, Type> models) => _models = models;

    /// <summary>The reader with the classes of this library.</summary>
    internal static TransactionReader Default { get; } = new(TransactionModels.All);

    internal XahauTransactionResponse Read(JsonElement received, JsonSerializerOptions options)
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
                : new XahauTransactionUnknown { Raw = received, DecodeError = e.Message };
        }
    }

    private XahauTransactionResponse ReadForm(JsonElement received, JsonSerializerOptions options)
    {
        if (received.ValueKind == JsonValueKind.String && IsHash(received.GetString()!))
        {
            return new XahauTransactionUnknown
            {
                Hash = received.GetString(),
                Raw = received,
                DecodeError = "The node sent only the hash of the transaction.",
            };
        }
        if (received.ValueKind != JsonValueKind.Object)
        {
            return new XahauTransactionUnknown
            {
                Raw = received,
                DecodeError = $"A transaction is an object, not a {received.ValueKind}.",
            };
        }
        if (received.TryGetProperty(TypeMember, out _))
            return ReadFields(received, options);

        foreach (string holder in Holders)
        {
            if (!received.TryGetProperty(holder, out JsonElement held))
                continue;
            if (held.ValueKind == JsonValueKind.Object)
                return ReadFields(Merge(held, received, null), options);
            if (held.ValueKind == JsonValueKind.String)
                return ReadBlob(held.GetString()!, received, options);
        }
        return ReadFields(received, options);
    }

    /// <summary>Reads the bytes of a transaction.</summary>
    /// <param name="blob">The bytes in hex.</param>
    /// <param name="around">The object that the node put them in, if there is one.</param>
    /// <param name="options">The options to read with.</param>
    internal XahauTransactionResponse ReadBlob(string blob, JsonElement? around, JsonSerializerOptions options)
    {
        JsonObject? fields = XahauBinary.DecodeTransaction(blob, out string? error);
        string? hash = XahauBinary.TransactionHash(blob);
        if (error is null
            && around is JsonElement holder
            && holder.TryGetProperty("hash", out JsonElement stated)
            && stated.ValueKind == JsonValueKind.String
            && !string.Equals(stated.GetString(), hash, StringComparison.OrdinalIgnoreCase))
        {
            // Bytes that were cut between two fields still decode. This is what tells.
            error = $"The bytes have the hash {hash}, but the node says {stated.GetString()}.";
        }

        JsonObject known = fields ?? new JsonObject { [TypeMember] = XahauBinary.TransactionTypeName(blob) };
        JsonElement transaction = Merge(JsonSerializer.SerializeToElement(known), around, hash);
        XahauTransactionResponse result =
            error is null ? ReadFields(transaction, options) : Unknown(transaction, options, error);
        if (result is XahauTransactionUnknown unknown)
        {
            unknown.Blob = blob;
            if (fields is null)
                unknown.Raw = null;
        }
        return result;
    }

    /// <summary>Reads an object that has the fields and what the node adds side by side.</summary>
    private XahauTransactionResponse ReadFields(JsonElement transaction, JsonSerializerOptions options)
    {
        string? name = transaction.TryGetProperty(TypeMember, out JsonElement type) && type.ValueKind == JsonValueKind.String
            ? type.GetString()
            : null;
        if (!_models.TryGetValue(XahauTransactionTypes.Parse(name), out Type? model))
            return Unknown(transaction, options, type.ValueKind == JsonValueKind.Undefined ? "There is no transaction type." : null);
        try
        {
            XahauTransactionResponse known = (XahauTransactionResponse)transaction.Deserialize(model, options)!;
            known.Raw = transaction;
            return known;
        }
        catch (Exception e) when (MemberReader.IsContent(e))
        {
            return Unknown(transaction, options, e.Message);
        }
    }

    private static XahauTransactionUnknown Unknown(JsonElement transaction, JsonSerializerOptions options, string? error)
    {
        XahauTransactionUnknown unknown =
            MemberReader.Read<XahauTransactionUnknown>(transaction, options, out string? commonError);
        unknown.Raw = transaction;
        unknown.DecodeError = error ?? commonError;
        return unknown;
    }

    /// <summary>
    /// One object with the members of the transaction and those around it, which have other names. Where both have one,
    /// such as <c>ledger_index</c>, they say the same.
    /// </summary>
    private static JsonElement Merge(JsonElement transaction, JsonElement? around, string? hash)
        => MemberReader.Object(writer =>
        {
            HashSet<string> names = new(Holders, StringComparer.Ordinal);
            foreach (JsonProperty member in transaction.EnumerateObject())
            {
                names.Add(member.Name);
                member.WriteTo(writer);
            }
            if (around is JsonElement holder)
            {
                foreach (JsonProperty member in holder.EnumerateObject().Where(member => names.Add(member.Name)))
                    member.WriteTo(writer);
            }
            if (hash is not null && names.Add("hash"))
                writer.WriteString("hash", hash);
        });

    internal static bool IsHash(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigit);
}
