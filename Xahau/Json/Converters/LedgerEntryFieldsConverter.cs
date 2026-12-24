using System;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Models.Metadata;

namespace Xahau.Json.Converters;

internal sealed class LedgerEntryFieldsConverter : JsonConverter<LedgerEntryFields>, IStrictShape
{
    /// <summary>
    /// Nothing here: which class the fields are of is said beside them, so <see cref="AffectedNodesConverter"/> looks
    /// into them.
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
