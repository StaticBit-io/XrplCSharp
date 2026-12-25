using System;
using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Changes the settings of the sender's account.</summary>
public sealed class AccountSetResponse : XahauTransactionResponse
{
    /// <summary>A 128-bit hash in hex of an email address, for avatars.</summary>
    public string? EmailHash { get; init; }

    /// <summary>A 256-bit number in hex that the account may use as it likes.</summary>
    public string? WalletLocator { get; init; }

    /// <summary>A number without effect: the node takes it and does not store it.</summary>
    public uint? WalletSize { get; init; }

    /// <summary>A public key in hex for sending the account encrypted messages; empty removes it.</summary>
    public string? MessageKey { get; init; }

    /// <summary>The domain of the account, as bytes in hex; empty removes it.</summary>
    public string? Domain { get; init; }

    /// <summary>The fee on transfers of the account's tokens, as billionths of the amount sent: 1005000000 is 0.5%, 0 or 1000000000 none.</summary>
    public uint? TransferRate { get; init; }

    /// <summary>The setting to turn on.</summary>
    public AccountSetAsfFlag? SetFlag { get; init; }

    /// <summary>
    /// The setting to turn off. A success does not mean that it is off: the node ignores the attempt for
    /// <see cref="AccountSetAsfFlag.asfNoFreeze"/>, for <see cref="AccountSetAsfFlag.asfAllowTrustLineClawback"/>, and for
    /// <see cref="AccountSetAsfFlag.asfGlobalFreeze"/> of an account that gave up freezing.
    /// </summary>
    public AccountSetAsfFlag? ClearFlag { get; init; }

    /// <summary>How many significant digits prices of offers for the account's tokens have, 3 to 15; 0 or 16 removes the limit.</summary>
    public byte? TickSize { get; init; }

    /// <summary>Another account that may mint NFTokens for this one.</summary>
    public string? NFTokenMinter { get; init; }

    /// <summary>The size of each hook state entry of the account in units of 256 bytes, 1 to 16.</summary>
    public ushort? HookStateScale { get; init; }

    /// <summary>A document in hex that tells clients how to load the application of the account; empty removes it. Each byte adds one drop to the fee.</summary>
    public string? AppLoader { get; init; }

    /// <summary><see cref="XahauTransactionResponse.Flags"/> as the flags of this type; bits without a name are kept.</summary>
    [JsonIgnore]
    public AccountSetFlags? TypeFlags => (AccountSetFlags?)Flags;
}

/// <summary>The flags of an <c>AccountSet</c>, an older way to change some of the settings.</summary>
[Flags]
public enum AccountSetFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>Payments to the account need a destination tag.</summary>
    tfRequireDestTag = 0x00010000,

    /// <summary>Payments need no destination tag any more.</summary>
    tfOptionalDestTag = 0x00020000,

    /// <summary>Holding the account's tokens needs its approval.</summary>
    tfRequireAuth = 0x00040000,

    /// <summary>Holding the account's tokens needs no approval any more.</summary>
    tfOptionalAuth = 0x00080000,

    /// <summary>Ask others not to send the account XAH.</summary>
    tfDisallowXRP = 0x00100000,

    /// <summary>Stop asking that.</summary>
    tfAllowXRP = 0x00200000,

    /// <summary>The signature has to be in its one canonical form; every new transaction has it anyway.</summary>
    tfFullyCanonicalSig = 0x80000000,
}

/// <summary>A setting of an account, as <c>SetFlag</c> and <c>ClearFlag</c> number them.</summary>
public enum AccountSetAsfFlag : uint
{
    /// <summary>Payments to the account need a destination tag.</summary>
    asfRequireDest = 1,

    /// <summary>Holding the account's tokens needs its approval.</summary>
    asfRequireAuth = 2,

    /// <summary>Others are asked not to send the account XAH.</summary>
    asfDisallowXRP = 3,

    /// <summary>The master key cannot sign.</summary>
    asfDisableMaster = 4,

    /// <summary>The ledger keeps the id of the account's latest transaction.</summary>
    asfAccountTxnID = 5,

    /// <summary>
    /// The account gives up freezing its trust lines; it cannot be undone. A global freeze that is there, or is set later, can then
    /// never be lifted.
    /// </summary>
    asfNoFreeze = 6,

    /// <summary>
    /// All tokens of the account are frozen. With <see cref="asfNoFreeze"/> this is final: clearing it gives <c>tesSUCCESS</c> and
    /// changes nothing.
    /// </summary>
    asfGlobalFreeze = 7,

    /// <summary>Payments may pass through the account's new trust lines.</summary>
    asfDefaultRipple = 8,

    /// <summary>Only approved senders can pay the account.</summary>
    asfDepositAuth = 9,

    /// <summary>The account named in <c>NFTokenMinter</c> may mint for this one.</summary>
    asfAuthorizedNFTokenMinter = 10,

    /// <summary>The account's hooks also run after transactions that only touch it, and the account pays for that.</summary>
    asfTshCollect = 11,

    /// <summary>Others cannot make NFToken offers to the account.</summary>
    asfDisallowIncomingNFTokenOffer = 12,

    /// <summary>Others cannot write checks to the account.</summary>
    asfDisallowIncomingCheck = 13,

    /// <summary>Others cannot open payment channels to the account.</summary>
    asfDisallowIncomingPayChan = 14,

    /// <summary>Others cannot create trust lines to the account.</summary>
    asfDisallowIncomingTrustline = 15,

    /// <summary>Others cannot send the account a <c>Remit</c>.</summary>
    asfDisallowIncomingRemit = 16,

    /// <summary>The account may take back its tokens from holders; it cannot be undone.</summary>
    asfAllowTrustLineClawback = 17,
}
