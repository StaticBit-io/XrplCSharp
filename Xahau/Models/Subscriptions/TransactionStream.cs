using System;
using System.Linq;
using System.Text.Json;

using Xahau.Json;
using Xahau.Models.Transactions;

namespace Xahau.Models.Subscriptions;

/// <summary>What the messages about validated and about proposed transactions share.</summary>
/// <remarks>
/// A message always arrives, also when something in it cannot be read: the transaction is then a
/// <see cref="XahauTransactionUnknown"/>, a member here is <c>null</c>, and <see cref="XahauStreamMessage.Raw"/> has all of
/// it.
/// </remarks>
public abstract class TransactionStreamBase : XahauStreamMessage
{
    private protected TransactionStreamBase()
    {
    }

    /// <summary>
    /// The transaction, as <c>tx</c> and <c>account_tx</c> give it. One of a type that this version of the library does not
    /// know is a <see cref="XahauTransactionUnknown"/> with its hash and its JSON.
    /// </summary>
    public XahauTransactionResponse Transaction { get; init; } = new XahauTransactionUnknown();

    /// <summary>The result code, such as <c>tesSUCCESS</c> or <c>tecPATH_DRY</c>.</summary>
    public string? EngineResult { get; init; }

    /// <summary>Its number.</summary>
    public int? EngineResultCode { get; init; }

    /// <summary>
    /// Its text. The node says "The transaction was applied" also for a proposed transaction; that is not final.
    /// </summary>
    public string? EngineResultMessage { get; init; }

    /// <summary><c>closed</c> for a validated transaction and <c>proposed</c> for another.</summary>
    public string? Status { get; init; }

    /// <summary>
    /// For an <c>OfferCreate</c>, what the sender can spend of the currency it gives, in drops of XAH or units of the
    /// token, without regard to a freeze; absent when it issues the token itself.
    /// </summary>
    public string? OwnerFunds { get; init; }
}

/// <summary>A transaction in a validated ledger. It is final.</summary>
/// <remarks>
/// <para>
/// <b>Final does not mean successful.</b> A transaction that failed with a <c>tec</c> code is here too.
/// <see cref="XahauTransactionResponse.DeliveredAmount"/> of <see cref="TransactionStreamBase.Transaction"/> is what a
/// payment delivered, and <c>null</c> when it failed; the amount in the transaction can be larger.
/// </para>
/// <para>
/// The same transaction can arrive more than once: for subscriptions that overlap, and after a reconnect together with
/// <c>account_tx</c>. Its <see cref="XahauTransactionResponse.Hash"/> tells.
/// </para>
/// </remarks>
public sealed class TransactionStream : TransactionStreamBase
{
    /// <summary>
    /// The position in the history of an account; only for the experimental subscription
    /// <c>account_history_tx_stream</c>, for which this library has no model. Negative for what was before it.
    /// </summary>
    public long? AccountHistoryTxIndex { get; init; }

    /// <summary>For that subscription: whether it is the last transaction of its ledger.</summary>
    public bool? AccountHistoryBoundary { get; init; }

    /// <summary>For that subscription: whether it is the first transaction of the account.</summary>
    public bool? AccountHistoryTxFirst { get; init; }
}

/// <summary>
/// A transaction that the node has applied to its open ledger, or could not apply yet. <b>Nothing in it is final.</b>
/// </summary>
/// <remarks>
/// <para>
/// It can fail, change its result or never enter a ledger, also when <see cref="TransactionStreamBase.EngineResult"/> is
/// <c>tesSUCCESS</c>. Do not credit a payment on it: wait for the <see cref="TransactionStream"/> with the same hash. There
/// is no metadata, and <see cref="XahauTransactionResponse.DeliveredAmount"/> is <c>null</c>.
/// </para>
/// <para>
/// The node can send the same one several times, and none for a transaction that a hook emitted: that one comes only when it
/// is validated.
/// </para>
/// </remarks>
public sealed class ProposedTransactionStream : TransactionStreamBase
{
    /// <summary>The index of the open ledger it was applied to.</summary>
    public uint? LedgerCurrentIndex { get; init; }
}

/// <summary>Reads the messages of type <c>transaction</c>.</summary>
/// <remarks>
/// Member by member and not through the serializer: one member of another kind must not cost the application a payment.
/// </remarks>
internal static class TransactionStreamReader
{
    private static readonly string[] MetadataNames = { "meta", "metaData", "metadata", "meta_blob" };

    /// <summary>
    /// Reads a message. Only <c>"validated":true</c> makes a <see cref="TransactionStream"/>; whatever does not say that is
    /// proposed.
    /// </summary>
    internal static TransactionStreamBase Read(byte[] frame)
    {
        Utf8JsonReader reader = new(frame);
        JsonElement message = JsonElement.ParseValue(ref reader);
        XahauRawJson raw = XahauRawJson.Own(frame);
        if (message.TryGetProperty("validated", out JsonElement validated) && validated.ValueKind == JsonValueKind.True)
        {
            XahauTransactionResponse final = TransactionReader.Default.Read(message, XahauJsonOptions.Default);
            return new TransactionStream
            {
                Type = Text(message, "type"),
                Raw = raw,
                Transaction = final,
                EngineResult = Text(message, "engine_result"),
                EngineResultCode = Code(message, "engine_result_code"),
                EngineResultMessage = Text(message, "engine_result_message"),
                Status = Text(message, "status"),
                OwnerFunds = OwnerFunds(final),
                AccountHistoryTxIndex = Number(message, "account_history_tx_index"),
                AccountHistoryBoundary = Flag(message, "account_history_boundary"),
                AccountHistoryTxFirst = Flag(message, "account_history_tx_first"),
            };
        }

        // No node sends metadata here. Were there any, a delivered amount would be calculated from it.
        JsonElement withoutMetadata = MetadataNames.Any(name => message.TryGetProperty(name, out _))
            ? MemberReader.Object(message.EnumerateObject().Where(member => !MetadataNames.Contains(member.Name)))
            : message;
        XahauTransactionResponse proposed = TransactionReader.Default.Read(withoutMetadata, XahauJsonOptions.Default);
        return new ProposedTransactionStream
        {
            Type = Text(message, "type"),
            Raw = raw,
            Transaction = proposed,
            EngineResult = Text(message, "engine_result"),
            EngineResultCode = Code(message, "engine_result_code"),
            EngineResultMessage = Text(message, "engine_result_message"),
            Status = Text(message, "status"),
            OwnerFunds = OwnerFunds(proposed),
            LedgerCurrentIndex = Number(message, "ledger_current_index") is long index and >= 0 and <= uint.MaxValue
                ? (uint)index
                : null,
        };
    }

    // The node puts it among the fields of the transaction (NetworkOPs.cpp:3593).
    private static string? OwnerFunds(XahauTransactionResponse transaction)
        => transaction.Raw is JsonElement { ValueKind: JsonValueKind.Object } fields ? Text(fields, "owner_funds") : null;

    private static string? Text(JsonElement message, string name)
    {
        try
        {
            return message.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (InvalidOperationException)
        {
            // Half of a surrogate pair is a string for the parser and no text.
            return null;
        }
    }

    private static long? Number(JsonElement message, string name)
        => message.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out long number) ? number : null;

    private static int? Code(JsonElement message, string name)
        => Number(message, name) is long code and >= int.MinValue and <= int.MaxValue ? (int)code : null;

    private static bool? Flag(JsonElement message, string name)
        => message.TryGetProperty(name, out JsonElement value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
}
