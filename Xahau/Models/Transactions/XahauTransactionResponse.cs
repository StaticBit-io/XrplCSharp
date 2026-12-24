using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Json;
using Xahau.Json.Converters;
using Xahau.Models.Common;
using Xahau.Models.Metadata;

namespace Xahau.Models.Transactions;

/// <summary>
/// A transaction as the network gives it back: the fields that every type has, what the node adds, and the metadata.
/// The class that is read depends on the type; a type without a class of its own is read as
/// <see cref="XahauTransactionUnknown"/>.
/// </summary>
/// <remarks>
/// <para>
/// Read and write it as <see cref="XahauTransactionResponse"/> and not as one of its classes: only then is every form a
/// node uses understood (the fields next to <c>hash</c> and <c>meta</c>, inside <c>tx_json</c>, <c>tx</c> or <c>transaction</c>, or
/// binary in <c>tx_blob</c> or <c>tx</c>), and only then does a transaction that cannot be read become an unknown one
/// instead of an error, and is written with everything it was read from.
/// </para>
/// <para>
/// A member that the node did not send is <c>null</c>.
/// </para>
/// </remarks>
[JsonConverter(typeof(TransactionConverter))]
public abstract class XahauTransactionResponse
{
    /// <summary>The time from which ledger time counts seconds, 2000-01-01T00:00:00Z.</summary>
    private static readonly DateTimeOffset LedgerEpoch = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // The library has to know every class to be able to read it.
    private protected XahauTransactionResponse()
    {
    }

    /// <summary>The type; <see cref="XahauTransactionType.Unknown"/> when this version of the library has no such type.</summary>
    [JsonIgnore]
    public XahauTransactionType TransactionType => XahauTransactionTypes.Parse(TransactionTypeName);

    /// <summary>The name of the type as the node wrote it, or its number when that is all there is.</summary>
    [JsonPropertyName("TransactionType")]
    [JsonConverter(typeof(NameOrNumberConverter))]
    public string? TransactionTypeName { get; init; }

    /// <summary>The sender. Empty or the zero account for transactions that the network makes itself.</summary>
    public string? Account { get; init; }

    /// <summary>The fee, in drops of XAH.</summary>
    public XahauAmount? Fee { get; init; }

    /// <summary>The flags. What the lower 16 bits and some others mean depends on the type.</summary>
    public uint? Flags { get; init; }

    /// <summary>
    /// The sequence number of the sender that the transaction used; 0 when it used a ticket or was emitted by a hook.
    /// </summary>
    public uint? Sequence { get; init; }

    /// <summary>The ticket that the transaction used in place of a sequence number.</summary>
    public uint? TicketSequence { get; init; }

    /// <summary>The ticket if one was used, otherwise the sequence number.</summary>
    [JsonIgnore]
    public uint? SequenceOrTicket => TicketSequence ?? Sequence;

    /// <summary>The network the transaction is for.</summary>
    [JsonPropertyName("NetworkID")]
    public uint? NetworkId { get; init; }

    /// <summary>The last ledger that could take the transaction.</summary>
    public uint? LastLedgerSequence { get; init; }

    /// <summary>The first ledger that could take the transaction. Only on emitted transactions.</summary>
    public uint? FirstLedgerSequence { get; init; }

    /// <summary>The transaction that had to be the sender's previous one.</summary>
    [JsonPropertyName("AccountTxnID")]
    public string? AccountTxnId { get; init; }

    /// <summary>An old form of <see cref="AccountTxnId"/> that the network still takes.</summary>
    [JsonPropertyName("PreviousTxnID")]
    public string? PreviousTxnId { get; init; }

    /// <summary>A number the sender chose, usually for a user or a service behind the account.</summary>
    public uint? SourceTag { get; init; }

    /// <summary>On a transaction of the XRP Ledger that is meant for import, the network it is for.</summary>
    public uint? OperationLimit { get; init; }

    /// <summary>The notes of the sender.</summary>
    [WrappedList("Memo")]
    public IReadOnlyList<Memo>? Memos { get; init; }

    /// <summary>
    /// The key that signed, in hex. Empty when several signed, empty or all zeros when a hook emitted the transaction.
    /// </summary>
    public string? SigningPubKey { get; init; }

    /// <summary>The signature in hex, when there was one signer.</summary>
    public string? TxnSignature { get; init; }

    /// <summary>The signatures, when there were several.</summary>
    [WrappedList("Signer")]
    public IReadOnlyList<Signer>? Signers { get; init; }

    /// <summary>What the sender told the hooks.</summary>
    [WrappedList("HookParameter")]
    public IReadOnlyList<HookParameter>? HookParameters { get; init; }

    /// <summary>The name of a hook, in hex. Not in use on mainnet yet.</summary>
    public string? HookName { get; init; }

    /// <summary>A time given by the sender. Not in use on mainnet yet.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? Time { get; init; }

    /// <summary>Data that belongs to a signature over JSON, in hex. Not in use on mainnet yet.</summary>
    public string? JsonTxDelta { get; init; }

    /// <summary>Where the transaction comes from if a hook emitted it; otherwise <c>null</c>.</summary>
    public EmitDetails? EmitDetails { get; init; }

    /// <summary>
    /// The id. For a transaction that was read from bytes without one, it is calculated from them.
    /// </summary>
    [JsonPropertyName("hash")]
    public string? Hash { get; init; }

    /// <summary>The ledger that has the transaction.</summary>
    [JsonPropertyName("ledger_index")]
    public uint? LedgerIndex { get; init; }

    /// <summary>The hash of that ledger.</summary>
    [JsonPropertyName("ledger_hash")]
    public string? LedgerHash { get; init; }

    /// <summary>When that ledger closed, in seconds since 2000-01-01T00:00:00Z.</summary>
    [JsonPropertyName("date")]
    public uint? Date { get; init; }

    /// <summary>When that ledger closed, as the node writes it in version 2 of the API.</summary>
    [JsonPropertyName("close_time_iso")]
    public string? CloseTimeIso { get; init; }

    /// <summary>When that ledger closed, from whichever of the two forms the node sent.</summary>
    [JsonIgnore]
    public DateTimeOffset? CloseTime
    {
        get
        {
            if (Date is uint seconds)
                return LedgerEpoch.AddSeconds(seconds);
            return DateTimeOffset.TryParse(
                CloseTimeIso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset time)
                    ? time
                    : null;
        }
    }

    /// <summary>Whether that ledger is validated, so that nothing here can change any more.</summary>
    [JsonPropertyName("validated")]
    public bool? Validated { get; init; }

    /// <summary>The compact id: ledger, position and network.</summary>
    [JsonPropertyName("ctid")]
    public string? Ctid { get; init; }

    /// <summary>
    /// What the transaction did. When the node sent metadata that cannot be read, this is there nevertheless and
    /// <see cref="XahauTransactionMetadata.DecodeError"/> says why.
    /// </summary>
    [JsonPropertyName("meta")]
    [JsonConverter(typeof(MetadataConverter))]
    public XahauTransactionMetadata? Meta { get; init; }

    // Other names of the same things, which depend on the method and on the version of the API. They are never written.
    [JsonInclude]
    [JsonPropertyName("metaData")]
    [JsonConverter(typeof(MetadataConverter))]
    internal XahauTransactionMetadata? LedgerMethodMeta { get => null; init => Meta ??= value; }

    [JsonInclude]
    [JsonPropertyName("meta_blob")]
    [JsonConverter(typeof(MetadataConverter))]
    internal XahauTransactionMetadata? BinaryMeta { get => null; init => Meta ??= value; }

    [JsonInclude]
    [JsonPropertyName("metadata")]
    [JsonConverter(typeof(MetadataConverter))]
    internal XahauTransactionMetadata? TransactionEntryMeta { get => null; init => Meta ??= value; }

    [JsonInclude]
    [JsonPropertyName("inLedger")]
    internal uint? InLedger { get => null; init => LedgerIndex ??= value; }

    /// <summary>The result code, such as <c>tesSUCCESS</c>; <c>null</c> without metadata.</summary>
    [JsonIgnore]
    public string? Result => Meta?.TransactionResult;

    /// <summary>
    /// What a payment or a cashed check delivered, which can be less than its amount, or what a deleted account left to its
    /// destination. It is
    /// <see cref="XahauDeliveredAmount.Unavailable"/> when the metadata has an amount that could not be read, and
    /// <c>null</c> for other types, when the transaction failed, without metadata, and when the metadata could not be read
    /// far enough to tell. An <c>AccountDelete</c> has it only where its metadata records it.
    /// </summary>
    /// <remarks>
    /// Binary metadata names the amount only when it can differ from the one asked for. Otherwise it is the amount asked
    /// for, as for the node, but only when all of the metadata was read.
    /// </remarks>
    [JsonIgnore]
    public XahauDeliveredAmount? DeliveredAmount
    {
        get
        {
            if (Meta is null)
                return null;
            if (Meta.DeliveredAmount is XahauDeliveredAmount stated)
                return stated;
            if (Meta.RecordedDeliveredAmount is XahauAmount recorded)
                return XahauDeliveredAmount.Of(recorded);
            if (Meta.HasUnreadableDeliveredAmount)
                return XahauDeliveredAmount.Unavailable;
            return Meta.DecodeError is null && Result == "tesSUCCESS" && RequestedAmount is XahauAmount requested
                ? XahauDeliveredAmount.Of(requested)
                : null;
        }
    }

    /// <summary>
    /// The amount that the transaction asked to deliver, for the types whose metadata can leave the delivered amount out:
    /// <c>Payment</c> and <c>CheckCash</c> (<c>DeliveredAmount.cpp</c>). Their classes override it with <c>Amount</c>,
    /// which for a payment has to be read from <c>DeliverMax</c> too, the only name in version 2 of the API.
    /// </summary>
    internal virtual XahauAmount? RequestedAmount => null;

    /// <summary>
    /// The transaction as JSON, with every member the node sent, known or not: the fields, and next to them what the
    /// node put around them, such as <c>hash</c> and <c>meta</c>. For a binary transaction it is what the bytes say.
    /// It may be absent: <c>null</c> when the bytes could not be decoded and when the object was not read as a
    /// <see cref="XahauTransactionResponse"/>. Nothing else in this class depends on it.
    /// </summary>
    [JsonIgnore]
    public JsonElement? Raw { get; internal set; }

    /// <summary>Whether a hook made this transaction. <see cref="EmitDetails"/> then names the parent.</summary>
    [JsonIgnore]
    public bool IsEmitted => EmitDetails is not null;

    /// <summary>
    /// Whether a hook emitted this transaction while <paramref name="parent"/> ran. Either side is enough: the parent's
    /// metadata names this transaction, or this one names the parent. The metadata of old ledgers has no emissions.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="parent"/> is <c>null</c>.</exception>
    public bool IsEmittedBy(XahauTransactionResponse parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        return SameId(EmitDetails?.EmitParentTxnId, parent.Hash)
            || (parent.Meta?.HookEmissions?.Any(emission => SameId(emission.EmittedTxnId, Hash)) ?? false);
    }

    /// <summary>
    /// The transactions in a list, such as the next ledgers, that hooks emitted while this one ran. An emitted
    /// transaction enters a later ledger than its parent, or none.
    /// </summary>
    /// <param name="transactions">Where to look.</param>
    /// <exception cref="ArgumentNullException"><paramref name="transactions"/> is <c>null</c>.</exception>
    public IEnumerable<XahauTransactionResponse> FindEmitted(IEnumerable<XahauTransactionResponse> transactions)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        return transactions.Where(transaction => transaction.IsEmittedBy(this));
    }

    private static bool SameId(string? left, string? right)
        => !string.IsNullOrEmpty(left) && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
