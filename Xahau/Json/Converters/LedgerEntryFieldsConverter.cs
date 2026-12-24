using System;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Models.Metadata;

namespace Xahau.Json.Converters;

internal sealed class LedgerEntryFieldsConverter : JsonConverter<LedgerEntryFields>, IStrictShape
{
    /// <summary>
    /// Everything is kept, so nothing is unknown yet. The models of ledger objects will be able to tell, by the
    /// <c>LedgerEntryType</c> next to the fields.
    /// </summary>
    public void Walk(JsonElement element, string path, UnknownMemberWalker walker)
    {
    }

    public override LedgerEntryFields Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType == JsonTokenType.StartObject
            ? new LedgerEntryFields(JsonElement.ParseValue(ref reader))
            : throw new JsonException("The fields of a ledger object are an object.");

    public override void Write(Utf8JsonWriter writer, LedgerEntryFields value, JsonSerializerOptions options)
        => value.Json.WriteTo(writer);
}
