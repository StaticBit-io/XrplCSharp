using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Json;

namespace Xahau.Models.Methods;

/// <summary>An entry of a list in an answer.</summary>
public abstract class XahauListEntry
{
    private protected XahauListEntry()
    {
    }

    /// <summary>
    /// Why a part of the entry could not be read; <c>null</c> when all of it was. The members that could be read are there.
    /// </summary>
    [JsonIgnore]
    public string? DecodeError { get; internal set; }
}

/// <summary>Reads a list of entries so that one that cannot be read does not spoil the page.</summary>
internal sealed class XahauListConverter<T> : JsonConverter<IReadOnlyList<T>>, IStrictShape
    where T : XahauListEntry, new()
{
    public void Walk(JsonElement element, string path, UnknownMemberWalker walker)
    {
        if (element.ValueKind != JsonValueKind.Array)
            return;
        int index = 0;
        foreach (JsonElement item in element.EnumerateArray())
        {
            string place = $"{path}[{index++}]";
            T entry = Read(item, walker.Options);
            if (entry.DecodeError is string error)
                walker.Unreadable(place, error);
            walker.Walk(item, typeof(T), place);
        }
    }

    public override IReadOnlyList<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("A list is expected.");
        List<T> entries = new();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            entries.Add(Read(JsonElement.ParseValue(ref reader), options));
        return entries;
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<T> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (T entry in value)
            JsonSerializer.Serialize(writer, entry, options);
        writer.WriteEndArray();
    }

    private static T Read(JsonElement item, JsonSerializerOptions options)
    {
        if (item.ValueKind == JsonValueKind.Object)
            return item.Deserialize<T>(options)!;
        if (item.ValueKind != JsonValueKind.Object)
            return new T { DecodeError = $"An entry is an object, not a {item.ValueKind}." };
        T entry = MemberReader.Read<T>(item, options, out string? error);
        entry.DecodeError = error;
        return entry;
    }
}
