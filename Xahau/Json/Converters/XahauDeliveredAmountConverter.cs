using System;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Json.Converters;

internal sealed class XahauDeliveredAmountConverter : JsonConverter<XahauDeliveredAmount>, IStrictShape
{
    private readonly XahauAmountConverter _amount;

    public XahauDeliveredAmountConverter()
        : this(ignoreUnknown: false)
    {
    }

    public XahauDeliveredAmountConverter(bool ignoreUnknown) => _amount = new XahauAmountConverter(ignoreUnknown);

    public void Walk(JsonElement element, string path, UnknownMemberWalker walker) => _amount.Walk(element, path, walker);

    public override XahauDeliveredAmount Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType == JsonTokenType.String && reader.ValueTextEquals(XahauDeliveredAmount.UnavailableText)
            ? XahauDeliveredAmount.Unavailable
            : XahauDeliveredAmount.Of(_amount.Read(ref reader, typeof(XahauAmount), options));

    public override void Write(Utf8JsonWriter writer, XahauDeliveredAmount value, JsonSerializerOptions options)
    {
        if (value.Amount is XahauAmount amount)
            _amount.Write(writer, amount, options);
        else
            writer.WriteStringValue(XahauDeliveredAmount.UnavailableText);
    }
}
