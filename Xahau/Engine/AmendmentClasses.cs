using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Xahau.Engine;

/// <summary>What an amendment means for a quote.</summary>
internal enum AmendmentClass
{
    /// <summary>A quote is the same with and without it.</summary>
    NoEffect,

    /// <summary>The engine follows it in either state.</summary>
    Rule,

    /// <summary>The engine only computes with it: not enabled, a market is refused, unless it is retired.</summary>
    AssumedOn,

    /// <summary>The engine does not have its behaviour: enabled, a market is refused, whatever the caller accepts.</summary>
    Unsupported,
}

/// <summary>One amendment of the pinned release.</summary>
/// <param name="Name">The name in <c>features.macro</c>.</param>
/// <param name="Id">The id in a ledger: SHA-512Half of the name.</param>
/// <param name="Class">What it means for a quote.</param>
/// <param name="Retired">The node has its behaviour whatever a ledger records.</param>
/// <param name="Supported">
/// The pinned release can have it enabled. One that it cannot comes with a later release, whose code nobody has read:
/// enabled, it is treated like an unknown one.
/// </param>
/// <param name="Reason">Why it is of this class; a place is one of the node at the pinned commit.</param>
internal sealed record AmendmentEntry(
    string Name, string Id, AmendmentClass Class, bool Retired, bool Supported, string Reason);

/// <summary>
/// Every amendment of the pinned release, classed by hand. <c>Xahau/Protocol/amendments.json</c> is what the sources
/// say; a test is red while it names one that is not here.
/// </summary>
internal static class AmendmentClasses
{
    /// <summary>The reason of an amendment that the searched sources do not ask for.</summary>
    internal const string NotAskedReason = "not asked in offers and payments";

    /// <summary><c>Supported::no</c> in <c>features.macro</c>.</summary>
    private static readonly HashSet<string> NotInTheRelease = new(StringComparer.Ordinal)
    {
        "AMM", "AMMClawback", "Credentials", "DID", "DynamicNFT", "HookOnV2", "InvariantsV1_1", "JsonTx", "MPTokensV1",
        "NFTokenMintOffer", "OwnerPaysFee", "PermissionedDomains", "XChainBridge",
    };

    internal static IReadOnlyList<AmendmentEntry> All { get; } = new[]
    {
        // The engine has it as a rule.
        Entry("fixUniversalNumber", AmendmentClass.Rule, "Arithmetic of token amounts (Transactor.cpp:2233); the engine follows it."),
        Entry("PaychanAndEscrowForTokens", AmendmentClass.Rule, "What is locked on a trust line is withheld (View.cpp:367)."),
        Entry("fixReducedOffersV2", AmendmentClass.Rule, "An offer cut to an input limit is sized rounded down (Offer.h:258)."),
        Entry("fixFillOrKill", AmendmentClass.Rule, "What fill-or-kill requires to be received or spent (StrandFlow.h:862)."),
        Entry("XahauGenesis", AmendmentClass.Rule, "The first Sequence of a new account is the close time of the parent ledger (View.h:1273)."),
        Entry("DeletableAccounts", AmendmentClass.Rule, "Without XahauGenesis the first Sequence of a new account is the ledger (View.h:1283). It also decides whether a failed direct send of a token is reported (View.cpp:1379), which takes a full directory or a broken ledger."),

        // The engine assumes it on.
        Entry("Flow", AmendmentClass.AssumedOn, "The library computes with the payment engine. Without the amendment the node only logs, and computes with it too (RippleCalc.cpp:62)."),
        Entry("FlowCross", AmendmentClass.AssumedOn, "Offers cross through the payment engine (BookStep.cpp:741, CreateOffer.cpp:946)."),
        Entry("FlowSortStrands", AmendmentClass.AssumedOn, "Order in which strands are used (StrandFlow.h:450)."),
        Entry("fix1515", AmendmentClass.AssumedOn, "Limit of offers that one book step takes (BookStep.cpp:87)."),
        Entry("fix1781", AmendmentClass.AssumedOn, "Loops through XAH are refused (XRPEndpointStep.cpp:364)."),
        Entry("fixQualityUpperBound", AmendmentClass.AssumedOn, "Upper bound of the quality of a direct step (DirectStep.cpp:846)."),
        Entry("fixRmSmallIncreasedQOffers", AmendmentClass.AssumedOn, "Small offers whose quality got worse are removed (OfferStream.cpp:157)."),
        Entry("fixReducedOffersV1", AmendmentClass.AssumedOn, "An offer cut to an output limit is sized rounded down (OfferStream.cpp:186, Offer.h:241)."),
        Entry("fix1578", AmendmentClass.AssumedOn, "A killed fill-or-kill offer gives tecKILLED (CreateOffer.cpp:1208)."),
        Entry("ImmediateOfferKilled", AmendmentClass.AssumedOn, "An immediate-or-cancel offer that takes nothing gives tecKILLED (CreateOffer.cpp:1218)."),
        Entry("DepositAuth", AmendmentClass.AssumedOn, "An account may require authorization for payments to it (Payment.cpp:392)."),
        Entry("DepositPreauth", AmendmentClass.AssumedOn, "Preauthorization of payments, and the codes of offers that came with it (Payment.cpp:396, CreateOffer.cpp:217)."),
        Entry("fixSTAmountCanonicalize", AmendmentClass.AssumedOn, "Canonical form of native amounts in arithmetic (Transactor.cpp:2232)."),
        Entry("TicketBatch", AmendmentClass.AssumedOn, "Tickets in place of a Sequence (Transactor.cpp:770)."),
        Entry("Hooks", AmendmentClass.AssumedOn, "OfferID of an offer (CreateOffer.cpp:172)."),
        Entry("XRPFees", AmendmentClass.AssumedOn, "The reserves are read in drops from FeeSettings (Ledger.cpp:701)."),
        Retired("TickSize", AmendmentClass.AssumedOn, "Retired: tick sizes are applied whatever the ledger lists."),
        Retired("fix1373", AmendmentClass.AssumedOn, "Retired: the checks of direct steps that came with it are always made."),

        // Without it the node takes these accounts before the result of the transaction is known, so that an outcome other
        // than a success charges accounts that the state the engine leaves does not show.
        Entry("IOUIssuerWeakTSH", AmendmentClass.AssumedOn, "Which accounts collect after offers and payments (Payment.cpp:448, CreateOffer.cpp:1333, Transactor.cpp:2737)."),

        // The engine cannot do it.
        Entry("AMM", AmendmentClass.Unsupported, "The engine of this library quotes no pool of Xahau (AMMCore.cpp:130)."),
        Entry("OwnerPaysFee", AmendmentClass.Unsupported, "The owner of an offer would pay the transfer fee (RippleCalc.cpp:96)."),

        // Asked for in offers and payments or beside them, without effect on what a quote says.
        Entry("NamedHooks", AmendmentClass.NoEffect, "Named hooks count as listening to every transaction (Transactor.cpp:260)."),
        Entry("BalanceRewards", AmendmentClass.NoEffect, "Counters of the reward, no balance (Transactor.cpp:2537)."),
        Entry("IOURewardClaim", AmendmentClass.NoEffect, "Counters of the reward on a trust line, no balance (Transactor.cpp:2547)."),
        Entry("fix240819", AmendmentClass.NoEffect, "Which field of the metadata the reward counters are read from (Transactor.cpp:2545)."),
        Entry("Touch", AmendmentClass.NoEffect, "A counter of an account (Transactor.cpp:1384)."),
        Entry("fixProvisionalDoubleThreading", AmendmentClass.NoEffect, "Threading and metadata (ApplyStateTable.cpp:276)."),
        Entry("fixCheckThreading", AmendmentClass.NoEffect, "Threading of checks (ApplyStateTable.cpp:808)."),
        Entry("fixPreviousTxnID", AmendmentClass.NoEffect, "Which entries record their previous transaction (STLedgerEntry.cpp:149)."),
        Entry("fixTakerDryOfferRemoval", AmendmentClass.NoEffect, "Crossing code from before FlowCross (CreateOffer.cpp:517)."),
        Entry("DeepFreeze", AmendmentClass.NoEffect, "A check after the engine of what a transaction does to frozen lines (InvariantCheck.cpp:754); the flags of a deep freeze are read without asking. The engine refuses a result that the check would refuse."),
        Entry("Clawback", AmendmentClass.NoEffect, "Whether tokens can be locked at all (View.h:789), which offers and payments do not do."),
        Entry("ZeroB2M", AmendmentClass.NoEffect, "A check of another transaction type (InvariantCheck.cpp:175)."),
        Entry("InvariantsV1_1", AmendmentClass.NoEffect, "A check after the engine (InvariantCheck.cpp:505)."),
        Entry("fixIOULockedBalanceInvariant", AmendmentClass.NoEffect, "A check after the engine that compares the final balance of a line with its lock (InvariantCheck.cpp:1981). The engine refuses a result that ends below a lock."),
        Entry("fixNFTokenPageLinks", AmendmentClass.NoEffect, "A check of pages of other transactions (InvariantCheck.cpp:1185)."),
        Entry("PWALoader", AmendmentClass.NoEffect, "A check of entries that offers and payments do not touch (InvariantCheck.cpp:2032)."),
        Entry("MPTokensV1", AmendmentClass.NoEffect, "Only for payments of an MPT, which no amount of the library can be (Payment.cpp:96)."),
        Entry("Credentials", AmendmentClass.NoEffect, "Only for CredentialIDs, which no transaction of the library has (Payment.cpp:70)."),
        Entry("PermissionedDomains", AmendmentClass.NoEffect, "Only for fields that no transaction of the library has."),
        Entry("JsonTx", AmendmentClass.NoEffect, "A form of signing and numbering that the wallet does not make (Transactor.cpp:764, apply.cpp:67)."),
        Entry("OnChainManifests", AmendmentClass.NoEffect, "Transactions of manifests, which are not offers or payments (Transactor.cpp:741)."),
        Entry("Import", AmendmentClass.NoEffect, "The first transaction of an imported account, which is not an offer or a payment (Transactor.cpp:722)."),
        Entry("RequireFullyCanonicalSig", AmendmentClass.NoEffect, "Which signatures are taken (apply.cpp:189)."),
        Entry("fixMasterKeyAsRegularKey", AmendmentClass.NoEffect, "Which key may sign (Transactor.cpp:1157)."),
        Entry("RNG", AmendmentClass.NoEffect, "Random numbers for hooks (HookAPI.cpp:1947)."),
        Entry("Cron", AmendmentClass.NoEffect, "A transaction type of its own, and its part of hooks (applyHook.cpp:2374)."),
        Entry("ExtendedHookState", AmendmentClass.NoEffect, "Size of hook state (applyHook.cpp:934)."),
        Entry("HooksUpdate1", AmendmentClass.NoEffect, "What hooks can do (applyHook.cpp:1648)."),
        Entry("fixXahauV3", AmendmentClass.NoEffect, "What hooks are told (applyHook.cpp:1085)."),
        Entry("fixHookAPI20251128", AmendmentClass.NoEffect, "Which hooks run after the transaction (Transactor.cpp:1957)."),
        Entry("fix20260929", AmendmentClass.NoEffect, "Refuses an empty HookName, which no transaction of the library has (Transactor.cpp:265)."),
        Entry("fix20261005", AmendmentClass.NoEffect, "Touch counters, reward marks and emitted transactions (Transactor.cpp:1404)."),
        Entry("EscrowDestinationCancel", AmendmentClass.NoEffect, "Cancelling of escrows (applyHook.cpp:389)."),
        Entry("PriceOracle", AmendmentClass.NoEffect, "Another transaction type, and its part of hooks (applyHook.cpp:2303)."),
        Entry("XChainBridge", AmendmentClass.NoEffect, "Other transaction types."),
        Entry("DID", AmendmentClass.NoEffect, "Another transaction type, and its part of hooks (applyHook.cpp:2239)."),
        Entry("fixPageCap", AmendmentClass.NoEffect, "Only a directory of more than 262,144 pages (ApplyView.cpp:94)."),
        Entry("AMMClawback", AmendmentClass.NoEffect, "Nothing without AMM."),
        Entry("fixInnerObjTemplate", AmendmentClass.NoEffect, "Templates of inner objects, which matter to AMM only (STObject.cpp:74)."),
        Entry("NonFungibleTokensV1_1", AmendmentClass.NoEffect, "Asked only as another name for NFT amendments (Rules.cpp:133)."),
        Entry("HookAPISerializedType240", AmendmentClass.NoEffect, "Which serialized fields hooks can read (HookAPI.cpp:3143)."),
        Entry("fixHookMap", AmendmentClass.NoEffect, "Grants for the state that a hook sets in another account (HookAPI.cpp:2136)."),
        Entry("fixFloatDivide", AmendmentClass.NoEffect, "Division of numbers in hooks (HookAPI.cpp:2792)."),
        Entry("fixCronStacking", AmendmentClass.NoEffect, "Which cron transactions are put into a ledger (TxQ.cpp:1513)."),
        Entry("fixNFTokenDirV1", AmendmentClass.NoEffect, "Asked only where NonFungibleTokensV1_1 stands for it (Rules.cpp:130)."),
        Entry("fixNFTokenNegOffer", AmendmentClass.NoEffect, "Asked only where NonFungibleTokensV1_1 stands for it (Rules.cpp:130)."),
        Entry("NonFungibleTokensV1", AmendmentClass.NoEffect, "Asked only where NonFungibleTokensV1_1 stands for it (Rules.cpp:130)."),

        // The sources that offers and payments go through do not ask for these.
        NotAsked("CheckCashMakesTrustLine"),
        NotAsked("Checks"),
        RetiredNotAsked("CryptoConditions"),
        NotAsked("CryptoConditionsSuite"),
        NotAsked("DisallowIncoming"),
        NotAsked("DynamicNFT"),
        RetiredNotAsked("EnforceInvariants"),
        RetiredNotAsked("Escrow"),
        NotAsked("ExpandedSignerList"),
        RetiredNotAsked("FeeEscalation"),
        NotAsked("HardenedValidations"),
        NotAsked("HookCanEmit"),
        NotAsked("HookOnV2"),
        NotAsked("HookOnV2_1"),
        NotAsked("HooksUpdate2"),
        RetiredNotAsked("MultiSign"),
        NotAsked("MultiSignReserve"),
        NotAsked("NFTokenMintOffer"),
        NotAsked("NegativeUNL"),
        RetiredNotAsked("PayChan"),
        NotAsked("Remarks"),
        NotAsked("Remit"),
        RetiredNotAsked("SortedDirectories"),
        RetiredNotAsked("TrustSetAuth"),
        NotAsked("URIToken"),
        RetiredNotAsked("fix1201"),
        RetiredNotAsked("fix1368"),
        RetiredNotAsked("fix1512"),
        NotAsked("fix1513"),
        RetiredNotAsked("fix1523"),
        RetiredNotAsked("fix1528"),
        NotAsked("fix1543"),
        NotAsked("fix1571"),
        NotAsked("fix1623"),
        NotAsked("fix20250131"),
        RetiredNotAsked("fix240911"),
        NotAsked("fixAmendmentMajorityCalc"),
        NotAsked("fixDisallowIncomingV1"),
        NotAsked("fixEnforceNFTokenTrustline"),
        NotAsked("fixGuardDepth32"),
        NotAsked("fixImportIssuer"),
        NotAsked("fixInvalidTxFlags"),
        NotAsked("fixNFTokenRemint"),
        NotAsked("fixNFTokenReserve"),
        NotAsked("fixNSDelete"),
        NotAsked("fixNonFungibleTokensV1_2"),
        NotAsked("fixPayChanRecipientOwnerDir"),
        NotAsked("fixReduceImport"),
        NotAsked("fixRemoveNFTokenAutoTrustLine"),
        NotAsked("fixRewardClaimFlags"),
        NotAsked("fixTrustLinesToSelf"),
        RetiredNotAsked("fixXahauV1"),
        RetiredNotAsked("fixXahauV2"),
    };

    private static readonly Dictionary<string, AmendmentEntry> ById = All.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, AmendmentEntry> ByName = All.ToDictionary(a => a.Name, StringComparer.Ordinal);

    /// <returns>The entry, or null for an amendment the library does not know.</returns>
    internal static AmendmentEntry? Find(string id) => ById.GetValueOrDefault(id);

    /// <summary>The entry of an amendment that the library names itself.</summary>
    internal static AmendmentEntry Named(string name) => ByName[name];

    private static AmendmentEntry Entry(string name, AmendmentClass amendmentClass, string reason)
        => new(name, IdOf(name), amendmentClass, false, !NotInTheRelease.Contains(name), reason);

    private static AmendmentEntry Retired(string name, AmendmentClass amendmentClass, string reason)
        => new(name, IdOf(name), amendmentClass, true, true, reason);

    private static AmendmentEntry NotAsked(string name) => Entry(name, AmendmentClass.NoEffect, NotAskedReason);

    private static AmendmentEntry RetiredNotAsked(string name) => Retired(name, AmendmentClass.NoEffect, NotAskedReason);

    private static string IdOf(string name) => Convert.ToHexString(SHA512.HashData(Encoding.UTF8.GetBytes(name)), 0, 32);
}
