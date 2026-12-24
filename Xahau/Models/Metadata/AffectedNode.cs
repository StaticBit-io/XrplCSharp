using System.Text.Json.Serialization;

using Xahau.Json.Converters;

namespace Xahau.Models.Metadata;

/// <summary>What happened to a ledger object.</summary>
public enum AffectedNodeKind
{
    /// <summary>Something that this version of the library does not know.</summary>
    Unknown,

    /// <summary>It was created.</summary>
    Created,

    /// <summary>It was changed, or only touched.</summary>
    Modified,

    /// <summary>It was deleted.</summary>
    Deleted,
}

/// <summary>A ledger object that a transaction created, changed or deleted.</summary>
public sealed class AffectedNode
{
    // In JSON one of three members says what happened and holds the rest.
    [JsonInclude]
    [JsonPropertyName("CreatedNode")]
    internal AffectedNodeBody? Created { get; init; }

    [JsonInclude]
    [JsonPropertyName("ModifiedNode")]
    internal AffectedNodeBody? Modified { get; init; }

    [JsonInclude]
    [JsonPropertyName("DeletedNode")]
    internal AffectedNodeBody? Deleted { get; init; }

    private AffectedNodeBody? Body => Created ?? Modified ?? Deleted;

    /// <summary>What happened to the object.</summary>
    [JsonIgnore]
    public AffectedNodeKind Kind
        => Created is not null ? AffectedNodeKind.Created
            : Modified is not null ? AffectedNodeKind.Modified
            : Deleted is not null ? AffectedNodeKind.Deleted
            : AffectedNodeKind.Unknown;

    /// <summary>The type of the object, such as <c>AccountRoot</c>; its number when the node has no name for it.</summary>
    [JsonIgnore]
    public string? LedgerEntryTypeName => Body?.LedgerEntryType;

    /// <summary>The id of the object.</summary>
    [JsonIgnore]
    public string? LedgerIndex => Body?.LedgerIndex;

    /// <summary>The fields of a created object. Those with their default value are left out.</summary>
    [JsonIgnore]
    public LedgerEntryFields? NewFields => Body?.NewFields;

    /// <summary>The fields of a changed object after the transaction, or of a deleted one at the end.</summary>
    [JsonIgnore]
    public LedgerEntryFields? FinalFields => Body?.FinalFields;

    /// <summary>The earlier values of the fields that changed, and only of those.</summary>
    [JsonIgnore]
    public LedgerEntryFields? PreviousFields => Body?.PreviousFields;

    /// <summary>
    /// The transaction that changed the object before this one, for a changed object; a deleted one has it in
    /// <see cref="FinalFields"/>.
    /// </summary>
    [JsonIgnore]
    public string? PreviousTxnId => Body?.PreviousTxnId;

    /// <summary>The ledger of that transaction.</summary>
    [JsonIgnore]
    public uint? PreviousTxnLgrSeq => Body?.PreviousTxnLgrSeq;
}

/// <summary>What is inside <c>CreatedNode</c>, <c>ModifiedNode</c> and <c>DeletedNode</c>.</summary>
internal sealed class AffectedNodeBody : IJsonOnDeserialized
{
    [JsonConverter(typeof(NameOrNumberConverter))]
    public string? LedgerEntryType { get; init; }

    public string? LedgerIndex { get; init; }

    public LedgerEntryFields? NewFields { get; init; }

    public LedgerEntryFields? FinalFields { get; init; }

    public LedgerEntryFields? PreviousFields { get; init; }

    [JsonPropertyName("PreviousTxnID")]
    public string? PreviousTxnId { get; init; }

    public uint? PreviousTxnLgrSeq { get; init; }

    public void OnDeserialized()
    {
        // The fields alone do not say what they are fields of.
        Describe(NewFields);
        Describe(FinalFields);
        Describe(PreviousFields);
    }

    private void Describe(LedgerEntryFields? fields)
    {
        if (fields is null)
            return;
        fields.EntryTypeName = LedgerEntryType;
        fields.EntryIndex = LedgerIndex;
    }
}
