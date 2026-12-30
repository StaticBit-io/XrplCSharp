using System.Collections.Generic;

namespace XahauProtocolTool;

/// <summary>
/// What the sources of the ledger entries do not say in a form that can be read: which type a flag of
/// <c>LedgerFormats.h</c> belongs to, where only a comment names it, and which types cannot exist yet. The generator
/// refuses a flag that is nowhere here and a name the sources no longer have. After an edit, <c>table</c> rewrites
/// <c>ledger-entries.json</c>.
/// </summary>
internal static class LedgerEntryCategories
{
    /// <summary>Types of amendments that are not enabled. They are read as unknown objects.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Amendments = new Dictionary<string, string>
    {
        ["NFTokenOffer"] = "NonFungibleTokensV1",
        ["NFTokenPage"] = "NonFungibleTokensV1",
        ["AMM"] = "AMM",
        ["Bridge"] = "XChainBridge",
        ["XChainOwnedClaimID"] = "XChainBridge",
        ["XChainOwnedCreateAccountClaimID"] = "XChainBridge",
        ["DID"] = "DID",
        ["MPTokenIssuance"] = "MPTokensV1",
        ["MPToken"] = "MPTokensV1",
        ["Credential"] = "Credentials",
        ["PermissionedDomain"] = "PermissionedDomains",
    };

    /// <summary>The flags of each type, after the comments of <c>enum LedgerSpecificFlags</c>.</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> Flags = new Dictionary<string, string[]>
    {
        ["AccountRoot"] = new[]
        {
            "lsfPasswordSpent", "lsfRequireDestTag", "lsfRequireAuth", "lsfDisallowXRP", "lsfDisableMaster",
            "lsfNoFreeze", "lsfGlobalFreeze", "lsfDefaultRipple", "lsfDepositAuth", "lsfTshCollect",
            "lsfDisallowIncomingNFTokenOffer", "lsfDisallowIncomingCheck", "lsfDisallowIncomingPayChan",
            "lsfDisallowIncomingTrustline", "lsfURITokenIssuer", "lsfDisallowIncomingRemit",
            "lsfAllowTrustLineClawback",
        },
        ["Offer"] = new[] { "lsfPassive", "lsfSell" },
        ["RippleState"] = new[]
        {
            "lsfLowReserve", "lsfHighReserve", "lsfLowAuth", "lsfHighAuth", "lsfLowNoRipple", "lsfHighNoRipple",
            "lsfLowFreeze", "lsfHighFreeze", "lsfLowDeepFreeze", "lsfHighDeepFreeze", "lsfAMMNode",
        },
        ["SignerList"] = new[] { "lsfOneOwnerCount" },
        ["DirectoryNode"] = new[] { "lsfNFTokenBuyOffers", "lsfNFTokenSellOffers", "lsfEmittedDir" },
        ["NFTokenOffer"] = new[] { "lsfSellNFToken" },
        ["URIToken"] = new[] { "lsfBurnable" },
        ["MPTokenIssuance"] = new[]
        {
            "lsfMPTLocked", "lsfMPTCanLock", "lsfMPTRequireAuth", "lsfMPTCanEscrow", "lsfMPTCanTrade",
            "lsfMPTCanTransfer", "lsfMPTCanClawback",
        },
        ["MPToken"] = new[] { "lsfMPTLocked", "lsfMPTAuthorized" },
        ["Credential"] = new[] { "lsfAccepted" },
    };

    /// <summary>The flags of a remark, which is a part of an object and not a type.</summary>
    internal static readonly string[] RemarkFlags = { "lsfImmutable" };
}
