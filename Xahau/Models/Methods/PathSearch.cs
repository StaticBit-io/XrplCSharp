using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Subscriptions;

namespace Xahau.Models.Methods;

/// <summary>A currency the sender is willing to pay with, for the search of paths.</summary>
public sealed class XahauSourceCurrency
{
    /// <summary>Creates it.</summary>
    /// <param name="currency"><c>XAH</c>, a code of three characters or 40 hex digits, spelled as the ledger has it.</param>
    /// <param name="issuer">
    /// The issuer; <c>null</c> for XAH, and for a token it stands for the sender's own account, which takes the tokens of
    /// every issuer the sender holds.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="currency"/> is null or empty.</exception>
    public XahauSourceCurrency(string currency, string? issuer = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(currency);
        Currency = currency;
        Issuer = issuer;
    }

    /// <summary>The currency code.</summary>
    [JsonPropertyName("currency")]
    public string Currency { get; }

    /// <summary>The issuer.</summary>
    [JsonPropertyName("issuer")]
    public string? Issuer { get; }
}

/// <summary>A way to pay that the node found.</summary>
public sealed class XahauPathAlternative : XahauListEntry
{
    /// <summary>
    /// What the sender would have to pay to deliver the amount that was asked for, transfer fees included and the fee of
    /// the transaction not: an amount in drops of XAH, or in units of a token. It holds for the ledger that was searched;
    /// give <c>SendMax</c> some room.
    /// </summary>
    [JsonPropertyName("source_amount")]
    public XahauAmount? SourceAmount { get; init; }

    /// <summary>
    /// The paths for <c>Paths</c> of the <c>Payment</c>; empty when the default path does it. Leave <c>Paths</c> out
    /// then.
    /// </summary>
    [JsonPropertyName("paths_computed")]
    public IReadOnlyList<IReadOnlyList<XahauPathStep>>? PathsComputed { get; init; }

    // An empty list that ripple_path_find adds for clients of an old form of it (PathRequest.cpp).
    [JsonInclude]
    [JsonPropertyName("paths_canonical")]
    internal IReadOnlyList<JsonElement>? PathsCanonical { get; init; }

    /// <summary>
    /// What would arrive; only when the request asked for as much as possible, with the value -1 as the destination
    /// amount.
    /// </summary>
    [JsonPropertyName("destination_amount")]
    public XahauAmount? DestinationAmount { get; init; }
}

/// <summary>What the answers of the searches for paths share.</summary>
public abstract class XahauPathSearchResult
{
    private protected XahauPathSearchResult()
    {
    }

    /// <summary>The sender.</summary>
    [JsonPropertyName("source_account")]
    public string? SourceAccount { get; init; }

    /// <summary>The receiver.</summary>
    [JsonPropertyName("destination_account")]
    public string? DestinationAccount { get; init; }

    /// <summary>The amount to deliver, as the request gave it.</summary>
    [JsonPropertyName("destination_amount")]
    public XahauAmount? DestinationAmount { get; init; }

    /// <summary>
    /// One for each currency of the sender with which the amount can be paid now; empty when there is none, such as when
    /// the sender cannot pay it.
    /// </summary>
    [JsonPropertyName("alternatives")]
    [JsonConverter(typeof(XahauListConverter<XahauPathAlternative>))]
    public IReadOnlyList<XahauPathAlternative>? Alternatives { get; init; }

    /// <summary>
    /// <c>false</c> for the quick first search of <c>path_find</c>, whose alternatives may not be the best; a fuller one
    /// follows.
    /// </summary>
    [JsonPropertyName("full_reply")]
    public bool? FullReply { get; init; }

    /// <summary>The <c>id</c> of the request that started the search, which the client gives.</summary>
    [JsonPropertyName("id")]
    public JsonElement? Id { get; init; }
}

/// <summary>
/// <c>ripple_path_find</c>: the ways a payment could go, asked and answered once. The answer is a
/// <see cref="RipplePathFindResponse"/>.
/// </summary>
/// <remarks>
/// <para>For searches that follow the ledger, see <see cref="PathFindCreateRequest"/>.</para>
/// <para>
/// Without <see cref="XahauLedgerRequest.Ledger"/> a node in a network searches its last closed ledger and names none in
/// the answer. A search is costly; nodes limit it and answer <c>tooBusy</c> or <c>notSupported</c>.
/// </para>
/// </remarks>
public sealed class RipplePathFindRequest : XahauLedgerRequest
{
    /// <summary>Creates the request.</summary>
    public RipplePathFindRequest()
        : base("ripple_path_find")
    {
    }

    /// <summary>The sender.</summary>
    [JsonPropertyName("source_account")]
    public string? SourceAccount { get; set; }

    /// <summary>The receiver.</summary>
    [JsonPropertyName("destination_account")]
    public string? DestinationAccount { get; set; }

    /// <summary>
    /// What is to arrive: drops of XAH, or an amount of a token, whose issuer can be the receiver to take any issuer it
    /// accepts. The value -1 asks for as much as possible.
    /// </summary>
    [JsonPropertyName("destination_amount")]
    public XahauAmount? DestinationAmount { get; set; }

    /// <summary>The most to spend. Only with a <see cref="DestinationAmount"/> of -1.</summary>
    [JsonPropertyName("send_max")]
    public XahauAmount? SendMax { get; set; }

    /// <summary>
    /// The currencies to pay with, 1 to 18; <c>null</c> for all the sender can send, XAH included, and the node answers
    /// with an internal error when these are more than 88. With <see cref="SendMax"/> only its currency is searched:
    /// listed currencies that differ from it are ignored.
    /// </summary>
    [JsonPropertyName("source_currencies")]
    public IReadOnlyList<XahauSourceCurrency>? SourceCurrencies { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network) => Accounts(json, network);

    internal static void Accounts(JsonObject json, XahauNetwork network)
    {
        XahauAccounts.Classic(json, network, "source_account", "destination_account");
        if (json["source_currencies"] is JsonArray currencies)
        {
            foreach (JsonNode? currency in currencies)
                XahauAccounts.Classic(currency, network, "issuer");
        }
    }
}

/// <summary>The answer to <c>ripple_path_find</c>.</summary>
public sealed class RipplePathFindResponse : XahauPathSearchResult
{
    /// <summary>The currencies the receiver can be paid in.</summary>
    [JsonPropertyName("destination_currencies")]
    public IReadOnlyList<string>? DestinationCurrencies { get; init; }

    /// <summary>The hash of the ledger, when the request named one.</summary>
    [JsonPropertyName("ledger_hash")]
    public string? LedgerHash { get; init; }

    /// <summary>The index of the ledger, when the request named one.</summary>
    [JsonPropertyName("ledger_index")]
    public uint? LedgerIndex { get; init; }

    /// <summary>The index of the open ledger, when that was searched.</summary>
    [JsonPropertyName("ledger_current_index")]
    public uint? LedgerCurrentIndex { get; init; }

    /// <summary>Whether that ledger is validated.</summary>
    [JsonPropertyName("validated")]
    public bool? Validated { get; init; }
}

/// <summary>
/// <c>path_find</c> with <c>create</c>: starts a search for paths that the node repeats as ledgers close. The answer is a
/// <see cref="PathFindResponse"/> with a quick first result.
/// </summary>
/// <remarks>
/// <para>
/// It is a subscription of the connection. Later results come through <see cref="IXahauClient.OnPathFind"/>, and the first
/// of them can come before this answer. They have the same <see cref="XahauPathSearchResult.Id"/> as the answer. A
/// connection has one search: a new <c>create</c> ends the previous one, whose last result can still arrive, and the search
/// ends with the connection.
/// </para>
/// <para>The members are those of <see cref="RipplePathFindRequest"/>; a ledger cannot be chosen.</para>
/// </remarks>
public sealed class PathFindCreateRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public PathFindCreateRequest()
        : base("path_find")
    {
    }

    /// <summary><c>create</c>.</summary>
    [JsonPropertyName("subcommand")]
    public string Subcommand => "create";

    /// <summary>The sender.</summary>
    [JsonPropertyName("source_account")]
    public string? SourceAccount { get; set; }

    /// <summary>The receiver.</summary>
    [JsonPropertyName("destination_account")]
    public string? DestinationAccount { get; set; }

    /// <summary>What is to arrive; see <see cref="RipplePathFindRequest.DestinationAmount"/>.</summary>
    [JsonPropertyName("destination_amount")]
    public XahauAmount? DestinationAmount { get; set; }

    /// <summary>The most to spend. Only with a <see cref="DestinationAmount"/> of -1.</summary>
    [JsonPropertyName("send_max")]
    public XahauAmount? SendMax { get; set; }

    /// <summary>The currencies to pay with; see <see cref="RipplePathFindRequest.SourceCurrencies"/>.</summary>
    [JsonPropertyName("source_currencies")]
    public IReadOnlyList<XahauSourceCurrency>? SourceCurrencies { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network) => RipplePathFindRequest.Accounts(json, network);
}

/// <summary>
/// <c>path_find</c> with <c>close</c>: ends the search of the connection. The answer is a <see cref="PathFindResponse"/>
/// with the last result. Without a search the node answers <c>noPathRequest</c>.
/// </summary>
public sealed class PathFindCloseRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public PathFindCloseRequest()
        : base("path_find")
    {
    }

    /// <summary><c>close</c>.</summary>
    [JsonPropertyName("subcommand")]
    public string Subcommand => "close";
}

/// <summary>
/// <c>path_find</c> with <c>status</c>: the last result of the search of the connection, as a
/// <see cref="PathFindResponse"/>. Without a search the node answers <c>noPathRequest</c>.
/// </summary>
public sealed class PathFindStatusRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public PathFindStatusRequest()
        : base("path_find")
    {
    }

    /// <summary><c>status</c>.</summary>
    [JsonPropertyName("subcommand")]
    public string Subcommand => "status";
}

/// <summary>The answer to <c>path_find</c>.</summary>
public sealed class PathFindResponse : XahauPathSearchResult
{
    /// <summary>Whether the search has been ended; only in the answer to <c>close</c>.</summary>
    [JsonPropertyName("closed")]
    public bool? Closed { get; init; }

    /// <summary><c>success</c>, which the node writes into the result of <c>status</c>.</summary>
    [JsonPropertyName("status")]
    public string? Status { get; init; }
}

/// <summary>A stream message of type <c>path_find</c>: a new result of the search.</summary>
/// <remarks>
/// When the search cannot go on, such as after the sender's account is deleted, the message has <see cref="Error"/> in
/// place of a result, and no <see cref="XahauPathSearchResult.Id"/>.
/// </remarks>
public sealed class XahauPathFindUpdate : XahauPathSearchResult, IStreamMessage
{
    /// <summary>The whole message as it came. Empty for one made in a test.</summary>
    [JsonIgnore]
    public XahauRawJson Raw { get; internal set; }

    void IStreamMessage.Keep(XahauRawJson raw) => Raw = raw;

    /// <summary><c>path_find</c>.</summary>
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    /// <summary>The name of the error.</summary>
    [JsonPropertyName("error")]
    public string? Error { get; init; }

    /// <summary>Its number.</summary>
    [JsonPropertyName("error_code")]
    public int? ErrorCode { get; init; }

    /// <summary>Its text.</summary>
    [JsonPropertyName("error_message")]
    public string? ErrorMessage { get; init; }
}
