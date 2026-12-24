using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Models.Metadata;
using Xahau.Utils;

namespace Xahau.Json.Converters;

/// <summary>
/// Reads metadata, which is an object, or a string of its bytes in hex. It never fails because of what is in it, so that
/// a transaction stays readable without its metadata. A property names this converter; the type itself does not, because
/// the converter reads it by its contract.
/// </summary>
internal sealed class MetadataConverter : JsonConverter<XahauTransactionMetadata>, IStrictShape
{
    public void Walk(JsonElement element, string path, UnknownMemberWalker walker)
    {
        XahauTransactionMetadata metadata = Read(element, walker.Options, out JsonElement? fields);
        if (metadata.DecodeError is string error)
            walker.Unreadable(path, error);
        if (fields is JsonElement members)
            walker.Walk(members, typeof(XahauTransactionMetadata), path);
    }

    public override XahauTransactionMetadata Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => Read(JsonElement.ParseValue(ref reader), options, out _);

    public override void Write(Utf8JsonWriter writer, XahauTransactionMetadata value, JsonSerializerOptions options)
    {
        if (value.Raw is JsonElement raw)
            raw.WriteTo(writer);
        else if (value.DecodeError is not null && value.Blob is not null)
            writer.WriteStringValue(value.Blob);
        else
            JsonSerializer.Serialize(writer, value, options);
    }

    /// <param name="received">What the node sent.</param>
    /// <param name="options">The options to read with.</param>
    /// <param name="fields">The object that was read, decoded if need be; <c>null</c> when there is none.</param>
    private static XahauTransactionMetadata Read(JsonElement received, JsonSerializerOptions options, out JsonElement? fields)
    {
        string? blob = null;
        fields = null;
        if (received.ValueKind == JsonValueKind.Object)
        {
            fields = received;
        }
        else if (received.ValueKind == JsonValueKind.String)
        {
            string? undecoded;
            try
            {
                blob = received.GetString()!;
                JsonObject? decoded = XahauBinary.Decode(blob, out undecoded);
                fields = decoded is null ? null : JsonSerializer.SerializeToElement(decoded);
            }
            catch (InvalidOperationException e)
            {
                // A string with half of a surrogate pair is no text.
                undecoded = e.Message;
            }
            if (fields is null)
                return new XahauTransactionMetadata { Blob = blob, DecodeError = undecoded };
        }
        else
        {
            return new XahauTransactionMetadata
            {
                Raw = received,
                DecodeError = $"Metadata is an object or a string, not a {received.ValueKind}.",
            };
        }

        XahauTransactionMetadata metadata =
            MemberReader.Read<XahauTransactionMetadata>(fields.Value, options, out string? error);
        metadata.Blob = blob;
        metadata.DecodeError = error;
        metadata.Raw = error is null ? null : fields;
        return metadata;
    }
}
