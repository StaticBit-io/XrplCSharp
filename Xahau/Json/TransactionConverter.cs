using System;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Models.Transactions;

namespace Xahau.Json;

/// <summary>
/// Reads a transaction into the class of its type. The rules are in <see cref="TransactionReader"/>, the classes in
/// <see cref="TransactionModels"/>.
/// </summary>
internal sealed class TransactionConverter : JsonConverter<XahauTransactionResponse>, IStrictShape
{
    private readonly TransactionReader _reader;

    public TransactionConverter() : this(TransactionReader.Default)
    {
    }

    internal TransactionConverter(TransactionReader reader) => _reader = reader;

    /// <summary>
    /// A type without a class and a transaction that cannot be read are reported too: reading hides both, so nothing
    /// else would show them.
    /// </summary>
    public void Walk(JsonElement element, string path, UnknownMemberWalker walker)
    {
        // A list of a ledger that was not asked to expand has hashes: a known form, with nothing to report.
        if (element.ValueKind == JsonValueKind.String && TransactionReader.IsHash(element.GetString()!))
            return;

        XahauTransactionResponse transaction = _reader.Read(element, walker.Options);
        XahauTransactionUnknown? unknown = transaction as XahauTransactionUnknown;
        if (unknown?.DecodeError is string error)
            walker.Unreadable(path, error);
        else if (unknown is not null)
            walker.Unknown(path, $"TransactionType={unknown.TransactionTypeName}");

        if (transaction.Raw is not JsonElement { ValueKind: JsonValueKind.Object } fields)
            return;
        // The fields of the missing class would all be reported, which says nothing beyond the type.
        if (unknown is not null)
            walker.WalkKnown(fields, typeof(XahauTransactionUnknown), path);
        else
            walker.Walk(fields, transaction.GetType(), path);
    }

    public override XahauTransactionResponse Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => _reader.Read(JsonElement.ParseValue(ref reader), options);

    public override void Write(Utf8JsonWriter writer, XahauTransactionResponse value, JsonSerializerOptions options)
    {
        if (value is not XahauTransactionUnknown unknown)
        {
            JsonSerializer.Serialize(writer, value, value.GetType(), options);
            return;
        }
        if (unknown.Raw is JsonElement raw)
        {
            raw.WriteTo(writer);
            return;
        }

        // The form in which a node sends bytes, so that this can be read again.
        writer.WriteStartObject();
        if (unknown.Blob is not null)
            writer.WriteString("tx_blob", unknown.Blob);
        foreach (JsonProperty member in JsonSerializer.SerializeToElement(unknown, options).EnumerateObject())
            member.WriteTo(writer);
        writer.WriteEndObject();
    }
}
