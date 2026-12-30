using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Models.Common;

namespace Xahau.Models.Methods;

/// <summary><c>account_offers</c>: the offers of an account on the exchange. The answer is an <see cref="AccountOffersResponse"/>.</summary>
public sealed class AccountOffersRequest : XahauPagedRequest<AccountOffersResponse>
{
    /// <summary>Creates the request.</summary>
    public AccountOffersRequest()
        : base("account_offers")
    {
    }

    /// <summary>The account.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network) => XahauAccounts.Classic(json, network, "account");
}

/// <summary>A page of <c>account_offers</c>.</summary>
public sealed class AccountOffersResponse : XahauLedgerResponse, IXahauPage
{
    /// <summary>The account, as a classic address.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; init; }

    /// <summary>The offers.</summary>
    [JsonPropertyName("offers")]
    [JsonConverter(typeof(XahauListConverter<AccountOffer>))]
    public IReadOnlyList<AccountOffer>? Offers { get; init; }

    /// <summary>The limit that applied; only on a page that has a successor.</summary>
    [JsonPropertyName("limit")]
    public uint? Limit { get; init; }

    /// <inheritdoc/>
    [JsonPropertyName("marker")]
    public JsonElement? Marker { get; init; }
}

/// <summary>An offer of the account that was asked about.</summary>
public sealed class AccountOffer : XahauListEntry
{
    /// <summary>The sequence number of the transaction that placed it.</summary>
    [JsonPropertyName("seq")]
    public uint? Sequence { get; init; }

    /// <summary>The flags of the offer object.</summary>
    [JsonPropertyName("flags")]
    public uint? Flags { get; init; }

    /// <summary>What the owner asks for.</summary>
    [JsonPropertyName("taker_pays")]
    public XahauAmount? TakerPays { get; init; }

    /// <summary>What the owner gives.</summary>
    [JsonPropertyName("taker_gets")]
    public XahauAmount? TakerGets { get; init; }

    /// <summary>The price as it was when the offer was placed: <see cref="TakerPays"/> over <see cref="TakerGets"/>, in drops for XAH.</summary>
    [JsonPropertyName("quality")]
    public string? Quality { get; init; }

    /// <summary>When the offer ends, in seconds since 2000-01-01T00:00:00Z; <c>null</c> when it does not.</summary>
    [JsonPropertyName("expiration")]
    public uint? Expiration { get; init; }

    /// <summary><see cref="Expiration"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? ExpirationDate => LedgerTime.Read(Expiration);
}
