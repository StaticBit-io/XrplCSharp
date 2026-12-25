using System;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Models.Ledger;

namespace Xahau.Json.Converters;

/// <summary>
/// Reads a ledger object into the class of its type. The rules are in <see cref="LedgerEntryReader"/>, the classes in
/// <see cref="LedgerEntryModels"/>.
/// </summary>
internal sealed class LedgerEntryConverter : JsonConverter<XahauLedgerEntry>, IStrictShape
{
    private readonly LedgerEntryReader _reader = LedgerEntryReader.Default;

    /// <summary>A type without a class and an object that cannot be read are reported too: reading hides both.</summary>
    public void Walk(JsonElement element, string path, UnknownMemberWalker walker)
    {
        XahauLedgerEntry entry = _reader.Read(element, walker.Options);
        // The members of what was read, which for the binary forms are not those of the element.
        if (entry.Raw is JsonElement { ValueKind: JsonValueKind.Object } fields)
            Report(entry, fields, path, walker);
        else if (entry is XahauLedgerEntryUnknown { DecodeError: string error })
            walker.Unreadable(path, error);
    }

    /// <summary>Reports what is unknown in the fields that metadata has of an object.</summary>
    internal static void WalkPart(JsonElement fields, string? typeName, string path, UnknownMemberWalker walker)
        => Report(LedgerEntryReader.Default.ReadPart(fields, typeName, null, walker.Options), fields, path, walker);

    /// <summary>Reports a type without a class, for an object of which nothing but the type is there.</summary>
    internal static void WalkType(string? typeName, string path, UnknownMemberWalker walker)
    {
        if (typeName is null)
            walker.Unreadable(path, "There is no ledger entry type.");
        else if (!LedgerEntryReader.Default.HasClass(typeName))
            walker.Unknown(path, $"LedgerEntryType={typeName}");
    }

    private static void Report(XahauLedgerEntry entry, JsonElement fields, string path, UnknownMemberWalker walker)
    {
        if (entry is not XahauLedgerEntryUnknown unknown)
        {
            walker.Walk(fields, entry.GetType(), path);
            return;
        }
        if (unknown.DecodeError is string error)
            walker.Unreadable(path, error);
        else
            walker.Unknown(path, $"LedgerEntryType={unknown.LedgerEntryTypeName}");
        // The fields of the missing class would all be reported, which says nothing beyond the type.
        walker.WalkKnown(fields, typeof(XahauLedgerEntryUnknown), path);
    }

    public override XahauLedgerEntry Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => _reader.Read(JsonElement.ParseValue(ref reader), options);

    public override void Write(Utf8JsonWriter writer, XahauLedgerEntry value, JsonSerializerOptions options)
    {
        if (value is not XahauLedgerEntryUnknown unknown)
        {
            JsonSerializer.Serialize(writer, value, value.GetType(), options);
            return;
        }
        if (unknown.Raw is JsonElement raw)
        {
            raw.WriteTo(writer);
            return;
        }

        // The form in which ledger_data sends bytes, so that this can be read again.
        writer.WriteStartObject();
        if (unknown.Blob is not null)
            writer.WriteString("data", unknown.Blob);
        foreach (JsonProperty member in JsonSerializer.SerializeToElement(unknown, options).EnumerateObject())
            member.WriteTo(writer);
        writer.WriteEndObject();
    }
}
