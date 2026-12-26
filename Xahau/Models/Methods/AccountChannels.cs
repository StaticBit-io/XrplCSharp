using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Models.Common;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>account_channels</c>: the payment channels that an account is the source of. The answer is an
/// <see cref="AccountChannelsResponse"/>.
/// </summary>
public sealed class AccountChannelsRequest : XahauPagedRequest<AccountChannelsResponse>
{
    /// <summary>Creates the request.</summary>
    public AccountChannelsRequest()
        : base("account_channels")
    {
    }

    /// <summary>The source of the channels.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; set; }

    /// <summary>Only the channels to this account.</summary>
    [JsonPropertyName("destination_account")]
    public string? DestinationAccount { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network)
        => XahauAccounts.Classic(json, network, "account", "destination_account");
}

/// <summary>A page of <c>account_channels</c>.</summary>
public sealed class AccountChannelsResponse : XahauLedgerResponse, IXahauPage
{
    /// <summary>The account, as a classic address.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; init; }

    /// <summary>The channels.</summary>
    [JsonPropertyName("channels")]
    [JsonConverter(typeof(XahauListConverter<AccountChannel>))]
    public IReadOnlyList<AccountChannel>? Channels { get; init; }

    /// <summary>The limit that applied; only on a page that has a successor.</summary>
    [JsonPropertyName("limit")]
    public uint? Limit { get; init; }

    /// <inheritdoc/>
    [JsonPropertyName("marker")]
    public JsonElement? Marker { get; init; }
}

/// <summary>A payment channel.</summary>
public sealed class AccountChannel : XahauListEntry
{
    /// <summary>The id of the channel.</summary>
    [JsonPropertyName("channel_id")]
    public string? ChannelId { get; init; }

    /// <summary>The source.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; init; }

    /// <summary>The destination.</summary>
    [JsonPropertyName("destination_account")]
    public string? DestinationAccount { get; init; }

    /// <summary>All that was put into the channel, XAH or a token.</summary>
    [JsonPropertyName("amount")]
    public XahauAmount? Amount { get; init; }

    /// <summary>
    /// What was paid out of it, as the number alone: drops for XAH, the value for a token. <see cref="BalanceAmount"/>
    /// has it with what it counts.
    /// </summary>
    [JsonPropertyName("balance")]
    public string? Balance { get; init; }

    /// <summary>
    /// <see cref="Balance"/> as an amount of what <see cref="Amount"/> is of; <c>null</c> when it cannot be made into one.
    /// </summary>
    [JsonIgnore]
    public XahauAmount? BalanceAmount => Amount is null || Balance is null ? null
        : Amount.IsNative ? (long.TryParse(Balance, System.Globalization.CultureInfo.InvariantCulture, out long drops)
            && drops is >= -100_000_000_000_000_000 and <= 100_000_000_000_000_000 ? XahauAmount.Native(drops) : null)
        : XahauAmounts.Token(Amount.Currency, Amount.Issuer, Balance);

    /// <summary>The key that signs claims, in the form of the addresses; <c>null</c> when the key is not a valid one.</summary>
    [JsonPropertyName("public_key")]
    public string? PublicKey { get; init; }

    /// <summary>The same key in hex.</summary>
    [JsonPropertyName("public_key_hex")]
    public string? PublicKeyHex { get; init; }

    /// <summary>The seconds that have to pass before the source can close the channel.</summary>
    [JsonPropertyName("settle_delay")]
    public uint? SettleDelay { get; init; }

    /// <summary>When the channel closes, in seconds since 2000-01-01T00:00:00Z; only once closing has been asked for.</summary>
    [JsonPropertyName("expiration")]
    public uint? Expiration { get; init; }

    /// <summary><see cref="Expiration"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? ExpirationDate => LedgerTime.Read(Expiration);

    /// <summary>The time after which the channel cannot stay open, if one was set.</summary>
    [JsonPropertyName("cancel_after")]
    public uint? CancelAfter { get; init; }

    /// <summary><see cref="CancelAfter"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? CancelAfterDate => LedgerTime.Read(CancelAfter);

    /// <summary>The source tag, if one was set.</summary>
    [JsonPropertyName("source_tag")]
    public uint? SourceTag { get; init; }

    /// <summary>The destination tag, if one was set.</summary>
    [JsonPropertyName("destination_tag")]
    public uint? DestinationTag { get; init; }
}
