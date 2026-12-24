using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Xahau.Json;

/// <summary>
/// A converter that reads JSON objects itself, so that the serializer's contract of its type says nothing about their
/// members. Every such converter of a model implements this, or strict mode does not look inside what it reads.
/// </summary>
internal interface IStrictShape
{
    /// <summary>
    /// Reports the members of <paramref name="element"/> that the converter does not know. A converter that picks
    /// a model for the element passes it to <c>UnknownMemberWalker.Walk</c> with that type.
    /// </summary>
    void Walk(JsonElement element, string path, UnknownMemberWalker walker);
}

/// <summary>
/// Compares a JSON value with the contracts of the types it is read into and records the path of every member that
/// no contract has. The serializer has no such report of its own: it either ignores such a member or stops at the
/// first one, and a converter is not told where it is.
/// </summary>
internal sealed class UnknownMemberWalker
{
    private readonly JsonSerializerOptions _options;
    private readonly ICollection<string> _unknown;

    internal UnknownMemberWalker(JsonSerializerOptions options, ICollection<string> unknown)
    {
        _options = options;
        _unknown = unknown;
    }

    /// <summary>The options the models are read with.</summary>
    internal JsonSerializerOptions Options => _options;

    internal void Unknown(string path, string member) => _unknown.Add(Join(path, member));

    /// <summary>
    /// Records a value that a converter keeps unread instead of failing, with the reason after its path.
    /// </summary>
    internal void Unreadable(string path, string reason)
        => _unknown.Add(path.Length == 0 ? reason : $"{path}: {reason}");

    /// <summary>
    /// Looks inside the members that a type has a contract for, and passes over the others without a report.
    /// </summary>
    internal void WalkKnown(JsonElement element, Type type, string path)
        => WalkObject(element, _options.GetTypeInfo(type), path, reportUnknown: false);

    internal void Walk(JsonElement element, Type type, string path)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        // A scalar has no members, whatever reads it, and the raw type keeps all it is given.
        if (element.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array) || type == typeof(XahauRawJson))
            return;

        JsonConverter converter = _options.GetConverter(type);
        if (converter is IStrictShape shape)
        {
            shape.Walk(element, path, this);
            return;
        }
        // The serializer's own converters either follow the contract of the type or keep everything.
        if (converter.GetType().Assembly != typeof(JsonSerializer).Assembly)
            throw CannotLook(converter.GetType(), path);

        JsonTypeInfo info = _options.GetTypeInfo(type);
        if (info.Kind == JsonTypeInfoKind.Object && element.ValueKind == JsonValueKind.Object)
        {
            WalkObject(element, info, path);
        }
        else if (info.Kind == JsonTypeInfoKind.Enumerable && element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
                Walk(item, info.ElementType!, $"{path}[{index++}]");
        }
        else if (info.Kind == JsonTypeInfoKind.Dictionary && element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty entry in element.EnumerateObject())
                Walk(entry.Value, info.ElementType!, Join(path, entry.Name));
        }
        // No contract to compare with, and not a type that keeps everything. A scalar given an object is left to
        // the reader, which refuses it.
        else if (info.Kind == JsonTypeInfoKind.None && CanHaveMembers(type))
        {
            throw CannotLook(converter.GetType(), path);
        }
    }

    private void WalkObject(JsonElement element, JsonTypeInfo info, string path, bool reportUnknown = true)
    {
        Dictionary<string, JsonPropertyInfo> properties = new(StringComparer.Ordinal);
        foreach (JsonPropertyInfo property in info.Properties)
        {
            // A property that nothing can be put into does not keep the member.
            if (!property.IsExtensionData && (property.Set is not null || property.AssociatedParameter is not null))
                properties[property.Name] = property;
        }

        foreach (JsonProperty member in element.EnumerateObject())
        {
            if (!properties.TryGetValue(member.Name, out JsonPropertyInfo? property))
            {
                if (reportUnknown)
                    Unknown(path, member.Name);
            }
            else if (member.Value.ValueKind != JsonValueKind.Null)
                WalkProperty(member.Value, property, Join(path, member.Name));
        }
    }

    private void WalkProperty(JsonElement element, JsonPropertyInfo property, string path)
    {
        JsonConverter? converter = property.CustomConverter;
        if (converter is null)
        {
            Walk(element, property.PropertyType, path);
            return;
        }

        if (converter is JsonConverterFactory factory)
            converter = factory.CreateConverter(property.PropertyType, _options)!;
        // Before the check for scalars: a string can hold an object in hex.
        if (converter is IStrictShape shape)
        {
            shape.Walk(element, path, this);
            return;
        }
        if (element.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            return;
        // For a nullable value type the serializer wraps the converter that the attribute names.
        object[]? named = property.AttributeProvider?.GetCustomAttributes(typeof(JsonConverterAttribute), inherit: false);
        Type? declared = named is [JsonConverterAttribute attribute, ..] ? attribute.ConverterType : null;
        throw CannotLook(declared ?? converter.GetType(), path);
    }

    private static InvalidOperationException CannotLook(Type converter, string path)
        => new(
            $"Strict mode cannot look into what {converter.Name} reads at '{path}': a converter of an object or array "
                + "must implement IStrictShape.");

    /// <summary>Types that keep whatever they are given.</summary>
    private static bool IsOpaque(Type type)
        => type == typeof(object) || type == typeof(JsonElement) || type == typeof(JsonDocument)
            || typeof(JsonNode).IsAssignableFrom(type);

    private static string Join(string path, string member) => path.Length == 0 ? member : path + "." + member;

    internal static bool CanHaveMembers(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return !type.IsPrimitive && !type.IsEnum && type != typeof(string) && type != typeof(decimal)
            && !IsOpaque(type);
    }
}

/// <summary>
/// Stands for every type at the outermost level of a deserialization: walks the value, then reads it with options that
/// do not have this factory, so that nothing below is walked twice.
/// </summary>
internal sealed class StrictConverterFactory : JsonConverterFactory
{
    private readonly JsonSerializerOptions _reading;
    private readonly UnknownMemberWalker _walker;

    internal StrictConverterFactory(JsonSerializerOptions reading, ICollection<string> unknown)
    {
        _reading = reading;
        _walker = new UnknownMemberWalker(reading, unknown);
    }

    public override bool CanConvert(Type typeToConvert) => UnknownMemberWalker.CanHaveMembers(typeToConvert);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
        => (JsonConverter)Activator.CreateInstance(
            typeof(StrictConverter<>).MakeGenericType(typeToConvert), _reading, _walker)!;

    private sealed class StrictConverter<T> : JsonConverter<T>
    {
        private readonly JsonSerializerOptions _reading;
        private readonly UnknownMemberWalker _walker;

        public StrictConverter(JsonSerializerOptions reading, UnknownMemberWalker walker)
        {
            _reading = reading;
            _walker = walker;
        }

        public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using JsonDocument document = JsonDocument.ParseValue(ref reader);
            _walker.Walk(document.RootElement, typeof(T), "");
            return document.RootElement.Deserialize<T>(_reading);
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            => JsonSerializer.Serialize(writer, value, _reading);
    }
}
