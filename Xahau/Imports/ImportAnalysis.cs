using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Utils;

using Xrpl.AddressCodec;
using Xrpl.Keypairs;

namespace Xahau.Imports;

/// <summary>
/// Tells what an <c>Import</c> would do, from its proof and what is known of the account. <b>It never says that a proof is
/// genuine: it checks no signature of validators, and no other signature or hash.</b>
/// </summary>
/// <remarks>
/// <para>
/// <b>Not looked at</b>, so an import without <see cref="Problems"/> can still be refused: the signatures, manifests and hashes of
/// the proof and whether 80% of the validators signed; whether the node knows the publisher of the list
/// (<c>telIMPORT_VL_KEY_NOT_RECOGNISED</c>) and has seen a newer list of his (<c>tefPAST_IMPORT_VL_SEQ</c>); the key that will sign
/// the <c>Import</c>, which has to be that of the transaction in the proof; whether the <c>Issuer</c> exists
/// (<c>tecNO_ISSUER</c>); hooks; the balance and the signer list of the account; and the fee, but for whether it is 0.
/// </para>
/// <para>
/// <b>What is compared with a clock</b> is the time the list of validators is valid. The node uses the close time of its last
/// ledger, not the clock of this computer.
/// </para>
/// </remarks>
public sealed class ImportAnalysis
{
    /// <summary>The accounts that a regular key can be given to so that nobody holds it (<c>Import.cpp:970-976</c>).</summary>
    private static readonly string[] NobodysKeys = Enumerable.Range(0, 3)
        .Select(number => XrplCodec.EncodeAccountID([.. new byte[19], (byte)number]))
        .ToArray();

    private ImportAnalysis(IReadOnlyList<string> problems, bool? creates, bool? disablesMaster, ImportedKeys? keys)
    {
        Problems = problems;
        CreatesAccount = creates;
        DisablesMasterKey = disablesMaster;
        Keys = keys;
    }

    /// <summary>
    /// Why the node would refuse the import, or what it would do that the sender may not want, each with the rule. Empty when
    /// none of what is looked at is wrong, which is no promise, see the remarks of <see cref="ImportAnalysis"/>.
    /// </summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>
    /// Whether the import makes the account, if the ledger takes it; <c>null</c> when it was not said whether the account exists.
    /// </summary>
    public bool? CreatesAccount { get; }

    /// <summary>
    /// Whether the account is made with its master key disabled, which happens when the first import is not signed with the master
    /// key (<c>Import.cpp:1381-1391</c>); <c>null</c> when it is not known whether the account is made.
    /// </summary>
    public bool? DisablesMasterKey { get; }

    /// <summary>
    /// The keys that the import copies to the account, or <c>null</c> when the proof has none to copy: it is not of a successful
    /// <c>SetRegularKey</c> or <c>SignerListSet</c>. <b>Whoever holds these keys then controls the account on Xahau.</b>
    /// </summary>
    public ImportedKeys? Keys { get; }

    /// <summary>
    /// The XAH that the account gets for the fee that was burned on the XRP Ledger: always 0, because the amendment
    /// <c>ZeroB2M</c> is enabled (<c>Import.cpp:1340-1344</c>). A new account gets the starting bonus, which does not depend on the
    /// burned amount: the base reserve and five times the reserve of an object (<c>Import.h:35-92</c>).
    /// </summary>
    public ulong CreditedDrops => 0;

    /// <summary>Tells what an <c>Import</c> would do.</summary>
    /// <param name="xpop">The proof.</param>
    /// <param name="outer">
    /// The <c>Import</c> that would carry it. A <c>Sequence</c> or <c>Fee</c> that it does not have yet is not looked at.
    /// </param>
    /// <param name="network">The network the <c>Import</c> is for.</param>
    /// <param name="account">The account on Xahau as it is now; <c>null</c> when it is not at hand.</param>
    /// <param name="accountIsKnownMissing">
    /// Whether it is known that there is no account. Without it and without <paramref name="account"/>, what depends on the
    /// account is unknown.
    /// </param>
    /// <returns>What the import would do.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="account"/> is given and said to be missing, or is another account than the sender.
    /// </exception>
    public static ImportAnalysis For(
        Xpop xpop, Import outer, XahauNetwork network, AccountRootEntry? account, bool accountIsKnownMissing)
        => For(xpop, outer, network, account, accountIsKnownMissing, TimeProvider.System.GetUtcNow());

    internal static ImportAnalysis For(
        Xpop xpop, Import outer, XahauNetwork network, AccountRootEntry? account, bool accountIsKnownMissing, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(xpop);
        ArgumentNullException.ThrowIfNull(outer);
        ArgumentNullException.ThrowIfNull(network);
        if (account is not null && accountIsKnownMissing)
            throw new ArgumentException("An account that is at hand is not missing.", nameof(accountIsKnownMissing));
        string sender = Classic(outer.Account);
        if (account?.Account is string named && named != sender)
            throw new ArgumentException("It is not the account that sends the Import.", nameof(account));

        JsonObject inner = xpop.InnerTransaction;
        List<string> problems = new();
        if (!string.Equals(outer.Blob, xpop.Blob, StringComparison.OrdinalIgnoreCase))
            problems.Add("The Blob of the Import is not this proof.");
        if (outer.Issuer is not null && Classic(outer.Issuer) == sender)
            problems.Add("The Issuer of an Import is another account than the sender (temMALFORMED, Import.cpp:150-155).");
        problems.AddRange(ProofProblems(xpop, sender, network.Id));
        if (xpop.Expires <= now)
        {
            problems.Add(
                $"The list of validators expired at {Time(xpop.Expires)} by the clock of this computer (temMALFORMED, "
                + "Import.cpp:937-942). A proof with a newer list is needed.");
        }
        if (xpop.ValidFrom > now)
        {
            problems.Add(
                $"The list of validators is not valid before {Time(xpop.ValidFrom)} by the clock of this computer (temMALFORMED, "
                + "Import.cpp:944-949).");
        }

        bool? creates = account is not null ? false
            : outer.Issuer is not null || outer.TicketSequence is not null ? false
            : accountIsKnownMissing ? true
            : null;
        bool signedByMaster = IsSignedByMasterKey(inner);
        bool? disablesMaster = signedByMaster || creates == false ? false : creates;
        ImportedKeys? keys = Copied(inner, xpop.InnerResult);
        AccountProblems(problems, outer, account, accountIsKnownMissing, inner, keys);

        if (creates != false && LocksTheNewAccount(inner, keys))
        {
            problems.Add((creates is null ? "If there is no account on Xahau yet: " : string.Empty) + Lock);
        }
        return new ImportAnalysis(problems.AsReadOnly(), creates, disablesMaster, keys);
    }

    /// <summary>Why a first import that would make an account nobody can sign for is one to refuse.</summary>
    internal const string Lock =
        "The account would be made with its master key disabled, because the transaction in the proof is not signed with it "
        + "(Import.cpp:1381-1391), and the proof gives it no regular key and no signer list. Nobody could ever sign for it, and a "
        + "later import of keys is refused (tefIMPORT_BLACKHOLED, Import.cpp:958-998). Prove a SetRegularKey or a SignerListSet, "
        + "or sign with the master key.";

    /// <summary>
    /// What the node refuses in the proof whatever the ledger holds: it follows from the transaction, the sender and the network.
    /// </summary>
    internal static IEnumerable<string> ProofProblems(Xpop xpop, string account, uint networkId)
    {
        JsonObject inner = xpop.InnerTransaction;
        string type = inner["TransactionType"]!.GetValue<string>();

        if (!IsReadByXahau(xpop.InnerBlob, type))
        {
            yield return
                $"The node reads the transaction in the proof with the formats of Xahau, and it is a {type} of the XRP Ledger that "
                + "Xahau does not read as one (temMALFORMED, Import.cpp:100-108, 204-207).";
        }
        if (inner.ContainsKey("TicketSequence"))
            yield return "The transaction in the proof uses a ticket (temMALFORMED, Import.cpp:209-213).";
        if (inner.ContainsKey("EmitDetails") || type is "EnableAmendment" or "SetFee" or "UNLModify")
            yield return "The transaction in the proof is an emitted or a pseudo transaction (temMALFORMED, Import.cpp:216-222).";
        if (xpop.InnerResult != "tesSUCCESS" && !xpop.InnerResult.StartsWith("tec", StringComparison.Ordinal))
        {
            yield return
                $"The result in the proof is {xpop.InnerResult}; only tesSUCCESS and tec results can be imported (temMALFORMED, "
                + "Import.cpp:225-254).";
        }
        if (inner["Account"]!.GetValue<string>() != account)
        {
            yield return
                "The transaction in the proof is of another account than the Import (temMALFORMED, Import.cpp:257-263).";
        }
        if (inner.ContainsKey("NetworkID"))
        {
            yield return
                "The transaction in the proof has a NetworkID, so it is not one of XRPL mainnet (temMALFORMED, "
                + "Import.cpp:267-273).";
        }
        if (inner["OperationLimit"] is not JsonValue limit)
        {
            yield return
                $"The transaction in the proof has no OperationLimit; it has to be {networkId}, the network of the Import "
                + "(temMALFORMED, Import.cpp:277-283).";
        }
        else if (Number(limit) != networkId)
        {
            yield return
                $"The OperationLimit of the transaction in the proof is {Number(limit)}, and the Import is for network {networkId} "
                + "(telWRONG_NETWORK, Import.cpp:285-291).";
        }
        if (Text(inner, "SigningPubKey").Length == 0 && (inner["Signers"] as JsonArray)?.Count is null or < 2)
        {
            yield return
                "The transaction in the proof is signed by a list of fewer than two signers, which the node does not take "
                + "(temMALFORMED, Import.cpp:305-341).";
        }
        if (!inner.ContainsKey("Sequence") || inner["Fee"] is not JsonValue fee
            || !fee.TryGetValue(out string? drops))
        {
            yield return
                "The transaction in the proof needs a Sequence and a Fee in drops of XRP (temMALFORMED, Import.cpp:836-844).";
        }
        else if (!ulong.TryParse(drops, NumberStyles.None, CultureInfo.InvariantCulture, out ulong paid) || paid == 0)
        {
            yield return
                "The Fee of the transaction in the proof is not above zero (temBAD_FEE or tecINTERNAL, Import.cpp:846-851, "
                + "1286-1293).";
        }
    }

    /// <summary>Whether the proof makes a new account that nobody can ever sign for.</summary>
    internal static bool LocksTheNewAccount(Xpop xpop)
        => LocksTheNewAccount(xpop.InnerTransaction, Copied(xpop.InnerTransaction, xpop.InnerResult));

    private static bool LocksTheNewAccount(JsonObject inner, ImportedKeys? keys)
        => !IsSignedByMasterKey(inner) && keys is not { RegularKey: not null } && keys is not { Signers.Count: > 0 };

    private static void AccountProblems(
        List<string> problems, Import outer, AccountRootEntry? account, bool isMissing, JsonObject inner, ImportedKeys? keys)
    {
        bool? isFree = outer.Fee is XahauAmount fee ? fee.TryGetDrops(out long drops) && drops == 0 : null;
        if (isMissing)
        {
            if (outer.Issuer is not null)
            {
                problems.Add(
                    "An Import with an Issuer needs an account that exists (terNO_ACCOUNT, Transactor.cpp:824-835). Leave the Issuer "
                    + "out of the first import.");
                return;
            }
            if (outer.TicketSequence is not null || outer.Sequence is > 0)
                problems.Add("A first import has the Sequence 0 and no ticket (terNO_ACCOUNT, Transactor.cpp:721-735).");
            if (isFree == false)
                problems.Add("A first import has the Fee 0 (temBAD_FEE, Import.cpp:1010-1012).");
            return;
        }
        if (account is null)
            return;

        if (outer.Sequence == 0 && outer.TicketSequence is null)
            problems.Add("The account exists, so the Sequence 0 is used up (tefPAST_SEQ, Transactor.cpp:721-735).");
        if (isFree == true)
            problems.Add("The account exists, so the Import has a fee (telINSUF_FEE_P, Transactor.cpp:624-640).");
        uint sequence = inner["Sequence"] is JsonValue given ? (uint)Number(given) : 0;
        if (account.ImportSequence >= sequence)
        {
            problems.Add(
                $"The account has imported the Sequence {account.ImportSequence} of the XRP Ledger, and this proof is of the Sequence "
                + $"{sequence}, which is not higher (tefPAST_IMPORT_SEQ, Import.cpp:1001-1008).");
        }

        bool isMasterDisabled = account.EntryFlags?.HasFlag(AccountRootFlags.DisableMaster) == true;
        bool hasNoRegularKey = account.RegularKey is null || NobodysKeys.Contains(account.RegularKey);
        string type = inner["TransactionType"]!.GetValue<string>();
        if (isMasterDisabled && hasNoRegularKey && type is "SetRegularKey" or "SignerListSet")
        {
            problems.Add(
                "The master key of the account is disabled and it has no regular key: unless it has a signer list, the account is "
                + "blackholed and takes no keys (tefIMPORT_BLACKHOLED, Import.cpp:958-998).");
        }
        else if (isMasterDisabled && keys is { RemovesRegularKey: true })
        {
            problems.Add(
                "The import removes the regular key of an account whose master key is disabled. Unless the account has a signer "
                + "list, nobody can sign for it afterwards, and no later import of keys is taken (Import.cpp:1193-1200).");
        }
    }

    /// <summary>What <c>doSignerList</c> and <c>doRegularKey</c> copy (<c>Import.cpp:1403-1411</c>).</summary>
    private static ImportedKeys? Copied(JsonObject inner, string result)
    {
        if (result != "tesSUCCESS")
            return null;
        switch (Text(inner, "TransactionType"))
        {
            case "SetRegularKey":
                string key = Text(inner, "RegularKey");
                return key.Length == 0 ? new() { RemovesRegularKey = true } : new() { RegularKey = key };
            case "SignerListSet":
                if (inner["SignerQuorum"] is not JsonValue quorum)
                    return null;
                if (Number(quorum) == 0)
                    return new() { RemovesSignerList = true };
                List<SignerEntry> signers = (inner["SignerEntries"] as JsonArray ?? [])
                    .Select(item => item?["SignerEntry"] as JsonObject)
                    .Where(entry => entry is not null && entry.ContainsKey("Account") && entry["SignerWeight"] is JsonValue)
                    .Select(entry => new SignerEntry
                    {
                        Account = Text(entry!, "Account"),
                        SignerWeight = (ushort)Number((JsonValue)entry!["SignerWeight"]!),
                        WalletLocator = entry.ContainsKey("WalletLocator") ? Text(entry, "WalletLocator") : null,
                    })
                    .ToList();
                return signers.Count == 0 ? null : new() { Signers = signers.AsReadOnly(), SignerQuorum = (uint)Number(quorum) };
            default:
                return null;
        }
    }

    /// <summary>
    /// Whether the key that signed, which signs the <c>Import</c> too, is the master key of the account (<c>Import.cpp:1381-1386</c>).
    /// </summary>
    private static bool IsSignedByMasterKey(JsonObject inner)
    {
        string key = Text(inner, "SigningPubKey");
        return key.Length == 66 && HexText.Bytes(key) is not null && XrplKeypairs.DeriveAddress(key) == Text(inner, "Account");
    }

    /// <summary>
    /// Whether the node can read these bytes as a transaction: it has one table of types for both, and its own for Xahau.
    /// </summary>
    private static bool IsReadByXahau(string blob, string type)
        => Xrpl.BinaryCodec.ProtocolDefinitions.Xrpl.TryGetTransactionType(type, out int code)
            && XahauProtocol.Definitions.TryGetTransactionType(code, out string name)
            && name == type
            && XahauBinary.Decode(blob, out _) is not null;

    private static string Text(JsonObject json, string name)
        => json[name] is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;

    private static long Number(JsonValue value) => long.Parse(value.ToJsonString(), CultureInfo.InvariantCulture);

    private static string Classic(string address)
        => XrplAddressCodec.IsValidXAddress(address)
            ? XrplAddressCodec.XAddressToClassicAddress(address).ClassicAddress
            : address;

    private static string Time(DateTimeOffset time) => time.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
}
