using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Opens a channel that pays one destination bit by bit against signed claims.</summary>
public sealed class PaymentChannelCreateResponse : XahauTransactionResponse
{
    /// <summary>The account that the channel pays.</summary>
    public string? Destination { get; init; }

    /// <summary>What is put into the channel.</summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>How long, in seconds, the channel stays open after its owner asks to close it.</summary>
    public uint? SettleDelay { get; init; }

    /// <summary>The public key, in hex, that signs the claims.</summary>
    public string? PublicKey { get; init; }

    /// <summary>The time at which the channel closes for good, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? CancelAfter { get; init; }

    /// <summary><see cref="CancelAfter"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? CancelAfterDate => LedgerTime.Read(CancelAfter);

    /// <summary>A number that tells the receiver whom the channel is for.</summary>
    public uint? DestinationTag { get; init; }
}
