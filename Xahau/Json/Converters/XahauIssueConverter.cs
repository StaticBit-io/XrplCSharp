using System;
using System.Text.Json;

using Xahau.Models.Common;

namespace Xahau.Json.Converters;

internal sealed class XahauIssueConverter : ValueConverter<XahauIssue>
{
    public XahauIssueConverter()
        : this(ignoreUnknown: false)
    {
    }

    public XahauIssueConverter(bool ignoreUnknown)
        : base(ignoreUnknown)
    {
    }

    protected override string[] Members { get; } = { "currency", "issuer" };

    public override XahauIssue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("An issue is an object of currency and, for a token, issuer.");

        string? currency = null;
        string? issuer = null;
        while (NextMember(ref reader) is string name)
        {
            if (name == "currency")
                currency = Text(ref reader, name, currency);
            else
                issuer = Text(ref reader, name, issuer);
        }

        if (currency is null)
            throw new JsonException("An issue needs a currency.");
        return Make(() => XahauIssue.Read(currency, issuer));
    }

    public override void Write(Utf8JsonWriter writer, XahauIssue value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("currency", value.Currency);
        if (value.Issuer is not null)
            writer.WriteString("issuer", value.Issuer);
        writer.WriteEndObject();
    }
}
