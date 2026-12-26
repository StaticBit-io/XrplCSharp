using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Locks XAH or a token until a time or a condition lets it go to the destination or back.</summary>
public sealed class EscrowCreateResponse : XahauTransactionResponse
{
    /// <summary>Who receives the funds when the escrow is finished.</summary>
    public string? Destination { get; init; }

    /// <summary>What is locked.</summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>A crypto-condition in hex that has to be fulfilled to finish.</summary>
    public string? Condition { get; init; }

    /// <summary>The time from which the funds can go back, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? CancelAfter { get; init; }

    /// <summary><see cref="CancelAfter"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? CancelAfterDate => LedgerTime.Read(CancelAfter);

    /// <summary>The time before which the escrow cannot be finished, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? FinishAfter { get; init; }

    /// <summary><see cref="FinishAfter"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? FinishAfterDate => LedgerTime.Read(FinishAfter);

    /// <summary>A number that tells the receiver whom the funds are for.</summary>
    public uint? DestinationTag { get; init; }
}
