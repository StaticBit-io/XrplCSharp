using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Json.Converters;
using Xahau.Models.Common;
using Xahau.Models.Ledger;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>account_info</c>: the root of an account and, when asked for, its hooks, signer list and queued transactions. The
/// answer is an <see cref="AccountInfoResponse"/>.
/// </summary>
public sealed class AccountInfoRequest : XahauLedgerRequest
{
    /// <summary>Creates the request.</summary>
    public AccountInfoRequest()
        : base("account_info")
    {
    }

    /// <summary>The account.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; set; }

    /// <summary>Whether to give the hooks of the account with the values in effect.</summary>
    [JsonPropertyName("hooks")]
    public bool? Hooks { get; set; }

    /// <summary>Whether to give the signer list.</summary>
    [JsonPropertyName("signer_lists")]
    public bool? SignerLists { get; set; }

    /// <summary>
    /// Whether to give the queued transactions. Only for the open ledger; the node refuses it for any other.
    /// </summary>
    [JsonPropertyName("queue")]
    public bool? Queue { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network) => XahauAccounts.Classic(json, network, "account");
}

/// <summary>The answer to <c>account_info</c>.</summary>
public sealed class AccountInfoResponse : XahauLedgerResponse
{
    /// <summary>The account root.</summary>
    [JsonPropertyName("account_data")]
    public AccountRootEntry? AccountData { get; init; }

    /// <summary>The flags of the account by name.</summary>
    [JsonPropertyName("account_flags")]
    public AccountInfoFlags? AccountFlags { get; init; }

    /// <summary>
    /// The hook positions of the account, with the values of their definitions filled in; an empty position is an
    /// <see cref="InstalledHook"/> that <see cref="InstalledHook.IsEmpty"/>. <c>null</c> unless asked for.
    /// </summary>
    [JsonPropertyName("hooks")]
    [WrappedList("Hook")]
    public IReadOnlyList<InstalledHook>? Hooks { get; init; }

    /// <summary>
    /// The signer list where version 2 of the API puts it. Version 1 puts it inside <see cref="AccountData"/>:
    /// <see cref="AllSignerLists"/> has it from either place.
    /// </summary>
    [JsonPropertyName("signer_lists")]
    public IReadOnlyList<SignerListEntry>? SignerLists { get; init; }

    /// <summary>The signer list, empty when there is none; <c>null</c> unless asked for.</summary>
    [JsonIgnore]
    public IReadOnlyList<SignerListEntry>? AllSignerLists => SignerLists ?? AccountData?.SignerLists;

    /// <summary>The queued transactions; <c>null</c> unless asked for.</summary>
    [JsonPropertyName("queue_data")]
    public AccountQueueData? QueueData { get; init; }
}

/// <summary>
/// The flags of an account by name. A node leaves out the flags of amendments that are not enabled; those are
/// <c>null</c>.
/// </summary>
public sealed class AccountInfoFlags
{
#pragma warning disable CS1591 // The names are those of AccountRootFlags, which documents each.
    [JsonPropertyName("defaultRipple")]
    public bool? DefaultRipple { get; init; }

    [JsonPropertyName("depositAuth")]
    public bool? DepositAuth { get; init; }

    [JsonPropertyName("disableMasterKey")]
    public bool? DisableMasterKey { get; init; }

    [JsonPropertyName("disallowIncomingXRP")]
    public bool? DisallowIncomingXrp { get; init; }

    [JsonPropertyName("globalFreeze")]
    public bool? GlobalFreeze { get; init; }

    [JsonPropertyName("noFreeze")]
    public bool? NoFreeze { get; init; }

    [JsonPropertyName("passwordSpent")]
    public bool? PasswordSpent { get; init; }

    [JsonPropertyName("requireAuthorization")]
    public bool? RequireAuthorization { get; init; }

    [JsonPropertyName("tshCollect")]
    public bool? TshCollect { get; init; }

    [JsonPropertyName("requireDestinationTag")]
    public bool? RequireDestinationTag { get; init; }

    [JsonPropertyName("uriTokenIssuer")]
    public bool? UriTokenIssuer { get; init; }

    [JsonPropertyName("disallowIncomingNFTokenOffer")]
    public bool? DisallowIncomingNFTokenOffer { get; init; }

    [JsonPropertyName("disallowIncomingCheck")]
    public bool? DisallowIncomingCheck { get; init; }

    [JsonPropertyName("disallowIncomingPayChan")]
    public bool? DisallowIncomingPayChan { get; init; }

    [JsonPropertyName("disallowIncomingTrustline")]
    public bool? DisallowIncomingTrustline { get; init; }

    [JsonPropertyName("disallowIncomingRemit")]
    public bool? DisallowIncomingRemit { get; init; }

    [JsonPropertyName("allowTrustLineClawback")]
    public bool? AllowTrustLineClawback { get; init; }
#pragma warning restore CS1591
}

/// <summary>
/// The transactions of an account that wait in the queue of the node. Only <see cref="TxnCount"/> is there when it is 0.
/// </summary>
public sealed class AccountQueueData
{
    /// <summary>How many there are.</summary>
    [JsonPropertyName("txn_count")]
    public uint? TxnCount { get; init; }

    /// <summary>Them, sequence numbers first, each in order.</summary>
    [JsonPropertyName("transactions")]
    public IReadOnlyList<AccountQueueTransaction>? Transactions { get; init; }

    /// <summary>How many use a sequence number; <c>null</c> when none does.</summary>
    [JsonPropertyName("sequence_count")]
    public uint? SequenceCount { get; init; }

    /// <summary>How many use a ticket; <c>null</c> when none does.</summary>
    [JsonPropertyName("ticket_count")]
    public uint? TicketCount { get; init; }

    /// <summary>The lowest sequence number among them.</summary>
    [JsonPropertyName("lowest_sequence")]
    public uint? LowestSequence { get; init; }

    /// <summary>The highest sequence number among them.</summary>
    [JsonPropertyName("highest_sequence")]
    public uint? HighestSequence { get; init; }

    /// <summary>The lowest ticket among them.</summary>
    [JsonPropertyName("lowest_ticket")]
    public uint? LowestTicket { get; init; }

    /// <summary>The highest ticket among them.</summary>
    [JsonPropertyName("highest_ticket")]
    public uint? HighestTicket { get; init; }

    /// <summary>Whether one of them changes how the account signs, so that no further one is queued behind it.</summary>
    [JsonPropertyName("auth_change_queued")]
    public bool? AuthChangeQueued { get; init; }

    /// <summary>The XAH they can spend together, fees included, in drops.</summary>
    [JsonPropertyName("max_spend_drops_total")]
    public XahauAmount? MaxSpendDropsTotal { get; init; }
}

/// <summary>A transaction in the queue.</summary>
public sealed class AccountQueueTransaction
{
    /// <summary>The sequence number, unless it uses a ticket.</summary>
    [JsonPropertyName("seq")]
    public uint? Sequence { get; init; }

    /// <summary>The ticket it uses.</summary>
    [JsonPropertyName("ticket")]
    public uint? Ticket { get; init; }

    /// <summary>Its fee as a level: the fee in relation to the cheapest one, which is 256.</summary>
    [JsonPropertyName("fee_level")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? FeeLevel { get; init; }

    /// <summary>The last ledger that could take it.</summary>
    public uint? LastLedgerSequence { get; init; }

    /// <summary>Its fee, in drops of XAH.</summary>
    [JsonPropertyName("fee")]
    public XahauAmount? Fee { get; init; }

    /// <summary>The XAH it can spend, fee included, in drops.</summary>
    [JsonPropertyName("max_spend_drops")]
    public XahauAmount? MaxSpendDrops { get; init; }

    /// <summary>Whether it changes how the account signs.</summary>
    [JsonPropertyName("auth_change")]
    public bool? AuthChange { get; init; }
}
