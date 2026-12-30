using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Models.Common;

namespace Xahau.Models.Methods;

/// <summary><c>account_lines</c>: the trust lines of an account. The answer is an <see cref="AccountLinesResponse"/>.</summary>
public sealed class AccountLinesRequest : XahauPagedRequest<AccountLinesResponse>
{
    /// <summary>Creates the request.</summary>
    public AccountLinesRequest()
        : base("account_lines")
    {
    }

    /// <summary>The account.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; set; }

    /// <summary>Only the lines with this account.</summary>
    [JsonPropertyName("peer")]
    public string? Peer { get; set; }

    /// <summary>Whether to leave out lines that are in their default state on the side of <see cref="Account"/>.</summary>
    [JsonPropertyName("ignore_default")]
    public bool? IgnoreDefault { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network)
        => XahauAccounts.Classic(json, network, "account", "peer");
}

/// <summary>A page of <c>account_lines</c>.</summary>
public sealed class AccountLinesResponse : XahauLedgerResponse, IXahauPage
{
    /// <summary>The account, as a classic address.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; init; }

    /// <summary>The lines.</summary>
    [JsonPropertyName("lines")]
    [JsonConverter(typeof(XahauListConverter<AccountLine>))]
    public IReadOnlyList<AccountLine>? Lines { get; init; }

    /// <summary>The limit that applied; only on a page that has a successor.</summary>
    [JsonPropertyName("limit")]
    public uint? Limit { get; init; }

    /// <inheritdoc/>
    [JsonPropertyName("marker")]
    public JsonElement? Marker { get; init; }
}

/// <summary>A trust line, seen from the account that was asked about.</summary>
public sealed class AccountLine : XahauListEntry
{
    /// <summary>The account at the other end.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; init; }

    /// <summary>
    /// The balance. Positive when the account holds tokens of the other one, negative when the other holds its tokens.
    /// </summary>
    [JsonPropertyName("balance")]
    public string? Balance { get; init; }

    /// <summary>The part of the balance that is locked, without a sign; <c>null</c> when the line has none.</summary>
    [JsonPropertyName("locked_balance")]
    public string? LockedBalance { get; init; }

    /// <summary>How many locks there are on the line.</summary>
    [JsonPropertyName("lock_count")]
    public uint? LockCount { get; init; }

    /// <summary>The currency code.</summary>
    [JsonPropertyName("currency")]
    public string? Currency { get; init; }

    /// <summary>How much of the other account's tokens the account accepts.</summary>
    [JsonPropertyName("limit")]
    public string? Limit { get; init; }

    /// <summary>How much of the account's tokens the other one accepts.</summary>
    [JsonPropertyName("limit_peer")]
    public string? LimitPeer { get; init; }

    /// <summary>The rate at which the account values incoming balances, in billionths; 0 means one to one.</summary>
    [JsonPropertyName("quality_in")]
    public uint? QualityIn { get; init; }

    /// <summary>The rate at which the account values outgoing balances, in billionths; 0 means one to one.</summary>
    [JsonPropertyName("quality_out")]
    public uint? QualityOut { get; init; }

    /// <summary>Whether the account authorized the line; <c>null</c> when it did not.</summary>
    [JsonPropertyName("authorized")]
    public bool? Authorized { get; init; }

    /// <summary>Whether the other account authorized the line; <c>null</c> when it did not.</summary>
    [JsonPropertyName("peer_authorized")]
    public bool? PeerAuthorized { get; init; }

    /// <summary>The NoRipple flag of the account. <c>null</c> when it is off and the account has DefaultRipple on.</summary>
    [JsonPropertyName("no_ripple")]
    public bool? NoRipple { get; init; }

    /// <summary>The NoRipple flag of the other account, given under the same conditions.</summary>
    [JsonPropertyName("no_ripple_peer")]
    public bool? NoRipplePeer { get; init; }

    /// <summary>Whether the account froze the line; <c>null</c> when it did not.</summary>
    [JsonPropertyName("freeze")]
    public bool? Freeze { get; init; }

    /// <summary>Whether the other account froze the line; <c>null</c> when it did not.</summary>
    [JsonPropertyName("freeze_peer")]
    public bool? FreezePeer { get; init; }

    /// <summary>Whether the account froze the line deeply; <c>null</c> when it did not.</summary>
    [JsonPropertyName("deep_freeze")]
    public bool? DeepFreeze { get; init; }

    /// <summary>Whether the other account froze the line deeply; <c>null</c> when it did not.</summary>
    [JsonPropertyName("deep_freeze_peer")]
    public bool? DeepFreezePeer { get; init; }

    /// <summary>
    /// <see cref="Balance"/> with its currency. The issuer of the amount is the other account, whichever way the sign
    /// points. <c>null</c> when it cannot be made into an amount.
    /// </summary>
    [JsonIgnore]
    public XahauAmount? BalanceAmount => XahauAmounts.Token(Currency, Account, Balance);
}
