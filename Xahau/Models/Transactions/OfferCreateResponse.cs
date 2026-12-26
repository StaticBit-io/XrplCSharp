using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Places an offer to exchange one asset for another.</summary>
public sealed class OfferCreateResponse : XahauTransactionResponse
{
    /// <summary>What the creator of the offer receives.</summary>
    public XahauAmount? TakerPays { get; init; }

    /// <summary>What the creator of the offer gives.</summary>
    public XahauAmount? TakerGets { get; init; }

    /// <summary>The time after which the offer is gone, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? Expiration { get; init; }

    /// <summary><see cref="Expiration"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? ExpirationDate => LedgerTime.Read(Expiration);

    /// <summary>The sequence or ticket number of an earlier offer to cancel.</summary>
    public uint? OfferSequence { get; init; }

    /// <summary>The id, in hex, of an earlier offer to cancel.</summary>
    [JsonPropertyName("OfferID")]
    public string? OfferId { get; init; }

    /// <summary><see cref="XahauTransactionResponse.Flags"/> as the flags of this type; bits without a name are kept.</summary>
    [JsonIgnore]
    public OfferCreateFlags? TypeFlags => (OfferCreateFlags?)Flags;
}

/// <summary>The flags of an <c>OfferCreate</c>.</summary>
[Flags]
public enum OfferCreateFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>Do not take offers of exactly the same price.</summary>
    tfPassive = 0x00010000,

    /// <summary>Take what is there now and do not stay in the book.</summary>
    tfImmediateOrCancel = 0x00020000,

    /// <summary>Exchange the whole amount now or nothing.</summary>
    tfFillOrKill = 0x00040000,

    /// <summary>Give all of <c>TakerGets</c>, even if that brings more than <c>TakerPays</c>.</summary>
    tfSell = 0x00080000,

    /// <summary>The signature has to be in its one canonical form; every new transaction has it anyway.</summary>
    tfFullyCanonicalSig = 0x80000000,
}
