using System;
using System.Text.Json;

using Xahau.Models.Common;

namespace Xahau.Json.Converters;

internal sealed class XahauAmountConverter : ValueConverter<XahauAmount>
{
    public XahauAmountConverter()
        : this(ignoreUnknown: false)
    {
    }

    public XahauAmountConverter(bool ignoreUnknown)
        : base(ignoreUnknown)
    {
    }

    protected override string[] Members { get; } = { "currency", "issuer", "value" };

    public override XahauAmount Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string drops = reader.GetString()!;
            return Make(() => XahauAmount.Drops(drops));
        }
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("An amount is a string of drops or an object of currency, issuer and value.");

        string? currency = null;
        string? issuer = null;
        string? value = null;
        while (NextMember(ref reader) is string name)
        {
            if (name == "currency")
                currency = Text(ref reader, name, currency);
            else if (name == "issuer")
                issuer = Text(ref reader, name, issuer);
            else
                value = Text(ref reader, name, value);
        }

        if (currency is null || value is null)
            throw new JsonException($"An amount object needs a {(currency is null ? "currency" : "value")}.");
        if (issuer is null)
        {
            throw new JsonException(currency == LedgerText.NativeCode
                ? "An amount of XAH is a string of drops, not an object."
                : "An amount object needs an issuer.");
        }
        return Make(() => XahauAmount.Issued(currency, issuer, value));
    }

    public override void Write(Utf8JsonWriter writer, XahauAmount value, JsonSerializerOptions options)
    {
        if (value.IsNative)
        {
            writer.WriteStringValue(value.Value);
            return;
        }
        writer.WriteStartObject();
        writer.WriteString("currency", value.Currency);
        writer.WriteString("issuer", value.Issuer);
        writer.WriteString("value", value.Value);
        writer.WriteEndObject();
    }
}
