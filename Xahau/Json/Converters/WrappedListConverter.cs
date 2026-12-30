using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xahau.Json.Converters;

/// <summary>
/// For a list whose elements the network wraps in an object with one member that is always the same, such as
/// <c>"Memos": [{"Memo": {...}}]</c>. The property is an <c>IReadOnlyList</c> of what is inside.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class WrappedListAttribute : JsonConverterAttribute
{
    /// <param name="name">The name of the member.</param>
    internal WrappedListAttribute(string name) => Name = name;

    /// <summary>The name of the member that wraps each element.</summary>
    internal string Name { get; }

    public override JsonConverter CreateConverter(Type typeToConvert)
    {
        if (!typeToConvert.IsGenericType || typeToConvert.GetGenericTypeDefinition() != typeof(IReadOnlyList<>))
            throw new InvalidOperationException($"A property with [WrappedList(\"{Name}\")] must be an IReadOnlyList.");
        return (JsonConverter)Activator.CreateInstance(
            typeof(WrappedListConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()), Name)!;
    }
}

internal sealed class WrappedListConverter<T> : JsonConverter<IReadOnlyList<T>>, IStrictShape
    where T : class
{
    private readonly string _name;

    public WrappedListConverter(string name) => _name = name;

    public void Walk(JsonElement element, string path, UnknownMemberWalker walker)
    {
        if (element.ValueKind != JsonValueKind.Array)
            return;
        int index = 0;
        foreach (JsonElement item in element.EnumerateArray())
        {
            string place = $"{path}[{index++}]";
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            foreach (JsonProperty member in item.EnumerateObject())
            {
                if (member.NameEquals(_name))
                    walker.Walk(member.Value, typeof(T), $"{place}.{_name}");
                else
                    walker.Unknown(place, member.Name);
            }
        }
    }

    public override IReadOnlyList<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw NotWrapped();
        List<T> items = new();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
                throw NotWrapped();
            T? item = null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                bool wanted = reader.ValueTextEquals(_name);
                reader.Read();
                if (!wanted)
                    reader.Skip();
                else if (item is null)
                    item = JsonSerializer.Deserialize<T>(ref reader, options);
                else
                    throw new JsonException($"The member '{_name}' is there twice.");
            }
            items.Add(item ?? throw NotWrapped());
        }
        return items;
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<T> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (T item in value)
        {
            writer.WriteStartObject();
            writer.WritePropertyName(_name);
            JsonSerializer.Serialize(writer, item, options);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private JsonException NotWrapped() => new($"An array of objects with the member '{_name}' is expected.");
}
