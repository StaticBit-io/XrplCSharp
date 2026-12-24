using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Json;
using Xahau.Json.Converters;

namespace Xahau.Models.Metadata;

/// <summary>
/// Fields of a ledger object in metadata. They are rarely all of its fields: metadata leaves out defaults, and of the
/// earlier values it has only those that changed.
/// </summary>
[JsonConverter(typeof(LedgerEntryFieldsConverter))]
public sealed class LedgerEntryFields
{
    internal LedgerEntryFields(JsonElement json) => Json = json;

    /// <summary>The fields as a JSON object, as the node or the bytes give them.</summary>
    public JsonElement Json { get; }

    /// <summary>Whether a field is there.</summary>
    /// <param name="name">Its name, such as <c>Balance</c>.</param>
    public bool Contains(string name) => Json.TryGetProperty(name, out _);

    /// <summary>Reads one field.</summary>
    /// <param name="name">Its name, such as <c>Balance</c>.</param>
    /// <typeparam name="T">What to read it as, such as <c>XahauAmount</c>.</typeparam>
    /// <returns>The value, or the default of the type when the field is not there.</returns>
    /// <exception cref="JsonException">The field is not a <typeparamref name="T"/>.</exception>
    public T? Get<T>(string name)
        => Json.TryGetProperty(name, out JsonElement value) ? value.Deserialize<T>(XahauJsonOptions.Default) : default;

    /// <summary>The JSON text.</summary>
    public override string ToString() => Json.GetRawText();
}
