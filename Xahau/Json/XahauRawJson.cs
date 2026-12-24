using System;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;

namespace Xahau.Json;

/// <summary>
/// One JSON value as the UTF-8 text it arrived in, for a part of an answer that is read later or passed on unchanged.
/// </summary>
/// <remarks>
/// Equality compares the bytes: two texts of one value that differ in spacing or in the order of members are not
/// equal.
/// </remarks>
[DebuggerDisplay("XahauRawJson, {Utf8.Length} bytes")]
[JsonConverter(typeof(XahauRawJsonConverter))]
public readonly struct XahauRawJson : IEquatable<XahauRawJson>
{
    /// <summary>Holds a copy of a JSON value.</summary>
    /// <param name="utf8">Exactly one JSON value, or nothing.</param>
    /// <exception cref="JsonException">
    /// The reader does not take the bytes as one JSON value. It checks the structure, not that the text of strings is
    /// valid UTF-8.
    /// </exception>
    public XahauRawJson(ReadOnlyMemory<byte> utf8)
    {
        utf8 = utf8.ToArray();
        if (!utf8.IsEmpty)
        {
            Utf8JsonReader reader = new(utf8.Span);
            reader.Read();
            reader.Skip();
            // The reader itself refuses text after the value.
            reader.Read();
        }
        Utf8 = utf8;
    }

    private XahauRawJson(byte[] utf8, bool _) => Utf8 = utf8;

    /// <summary>Keeps an array that nothing else holds and that is known to be one JSON value.</summary>
    internal static XahauRawJson Own(byte[] utf8) => new(utf8, true);

    /// <summary>The text.</summary>
    public ReadOnlyMemory<byte> Utf8 { get; }

    /// <summary>Whether nothing is held.</summary>
    public bool IsEmpty => Utf8.IsEmpty;

    /// <summary>
    /// Reads the value with <see cref="XahauJsonOptions.Default"/>; <c>default</c> when nothing is held.
    /// </summary>
    /// <exception cref="JsonException">The value is not a <typeparamref name="T"/>.</exception>
    public T? Deserialize<T>() => IsEmpty ? default : JsonSerializer.Deserialize<T>(Utf8.Span, XahauJsonOptions.Default);

    /// <summary>
    /// A copy of the value that does not depend on the buffer; of kind <see cref="JsonValueKind.Undefined"/> when
    /// nothing is held.
    /// </summary>
    public JsonElement ToJsonElement()
    {
        if (IsEmpty)
            return default;
        using JsonDocument document = JsonDocument.Parse(Utf8);
        return document.RootElement.Clone();
    }

    /// <inheritdoc />
    public bool Equals(XahauRawJson other) => Utf8.Span.SequenceEqual(other.Utf8.Span);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XahauRawJson other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.AddBytes(Utf8.Span);
        return hash.ToHashCode();
    }

    /// <summary>Whether two hold the same bytes.</summary>
    public static bool operator ==(XahauRawJson left, XahauRawJson right) => left.Equals(right);

    /// <summary>Whether two hold different bytes.</summary>
    public static bool operator !=(XahauRawJson left, XahauRawJson right) => !left.Equals(right);

    /// <summary>The text; empty when nothing is held.</summary>
    public override string ToString() => Encoding.UTF8.GetString(Utf8.Span);
}
