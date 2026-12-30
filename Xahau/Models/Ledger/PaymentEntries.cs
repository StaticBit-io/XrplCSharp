using System;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Ledger;

/// <summary>A check: a permission to take an amount from the sender later.</summary>
public sealed class CheckEntry : XahauThreadedEntry
{
    /// <summary>Who wrote the check.</summary>
    public string? Account { get; init; }

    /// <summary>Who may cash it.</summary>
    public string? Destination { get; init; }

    /// <summary>The most that can be taken.</summary>
    public XahauAmount? SendMax { get; init; }

    /// <summary>The sequence number of the transaction that made the check.</summary>
    public uint? Sequence { get; init; }

    /// <summary>The page of the sender's directory that lists the check.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }

    /// <summary>The page of the destination's directory that lists the check.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? DestinationNode { get; init; }

    /// <summary>When the check expires, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? Expiration { get; init; }

    /// <summary><see cref="Expiration"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? ExpirationDate => LedgerTime.Read(Expiration);

    /// <summary>A 256-bit reference of the sender, in hex.</summary>
    [JsonPropertyName("InvoiceID")]
    public string? InvoiceId { get; init; }

    /// <summary>A number of the sender for its own use.</summary>
    public uint? SourceTag { get; init; }

    /// <summary>A number for the destination.</summary>
    public uint? DestinationTag { get; init; }
}

/// <summary>An amount held back until a time or a condition.</summary>
public sealed class EscrowEntry : XahauThreadedEntry
{
    /// <summary>Who created the escrow.</summary>
    public string? Account { get; init; }

    /// <summary>Who receives the amount.</summary>
    public string? Destination { get; init; }

    /// <summary>The held amount, XAH or a token.</summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>The fee on the token at creation, in billionths.</summary>
    public uint? TransferRate { get; init; }

    /// <summary>The crypto-condition to fulfil, in hex.</summary>
    public string? Condition { get; init; }

    /// <summary>After this time the escrow can be cancelled, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? CancelAfter { get; init; }

    /// <summary><see cref="CancelAfter"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? CancelAfterDate => LedgerTime.Read(CancelAfter);

    /// <summary>After this time the escrow can be finished, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? FinishAfter { get; init; }

    /// <summary><see cref="FinishAfter"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? FinishAfterDate => LedgerTime.Read(FinishAfter);

    /// <summary>A number of the sender for its own use.</summary>
    public uint? SourceTag { get; init; }

    /// <summary>A number for the destination.</summary>
    public uint? DestinationTag { get; init; }

    /// <summary>The page of the sender's directory that lists the escrow.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }

    /// <summary>The page of the destination's directory that lists the escrow.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? DestinationNode { get; init; }
}

/// <summary>A payment channel: an amount set aside, which signed claims pay out.</summary>
public sealed class PayChannelEntry : XahauThreadedEntry
{
    /// <summary>Who pays.</summary>
    public string? Account { get; init; }

    /// <summary>Who is paid.</summary>
    public string? Destination { get; init; }

    /// <summary>All that was put into the channel.</summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>What was paid out of it.</summary>
    public XahauAmount? Balance { get; init; }

    /// <summary>The key that signs claims, in hex.</summary>
    public string? PublicKey { get; init; }

    /// <summary>The seconds between a request to close and the close.</summary>
    public uint? SettleDelay { get; init; }

    /// <summary>The fee on the token at creation, in billionths.</summary>
    public uint? TransferRate { get; init; }

    /// <summary>When the channel closes, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? Expiration { get; init; }

    /// <summary><see cref="Expiration"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? ExpirationDate => LedgerTime.Read(Expiration);

    /// <summary>The fixed end of the channel, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? CancelAfter { get; init; }

    /// <summary><see cref="CancelAfter"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? CancelAfterDate => LedgerTime.Read(CancelAfter);

    /// <summary>A number of the sender for its own use.</summary>
    public uint? SourceTag { get; init; }

    /// <summary>A number for the destination.</summary>
    public uint? DestinationTag { get; init; }

    /// <summary>The page of the sender's directory that lists the channel.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }

    /// <summary>The page of the destination's directory that lists the channel.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? DestinationNode { get; init; }
}
