using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xahau.Json.Converters;

/// <summary>
/// A 64-bit number as the network writes it in JSON: a string of hex digits, from the node without leading zeros and
/// from the codec with them. It is written as the node does.
/// </summary>
internal class HexUInt64Converter : JsonConverter<ulong>
{
    public override ulong Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => ReadHex(ref reader);

    public override void Write(Utf8JsonWriter writer, ulong value, JsonSerializerOptions options)
        => WriteHex(writer, value);

    internal static ulong ReadHex(ref Utf8JsonReader reader)
        => reader.TokenType == JsonTokenType.String
            && ulong.TryParse(
                reader.GetString(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong value)
                    ? value
                    : throw new JsonException("A 64-bit number is a string of 1 to 16 hex digits.");

    internal static void WriteHex(Utf8JsonWriter writer, ulong value)
        => writer.WriteStringValue(value.ToString("x", CultureInfo.InvariantCulture));
}

/// <summary>
/// The code a hook returned. The node stores the top bit as the sign and the rest as the magnitude
/// (<c>finalizeHookResult</c> in <c>applyHook.cpp</c>), so that -5 is <c>8000000000000005</c>.
/// </summary>
internal sealed class HookReturnCodeConverter : JsonConverter<long>
{
    private const ulong Sign = 0x8000_0000_0000_0000;

    public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ulong stored = HexUInt64Converter.ReadHex(ref reader);
        long magnitude = (long)(stored & ~Sign);
        return (stored & Sign) == 0 ? magnitude : -magnitude;
    }

    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options)
        // The sum wraps around to 0 for long.MinValue, which has no magnitude in 63 bits. The node's sum does too.
        => HexUInt64Converter.WriteHex(writer, value >= 0 ? (ulong)value : unchecked(Sign + (ulong)-value));
}

/// <summary>Bytes as a string of hex digits.</summary>
internal sealed class HexBytesConverter : JsonConverter<byte[]>
{
    public override byte[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException("Bytes are a string of hex digits.");
        try
        {
            return Convert.FromHexString(reader.GetString()!);
        }
        catch (FormatException error)
        {
            throw new JsonException("Bytes are a string of hex digits.", error);
        }
    }

    public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options)
        => writer.WriteStringValue(Convert.ToHexString(value));
}

/// <summary>
/// The name of a type or result. The node writes the number of one that it has no name for, and this keeps its digits.
/// </summary>
internal sealed class NameOrNumberConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString()!,
            JsonTokenType.Number when reader.TryGetInt32(out int number) => number.ToString(CultureInfo.InvariantCulture),
            _ => throw new JsonException("A name, or a number for what has no name, is expected."),
        };

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        // No name of the protocol is made of digits.
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
            writer.WriteNumberValue(number);
        else
            writer.WriteStringValue(value);
    }
}
