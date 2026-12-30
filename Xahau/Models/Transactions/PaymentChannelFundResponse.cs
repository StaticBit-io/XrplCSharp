using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Adds funds to a payment channel or moves its expiration.</summary>
public sealed class PaymentChannelFundResponse : XahauTransactionResponse
{
    /// <summary>The id of the channel in hex.</summary>
    public string? Channel { get; init; }

    /// <summary>What is added to the channel.</summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>The new time at which the channel closes, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? Expiration { get; init; }

    /// <summary><see cref="Expiration"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? ExpirationDate => LedgerTime.Read(Expiration);
}
