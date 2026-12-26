using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Ledger;

/// <summary>The flags of a trust line. The low account is the one with the smaller id, the high one the other.</summary>
[Flags]
public enum RippleStateFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>The line counts towards the reserve of the low account.</summary>
    LowReserve = 0x00010000,

    /// <summary>The line counts towards the reserve of the high account.</summary>
    HighReserve = 0x00020000,

    /// <summary>The low account authorized the high one.</summary>
    LowAuth = 0x00040000,

    /// <summary>The high account authorized the low one.</summary>
    HighAuth = 0x00080000,

    /// <summary>The low account forbids rippling through the line.</summary>
    LowNoRipple = 0x00100000,

    /// <summary>The high account forbids rippling through the line.</summary>
    HighNoRipple = 0x00200000,

    /// <summary>The low account froze the line.</summary>
    LowFreeze = 0x00400000,

    /// <summary>The high account froze the line.</summary>
    HighFreeze = 0x00800000,

    /// <summary>The line holds tokens of a pool.</summary>
    AmmNode = 0x01000000,

    /// <summary>The low account froze the line deeply: the high account can neither send nor receive.</summary>
    LowDeepFreeze = 0x02000000,

    /// <summary>The high account froze the line deeply: the low account can neither send nor receive.</summary>
    HighDeepFreeze = 0x04000000,
}

/// <summary>A trust line: what two accounts owe each other in one currency.</summary>
public sealed class RippleStateEntry : XahauThreadedEntry
{
    /// <summary><see cref="XahauLedgerEntry.Flags"/> by name.</summary>
    [JsonIgnore]
    public RippleStateFlags? EntryFlags => (RippleStateFlags?)Flags;

    /// <summary>
    /// What the low account holds, negative when the high account holds it. The issuer is ACCOUNT_ONE, which stands for
    /// no account; the two accounts are the issuers of <see cref="LowLimit"/> and <see cref="HighLimit"/>.
    /// </summary>
    public XahauAmount? Balance { get; init; }

    /// <summary>The most the low account is willing to hold; the issuer of the amount is the low account.</summary>
    public XahauAmount? LowLimit { get; init; }

    /// <summary>The most the high account is willing to hold; the issuer of the amount is the high account.</summary>
    public XahauAmount? HighLimit { get; init; }

    /// <summary>The page of the low account's directory that lists the line.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? LowNode { get; init; }

    /// <summary>The rate, in billionths, at which the low account values incoming balances.</summary>
    public uint? LowQualityIn { get; init; }

    /// <summary>The rate, in billionths, at which the low account values outgoing balances.</summary>
    public uint? LowQualityOut { get; init; }

    /// <summary>The page of the high account's directory that lists the line.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? HighNode { get; init; }

    /// <summary>The rate, in billionths, at which the high account values incoming balances.</summary>
    public uint? HighQualityIn { get; init; }

    /// <summary>The rate, in billionths, at which the high account values outgoing balances.</summary>
    public uint? HighQualityOut { get; init; }

    /// <summary>The part of the balance that escrows and payment channels hold back.</summary>
    public XahauAmount? LockedBalance { get; init; }

    /// <summary>How many escrows and channels hold a part back.</summary>
    public uint? LockCount { get; init; }

    /// <summary>The reward accounting of the high account.</summary>
    public TrustLineReward? HighReward { get; init; }

    /// <summary>The reward accounting of the low account.</summary>
    public TrustLineReward? LowReward { get; init; }
}

/// <summary>The flags of an offer.</summary>
[Flags]
public enum OfferFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>Placing the offer took only offers with a better price than its own, none at exactly its price.</summary>
    Passive = 0x00010000,

    /// <summary>The offer sells all of <c>TakerGets</c>, even for more than <c>TakerPays</c>.</summary>
    Sell = 0x00020000,
}

/// <summary>An offer to exchange.</summary>
public sealed class OfferEntry : XahauThreadedEntry
{
    /// <summary><see cref="XahauLedgerEntry.Flags"/> by name.</summary>
    [JsonIgnore]
    public OfferFlags? EntryFlags => (OfferFlags?)Flags;

    /// <summary>Who made the offer.</summary>
    public string? Account { get; init; }

    /// <summary>The sequence number of the transaction that made it.</summary>
    public uint? Sequence { get; init; }

    /// <summary>What is still asked for.</summary>
    public XahauAmount? TakerPays { get; init; }

    /// <summary>What is still offered.</summary>
    public XahauAmount? TakerGets { get; init; }

    /// <summary>The id of the book directory that lists the offer.</summary>
    public string? BookDirectory { get; init; }

    /// <summary>The page of that directory.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? BookNode { get; init; }

    /// <summary>The page of the owner directory that lists the offer.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }

    /// <summary>When the offer expires, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? Expiration { get; init; }

    /// <summary><see cref="Expiration"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? ExpirationDate => LedgerTime.Read(Expiration);
}

/// <summary>The flags of a directory page.</summary>
[Flags]
public enum DirectoryNodeFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>A directory of offers to buy an NFT.</summary>
    NFTokenBuyOffers = 0x00000001,

    /// <summary>A directory of offers to sell an NFT.</summary>
    NFTokenSellOffers = 0x00000002,

    /// <summary>The directory of emitted transactions.</summary>
    EmittedDir = 0x00000004,
}

/// <summary>A page of a list of object ids: an owner's, an order book's, a hook namespace's.</summary>
public sealed class DirectoryNodeEntry : XahauThreadedEntry
{
    /// <summary><see cref="XahauLedgerEntry.Flags"/> by name.</summary>
    [JsonIgnore]
    public DirectoryNodeFlags? EntryFlags => (DirectoryNodeFlags?)Flags;

    /// <summary>The owner, for an owner directory.</summary>
    public string? Owner { get; init; }

    /// <summary>For a book: the currency the offers ask for, 40 hex digits.</summary>
    public string? TakerPaysCurrency { get; init; }

    /// <summary>For a book: the issuer of that currency, as 40 hex digits of the account id.</summary>
    public string? TakerPaysIssuer { get; init; }

    /// <summary>For a book: the currency the offers give, 40 hex digits.</summary>
    public string? TakerGetsCurrency { get; init; }

    /// <summary>For a book: the issuer of that currency, as 40 hex digits of the account id.</summary>
    public string? TakerGetsIssuer { get; init; }

    /// <summary>For a book: the price of its offers, in the packed form of the ledger.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? ExchangeRate { get; init; }

    /// <summary>
    /// Meant for the root of a hook namespace; the node of this release writes it into hook definitions only.
    /// </summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? ReferenceCount { get; init; }

    /// <summary>The ids this page lists. Metadata does not have them.</summary>
    public IReadOnlyList<string>? Indexes { get; init; }

    /// <summary>The id of the first page.</summary>
    public string? RootIndex { get; init; }

    /// <summary>The number of the next page; 0 or absent on the last.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? IndexNext { get; init; }

    /// <summary>The number of the previous page; on the first page, that of the last.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? IndexPrevious { get; init; }

    /// <summary>The NFT, for a directory of offers for one.</summary>
    [JsonPropertyName("NFTokenID")]
    public string? NFTokenId { get; init; }
}
