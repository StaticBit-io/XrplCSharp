using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xahau.Models.Methods;

/// <summary>A member that is a number in one case and a word in another, kept as text.</summary>
internal sealed class ScalarTextConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString()!,
            JsonTokenType.Number when reader.TryGetInt64(out long number) => number.ToString(CultureInfo.InvariantCulture),
            _ => throw new JsonException("A string or a whole number is expected."),
        };

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        => writer.WriteStringValue(value);
}
