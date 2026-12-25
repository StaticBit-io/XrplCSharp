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

/// <summary>A signed number of 32 bits that the node writes as an unsigned one (<c>NetworkOPs.cpp</c>).</summary>
internal sealed class SignedOffsetConverter : JsonConverter<long>
{
    public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        long value = reader.GetInt64();
        return value is > int.MaxValue and <= uint.MaxValue ? unchecked((int)(uint)value) : value;
    }

    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options)
        => writer.WriteNumberValue(value);
}
