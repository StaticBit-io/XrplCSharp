using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Ledger;

/// <summary>The flags of an account.</summary>
[Flags]
public enum AccountRootFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>The account may clawback its tokens.</summary>
    AllowTrustLineClawback = 0x00001000,

    /// <summary>The free key change was used.</summary>
    PasswordSpent = 0x00010000,

    /// <summary>Payments to the account need a destination tag.</summary>
    RequireDestTag = 0x00020000,

    /// <summary>The account has to authorize who holds its tokens.</summary>
    RequireAuth = 0x00040000,

    /// <summary>The account asks not to be sent XAH. The node does not enforce it.</summary>
    DisallowXrp = 0x00080000,

    /// <summary>The master key cannot sign.</summary>
    DisableMaster = 0x00100000,

    /// <summary>The account gave up the right to freeze.</summary>
    NoFreeze = 0x00200000,

    /// <summary>All tokens of the account are frozen.</summary>
    GlobalFreeze = 0x00400000,

    /// <summary>New trust lines of the account allow rippling.</summary>
    DefaultRipple = 0x00800000,

    /// <summary>Payments to the account need its authorization.</summary>
    DepositAuth = 0x01000000,

    /// <summary>
    /// The account lets its hooks run, and pay for the run from its balance, after transactions of others that concern
    /// it.
    /// </summary>
    TshCollect = 0x02000000,

    /// <summary>No NFT offers to the account.</summary>
    DisallowIncomingNFTokenOffer = 0x04000000,

    /// <summary>No checks to the account.</summary>
    DisallowIncomingCheck = 0x08000000,

    /// <summary>No payment channels to the account.</summary>
    DisallowIncomingPayChan = 0x10000000,

    /// <summary>No new trust lines to the account.</summary>
    DisallowIncomingTrustline = 0x20000000,

    /// <summary>The account has minted URI tokens.</summary>
    UriTokenIssuer = 0x40000000,

    /// <summary>No <c>Remit</c> to the account.</summary>
    DisallowIncomingRemit = 0x80000000,
}

/// <summary>An account.</summary>
public sealed class AccountRootEntry : XahauThreadedEntry
{
    /// <summary><see cref="XahauLedgerEntry.Flags"/> by name.</summary>
    [JsonIgnore]
    public AccountRootFlags? EntryFlags => (AccountRootFlags?)Flags;

    /// <summary>The address.</summary>
    public string? Account { get; init; }

    /// <summary>The sequence number of the next transaction of the account.</summary>
    public uint? Sequence { get; init; }

    /// <summary>The XAH of the account, in drops, reserve included.</summary>
    public XahauAmount? Balance { get; init; }

    /// <summary>How many objects count towards the reserve of the account.</summary>
    public uint? OwnerCount { get; init; }

    /// <summary>The last transaction the account sent, when the account asked to have it kept.</summary>
    [JsonPropertyName("AccountTxnID")]
    public string? AccountTxnId { get; init; }

    /// <summary>The address of the second key that can sign for the account.</summary>
    public string? RegularKey { get; init; }

    /// <summary>A hash of an e-mail address, 32 hex digits, used for an avatar.</summary>
    public string? EmailHash { get; init; }

    /// <summary>Free 256 bits of the account, in hex.</summary>
    public string? WalletLocator { get; init; }

    /// <summary>A number without a meaning on the ledger.</summary>
    public uint? WalletSize { get; init; }

    /// <summary>The public key for encrypted messages to the account, in hex.</summary>
    public string? MessageKey { get; init; }

    /// <summary>The fee on transfers of the account's tokens, in billionths: 1,000,000,000 is no fee.</summary>
    public uint? TransferRate { get; init; }

    /// <summary>The domain of the account, as hex of its text.</summary>
    public string? Domain { get; init; }

    /// <summary>The significant digits of exchange rates of offers in the account's tokens.</summary>
    public byte? TickSize { get; init; }

    /// <summary>How many tickets the account owns.</summary>
    public uint? TicketCount { get; init; }

    /// <summary>The account that may mint NFTs for this one.</summary>
    [JsonPropertyName("NFTokenMinter")]
    public string? NFTokenMinter { get; init; }

    /// <summary>How many NFTs the account has minted.</summary>
    [JsonPropertyName("MintedNFTokens")]
    public uint? MintedNFTokens { get; init; }

    /// <summary>How many of them were burned.</summary>
    [JsonPropertyName("BurnedNFTokens")]
    public uint? BurnedNFTokens { get; init; }

    /// <summary>How many hook state entries the account has.</summary>
    public uint? HookStateCount { get; init; }

    /// <summary>The namespaces in which the account has hook state, each 256 bits in hex.</summary>
    public IReadOnlyList<string>? HookNamespaces { get; init; }

    /// <summary>The ledger index at which the current reward period began.</summary>
    public uint? RewardLgrFirst { get; init; }

    /// <summary>The ledger index up to which the reward has been counted.</summary>
    public uint? RewardLgrLast { get; init; }

    /// <summary>When the current reward period began, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? RewardTime { get; init; }

    /// <summary>The sum over ledgers of the balance in whole XAH since the last claim; the reward follows from it.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? RewardAccumulator { get; init; }

    /// <summary>The sequence number of the first NFT the account minted.</summary>
    [JsonPropertyName("FirstNFTokenSequence")]
    public uint? FirstNFTokenSequence { get; init; }

    /// <summary>
    /// The account sequence of the newest transaction of the XRP Ledger that was imported; an import with this sequence
    /// or a lower one is refused.
    /// </summary>
    public uint? ImportSequence { get; init; }

    /// <summary>256 bits of the governance hooks, in hex.</summary>
    public string? GovernanceFlags { get; init; }

    /// <summary>256 bits of the governance hooks, in hex.</summary>
    public string? GovernanceMarks { get; init; }

    /// <summary>The number of the account in the order of creation.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? AccountIndex { get; init; }

    /// <summary>
    /// A counter that the node raises when a transaction of another account concerns this one, as a stakeholder whose
    /// hooks may run or by a write into its hook state, and when a hook writes into the state during a transaction of the
    /// account itself.
    /// </summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? TouchCount { get; init; }

    /// <summary>The multiple of the basic size that a hook state entry of the account may have, 1 to 16.</summary>
    public ushort? HookStateScale { get; init; }

    /// <summary>The id of the scheduled execution of the account.</summary>
    public string? Cron { get; init; }

    /// <summary>The id of the pool, when the account belongs to one.</summary>
    [JsonPropertyName("AMMID")]
    public string? AmmId { get; init; }

    /// <summary>The number of the last write of the account's <c>AppLoader</c> object.</summary>
    public uint? AppLoaderSequence { get; init; }

    /// <summary>The id of the <c>Manifest</c> object of the account.</summary>
    [JsonPropertyName("ManifestID")]
    public string? ManifestId { get; init; }

    /// <summary>The <c>Time</c> of the last applied transaction that was ordered by time and not by sequence.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? LastTxnTime { get; init; }

    /// <summary>The address of the avatar, which <c>account_info</c> adds when there is an <see cref="EmailHash"/>.</summary>
    [JsonPropertyName("urlgravatar")]
    public string? UrlGravatar { get; init; }

    /// <summary>The signer list, which <c>account_info</c> of API version 1 puts inside the account.</summary>
    [JsonPropertyName("signer_lists")]
    public IReadOnlyList<SignerListEntry>? SignerLists { get; init; }
}
