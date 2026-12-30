using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text.Json;

namespace Xahau.Json;

/// <summary>Reads an object even if some of its members cannot be read.</summary>
internal static class MemberReader
{
    /// <summary>
    /// Reads an object; when that fails, reads it again without the members that cannot be read on their own.
    /// </summary>
    /// <param name="element">A JSON object.</param>
    /// <param name="options">Options with which <typeparamref name="T"/> has a contract and no converter of its own.</param>
    /// <param name="error">Why the whole object could not be read, or <c>null</c>.</param>
    internal static T Read<T>(JsonElement element, JsonSerializerOptions options, out string? error)
        where T : class, new()
    {
        try
        {
            error = null;
            return element.Deserialize<T>(options) ?? new T();
        }
        catch (Exception e) when (IsContent(e))
        {
            error = e.Message;
        }

        HashSet<string> names = new(StringComparer.Ordinal);
        List<JsonProperty> readable = new();
        foreach (JsonProperty member in element.EnumerateObject())
        {
            try
            {
                if (names.Add(member.Name))
                {
                    Object(new[] { member }).Deserialize<T>(options);
                    readable.Add(member);
                }
            }
            catch (Exception e) when (IsContent(e))
            {
                // The error of the whole object already tells about the first of these.
            }
        }
        try
        {
            return Object(readable).Deserialize<T>(options) ?? new T();
        }
        catch (Exception e) when (IsContent(e))
        {
            return new T();
        }
    }

    /// <summary>
    /// Whether an error can come from what was read. The serializer and the codec throw many types for content, also
    /// <see cref="InvalidOperationException"/> for a string that is no text; only the state of the process is no content.
    /// </summary>
    internal static bool IsContent(Exception error) => error is not (OutOfMemoryException or OperationCanceledException);

    /// <summary>
    /// Whether the name or the text at the reader is this one. The reader throws for one with half of a surrogate pair in it, which
    /// is none that is looked for.
    /// </summary>
    internal static bool Is(ref Utf8JsonReader reader, ReadOnlySpan<byte> text)
    {
        try
        {
            return reader.ValueTextEquals(text);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>An object of its own with these members.</summary>
    internal static JsonElement Object(IEnumerable<JsonProperty> members)
        => Object(writer =>
        {
            foreach (JsonProperty member in members)
                member.WriteTo(writer);
        });

    /// <summary>An object of its own with the members that <paramref name="write"/> writes.</summary>
    internal static JsonElement Object(Action<Utf8JsonWriter> write)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }
        Utf8JsonReader reader = new(buffer.WrittenSpan);
        return JsonElement.ParseValue(ref reader);
    }
}
