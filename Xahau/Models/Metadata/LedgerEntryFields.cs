using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Json;
using Xahau.Json.Converters;
using Xahau.Models.Ledger;

namespace Xahau.Models.Metadata;

/// <summary>
/// Fields of a ledger object in metadata. They are rarely all of its fields: metadata leaves out defaults, and of the
/// earlier values it has only those that changed.
/// </summary>
/// <remarks>
/// <para>
/// A field that is missing in <c>PreviousFields</c> was not changed, or was not there before: the two cannot be told
/// apart. A field that the transaction removed is in <c>PreviousFields</c> and missing in <c>FinalFields</c>.
/// </para>
/// <para>
/// Some fields are never here, whether they changed or not: <c>Indexes</c> of a directory, <c>RandomData</c> and
/// <c>RandomDigests</c> of the <c>Random</c> object.
/// </para>
/// <para>
/// <c>PreviousTxnID</c> and <c>PreviousTxnLgrSeq</c> stand on the node itself for a changed object, and in
/// <c>FinalFields</c> for a deleted one.
/// </para>
/// </remarks>
[JsonConverter(typeof(LedgerEntryFieldsConverter))]
public sealed class LedgerEntryFields
{
    private XahauLedgerEntry? _entry;

    internal LedgerEntryFields(JsonElement json) => Json = json;

    /// <summary>The type of the object, which the node has next to the fields.</summary>
    internal string? EntryTypeName { get; set; }

    /// <summary>The id of the object, which the node has there too.</summary>
    internal string? EntryIndex { get; set; }

    /// <summary>
    /// The fields as the class of the type of the object, such as <c>AccountRootEntry</c>, with its
    /// <c>LedgerEntryType</c> and id put in. A field that is not there is <c>null</c>. For a type without a class, and
    /// for fields that cannot be read, it is <see cref="XahauLedgerEntryUnknown"/>; it never fails. Fields read on their
    /// own, outside a node of metadata, have no type to go by.
    /// </summary>
    public XahauLedgerEntry Entry
        => _entry ??= LedgerEntryReader.Default.ReadPart(Json, EntryTypeName, EntryIndex, XahauJsonOptions.Default);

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
