using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Json;
using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Ledger;

/// <summary>
/// An object of the ledger, or the part of one that metadata has: the fields that every type can have. The class that is
/// read depends on <c>LedgerEntryType</c>; a type without a class of its own is read as
/// <see cref="XahauLedgerEntryUnknown"/>.
/// </summary>
/// <remarks>
/// <para>
/// Every field can be <c>null</c>: metadata leaves out fields with their default value in <c>NewFields</c>, and has only
/// the fields that changed in <c>PreviousFields</c>. There <c>null</c> means that the field is unchanged, or that the
/// object did not have it before the transaction, not that it was empty; the two cannot be told apart. A field that the
/// transaction removed is in <c>PreviousFields</c> and <c>null</c> in <c>FinalFields</c>. Metadata never has
/// <c>Indexes</c>, <c>RandomData</c> and <c>RandomDigests</c>. <c>PreviousTxnID</c> and <c>PreviousTxnLgrSeq</c> are on
/// the node itself for a changed object, and in <c>FinalFields</c> for a deleted one.
/// </para>
/// <para>
/// Read it as <see cref="XahauLedgerEntry"/> and not as one of its classes where the type is not certain: only then does
/// an object that cannot be read become an unknown one instead of an error, so that it does not spoil a page, and only
/// then are the binary forms of a node understood (<c>data</c>, <c>tx_blob</c> or <c>node_binary</c> with the bytes in
/// hex).
/// </para>
/// </remarks>
[JsonConverter(typeof(LedgerEntryConverter))]
public abstract class XahauLedgerEntry
{
    // The library has to know every class to be able to read it.
    private protected XahauLedgerEntry()
    {
    }

    /// <summary>The type; <see cref="XahauLedgerEntryType.Unknown"/> when this version of the library has no such type.</summary>
    [JsonIgnore]
    public XahauLedgerEntryType Type => XahauLedgerEntryTypes.Parse(LedgerEntryTypeName);

    /// <summary>The name of the type as the node wrote it, or its number when that is all there is.</summary>
    [JsonPropertyName("LedgerEntryType")]
    [JsonConverter(typeof(NameOrNumberConverter))]
    public string? LedgerEntryTypeName { get; init; }

    /// <summary>
    /// The id of the object, 64 hex digits. It is no field of the object: the node adds it as <c>index</c>, and it is
    /// <c>null</c> where it does not.
    /// </summary>
    [JsonPropertyName("index")]
    public string? Index { get; init; }

    /// <summary>The field <c>LedgerIndex</c>, the id again. Objects rarely hold it; see <see cref="Id"/>.</summary>
    public string? LedgerIndex { get; init; }

    /// <summary>The id of the object from <see cref="Index"/> or <see cref="LedgerIndex"/>.</summary>
    [JsonIgnore]
    public string? Id => Index ?? LedgerIndex;

    /// <summary>
    /// The flags as the number the ledger holds, with the bits this library does not know. The classes of types with
    /// flags name them in <c>EntryFlags</c>.
    /// </summary>
    public uint? Flags { get; init; }

    /// <summary>Named notes on the object, which its owner or issuer wrote with <c>SetRemarks</c>.</summary>
    [WrappedList("Remark")]
    public IReadOnlyList<Remark>? Remarks { get; init; }

    /// <summary>
    /// The object as JSON with every member it was read from, known or not. <c>null</c> when its bytes could not be
    /// decoded and when it was not read as a <see cref="XahauLedgerEntry"/>.
    /// </summary>
    [JsonIgnore]
    public JsonElement? Raw { get; internal set; }
}

/// <summary>An object that records which transaction changed it last.</summary>
public abstract class XahauThreadedEntry : XahauLedgerEntry
{
    private protected XahauThreadedEntry()
    {
    }

    /// <summary>The hash of the last transaction that changed the object.</summary>
    [JsonPropertyName("PreviousTxnID")]
    public string? PreviousTxnId { get; init; }

    /// <summary>The index of the ledger that has that transaction.</summary>
    public uint? PreviousTxnLgrSeq { get; init; }
}

/// <summary>
/// An object that this version of the library has no class for, or that it could not read. It has the common fields as
/// far as they could be read, and everything it was read from.
/// </summary>
/// <remarks>
/// <see cref="DecodeError"/> is <c>null</c> when only the class is missing, as for the types of amendments that are not
/// enabled; <see cref="XahauLedgerEntry.Raw"/> then has all fields. Otherwise it says what could not be read.
/// <para>
/// Serialized by this type, as a value declared as <see cref="XahauLedgerEntryUnknown"/>, it loses every member that has
/// no property. Serialize it as <see cref="XahauLedgerEntry"/>, or write <see cref="XahauLedgerEntry.Raw"/>.
/// </para>
/// </remarks>
public sealed class XahauLedgerEntryUnknown : XahauLedgerEntry
{
    /// <summary>The bytes in hex as they came, when the object was binary.</summary>
    [JsonIgnore]
    public string? Blob { get; internal set; }

    /// <summary>Why the object could not be read; <c>null</c> when only a class for its type is missing.</summary>
    [JsonIgnore]
    public string? DecodeError { get; internal set; }
}
