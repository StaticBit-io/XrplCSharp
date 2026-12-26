using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Writes a check that the destination can cash later.</summary>
public sealed class CheckCreateResponse : XahauTransactionResponse
{
    /// <summary>The account that can cash the check.</summary>
    public string? Destination { get; init; }

    /// <summary>The most that cashing the check can take from the sender.</summary>
    public XahauAmount? SendMax { get; init; }

    /// <summary>The time after which the check cannot be cashed, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? Expiration { get; init; }

    /// <summary><see cref="Expiration"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? ExpirationDate => LedgerTime.Read(Expiration);

    /// <summary>A number that tells the receiver whom the check is for.</summary>
    public uint? DestinationTag { get; init; }

    /// <summary>A 256-bit number in hex that the sender chose to name what is paid for.</summary>
    [JsonPropertyName("InvoiceID")]
    public string? InvoiceId { get; init; }
}
