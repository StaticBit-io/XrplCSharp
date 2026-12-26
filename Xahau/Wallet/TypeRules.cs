using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

using Xahau.Client;
using Xahau.Imports;
using Xahau.Models.Common;
using Xahau.Protocol;
using Xahau.Utils;

using Xrpl.Utils;

namespace Xahau.Wallet;

/// <summary>The rules of each type of transaction, after the <c>preflight</c> of its transactor.</summary>
/// <remarks>See <see cref="SigningRules"/> for where the named files are.</remarks>
internal static class TypeRules
{
    /// <summary>
    /// The account of the seed "masterpassphrase", which pays the rewards in XAH (<c>ClaimReward.cpp:95</c>).
    /// </summary>
    internal const string GenesisAccount = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

    private const string OptOut = "tfOptOut";

    /// <summary><c>hsfOVERRIDE</c>, <c>hsfNSDELETE</c> and <c>hsfCOLLECT</c>, <c>Enum.h:45-47</c>.</summary>
    private const uint HookOverride = 1;
    private const uint HookNamespaceDelete = 2;
    private const uint HookCollect = 4;

    private static ReadOnlySpan<byte> WasmMagic => [0x00, 0x61, 0x73, 0x6D];

    /// <summary><c>epoch_offset</c>: the year 2000 in seconds of Unix.</summary>
    private const uint LedgerEpoch = (uint)DateTimeUtils.RippleEpochUnixSeconds;

    private const uint QualityOne = 1_000_000_000;

    /// <summary>The longest <c>SettleDelay</c> the library takes, in seconds: 68 years.</summary>
    private const uint LongestSettleDelay = 0x7FFF_FFFF;

    private static readonly Dictionary<string, Action<TransactionFields>> Rules = new(StringComparer.Ordinal)
    {
        ["Payment"] = Payment,
        ["EscrowCreate"] = EscrowCreate,
        ["EscrowFinish"] = EscrowFinish,
        ["AccountSet"] = AccountSet,
        ["EscrowCancel"] = tx => ExactlyOne(tx, "EscrowID", "OfferSequence"),       // Escrow.cpp:736
        ["SetRegularKey"] = tx => NotSelf(tx, "RegularKey"),                        // SetRegularKey.cpp:53
        ["OfferCreate"] = OfferCreate,
        ["OfferCancel"] = OfferCancel,
        ["TicketCreate"] = TicketCreate,
        ["SignerListSet"] = SignerListSet,
        ["PaymentChannelCreate"] = PaymentChannelCreate,
        ["PaymentChannelFund"] = tx => Positive(tx, "Amount"),                      // PayChan.cpp:464
        ["PaymentChannelClaim"] = PaymentChannelClaim,
        ["CheckCreate"] = CheckCreate,
        ["CheckCash"] = CheckCash,
        ["CheckCancel"] = Nothing,
        ["DepositPreauth"] = DepositPreauth,
        ["TrustSet"] = TrustSet,
        ["SetHook"] = SetHook,
        ["Clawback"] = Clawback,
        ["URITokenMint"] = UriToken,
        ["URITokenBurn"] = Nothing,
        ["URITokenBuy"] = UriTokenBuy,
        ["URITokenCreateSellOffer"] = UriToken,
        ["URITokenCancelSellOffer"] = Nothing,
        ["OracleSet"] = OracleSet,
        ["OracleDelete"] = Nothing,
        ["CronSet"] = CronSet,
        ["SetRemarks"] = SetRemarks,
        ["Remit"] = Remit,
        ["Import"] = Import,
        ["ClaimReward"] = ClaimReward,
        ["Invoke"] = tx => AtMost(tx, "Blob", 128 * 1024),                          // Invoke.cpp:40
    };

    /// <summary>The types with an entry; a test compares them with the table.</summary>
    internal static IEnumerable<string> Types => Rules.Keys;

    internal static void Check(string type, TransactionFields transaction)
    {
        if (!Rules.TryGetValue(type, out Action<TransactionFields>? rules))
            throw new InvalidOperationException($"There are no rules for {type}.");
        rules(transaction);
    }

    /// <summary>The node has no check of its own before it looks at the ledger.</summary>
    private static void Nothing(TransactionFields tx)
    {
    }

    /// <summary>
    /// <c>Payment.cpp:88-245</c>. The limits of <c>Paths</c> are in <see cref="TransactionShape"/>.
    /// </summary>
    private static void Payment(TransactionFields tx)
    {
        uint flags = tx.Number("Flags");
        bool isPartial = (flags & Flag("Payment", "tfPartialPayment")) != 0;
        SigningRules.RefuseZeroAccount(tx, "Destination");
        Positive(tx, "Amount");
        Positive(tx, "SendMax");

        Quantity amount = tx.Amount("Amount");
        string source = tx.Has("SendMax") ? tx.Amount("SendMax").Currency : amount.Currency;
        // Payment.cpp:159. Only the currencies are compared there, not the issuers (Asset.h:195).
        if (tx.Text("Account") == tx.Text("Destination") && source == amount.Currency && !tx.Has("Paths"))
            throw tx.Refuse("Destination", "A payment to oneself in one currency needs Paths.");

        if (amount.IsMpt || (tx.Has("SendMax") && tx.Amount("SendMax").IsMpt))
        {
            // Payment.cpp:77-85, 101 and 116: the token itself is sent, so nothing else can be paid with.
            if (source != amount.Currency)
                throw tx.Refuse("SendMax", "A multi-purpose token is paid with itself only.");
            if (tx.Has("Paths"))
                throw tx.Refuse("Paths", "A payment of a multi-purpose token has no paths.");
            if ((flags & (Flag("Payment", "tfLimitQuality") | Flag("Payment", "tfNoRippleDirect"))) != 0)
                throw tx.Refuse("Flags", "A payment of a multi-purpose token has no flag but tfPartialPayment.");
        }
        else if (source == amount.Currency && amount.IsNative)
        {
            // Payment.cpp:168-204: XAH is sent directly.
            foreach (string field in new[] { "SendMax", "Paths" })
            {
                if (tx.Has(field))
                    throw tx.Refuse(field, "A payment of XAH with XAH has no such field.");
            }
            foreach (string flag in new[] { "tfPartialPayment", "tfLimitQuality", "tfNoRippleDirect" })
            {
                if ((flags & Flag("Payment", flag)) != 0)
                    throw tx.Refuse("Flags", $"A payment of XAH with XAH cannot have {flag}.");
            }
        }

        if (tx.Has("DeliverMin"))
        {
            // Payment.cpp:206-239.
            if (!isPartial)
                throw tx.Refuse("DeliverMin", "It needs the flag tfPartialPayment.");
            Positive(tx, "DeliverMin");
            NotMore(tx, "DeliverMin", "Amount");
        }
    }

    /// <summary><c>Escrow.cpp:110-171</c>.</summary>
    private static void EscrowCreate(TransactionFields tx)
    {
        Positive(tx, "Amount");
        bool hasFinish = tx.Has("FinishAfter");
        if (!hasFinish && !tx.Has("CancelAfter"))
            throw tx.Refuse("CancelAfter", "An escrow needs a CancelAfter or a FinishAfter.");
        if (hasFinish && tx.Has("CancelAfter") && tx.Number("CancelAfter") <= tx.Number("FinishAfter"))
            throw tx.Refuse("CancelAfter", "It has to be after FinishAfter.");
        if (!hasFinish && !tx.Has("Condition"))
            throw tx.Refuse("FinishAfter", "An escrow needs a FinishAfter or a Condition.");

        if (tx.Has("Condition"))
        {
            // Escrow.cpp:148-168.
            (int cost, byte[] fingerprint) = Condition(tx);
            // Stricter than the node on purpose: there is one preimage of no bytes, so a condition with this cost and another
            // hash can never be fulfilled, and the money would stay locked.
            if (cost == 0 && !fingerprint.AsSpan().SequenceEqual(SHA256.HashData(ReadOnlySpan<byte>.Empty)))
                throw tx.Refuse("Condition", "No fulfillment can satisfy it: it is for no bytes and has not their hash.");
        }
    }

    /// <summary>
    /// <c>Escrow.cpp:425</c>, and <c>463-467</c>, where the node looks after the signature.
    /// </summary>
    private static void EscrowFinish(TransactionFields tx)
    {
        ExactlyOne(tx, "EscrowID", "OfferSequence");
        if (tx.Has("Condition") != tx.Has("Fulfillment"))
            throw tx.Refuse("Condition", "A Condition and its Fulfillment come together.");
        if (!tx.Has("Condition"))
            return;

        // Escrow.cpp:389-403 and 574-579: with a pair that does not fit, the transaction never succeeds, whatever escrow is
        // named.
        (int cost, byte[] fingerprint) = Condition(tx);
        if (!PreimageCondition.TryReadFulfillment(tx.Bytes("Fulfillment"), out ReadOnlySpan<byte> preimage))
            throw tx.Refuse("Fulfillment", "It is no PREIMAGE-SHA-256 fulfillment that the node can read.");
        if (preimage.Length != cost || !fingerprint.AsSpan().SequenceEqual(SHA256.HashData(preimage)))
            throw tx.Refuse("Fulfillment", "It does not fulfil the Condition.");
    }

    private static (int Cost, byte[] Fingerprint) Condition(TransactionFields tx)
        => PreimageCondition.TryReadCondition(tx.Bytes("Condition"), out int cost, out ReadOnlySpan<byte> fingerprint)
            ? (cost, fingerprint.ToArray())
            : throw tx.Refuse(
                "Condition",
                $"It is no condition that the node can read: PREIMAGE-SHA-256, for at most {PreimageCondition.MaxPreimageBytes} "
                + "bytes.");

    /// <summary><c>SetAccount.cpp:92-244</c>. CONTENT: the document of <c>AppLoader</c>, <c>SetAccount.cpp:212-228</c>.</summary>
    private static void AccountSet(TransactionFields tx)
    {
        // Stricter than the node on purpose. It ignores a number it does not know, and the caller would believe that a
        // setting was made.
        IReadOnlyDictionary<string, uint> settings = XahauTransactionTable.Current.ByName["AccountSet"].SetFlagValues;
        foreach (string field in new[] { "SetFlag", "ClearFlag" })
        {
            if (tx.Number(field) != 0 && !settings.Values.Contains(tx.Number(field)))
                throw tx.Refuse(field, "There is no such setting.");
        }

        uint set = tx.Number("SetFlag");
        uint clear = tx.Number("ClearFlag");
        // Stricter than the node on purpose as well: SetAccount.cpp has no code that clears these two.
        foreach (string setting in new[] { "asfNoFreeze", "asfAllowTrustLineClawback" })
        {
            if (clear == settings[setting])
                throw tx.Refuse("ClearFlag", $"{setting} cannot be undone. The node would take the fee and do nothing.");
        }
        // SetAccount.cpp, doApply: without the amendment the node ignores the setting. The NetworkID was checked before.
        foreach (string field in new[] { "SetFlag", "ClearFlag" })
        {
            if (tx.Number(field) == settings["asfAuthorizedNFTokenMinter"] && tx.Number("NetworkID") == XahauNetwork.Mainnet.Id)
            {
                throw tx.Refuse(field, $"The amendment {TransactionShape.NonFungibleTokens} is not enabled, so the node ignores the setting.");
            }
        }
        // SetAccount.cpp:685-692: the field has no effect without the amendment either.
        if (tx.Has("NFTokenMinter") && tx.Number("NetworkID") == XahauNetwork.Mainnet.Id)
        {
            throw tx.Refuse(
                "NFTokenMinter", $"The amendment {TransactionShape.NonFungibleTokens} is not enabled, so the node ignores the field.");
        }
        if (set != 0 && set == clear)
            throw tx.Refuse("ClearFlag", "It is the flag that SetFlag sets.");

        // SetAccount.cpp:111-148.
        Contradiction(tx, "asfRequireAuth", "tfRequireAuth", "tfOptionalAuth");
        Contradiction(tx, "asfRequireDest", "tfRequireDestTag", "tfOptionalDestTag");
        Contradiction(tx, "asfDisallowXRP", "tfDisallowXRP", "tfAllowXRP");

        uint rate = tx.Number("TransferRate");
        if (rate != 0 && rate is < QualityOne or > 2 * QualityOne)
            throw tx.Refuse("TransferRate", $"It is 0, or from {QualityOne} to {2 * QualityOne}.");

        // Quality.h:116-117.
        uint tick = tx.Number("TickSize");
        if (tick != 0 && tick is < 3 or > 16)
            throw tx.Refuse("TickSize", "It is 0, or from 3 to 16.");

        if (tx.Size("MessageKey") > 0)
            SigningRules.RequirePublicKey(tx, "MessageKey");
        AtMost(tx, "Domain", 256);
        if (tx.Has("HookStateScale") && tx.Number("HookStateScale") is 0 or > 16)
            throw tx.Refuse("HookStateScale", "It is from 1 to 16.");
    }

    private static void Contradiction(TransactionFields tx, string setting, string setFlag, string clearFlag)
    {
        uint value = XahauTransactionTable.Current.ByName["AccountSet"].SetFlagValues[setting];
        uint flags = tx.Number("Flags");
        bool sets = tx.Number("SetFlag") == value || (flags & Flag("AccountSet", setFlag)) != 0;
        bool clears = tx.Number("ClearFlag") == value || (flags & Flag("AccountSet", clearFlag)) != 0;
        if (sets && clears)
            throw tx.Refuse("Flags", $"The transaction sets and clears {setting}.");
    }

    /// <summary><c>CreateOffer.cpp:49-132</c>.</summary>
    private static void OfferCreate(TransactionFields tx)
    {
        uint both = Flag("OfferCreate", "tfImmediateOrCancel") | Flag("OfferCreate", "tfFillOrKill");
        if ((tx.Number("Flags") & both) == both)
            throw tx.Refuse("Flags", "An offer is either tfImmediateOrCancel or tfFillOrKill.");
        NotZero(tx, "Expiration");
        NotZero(tx, "OfferSequence");
        if (tx.Has("OfferID") && tx.Has("OfferSequence"))
            throw tx.Refuse("OfferID", "An offer to replace is named by OfferID or by OfferSequence, not by both.");
        Positive(tx, "TakerPays");
        Positive(tx, "TakerGets");
        if (tx.Amount("TakerPays").IsSameAsset(tx.Amount("TakerGets")))
            throw tx.Refuse("TakerGets", "Both sides of the offer are the same.");
    }

    /// <summary><c>CancelOffer.cpp:36-44</c>.</summary>
    private static void OfferCancel(TransactionFields tx)
    {
        ExactlyOne(tx, "OfferSequence", "OfferID");
        // Stricter than the node on purpose: no offer has the number 0, and CancelOffer.cpp:144 answers tesSUCCESS.
        NotZero(tx, "OfferSequence");
    }

    /// <summary><c>CreateTicket.cpp:40</c>.</summary>
    private static void TicketCreate(TransactionFields tx)
    {
        if (tx.Number("TicketCount") is 0 or > 250)
            throw tx.Refuse("TicketCount", "It is from 1 to 250.");
    }

    /// <summary><c>SetSignerList.cpp:46-119</c> and <c>259-328</c>.</summary>
    private static void SignerListSet(TransactionFields tx)
    {
        uint quorum = tx.Number("SignerQuorum");
        if ((quorum != 0) != tx.Has("SignerEntries"))
        {
            throw tx.Refuse(
                "SignerEntries", "A list has entries and a quorum above 0. To delete it, give the quorum 0 and no entries.");
        }
        if (quorum == 0)
            return;

        IReadOnlyList<TransactionFields> entries = tx.List("SignerEntries", "SignerEntry");
        if (entries.Count is 0 or > SigningRules.MaxSigners)
            throw tx.Refuse("SignerEntries", $"There are from 1 to {SigningRules.MaxSigners} entries.");
        HashSet<string> accounts = new(StringComparer.Ordinal);
        ulong weight = 0;
        foreach (TransactionFields entry in entries)
        {
            string account = entry.Text("Account");
            if (!accounts.Add(account))
                throw entry.Refuse("Account", "The account is there twice.");
            if (account == tx.Text("Account"))
                throw entry.Refuse("Account", "An account cannot be a signer for itself.");
            // The node takes it, and then its weight can never be reached.
            if (SpecialAccounts.Nobodys.Contains(account))
                throw entry.Refuse("Account", "Nobody can sign for this account.");
            NotZero(entry, "SignerWeight");
            weight += entry.Number("SignerWeight");
        }
        if (weight < quorum)
            throw tx.Refuse("SignerQuorum", "All signers together have less weight.");
    }

    /// <summary><c>PayChan.cpp:219-244</c>.</summary>
    private static void PaymentChannelCreate(TransactionFields tx)
    {
        Positive(tx, "Amount");
        NotSelf(tx, "Destination");
        SigningRules.RequirePublicKey(tx, "PublicKey");

        if (tx.Number("SettleDelay") > LongestSettleDelay)
            throw tx.Refuse("SettleDelay", $"The library takes at most {LongestSettleDelay} seconds.");

        // The node takes it, and then closeChannel (PayChan.cpp:133) asks for a trust line of the sender with himself and
        // answers tecNO_LINE: the channel stays for good. With it neither account can be deleted (DeleteAccount.cpp:226-250).
        Quantity amount = tx.Amount("Amount");
        if (!amount.IsNative && amount.Issuer == tx.Text("Account"))
        {
            throw tx.Refuse(
                "Amount", "A channel in a token of the sender can never be closed. Open it from a second account of yours.");
        }
    }

    /// <summary><c>PayChan.cpp:636-711</c>. CONTENT: the signature, <c>PayChan.cpp:676-704</c>.</summary>
    /// <remarks>
    /// Everything that is signed is in the transaction, so the signature is checked in full. Whether the key is the one of the
    /// channel only the ledger knows.
    /// </remarks>
    private static void PaymentChannelClaim(TransactionFields tx)
    {
        Positive(tx, "Balance");
        Positive(tx, "Amount");
        if (tx.Has("Balance") && tx.Has("Amount"))
            NotMore(tx, "Balance", "Amount");

        uint both = Flag("PaymentChannelClaim", "tfClose") | Flag("PaymentChannelClaim", "tfRenew");
        if ((tx.Number("Flags") & both) == both)
            throw tx.Refuse("Flags", "A channel is closed or renewed, not both.");

        if (tx.Has("Signature"))
        {
            if (!tx.Has("PublicKey") || !tx.Has("Balance"))
                throw tx.Refuse("Signature", "It needs a PublicKey and a Balance.");
            SigningRules.RequirePublicKey(tx, "PublicKey");

            XahauAmount authorized = tx.Json[tx.Has("Amount") ? "Amount" : "Balance"]!.Deserialize<XahauAmount>()!;
            if (!XahauWallet.IsClaimSignature(
                tx.Text("PublicKey"), XahauBinary.EncodeForSigningClaim(tx.Text("Channel"), authorized), tx.Text("Signature")))
            {
                throw tx.Refuse(
                    "Signature",
                    "It is not the signature of this PublicKey for this Channel and Amount, or Balance without an Amount.");
            }
        }
        // PayChan.cpp: Amount is read only next to a Signature, which needs a Balance. Alone it does nothing.
        else if (tx.Has("Amount") && !tx.Has("Balance"))
        {
            throw tx.Refuse("Amount", "Without a Balance nothing is paid. Name the Balance, and sign the claim for the Amount.");
        }
    }

    /// <summary><c>CreateCheck.cpp:32-67</c>.</summary>
    private static void CheckCreate(TransactionFields tx)
    {
        NotSelf(tx, "Destination");
        Positive(tx, "SendMax");
        NotZero(tx, "Expiration");
    }

    /// <summary><c>CashCheck.cpp:36-66</c>.</summary>
    private static void CheckCash(TransactionFields tx)
    {
        ExactlyOne(tx, "Amount", "DeliverMin");
        Positive(tx, "Amount");
        Positive(tx, "DeliverMin");
    }

    /// <summary><c>DepositPreauth.cpp:48-103</c>.</summary>
    private static void DepositPreauth(TransactionFields tx)
    {
        string[] fields = { "Authorize", "Unauthorize", "AuthorizeCredentials", "UnauthorizeCredentials" };
        if (fields.Count(tx.Has) != 1)
            throw tx.Refuse("Authorize", "The transaction has one of the fields that authorize or unauthorize, and only one.");
        SigningRules.RefuseZeroAccount(tx, "Authorize");
        SigningRules.RefuseZeroAccount(tx, "Unauthorize");
        NotSelf(tx, "Authorize");
        Credentials(tx, "AuthorizeCredentials");
        Credentials(tx, "UnauthorizeCredentials");
    }

    /// <summary><c>checkArray</c>, <c>CredentialHelpers.cpp:229-271</c>, with the limits of <c>Protocol.h:144-147</c>.</summary>
    private static void Credentials(TransactionFields tx, string name)
    {
        if (!tx.Has(name))
            return;
        IReadOnlyList<TransactionFields> credentials = tx.List(name, "Credential");
        if (credentials.Count is 0 or > 8)
            throw tx.Refuse(name, "There are from 1 to 8 credentials.");
        HashSet<(string Issuer, string Type)> seen = new();
        foreach (TransactionFields credential in credentials)
        {
            SigningRules.RefuseZeroAccount(credential, "Issuer");
            NotEmpty(credential, "CredentialType", 64);
            if (!seen.Add((credential.Text("Issuer"), credential.Text("CredentialType"))))
                throw credential.Refuse("CredentialType", "The credential is there twice.");
        }
    }

    /// <summary><c>SetTrust.cpp:74-125</c>.</summary>
    private static void TrustSet(TransactionFields tx)
    {
        // The table has the field as optional; without it the node reads zero XAH and refuses that (SetTrust.cpp:96).
        if (!tx.Has("LimitAmount") || tx.Amount("LimitAmount") is { IsNative: true } or { Sign: < 0 })
            throw tx.Refuse("LimitAmount", "A trust line needs a limit in a token, zero or more.");

        // SetTrust.cpp:154-172. The node takes it only to delete a line to oneself, of which an old bug left two.
        if (tx.Amount("LimitAmount").Issuer == tx.Text("Account"))
        {
            throw XahauTransactionException.Rule(
                TransactionInput.Join("LimitAmount", "issuer"), "An account has no trust line to itself.");
        }

        // SetTrust.cpp:241-248, tecNO_PERMISSION: the node takes the fee and changes nothing.
        uint flags = tx.Number("Flags");
        if ((flags & (Flag("TrustSet", "tfSetFreeze") | Flag("TrustSet", "tfSetDeepFreeze"))) != 0
            && (flags & (Flag("TrustSet", "tfClearFreeze") | Flag("TrustSet", "tfClearDeepFreeze"))) != 0)
        {
            throw tx.Refuse("Flags", "One transaction cannot freeze and unfreeze.");
        }

        // SetTrust.cpp:494-506: the node ignores both.
        uint ripple = Flag("TrustSet", "tfSetNoRipple") | Flag("TrustSet", "tfClearNoRipple");
        if ((flags & ripple) == ripple)
            throw tx.Refuse("Flags", "One transaction cannot forbid rippling and allow it.");
    }

    /// <summary><c>SetHook.cpp:777-893</c>.</summary>
    private static void SetHook(TransactionFields tx)
    {
        IReadOnlyList<TransactionFields> hooks = tx.List("Hooks", "Hook");
        // Enum.h:104.
        if (hooks.Count is 0 or > 10)
            throw tx.Refuse("Hooks", "There are from 1 to 10 positions.");
        if (hooks.All(hook => hook.Json.Count == 0))
            throw tx.Refuse("Hooks", "At least one position has to change something.");
        foreach (TransactionFields hook in hooks)
        {
            // Enum.h:98.
            AtMost(hook, "CreateCode", 0xFFFF);
            if (hook.Json.Count > 0)
                Hook(tx, hook);
        }
        OneDeletionOfState(hooks);
    }

    /// <summary>
    /// Stricter than the node on purpose. It deletes the namespaces one after another and goes on after a <c>tesPARTIAL</c>,
    /// so the result is that of the last one only and <c>tesSUCCESS</c> can leave state of an earlier one behind
    /// (<c>SetHook.cpp</c>, the loop over <c>namespacesToDestroy</c>).
    /// </summary>
    private static void OneDeletionOfState(IReadOnlyList<TransactionFields> hooks)
    {
        bool isDeleting = false;
        // The namespace of the deletion so far; null when it is the one that a position has in the ledger.
        string? named = null;
        foreach (TransactionFields hook in hooks)
        {
            uint flags = hook.Number("Flags");
            if ((flags & HookNamespaceDelete) == 0)
                continue;
            bool isByName = !hook.Has("HookHash") && !hook.Has("CreateCode");
            // Without hsfOVERRIDE nothing is replaced or removed, so no state goes.
            if (!isByName && (flags & HookOverride) == 0)
                continue;

            string? name = isByName ? hook.Text("HookNamespace") : null;
            if (isDeleting && (name is null || !string.Equals(name, named, StringComparison.OrdinalIgnoreCase)))
            {
                throw hook.Refuse(
                    "Flags",
                    "A SetHook may delete the state of one namespace: the node answers for the last one only, so tesSUCCESS "
                    + "could leave state behind. Send one transaction for each.");
            }
            isDeleting = true;
            named = name;
        }
    }

    /// <summary>
    /// <c>inferOperation</c> and <c>validateHookSetEntry</c>, <c>SetHook.cpp:209-661</c>. Of the code only its beginning is
    /// looked at; the rest of its check, <c>SetHook.cpp:564-648</c>, is <c>hook_validate</c> of a node.
    /// </summary>
    private static void Hook(TransactionFields tx, TransactionFields hook)
    {
        uint flags = hook.Number("Flags");
        // Stricter than the node on purpose: it writes an unknown flag into the ledger or drops it.
        if ((flags & ~(HookOverride | HookNamespaceDelete | HookCollect)) != 0)
            throw hook.Refuse("Flags", "A hook has the flags hsfOVERRIDE, hsfNSDELETE and hsfCOLLECT.");
        // SetHook.cpp:219-225.
        if (hook.Has("HookHash") && hook.Has("CreateCode"))
            throw hook.Refuse("HookHash", "A hook is created from CreateCode or installed by HookHash, not both.");
        if (hook.Has("HookOnOutgoing") != hook.Has("HookOnIncoming"))
            throw hook.Refuse("HookOnOutgoing", "HookOnOutgoing and HookOnIncoming come together.");

        if (hook.Has("CreateCode") && hook.Size("CreateCode") == 0)
        {
            // Deletion, SetHook.cpp:358-398.
            Only(hook, "deletes a hook", "CreateCode", "Flags");
            if ((flags & HookOverride) == 0)
                throw hook.Refuse("Flags", "Deleting a hook needs hsfOVERRIDE.");
            return;
        }

        if (hook.Has("CreateCode"))
        {
            // Creation, SetHook.cpp:500-650.
            if (!hook.Has("HookNamespace"))
                throw hook.Refuse("HookNamespace", "A new hook needs a namespace.");
            if (!hook.Has("HookApiVersion") || hook.Number("HookApiVersion") != 0)
                throw hook.Refuse("HookApiVersion", "A new hook needs the version 0.");
        }
        else
        {
            if (!hook.Has("HookHash"))
            {
                if (hook.Has("HookNamespace") && (flags & HookNamespaceDelete) != 0)
                {
                    // Deletion of a namespace, SetHook.cpp:324-356.
                    Only(hook, "deletes a namespace", "HookNamespace", "Flags");
                    if (flags != HookNamespaceDelete)
                        throw hook.Refuse("Flags", "Deleting a namespace takes hsfNSDELETE alone.");
                    return;
                }
                // Change of a hook, SetHook.cpp:450-462.
                if ((flags & (HookOverride | HookNamespaceDelete)) != 0)
                    throw hook.Refuse("Flags", "Changing a hook takes neither hsfOVERRIDE nor hsfNSDELETE.");
            }
            // SetHook.cpp:420 and 477.
            if (hook.Has("HookApiVersion"))
                throw hook.Refuse("HookApiVersion", "Only a new hook has it.");
        }

        SigningRules.CheckHookName(hook);
        SigningRules.CheckHookParameters(hook, ofHook: true);
        HookGrants(tx, hook);
        HookOn(hook, isRequired: hook.Has("CreateCode"));
        // The node refuses other bytes (WASM_BAD_MAGIC, Guard.h), so what is not a module at all, such as the source or a
        // file that was read as text, is caught before the fee for it is worked out.
        if (hook.Has("CreateCode") && !hook.Bytes("CreateCode").AsSpan().StartsWith(WasmMagic))
            throw hook.Refuse("CreateCode", "It is no WebAssembly module: it does not begin with 00 61 73 6D.");
    }

    /// <summary><c>SetHook.cpp:252-306</c>.</summary>
    private static void HookOn(TransactionFields hook, bool isRequired)
    {
        bool hasPair = hook.Has("HookOnOutgoing");
        if (hook.Has("HookOn") && hasPair)
            throw hook.Refuse("HookOn", "HookOnOutgoing and HookOnIncoming stand in its place, not beside it.");
        if (isRequired && !hook.Has("HookOn") && !hasPair)
            throw hook.Refuse("HookOn", "A new hook needs HookOn, or HookOnOutgoing and HookOnIncoming.");
        if (hasPair && hook.Text("HookOnOutgoing") == hook.Text("HookOnIncoming"))
            throw hook.Refuse("HookOnOutgoing", "It has to differ from HookOnIncoming. Use HookOn for one mask.");
    }

    /// <summary><c>SetHook.cpp:61-113</c>.</summary>
    private static void HookGrants(TransactionFields tx, TransactionFields hook)
    {
        IReadOnlyList<TransactionFields> grants = hook.List("HookGrants", "HookGrant");
        if (grants.Count > 8)
            throw hook.Refuse("HookGrants", "There are at most 8 grants.");
        HashSet<(string Hash, string Account)> seen = new();
        foreach (TransactionFields grant in grants)
        {
            if (grant.Text("Authorize") == tx.Text("Account"))
                throw grant.Refuse("Authorize", "The account of the hook needs no grant.");
            // Stricter than the node on purpose: there is no flag for a grant, and it does not look at the field.
            if (grant.Number("Flags") != 0)
                throw grant.Refuse("Flags", "A grant has no flags.");
            if (!seen.Add((grant.Text("HookHash"), grant.Text("Authorize"))))
                throw grant.Refuse("HookHash", "The grant is there twice.");
        }
    }

    /// <summary><c>Clawback.cpp:35-76</c>.</summary>
    private static void Clawback(TransactionFields tx)
    {
        Quantity amount = tx.Amount("Amount");
        if (amount.IsNative || amount.Sign <= 0)
            throw tx.Refuse("Amount", "It is a token and more than zero.");
        if (amount.IsMpt)
        {
            if (!tx.Has("Holder"))
                throw tx.Refuse("Holder", "A multi-purpose token is clawed back from a holder.");
            NotSelf(tx, "Holder");
            return;
        }
        if (amount.Issuer == tx.Text("Account"))
            throw tx.Refuse("Amount.issuer", "The holder of the token stands here, not the account that claws it back.");
        if (tx.Has("Holder"))
            throw tx.Refuse("Holder", "It is for multi-purpose tokens. Here the holder is the issuer in Amount.");
    }

    /// <summary><c>URIToken.cpp:44-118</c>.</summary>
    private static void UriToken(TransactionFields tx)
    {
        if (tx.Has("Amount"))
        {
            int sign = tx.Amount("Amount").Sign;
            if (sign < 0)
                throw tx.Refuse("Amount", "It is zero or more.");
            if (sign == 0 && !tx.Has("Destination"))
                throw tx.Refuse("Amount", "A price of zero needs a Destination.");
        }
        else if (tx.Has("Destination"))
        {
            throw tx.Refuse("Destination", "It needs an Amount.");
        }
        Uri(tx, "URI");
        NotSelf(tx, "Destination");
    }

    /// <summary><c>URIToken.cpp:54</c>: here the price may be zero.</summary>
    private static void UriTokenBuy(TransactionFields tx)
    {
        if (tx.Amount("Amount").Sign < 0)
            throw tx.Refuse("Amount", "It is zero or more.");
    }

    /// <summary>
    /// <c>SetOracle.cpp:40-59</c>, with the limits of <c>Protocol.h:174-192</c>, and <c>76</c> and <c>94-108</c>, which need no
    /// ledger either.
    /// </summary>
    private static void OracleSet(TransactionFields tx)
    {
        IReadOnlyList<TransactionFields> prices = tx.List("PriceDataSeries", "PriceData");
        if (prices.Count is 0 or > 10)
            throw tx.Refuse("PriceDataSeries", "There are from 1 to 10 prices.");
        NotEmpty(tx, "Provider", 256);
        NotEmpty(tx, "URI", 256);
        NotEmpty(tx, "AssetClass", 16);
        if (tx.Number("LastUpdateTime") < LedgerEpoch)
            throw tx.Refuse("LastUpdateTime", "It is counted in seconds since 1970, not since 2000 as other times of the ledger.");

        HashSet<(string Base, string Quote)> pairs = new();
        foreach (TransactionFields price in prices)
        {
            if (price.Text("BaseAsset") == price.Text("QuoteAsset"))
                throw price.Refuse("QuoteAsset", "It is the same as BaseAsset.");
            if (!pairs.Add((price.Text("BaseAsset"), price.Text("QuoteAsset"))))
                throw price.Refuse("BaseAsset", "The pair is there twice.");
            if (price.Number("Scale") > 20)
                throw price.Refuse("Scale", "It is at most 20.");
            // Stricter than the node on purpose. SetOracle.cpp:220-224 removes the pair and ignores the scale, so an entry
            // whose price was forgotten would delete the pair.
            if (price.Has("Scale") && !price.Has("AssetPrice"))
                throw price.Refuse("Scale", "An entry without AssetPrice removes its pair and takes no Scale.");
        }
    }

    /// <summary><c>CronSet.cpp:37-121</c>.</summary>
    private static void CronSet(TransactionFields tx)
    {
        if ((tx.Number("Flags") & Flag("CronSet", "tfCronUnset")) != 0)
        {
            foreach (string field in new[] { "DelaySeconds", "RepeatCount", "StartTime" })
            {
                if (tx.Has(field))
                    throw tx.Refuse(field, "tfCronUnset removes the cron and takes no such field.");
            }
            return;
        }

        if (!tx.Has("StartTime"))
            throw tx.Refuse("StartTime", "A cron needs it; 0 means at once.");
        if (tx.Has("DelaySeconds") != tx.Has("RepeatCount"))
            throw tx.Refuse("DelaySeconds", "DelaySeconds and RepeatCount come together.");
        if (tx.Number("DelaySeconds") > 31_536_000)
            throw tx.Refuse("DelaySeconds", "It is at most 365 days, 31536000 seconds.");
        if (tx.Has("RepeatCount") && tx.Number("RepeatCount") is 0 or > 256)
            throw tx.Refuse("RepeatCount", "It is from 1 to 256.");
    }

    /// <summary><c>SetRemarks.cpp:38-99</c>.</summary>
    private static void SetRemarks(TransactionFields tx)
    {
        const uint immutable = 1; // TxFlags.h:237
        IReadOnlyList<TransactionFields> remarks = tx.List("Remarks", "Remark");
        if (remarks.Count is 0 or > 32)
            throw tx.Refuse("Remarks", "There are from 1 to 32 remarks.");
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (TransactionFields remark in remarks)
        {
            NotEmpty(remark, "RemarkName", 256);
            if (!names.Add(remark.Text("RemarkName")))
                throw remark.Refuse("RemarkName", "The name is there twice.");
            uint flags = remark.Number("Flags");
            if (flags is not (0 or immutable))
                throw remark.Refuse("Flags", "It is 0, or 1 for a remark that cannot be changed.");
            if (!remark.Has("RemarkValue") && flags == immutable)
                throw remark.Refuse("Flags", "Without a value the remark is deleted, which takes no flag.");
            NotEmpty(remark, "RemarkValue", 256);
        }
    }

    /// <summary><c>Remit.cpp:54-228</c>.</summary>
    private static void Remit(TransactionFields tx)
    {
        NotSelf(tx, "Destination");
        SigningRules.RefuseZeroAccount(tx, "Destination");
        if (tx.Text("Destination") == SpecialAccounts.One)
            throw tx.Refuse("Destination", "This is ACCOUNT_ONE, which is nobody's.");
        if (tx.Has("Inform") && (tx.Text("Inform") == tx.Text("Destination") || tx.Text("Inform") == tx.Text("Account")))
            throw tx.Refuse("Inform", "It is an account other than the source and the destination.");
        AtMost(tx, "Blob", 128 * 1024);

        IReadOnlyList<TransactionFields> amounts = tx.List("Amounts", "AmountEntry");
        if (amounts.Count > 32)
            throw tx.Refuse("Amounts", "There are at most 32 amounts.");
        HashSet<(string Currency, string Issuer)> assets = new();
        foreach (TransactionFields entry in amounts)
        {
            Positive(entry, "Amount");
            Quantity amount = entry.Amount("Amount");
            if (!assets.Add((amount.Currency, amount.Issuer)))
                throw entry.Refuse("Amount", "The currency is there twice.");
        }

        if (tx.Has("MintURIToken"))
        {
            TransactionFields mint = new(tx.Json["MintURIToken"]!.AsObject(), "MintURIToken");
            Uri(mint, "URI");
            // Stricter than tfURITokenMintMask (Remit.cpp:201), which lets tfFullyCanonicalSig pass too. Remit.cpp:380-382
            // copies the number into the token, and URIToken.cpp:176 lets the issuer burn it only when that is exactly 1.
            if ((mint.Number("Flags") & ~Flag("URITokenMint", "tfBurnable")) != 0)
                throw mint.Refuse("Flags", "It is 0, or 1 for a token that its issuer can burn.");
        }

        if (tx.Has("URITokenIDs"))
        {
            SigningRules.CheckIds(tx, "URITokenIDs", 32);
        }
    }

    /// <summary><c>Import.cpp:141-172</c>. CONTENT: the proof, <c>Import.cpp:174-900</c>.</summary>
    private static void Import(TransactionFields tx)
    {
        if (tx.Has("Time"))
            throw tx.Refuse("Time", "An Import has no Time.");
        NotSelf(tx, "Issuer");
        AtMost(tx, "Blob", XpopReader.MaxBytes);

        Xpop proof;
        try
        {
            proof = XpopReader.Read(tx.Text("Blob"));
        }
        catch (XpopException e)
        {
            throw tx.Refuse("Blob", $"It is no proof (XPOP) that the node can read. {e.Message}");
        }
        // Only what follows from the proof, the sender and the network. What the ledger decides is left to the node.
        if (ImportAnalysis.ProofProblems(proof, tx.Text("Account"), tx.Number("NetworkID")).FirstOrDefault() is string problem)
            throw tx.Refuse("Blob", problem);
        // Stricter than the node on purpose: it takes this first import, and the account is lost.
        if (tx.Has("Sequence") && tx.Number("Sequence") == 0 && !tx.Has("Issuer") && !tx.Has("TicketSequence")
            && ImportAnalysis.LocksTheNewAccount(proof))
        {
            throw tx.Refuse("Blob", ImportAnalysis.Lock);
        }
    }

    /// <summary><c>ClaimReward.cpp:49-120</c>, and <c>133-135</c>, where the node looks at the flags again.</summary>
    private static void ClaimReward(TransactionFields tx)
    {
        uint flags = tx.Number("Flags");
        uint optOut = Flag("ClaimReward", OptOut);
        // ClaimReward.cpp:134 and 209 compare the whole field with tfOptOut.
        if ((flags & optOut) != 0 && flags != optOut)
        {
            throw tx.Refuse(
                "Flags",
                "The node stops the rewards only when Flags is exactly 1 (tfOptOut). With another flag beside it, "
                + "tfFullyCanonicalSig for example, it reads the transaction as a claim. Give Flags 1; the signature is "
                + "canonical without the flag.");
        }
        if ((flags == optOut) == tx.Has("Issuer"))
            throw tx.Refuse("Issuer", "A claim has an Issuer, and the end of the rewards (tfOptOut) has none.");

        NotSelf(tx, "Issuer");
        if (tx.Has("ClaimCurrency"))
        {
            string? issuer = tx.Json["ClaimCurrency"]!["issuer"]?.GetValue<string>();
            if (issuer is null || issuer == tx.Text("Account"))
                throw tx.Refuse("ClaimCurrency", "It is a token of another account.");
        }

        // ClaimReward.cpp:91-118.
        if (tx.Has("Issuer") && (tx.Text("Issuer") == GenesisAccount) == tx.Has("ClaimCurrency"))
        {
            throw tx.Refuse(
                "Issuer", $"A claim of XAH has the Issuer {GenesisAccount}, and one with a ClaimCurrency another one.");
        }
    }

    private static uint Flag(string type, string name) => XahauTransactionTable.Current.ByName[type].Flags[name];

    private static void Positive(TransactionFields fields, string name)
    {
        if (fields.Has(name) && fields.Amount(name).Sign <= 0)
            throw fields.Refuse(name, "The amount has to be more than zero.");
    }

    private static void NotMore(TransactionFields fields, string name, string limit)
    {
        Quantity amount = fields.Amount(name);
        Quantity most = fields.Amount(limit);
        if (!amount.IsSameAsset(most) || amount.IsMoreThan(most))
            throw fields.Refuse(name, $"It is in the currency of {limit} and not more.");
    }

    private static void NotZero(TransactionFields fields, string name)
    {
        if (fields.Has(name) && fields.Number(name) == 0)
            throw fields.Refuse(name, "The node does not take 0.");
    }

    private static void NotSelf(TransactionFields fields, string name)
    {
        if (fields.Text(name) == fields.Text("Account"))
            throw fields.Refuse(name, "It is the account that sends the transaction.");
    }

    private static void ExactlyOne(TransactionFields fields, string first, string second)
    {
        if (fields.Has(first) == fields.Has(second))
            throw fields.Refuse(first, $"The transaction needs either {first} or {second}.");
    }

    private static void AtMost(TransactionFields fields, string name, int bytes)
    {
        if (fields.Size(name) > bytes)
            throw fields.Refuse(name, $"The node takes at most {bytes} bytes.");
    }

    private static void NotEmpty(TransactionFields fields, string name, int bytes)
    {
        if (fields.Has(name) && fields.Size(name) == 0)
            throw fields.Refuse(name, "It is empty.");
        AtMost(fields, name, bytes);
    }

    /// <summary>1 to 256 bytes of UTF-8: <c>URIToken.cpp:92-109</c>, <c>Remit.cpp:186-199</c>.</summary>
    private static void Uri(TransactionFields fields, string name)
    {
        NotEmpty(fields, name, 256);
        if (!SigningRules.IsNodeText(fields.Text(name)))
            throw fields.Refuse(name, "The bytes are not UTF-8 that the node takes.");
    }

    private static void Only(TransactionFields fields, string operation, params string[] names)
    {
        foreach ((string name, _) in fields.Json)
        {
            if (!names.Contains(name))
                throw fields.Refuse(name, $"What {operation} has only {string.Join(" and ", names)}.");
        }
    }
}
