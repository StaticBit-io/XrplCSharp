using System;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xahau.Json.Converters;

internal sealed class XahauRawJsonConverter : JsonConverter<XahauRawJson>
{
    public override XahauRawJson Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        return new XahauRawJson(Encoding.UTF8.GetBytes(document.RootElement.GetRawText()));
    }

    public override void Write(Utf8JsonWriter writer, XahauRawJson value, JsonSerializerOptions options)
    {
        if (value.IsEmpty)
            writer.WriteNullValue();
        else
            writer.WriteRawValue(value.Utf8.Span, skipInputValidation: true);
    }
}
