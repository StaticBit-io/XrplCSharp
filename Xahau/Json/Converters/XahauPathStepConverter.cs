using System;
using System.Text.Json;

using Xahau.Models.Common;

namespace Xahau.Json.Converters;

internal sealed class XahauPathStepConverter : ValueConverter<XahauPathStep>
{
    public XahauPathStepConverter()
        : this(ignoreUnknown: false)
    {
    }

    public XahauPathStepConverter(bool ignoreUnknown)
        : base(ignoreUnknown)
    {
    }

    protected override string[] Members { get; } = { "account", "currency", "issuer", "type" };

    public override XahauPathStep Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("A path step is an object.");

        string? account = null;
        string? currency = null;
        string? issuer = null;
        int? type = null;
        while (NextMember(ref reader) is string name)
        {
            if (name == "account")
                account = Text(ref reader, name, account);
            else if (name == "currency")
                currency = Text(ref reader, name, currency);
            else if (name == "issuer")
                issuer = Text(ref reader, name, issuer);
            else if (type is null && reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int number))
                type = number;
            else
                throw new JsonException("The member 'type' must be one whole number.");
        }

        return Make(() => XahauPathStep.Make(account, currency, issuer, type));
    }

    public override void Write(Utf8JsonWriter writer, XahauPathStep value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        if (value.Account is not null)
            writer.WriteString("account", value.Account);
        if (value.Currency is not null)
            writer.WriteString("currency", value.Currency);
        if (value.Issuer is not null)
            writer.WriteString("issuer", value.Issuer);
        if (value.WritesType)
            writer.WriteNumber("type", value.Type);
        writer.WriteEndObject();
    }
}
