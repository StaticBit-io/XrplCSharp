using System;
using System.Collections.Generic;

namespace Xahau.Models.Transactions;

/// <summary>
/// The transaction types of Xahau, with the numbers they have there. The XRP Ledger uses many of the numbers for other
/// types.
/// </summary>
/// <remarks>
/// Every type of the definitions this library was made for is listed, also those whose amendment is not enabled.
/// </remarks>
public enum XahauTransactionType
{
    /// <summary>A type that this version of the library does not know. The network has no such number.</summary>
    Unknown = -1,

    /// <summary><c>Payment</c>.</summary>
    Payment = 0,

    /// <summary><c>EscrowCreate</c>.</summary>
    EscrowCreate = 1,

    /// <summary><c>EscrowFinish</c>.</summary>
    EscrowFinish = 2,

    /// <summary><c>AccountSet</c>.</summary>
    AccountSet = 3,

    /// <summary><c>EscrowCancel</c>.</summary>
    EscrowCancel = 4,

    /// <summary><c>SetRegularKey</c>.</summary>
    SetRegularKey = 5,

    /// <summary><c>OfferCreate</c>.</summary>
    OfferCreate = 7,

    /// <summary><c>OfferCancel</c>.</summary>
    OfferCancel = 8,

    /// <summary><c>TicketCreate</c>.</summary>
    TicketCreate = 10,

    /// <summary><c>SignerListSet</c>.</summary>
    SignerListSet = 12,

    /// <summary><c>PaymentChannelCreate</c>.</summary>
    PaymentChannelCreate = 13,

    /// <summary><c>PaymentChannelFund</c>.</summary>
    PaymentChannelFund = 14,

    /// <summary><c>PaymentChannelClaim</c>.</summary>
    PaymentChannelClaim = 15,

    /// <summary><c>CheckCreate</c>.</summary>
    CheckCreate = 16,

    /// <summary><c>CheckCash</c>.</summary>
    CheckCash = 17,

    /// <summary><c>CheckCancel</c>.</summary>
    CheckCancel = 18,

    /// <summary><c>DepositPreauth</c>.</summary>
    DepositPreauth = 19,

    /// <summary><c>TrustSet</c>.</summary>
    TrustSet = 20,

    /// <summary><c>AccountDelete</c>.</summary>
    AccountDelete = 21,

    /// <summary><c>SetHook</c>.</summary>
    SetHook = 22,

    /// <summary><c>NFTokenMint</c>.</summary>
    NFTokenMint = 25,

    /// <summary><c>NFTokenBurn</c>.</summary>
    NFTokenBurn = 26,

    /// <summary><c>NFTokenCreateOffer</c>.</summary>
    NFTokenCreateOffer = 27,

    /// <summary><c>NFTokenCancelOffer</c>.</summary>
    NFTokenCancelOffer = 28,

    /// <summary><c>NFTokenAcceptOffer</c>.</summary>
    NFTokenAcceptOffer = 29,

    /// <summary><c>Clawback</c>.</summary>
    Clawback = 30,

    /// <summary><c>AMMClawback</c>.</summary>
    AMMClawback = 31,

    /// <summary><c>AMMCreate</c>.</summary>
    AMMCreate = 35,

    /// <summary><c>AMMDeposit</c>.</summary>
    AMMDeposit = 36,

    /// <summary><c>AMMWithdraw</c>.</summary>
    AMMWithdraw = 37,

    /// <summary><c>AMMVote</c>.</summary>
    AMMVote = 38,

    /// <summary><c>AMMBid</c>.</summary>
    AMMBid = 39,

    /// <summary><c>AMMDelete</c>.</summary>
    AMMDelete = 40,

    /// <summary><c>URITokenMint</c>.</summary>
    URITokenMint = 45,

    /// <summary><c>URITokenBurn</c>.</summary>
    URITokenBurn = 46,

    /// <summary><c>URITokenBuy</c>.</summary>
    URITokenBuy = 47,

    /// <summary><c>URITokenCreateSellOffer</c>.</summary>
    URITokenCreateSellOffer = 48,

    /// <summary><c>URITokenCancelSellOffer</c>.</summary>
    URITokenCancelSellOffer = 49,

    /// <summary><c>XChainCreateClaimID</c>.</summary>
    XChainCreateClaimID = 50,

    /// <summary><c>XChainCommit</c>.</summary>
    XChainCommit = 51,

    /// <summary><c>XChainClaim</c>.</summary>
    XChainClaim = 52,

    /// <summary><c>XChainAccountCreateCommit</c>.</summary>
    XChainAccountCreateCommit = 53,

    /// <summary><c>XChainAddClaimAttestation</c>.</summary>
    XChainAddClaimAttestation = 54,

    /// <summary><c>XChainAddAccountCreateAttestation</c>.</summary>
    XChainAddAccountCreateAttestation = 55,

    /// <summary><c>XChainModifyBridge</c>.</summary>
    XChainModifyBridge = 56,

    /// <summary><c>XChainCreateBridge</c>.</summary>
    XChainCreateBridge = 57,

    /// <summary><c>DIDSet</c>.</summary>
    DIDSet = 58,

    /// <summary><c>DIDDelete</c>.</summary>
    DIDDelete = 59,

    /// <summary><c>OracleSet</c>.</summary>
    OracleSet = 60,

    /// <summary><c>OracleDelete</c>.</summary>
    OracleDelete = 61,

    /// <summary><c>LedgerStateFix</c>.</summary>
    LedgerStateFix = 62,

    /// <summary><c>MPTokenIssuanceCreate</c>.</summary>
    MPTokenIssuanceCreate = 63,

    /// <summary><c>MPTokenIssuanceDestroy</c>.</summary>
    MPTokenIssuanceDestroy = 64,

    /// <summary><c>MPTokenIssuanceSet</c>.</summary>
    MPTokenIssuanceSet = 65,

    /// <summary><c>MPTokenAuthorize</c>.</summary>
    MPTokenAuthorize = 66,

    /// <summary><c>CredentialCreate</c>.</summary>
    CredentialCreate = 67,

    /// <summary><c>CredentialAccept</c>.</summary>
    CredentialAccept = 68,

    /// <summary><c>CredentialDelete</c>.</summary>
    CredentialDelete = 69,

    /// <summary><c>NFTokenModify</c>.</summary>
    NFTokenModify = 70,

    /// <summary><c>PermissionedDomainSet</c>.</summary>
    PermissionedDomainSet = 71,

    /// <summary><c>PermissionedDomainDelete</c>.</summary>
    PermissionedDomainDelete = 72,

    /// <summary><c>Entropy</c>.</summary>
    Entropy = 89,

    /// <summary><c>SetManifest</c>.</summary>
    SetManifest = 91,

    /// <summary><c>Cron</c>.</summary>
    Cron = 92,

    /// <summary><c>CronSet</c>.</summary>
    CronSet = 93,

    /// <summary><c>SetRemarks</c>.</summary>
    SetRemarks = 94,

    /// <summary><c>Remit</c>.</summary>
    Remit = 95,

    /// <summary><c>GenesisMint</c>.</summary>
    GenesisMint = 96,

    /// <summary><c>Import</c>.</summary>
    Import = 97,

    /// <summary><c>ClaimReward</c>.</summary>
    ClaimReward = 98,

    /// <summary><c>Invoke</c>.</summary>
    Invoke = 99,

    /// <summary><c>EnableAmendment</c>.</summary>
    EnableAmendment = 100,

    /// <summary><c>SetFee</c>.</summary>
    SetFee = 101,

    /// <summary><c>UNLModify</c>.</summary>
    UNLModify = 102,

    /// <summary><c>EmitFailure</c>.</summary>
    EmitFailure = 103,

    /// <summary><c>UNLReport</c>.</summary>
    UNLReport = 104,
}

internal static class XahauTransactionTypes
{
    private static readonly Dictionary<string, XahauTransactionType> ByName = Names();

    /// <summary>
    /// The type with a name as the node writes it, or <see cref="XahauTransactionType.Unknown"/>.
    /// <c>Enum.TryParse</c> would also take numbers, lists and spaces.
    /// </summary>
    internal static XahauTransactionType Parse(string? name)
        => name is not null && ByName.TryGetValue(name, out XahauTransactionType type) ? type : XahauTransactionType.Unknown;

    private static Dictionary<string, XahauTransactionType> Names()
    {
        Dictionary<string, XahauTransactionType> names = new(StringComparer.Ordinal);
        foreach (XahauTransactionType type in Enum.GetValues<XahauTransactionType>())
            names[type.ToString()] = type;
        return names;
    }
}
