using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Models.Common;

namespace Xahau.Models.Methods;

/// <summary>The names of the streams for <see cref="XahauSubscriptionRequest.Streams"/>.</summary>
public static class XahauStreams
{
    /// <summary>Each validated ledger: <see cref="IXahauClient.OnLedgerClosed"/>.</summary>
    public const string Ledger = "ledger";

    /// <summary>Every validated transaction: <see cref="IXahauClient.OnTransaction"/>.</summary>
    public const string Transactions = "transactions";

    /// <summary>
    /// Every validated transaction, and before that those that the node has only applied to its open ledger:
    /// <see cref="IXahauClient.OnTransaction"/> and <see cref="IXahauClient.OnProposedTransaction"/>.
    /// </summary>
    public const string TransactionsProposed = "transactions_proposed";

    /// <summary>What was traded in each ledger: <see cref="IXahauClient.OnBookChanges"/>.</summary>
    /// <remarks>
    /// A node of version 2026.12.7 cannot end this subscription: it answers an <c>unsubscribe</c> that names it with
    /// <c>malformedStream</c>. It ends with the connection.
    /// </remarks>
    public const string BookChanges = "book_changes";

    /// <summary>Changes of the state and the load of the node: <see cref="IXahauClient.OnServerStatus"/>.</summary>
    public const string Server = "server";

    /// <summary>The validations that the node receives: <see cref="IXahauClient.OnValidationReceived"/>.</summary>
    public const string Validations = "validations";

    /// <summary>The manifests of validators that the node receives: <see cref="IXahauClient.OnManifestReceived"/>.</summary>
    public const string Manifests = "manifests";

    /// <summary>The phases of the consensus: <see cref="IXahauClient.OnConsensusPhase"/>.</summary>
    public const string Consensus = "consensus";

    /// <summary>
    /// What the peers of the node report: <see cref="IXahauClient.OnPeerStatusChange"/>. Only for administrators.
    /// </summary>
    public const string PeerStatus = "peer_status";
}

/// <summary>An order book to subscribe to.</summary>
/// <remarks>
/// <para>
/// A subscriber gets the successful transactions that create, change or remove an offer, through
/// <see cref="IXahauClient.OnTransaction"/>.
/// </para>
/// <para>
/// <b>Leave <see cref="Both"/> at <c>true</c>.</b> For one side alone the node sends the offers of the <b>opposite</b>
/// direction, those that ask for <see cref="TakerGets"/> and give <see cref="TakerPays"/>, while
/// <see cref="Snapshot"/> gives the offers of the direction that was named.
/// </para>
/// </remarks>
public sealed class XahauBook
{
    /// <summary>What the offers ask for.</summary>
    [JsonPropertyName("taker_pays")]
    public XahauIssue? TakerPays { get; set; }

    /// <summary>What the offers give.</summary>
    [JsonPropertyName("taker_gets")]
    public XahauIssue? TakerGets { get; set; }

    /// <summary>For whom the offers of the snapshot are computed; see <see cref="BookOffersRequest.Taker"/>.</summary>
    [JsonPropertyName("taker")]
    public string? Taker { get; set; }

    /// <summary>
    /// Whether the answer has the offers that are in the book now, at most 60 for each side. They are in
    /// <see cref="SubscribeResponse.Bids"/> and <see cref="SubscribeResponse.Asks"/>, and in
    /// <see cref="SubscribeResponse.Offers"/> only with <see cref="Both"/> set to <c>false</c> or <c>null</c>.
    /// </summary>
    [JsonPropertyName("snapshot")]
    public bool? Snapshot { get; set; }

    /// <summary>
    /// Whether both directions are meant, <c>true</c> by default; the node itself takes one side when nothing is said. With
    /// <c>false</c> or <c>null</c> the messages are about the opposite direction, not the one of <see cref="TakerPays"/>
    /// and <see cref="TakerGets"/>. Give the same value to end the subscription.
    /// </summary>
    [JsonPropertyName("both")]
    public bool? Both { get; set; } = true;
}

/// <summary>What <see cref="SubscribeRequest"/> and <see cref="UnsubscribeRequest"/> share.</summary>
/// <remarks>
/// The node goes through streams, proposed accounts, accounts and books in this order and stops at the first one that it
/// refuses. What came before it stays done, although the request fails.
/// </remarks>
public abstract class XahauSubscriptionRequest : XahauApiRequest
{
    private protected XahauSubscriptionRequest(string command)
        : base(command)
    {
    }

    /// <summary>The streams; their names are in <see cref="XahauStreams"/>.</summary>
    [JsonPropertyName("streams")]
    public IReadOnlyList<string>? Streams { get; set; }

    /// <summary>
    /// Accounts whose validated transactions are wanted: those that changed something of the account, whoever sent them,
    /// failed ones that cost a fee included. An empty list is an error.
    /// </summary>
    [JsonPropertyName("accounts")]
    public IReadOnlyList<string>? Accounts { get; set; }

    /// <summary>The same, and also the transactions that name the account and are not validated yet.</summary>
    [JsonPropertyName("accounts_proposed")]
    public IReadOnlyList<string>? AccountsProposed { get; set; }

    /// <summary>The order books.</summary>
    [JsonPropertyName("books")]
    public IReadOnlyList<XahauBook>? Books { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network)
    {
        XahauAccounts.Classic(json, network, "accounts", "accounts_proposed");
        if (json["books"] is JsonArray books)
        {
            foreach (JsonNode? book in books)
                XahauAccounts.Classic(book, network, "taker");
        }
    }
}

/// <summary>
/// <c>subscribe</c>: asks the node to send what happens from now on. The answer is a <see cref="SubscribeResponse"/>, and
/// the messages come through the events of <see cref="IXahauClient"/>.
/// </summary>
/// <remarks>
/// <para>
/// Attach the handlers first: messages can arrive before the answer has been given to the caller. The node forgets
/// subscriptions with the connection, so send the request in <see cref="IXahauClient.OnConnected"/>. The remarks of
/// <see cref="IXahauClient"/> say what is missing after a reconnect and how to get it.
/// </para>
/// <para>
/// Subscribing to the same thing twice changes nothing. Subscriptions that overlap do: the node sends a transaction once
/// for the stream <c>transactions</c>, once for <c>transactions_proposed</c>, once for all the accounts and once for all the
/// books, so a payment to an account of yours comes twice when you also have the stream.
/// </para>
/// <para>
/// <see cref="XahauApiRequest.ApiVersion"/> decides the form of all later messages of the connection, also for earlier
/// subscriptions. The events read both forms.
/// </para>
/// <para>
/// A gateway in front of a node can answer with success and never send a stream that it does not have. The one at
/// <c>xahau.network</c> sent nothing for <c>server</c>, <c>consensus</c> and <c>book_changes</c> on 2026-12-25.
/// </para>
/// <para>
/// Subscriptions that the node delivers to an address (<c>url</c>) are for administrators and not part of this class.
/// </para>
/// </remarks>
public sealed class SubscribeRequest : XahauSubscriptionRequest
{
    /// <summary>Creates the request.</summary>
    public SubscribeRequest()
        : base("subscribe")
    {
    }
}

/// <summary>
/// <c>unsubscribe</c>: ends subscriptions. The answer is an <see cref="UnsubscribeResponse"/>. Ending one that does not
/// exist is no error.
/// </summary>
/// <remarks>
/// Messages that the client had already received still reach the handlers after the answer. The search of
/// <see cref="PathFindCreateRequest"/> is ended with <see cref="PathFindCloseRequest"/>.
/// </remarks>
public sealed class UnsubscribeRequest : XahauSubscriptionRequest
{
    /// <summary>Creates the request.</summary>
    public UnsubscribeRequest()
        : base("unsubscribe")
    {
    }
}

/// <summary>The answer to <c>unsubscribe</c>, which says nothing.</summary>
public sealed class UnsubscribeResponse
{
}

/// <summary>
/// The answer to <c>subscribe</c>: how things are now, for the streams <c>ledger</c> and <c>server</c> and for books with
/// <see cref="XahauBook.Snapshot"/>. All else is <c>null</c>.
/// </summary>
public sealed class SubscribeResponse
{
    /// <summary>With <c>ledger</c>: the index of the last validated ledger. <c>null</c> when the node has none yet.</summary>
    [JsonPropertyName("ledger_index")]
    public uint? LedgerIndex { get; init; }

    /// <summary>With <c>ledger</c>: its hash.</summary>
    [JsonPropertyName("ledger_hash")]
    public string? LedgerHash { get; init; }

    /// <summary>With <c>ledger</c>: when it closed, in seconds since 2000-01-01T00:00:00Z.</summary>
    [JsonPropertyName("ledger_time")]
    public uint? LedgerTime { get; init; }

    /// <summary>With <c>ledger</c>: an old measure of the fee; absent once the amendment <c>XRPFees</c> is enabled.</summary>
    [JsonPropertyName("fee_ref")]
    public uint? FeeRef { get; init; }

    /// <summary>With <c>ledger</c>: the least fee of a transaction, in drops.</summary>
    [JsonPropertyName("fee_base")]
    public long? FeeBase { get; init; }

    /// <summary>With <c>ledger</c>: the reserve of an account, in drops.</summary>
    [JsonPropertyName("reserve_base")]
    public long? ReserveBase { get; init; }

    /// <summary>With <c>ledger</c>: the reserve for each object an account owns, in drops.</summary>
    [JsonPropertyName("reserve_inc")]
    public long? ReserveInc { get; init; }

    /// <summary>With <c>ledger</c>: the ledgers that the node has, such as <c>5-9,12</c>.</summary>
    [JsonPropertyName("validated_ledgers")]
    public string? ValidatedLedgers { get; init; }

    /// <summary>With <c>ledger</c>: the id of the network, which the gateway of the main network adds.</summary>
    [JsonPropertyName("network_id")]
    public uint? NetworkId { get; init; }

    /// <summary>
    /// With <c>server</c>: the state of the node, such as <c>full</c>. An administrator can get <c>proposing</c> or
    /// <c>validating</c> in place of it.
    /// </summary>
    [JsonPropertyName("server_status")]
    public string? ServerStatus { get; init; }

    /// <summary>With <c>server</c>: the load factor of a node without load.</summary>
    [JsonPropertyName("load_base")]
    public uint? LoadBase { get; init; }

    /// <summary>With <c>server</c>: the load factor; the fee is multiplied by it over <see cref="LoadBase"/>.</summary>
    [JsonPropertyName("load_factor")]
    public uint? LoadFactor { get; init; }

    /// <summary>With <c>server</c>: a name of the host.</summary>
    [JsonPropertyName("hostid")]
    public string? HostId { get; init; }

    /// <summary>With <c>server</c>: the public key of the node.</summary>
    [JsonPropertyName("pubkey_node")]
    public string? PubkeyNode { get; init; }

    /// <summary>With <c>server</c>: 256 random bits.</summary>
    [JsonPropertyName("random")]
    public string? Random { get; init; }

    /// <summary>With <c>server</c>: <c>true</c> when the node is in no network.</summary>
    [JsonPropertyName("stand_alone")]
    public bool? StandAlone { get; init; }

    /// <summary>
    /// The offers of the books with <see cref="XahauBook.Snapshot"/>, only with <see cref="XahauBook.Both"/> set to
    /// <c>false</c> or <c>null</c>; otherwise they are in <see cref="Bids"/> and <see cref="Asks"/>. With several books they
    /// stand one after another without a mark where one ends.
    /// </summary>
    [JsonPropertyName("offers")]
    [JsonConverter(typeof(XahauListConverter<BookOffer>))]
    public IReadOnlyList<BookOffer>? Offers { get; init; }

    /// <summary>With <see cref="XahauBook.Both"/>: the offers of the book as it was given.</summary>
    [JsonPropertyName("bids")]
    [JsonConverter(typeof(XahauListConverter<BookOffer>))]
    public IReadOnlyList<BookOffer>? Bids { get; init; }

    /// <summary>With <see cref="XahauBook.Both"/>: the offers of the opposite direction.</summary>
    [JsonPropertyName("asks")]
    [JsonConverter(typeof(XahauListConverter<BookOffer>))]
    public IReadOnlyList<BookOffer>? Asks { get; init; }
}
