using System;
using System.Collections.Generic;

using Xahau.Protocol;

namespace XahauProtocolTool;

/// <summary>
/// WRITTEN BY HAND. What the table needs and no source file of <c>xahaud</c> says in a form that can be read:
/// what the library may do with each type, and which declarations of <c>TxFlags.h</c> belong to which type.
/// The generator fails when a type, a mask or a flag of the sources is missing here, and when an entry here names
/// something the sources no longer have. After an edit, <c>table</c> rewrites <c>transactions.json</c>.
/// </summary>
internal static class TransactionCategories
{
    /// <summary>Section 7 of the Xahau design. A new type has to be put into one of the four lists.</summary>
    internal static readonly IReadOnlyDictionary<string, XahauCategory> Categories = ByName(
        (XahauCategory.Signable, new[]
        {
            // Of Xahau.
            "SetHook", "Invoke", "Remit", "Import", "ClaimReward", "CronSet", "SetRemarks", "URITokenMint",
            "URITokenBurn", "URITokenBuy", "URITokenCreateSellOffer", "URITokenCancelSellOffer",
            // Inherited from the XRP Ledger.
            "Payment", "AccountSet", "SetRegularKey", "SignerListSet", "TrustSet", "DepositPreauth", "TicketCreate",
            "Clawback", "OfferCreate", "OfferCancel", "EscrowCreate", "EscrowFinish", "EscrowCancel",
            "PaymentChannelCreate", "PaymentChannelFund", "PaymentChannelClaim", "CheckCreate", "CheckCash",
            "CheckCancel", "OracleSet", "OracleDelete",
        }),
        // Signed by the keys of a validator manifest (section 8.6).
        (XahauCategory.Relayed, new[] { "SetManifest" }),
        (XahauCategory.Readable, new[]
        {
            "Cron", "EmitFailure", "Entropy", "GenesisMint", "UNLReport", "EnableAmendment", "SetFee", "UNLModify",
            // Its amendment, DeletableAccounts, is vetoed. Only DeleteAccount.cpp names it.
            "AccountDelete",
        }),
        (XahauCategory.Unknown, new[]
        {
            "NFTokenMint", "NFTokenBurn", "NFTokenCreateOffer", "NFTokenCancelOffer", "NFTokenAcceptOffer",
            "NFTokenModify",
            "AMMClawback", "AMMCreate", "AMMDeposit", "AMMWithdraw", "AMMVote", "AMMBid", "AMMDelete",
            "XChainCreateClaimID", "XChainCommit", "XChainClaim", "XChainAccountCreateCommit",
            "XChainAddClaimAttestation", "XChainAddAccountCreateAttestation", "XChainModifyBridge",
            "XChainCreateBridge",
            "DIDSet", "DIDDelete", "LedgerStateFix",
            "MPTokenIssuanceCreate", "MPTokenIssuanceDestroy", "MPTokenIssuanceSet", "MPTokenAuthorize",
            "CredentialCreate", "CredentialAccept", "CredentialDelete",
            "PermissionedDomainSet", "PermissionedDomainDelete",
        }));

    /// <summary>
    /// The masks of <c>TxFlags.h</c> that the transactors of a type test <c>Flags</c> against, or the enumeration
    /// where there is no mask. A type with several masks has the flags of all of them.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string[]> Flags = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["AccountSet"] = new[] { "tfAccountSetMask" },
        ["OfferCreate"] = new[] { "tfOfferCreateMask" },
        ["Payment"] = new[] { "tfPaymentMask", "tfMPTPaymentMask" },
        ["TrustSet"] = new[] { "tfTrustSetMask" },
        ["EnableAmendment"] = new[] { "EnableAmendmentFlags" },
        ["PaymentChannelClaim"] = new[] { "tfPayChanClaimMask" },
        ["NFTokenMint"] = new[]
        {
            "tfNFTokenMintMask", "tfNFTokenMintOldMask", "tfNFTokenMintMaskWithMutable",
            "tfNFTokenMintOldMaskWithMutable",
        },
        ["NFTokenCreateOffer"] = new[] { "tfNFTokenCreateOfferMask" },
        ["NFTokenCancelOffer"] = new[] { "tfNFTokenCancelOfferMask" },
        ["NFTokenAcceptOffer"] = new[] { "tfNFTokenAcceptOfferMask" },
        ["MPTokenIssuanceCreate"] = new[] { "tfMPTokenIssuanceCreateMask" },
        ["MPTokenIssuanceDestroy"] = new[] { "tfMPTokenIssuanceDestroyMask" },
        ["MPTokenAuthorize"] = new[] { "tfMPTokenAuthorizeMask" },
        ["MPTokenIssuanceSet"] = new[] { "tfMPTokenIssuanceSetMask" },
        ["URITokenMint"] = new[] { "tfURITokenMintMask" },
        ["URITokenBurn"] = new[] { "tfURITokenNonMintMask" },
        ["URITokenBuy"] = new[] { "tfURITokenNonMintMask" },
        ["URITokenCreateSellOffer"] = new[] { "tfURITokenNonMintMask" },
        ["URITokenCancelSellOffer"] = new[] { "tfURITokenNonMintMask" },
        ["ClaimReward"] = new[] { "tfClaimRewardMask" },
        ["Clawback"] = new[] { "tfClawbackMask" },
        ["CronSet"] = new[] { "tfCronSetMask" },
        ["AMMDeposit"] = new[] { "tfDepositMask" },
        ["AMMWithdraw"] = new[] { "tfWithdrawMask" },
        ["AMMClawback"] = new[] { "tfAMMClawbackMask" },
        ["XChainModifyBridge"] = new[] { "tfBridgeModifyMask" },
    };

    /// <summary>The enumeration of <c>TxFlags.h</c> with the values of <c>SetFlag</c> and <c>ClearFlag</c>.</summary>
    internal static readonly IReadOnlyDictionary<string, string> SetFlagValues =
        new Dictionary<string, string>(StringComparer.Ordinal) { ["AccountSet"] = "AccountFlags" };

    /// <summary>Constants of <c>TxFlags.h</c> that are no bits of the <c>Flags</c> of a transaction.</summary>
    internal static readonly string[] NotTransactionFlags =
    {
        "tfImmutable", // A flag of one remark inside SetRemarks.
    };

    /// <summary>
    /// Types whose flags <c>server_definitions</c> leaves out although <c>TxFlags.h</c> has them. In
    /// <c>ServerDefinitions.cpp</c> <c>BridgeModifyFlags</c> has no <c>MAGIC_ENUM_FLAG</c> declaration, and its
    /// value 0x00010000 is outside the range <c>magic_enum</c> looks at without one, so the node lists none of it.
    /// </summary>
    internal static readonly string[] OmittedByNode = { "XChainModifyBridge" };

    private static IReadOnlyDictionary<string, XahauCategory> ByName(
        params (XahauCategory Category, string[] Names)[] lists)
    {
        Dictionary<string, XahauCategory> result = new Dictionary<string, XahauCategory>(StringComparer.Ordinal);
        foreach ((XahauCategory category, string[] names) in lists)
        {
            foreach (string name in names)
                result.Add(name, category);
        }
        return result;
    }
}
