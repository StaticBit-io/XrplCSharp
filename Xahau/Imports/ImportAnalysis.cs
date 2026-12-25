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
/// Tells what an <c>Import</c> would do, from its proof and what is known of the account, <b>and never that the proof is genuine:
/// it checks no signature of validators, and no other signature or hash.</b>
/// </summary>
/// <remarks>
/// <para>
/// <b>Not looked at</b>, so an import without <see cref="Problems"/> can still be refused: the signatures, manifests and hashes of
/// the proof and whether 80% of the validators signed; whether the node knows the publisher of the list
/// (<c>telIMPORT_VL_KEY_NOT_RECOGNISED</c>) and has seen a newer list of his (<c>tefPAST_IMPORT_VL_SEQ</c>); the key that will sign
/// the <c>Import</c>, which has to be that of the transaction in the proof; whether the <c>Issuer</c> exists
/// (<c>tecNO_ISSUER</c>); hooks; whether the account has a signer list; its balance, but for the reserve of a list that is
/// imported; and the fee, but for whether it is 0 and what it leaves of the balance.
/// </para>
/// <para>
/// <b>What is compared with a clock</b> is the time the list of validators is valid. The node uses the close time of its last
/// ledger, not the clock of this computer.
/// </para>
/// </remarks>
public sealed class ImportAnalysis
{
    /// <summary>The reserves of an account and of an object on the main network, in drops.</summary>
    private const ulong DefaultReserveBase = 1_000_000;
    private const ulong DefaultReserveIncrement = 200_000;

    /// <summary>The accounts that a regular key can be given to so that nobody holds it (<c>Import.cpp:974-985</c>).</summary>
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
    /// key (<c>Import.cpp:1389-1396</c>); <c>null</c> when it is not known whether the account is made.
    /// </summary>
    public bool? DisablesMasterKey { get; }

    /// <summary>
    /// The keys that the import copies to the account, or <c>null</c> when the proof has none to copy: it is not of a successful
    /// <c>SetRegularKey</c> or <c>SignerListSet</c>. <b>Whoever holds these keys then controls the account on Xahau.</b>
    /// </summary>
    public ImportedKeys? Keys { get; }

    /// <summary>
    /// The XAH that the account gets for the fee that was burned on the XRP Ledger: always 0, because the amendment
    /// <c>ZeroB2M</c> is enabled (<c>Import.cpp:1337-1341</c>). A new account gets the starting bonus, which does not depend on the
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
    /// <param name="fees">
    /// The fee settings of the ledger, for the reserves; without them those of the main network, 1 XAH and 0.2 XAH for an object,
    /// are taken.
    /// </param>
    /// <returns>What the import would do.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="account"/> is given and said to be missing, or is another account than the sender.
    /// </exception>
    public static ImportAnalysis For(
        Xpop xpop, Import outer, XahauNetwork network, AccountRootEntry? account, bool accountIsKnownMissing,
        FeeSettingsEntry? fees = null)
        => For(xpop, outer, network, account, accountIsKnownMissing, TimeProvider.System.GetUtcNow(), fees);

    internal static ImportAnalysis For(
        Xpop xpop, Import outer, XahauNetwork network, AccountRootEntry? account, bool accountIsKnownMissing, DateTimeOffset now,
        FeeSettingsEntry? fees = null)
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
            problems.Add("The Issuer of an Import is another account than the sender (temMALFORMED, Import.cpp:151-156).");
        problems.AddRange(ProofProblems(xpop, sender, network.Id));
        if (xpop.Expires <= now)
        {
            problems.Add(
                $"The list of validators expired at {Time(xpop.Expires)} by the clock of this computer (temMALFORMED, "
                + "Import.cpp:926-931). A proof with a newer list is needed.");
        }
        if (xpop.ValidFrom > now)
        {
            problems.Add(
                $"The list of validators is not valid before {Time(xpop.ValidFrom)} by the clock of this computer (temMALFORMED, "
                + "Import.cpp:933-938).");
        }

        bool? creates = account is not null ? false
            : outer.Issuer is not null || outer.TicketSequence is not null || outer.Sequence > 0 ? false
            : accountIsKnownMissing ? true
            : null;
        bool signedByMaster = IsSignedByMasterKey(inner);
        bool? disablesMaster = signedByMaster || creates == false ? false : creates;
        ImportedKeys? keys = Copied(inner, xpop.InnerResult);
        AccountProblems(problems, outer, account, accountIsKnownMissing);
        // A proof that the node cannot read copies nothing, whatever it says.
        if (UnreadByNode(xpop) is null)
        {
            KeyProblems(problems, outer, account, accountIsKnownMissing, inner, keys, fees);
            if (creates != false && LocksTheNewAccount(inner, keys))
                problems.Add((creates is null ? "If there is no account on Xahau yet: " : string.Empty) + Lock);
        }
        return new ImportAnalysis(problems.AsReadOnly(), creates, disablesMaster, keys);
    }

    /// <summary>Why a first import that would make an account nobody can sign for is one to refuse.</summary>
    internal const string Lock =
        "The account would be made with its master key disabled, because the transaction in the proof is not signed with it "
        + "(Import.cpp:1389-1396), and the proof gives it no signer list and no regular key, or a key that nobody holds (the account "
        + "of zeros, one or two). Nobody could ever sign for it, and a "
        + "later import of keys is refused (tefIMPORT_BLACKHOLED, Import.cpp:961-999). Prove a SetRegularKey or a SignerListSet, "
        + "or sign with the master key.";

    /// <summary>
    /// What the node refuses in the proof whatever the ledger holds: it follows from the transaction, the sender and the network.
    /// The node's check of the result (<c>Import.cpp:225-254</c>) is not here: the definitions of the XRP Ledger name no result
    /// but <c>tesSUCCESS</c> and the <c>tec</c> codes for a byte of metadata, so <see cref="XpopReader"/> refuses any other.
    /// </summary>
    internal static IEnumerable<string> ProofProblems(Xpop xpop, string account, uint networkId)
    {
        JsonObject inner = xpop.InnerTransaction;
        string type = inner["TransactionType"]!.GetValue<string>();

        // The node stops here: the checks that follow are of what it has read.
        if (UnreadByNode(xpop) is string unread)
        {
            yield return unread;
            yield break;
        }
        if (inner.ContainsKey("TicketSequence"))
            yield return "The transaction in the proof uses a ticket (temMALFORMED, Import.cpp:210-214).";
        if (inner.ContainsKey("EmitDetails") || type is "EnableAmendment" or "SetFee" or "UNLModify")
            yield return "The transaction in the proof is an emitted or a pseudo transaction (temMALFORMED, Import.cpp:217-223).";
        if (inner["Account"]!.GetValue<string>() != account)
        {
            yield return
                "The transaction in the proof is of another account than the Import (temMALFORMED, Import.cpp:255-261).";
        }
        if (inner.ContainsKey("NetworkID"))
        {
            yield return
                "The transaction in the proof has a NetworkID, so it is not one of XRPL mainnet (temMALFORMED, "
                + "Import.cpp:265-271).";
        }
        if (inner["OperationLimit"] is not JsonValue limit)
        {
            yield return
                $"The transaction in the proof has no OperationLimit; it has to be {networkId}, the network of the Import "
                + "(temMALFORMED, Import.cpp:275-281).";
        }
        else if (Number(limit) != networkId)
        {
            yield return
                $"The OperationLimit of the transaction in the proof is {Number(limit)}, and the Import is for network {networkId} "
                + "(telWRONG_NETWORK, Import.cpp:283-289).";
        }
        if (Text(inner, "SigningPubKey").Length == 0 && (inner["Signers"] as JsonArray)?.Count is null or < 2)
        {
            yield return
                "The transaction in the proof is signed by a list of fewer than two signers, which the node does not take "
                + "(temMALFORMED, Import.cpp:297-333).";
        }
        if (inner["Fee"] is not JsonValue fee || !fee.TryGetValue(out string? drops))
            yield return "The Fee of the transaction in the proof is not in drops of XRP (temMALFORMED, Import.cpp:880-889).";
        else if (!ulong.TryParse(drops, NumberStyles.None, CultureInfo.InvariantCulture, out ulong paid) || paid == 0)
        {
            yield return
                "The Fee of the transaction in the proof is not above zero (temBAD_FEE or tecINTERNAL, Import.cpp:891-896, "
                + "1301-1305).";
        }
    }

    /// <summary>Whether the proof makes a new account that nobody can ever sign for.</summary>
    internal static bool LocksTheNewAccount(Xpop xpop)
        => LocksTheNewAccount(xpop.InnerTransaction, Copied(xpop.InnerTransaction, xpop.InnerResult));

    private static bool LocksTheNewAccount(JsonObject inner, ImportedKeys? keys)
        => !IsSignedByMasterKey(inner) && !IsSomebodysKey(keys?.RegularKey) && keys is not { Signers.Count: > 0 };

    private static bool IsSomebodysKey(string? regularKey) => regularKey is not null && !NobodysKeys.Contains(regularKey);

    /// <summary>What the sender, the number and the fee of the <c>Import</c> have to be for the account that there is or is not.</summary>
    private static void AccountProblems(List<string> problems, Import outer, AccountRootEntry? account, bool isMissing)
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
    }

    /// <summary>What the import of this proof does to the ways to sign for an account that exists.</summary>
    private static void KeyProblems(
        List<string> problems, Import outer, AccountRootEntry? account, bool isMissing, JsonObject inner, ImportedKeys? keys,
        FeeSettingsEntry? fees)
    {
        bool removesList = keys is { RemovesSignerList: true };
        // A key that nobody holds in the place of the old one takes it away as well.
        bool removesKey = keys is { RemovesRegularKey: true }
            || (keys?.RegularKey is string given && !IsSomebodysKey(given));
        if (isMissing)
            return;
        if (account is null)
        {
            // With the Sequence 0 it is a first import, which an account that exists does not take.
            if ((removesList || removesKey) && !(outer.Sequence == 0 && outer.TicketSequence is null))
            {
                problems.Add(
                    "The account is not at hand, so it is unknown whether the import takes away the last way to sign. It removes "
                    + $"the {(removesList ? "signer list" : "regular key")}, also when the master key is disabled and there is no other "
                    + "key (Import.cpp:1081-1097, 1200-1208).");
            }
            return;
        }

        uint sequence = inner["Sequence"] is JsonValue number ? (uint)Number(number) : 0;
        if (account.ImportSequence >= sequence)
        {
            problems.Add(
                $"The account has imported the Sequence {account.ImportSequence} of the XRP Ledger, and this proof is of the Sequence "
                + $"{sequence}, which is not higher (tefPAST_IMPORT_SEQ, Import.cpp:1001-1008).");
        }
        ReserveProblem(problems, outer, account, keys, fees);

        bool? isMasterDisabled = account.EntryFlags?.HasFlag(AccountRootFlags.DisableMaster);
        if (isMasterDisabled == false)
            return;
        string unknown = isMasterDisabled is null
            ? "The flags of the account are not known. If its master key is disabled: "
            : string.Empty;
        bool hasRegularKey = IsSomebodysKey(account.RegularKey);
        string type = Text(inner, "TransactionType");
        if (!hasRegularKey && removesList)
        {
            problems.Add(
                unknown + "The import removes the signer list of an account without a regular key, which takes away the last way "
                + "to sign: the node does not check it (Import.cpp:1081-1097). Without a signer list the account is blackholed "
                + "and the import is refused (tefIMPORT_BLACKHOLED, Import.cpp:961-999).");
        }
        else if (!hasRegularKey && type is "SetRegularKey" or "SignerListSet")
        {
            problems.Add(
                unknown + "The account has no regular key: unless it has a signer list, it is blackholed and takes no keys "
                + "(tefIMPORT_BLACKHOLED, Import.cpp:961-999).");
        }
        else if (hasRegularKey && removesKey)
        {
            problems.Add(
                unknown + "The import removes the regular key of the account, or puts one in its place that nobody holds: unless "
                + "the account has a signer list, that takes away the last way to sign, and no later import of keys is taken "
                + "(Import.cpp:1200-1215).");
        }
    }

    /// <summary>
    /// <c>replaceSignersFromLedger</c> in <c>SetSignerList.h</c>: the balance after the fee has to pay the reserve with the list, or
    /// the node leaves the list out (<c>Import.cpp:1162-1185</c>).
    /// </summary>
    private static void ReserveProblem(
        List<string> problems, Import outer, AccountRootEntry account, ImportedKeys? keys, FeeSettingsEntry? fees)
    {
        if (keys is not { Signers.Count: > 0 }
            || account.OwnerCount is not uint owned
            || account.Balance is not XahauAmount balance || !balance.TryGetDrops(out long drops))
        {
            return;
        }
        if (outer.Fee is XahauAmount fee && fee.TryGetDrops(out long paid))
            drops -= paid;
        ulong? givenBase = Drops(fees?.ReserveBaseDrops) ?? fees?.ReserveBase;
        ulong? givenIncrement = Drops(fees?.ReserveIncrementDrops) ?? fees?.ReserveIncrement;
        ulong reserveBase = givenBase ?? DefaultReserveBase;
        ulong increment = givenIncrement ?? DefaultReserveIncrement;
        // A list that there is already is removed first, so it may take one object less than this.
        ulong needed = reserveBase + increment * (owned + 1UL);
        if (drops < 0 || (ulong)drops < needed)
        {
            problems.Add(
                $"The balance does not pay the reserve with a signer list, {needed} drops, unless the account has one already that "
                + "is replaced. The import then succeeds without the list, the old signers keep control, and this proof is not "
                + "taken again (Import.cpp:1162-1185)."
                + (givenBase is null || givenIncrement is null
                    ? " The reserves of the main network, 1 XAH and 0.2 XAH for an object, are assumed: give the fee settings "
                        + "of the ledger to be sure."
                    : string.Empty));
        }

        static ulong? Drops(XahauAmount? amount)
            => amount is not null && amount.TryGetDrops(out long value) && value >= 0 ? (ulong)value : null;
    }

    /// <summary>What <c>doSignerList</c> and <c>doRegularKey</c> copy (<c>Import.cpp:1416-1423</c>).</summary>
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
    /// Whether the key that signed, which signs the <c>Import</c> too, is the master key of the account (<c>Import.cpp:1389-1391</c>).
    /// </summary>
    private static bool IsSignedByMasterKey(JsonObject inner)
    {
        string key = Text(inner, "SigningPubKey");
        return key.Length == 66 && HexText.Bytes(key) is not null && XrplKeypairs.DeriveAddress(key) == Text(inner, "Account");
    }

    /// <summary>
    /// Why the node cannot read the transaction or its metadata, or <c>null</c>: it reads both with its own definitions, those of
    /// Xahau, and holds the transaction against the format of its type (<c>Import.cpp:110-124</c>).
    /// </summary>
    private static string? UnreadByNode(Xpop xpop)
    {
        const string rule = "(temMALFORMED, Import.cpp:110-124, 205-208)";
        string type = Text(xpop.InnerTransaction, "TransactionType");
        string reads = $"The node reads the transaction in the proof with the formats of Xahau, and it is a {type} of the XRP Ledger";
        if (!Xrpl.BinaryCodec.ProtocolDefinitions.Xrpl.TryGetTransactionType(type, out int code)
            || !XahauProtocol.Definitions.TryGetTransactionType(code, out string name)
            || name != type
            || XahauBinary.Decode(xpop.InnerBlob, out _) is not JsonObject read)
        {
            return $"{reads} that Xahau does not read as one {rule}.";
        }

        XahauTransactionTable table = XahauTransactionTable.Current;
        List<XahauField> format = table.CommonFields.Concat(table.ByName[type].Fields).ToList();
        string[] missing = format
            .Where(field => field.Presence == XahauPresence.Required && !read.ContainsKey(field.Name))
            .Select(field => field.Name)
            .ToArray();
        if (missing.Length > 0)
            return $"{reads} that lacks {string.Join(", ", missing)} {rule}.";
        string[] extra = read.Select(member => member.Key).Except(format.Select(field => field.Name)).ToArray();
        if (extra.Length > 0)
            return $"{reads} with {string.Join(", ", extra)}, which a {type} of Xahau does not have {rule}.";

        return XahauBinary.Decode(XpopReader.WithCommonCodes(xpop.InnerMetadata), out _) is null
            ? $"The node cannot read the metadata in the proof with the definitions of Xahau {rule}."
            : null;
    }

    /// <summary>
    /// Why the node refuses an <c>Import</c> with these signers, or <c>null</c>: they are those of the transaction in the proof,
    /// each with its key and none missing (<c>Import.cpp:297-333</c>).
    /// </summary>
    internal static string? CombinedSignersProblem(Xpop xpop, JsonArray signers)
    {
        static HashSet<(string, string)> Of(JsonArray? list) => (list ?? [])
            .Select(item => item?["Signer"] as JsonObject)
            .Where(entry => entry is not null)
            .Select(entry => (Text(entry!, "Account"), Text(entry!, "SigningPubKey").ToUpperInvariant()))
            .ToHashSet();

        return Of(signers).SetEquals(Of(xpop.InnerTransaction["Signers"] as JsonArray))
            ? null
            : "Every signer of the transaction in the proof has to sign the Import, with the same key, and nobody else "
                + "(temMALFORMED, Import.cpp:297-333).";
    }

    /// <summary>
    /// Why the node refuses an <c>Import</c> that this key signs, or <c>null</c>: it has to be signed as the transaction in the proof
    /// is (<c>Import.cpp:291-342</c>). The keys of the account on Xahau play no part.
    /// </summary>
    /// <param name="xpop">The proof.</param>
    /// <param name="publicKey">The key that signs.</param>
    /// <param name="signer">The account of one of several signers; <c>null</c> for a single signature.</param>
    internal static string? OuterSignerProblem(Xpop xpop, string publicKey, string? signer)
    {
        const string rule = "(temMALFORMED, Import.cpp:291-342)";
        JsonObject inner = xpop.InnerTransaction;
        string key = Text(inner, "SigningPubKey");
        if (signer is null)
        {
            return string.Equals(key, publicKey, StringComparison.OrdinalIgnoreCase)
                ? null
                : $"An Import is signed with the key that signed the transaction in the proof, and this is another one {rule}.";
        }
        if (key.Length > 0)
            return $"One key signed the transaction in the proof, so the Import has that one signature {rule}.";
        bool isListed = (inner["Signers"] as JsonArray ?? [])
            .Select(item => item?["Signer"] as JsonObject)
            .Any(entry => entry is not null && Text(entry, "Account") == signer
                && string.Equals(Text(entry, "SigningPubKey"), publicKey, StringComparison.OrdinalIgnoreCase));
        return isListed
            ? null
            : $"The signers of an Import are those of the transaction in the proof, with their keys, and this is none of them {rule}.";
    }

    private static string Text(JsonObject json, string name)
        => json[name] is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;

    private static long Number(JsonValue value) => long.Parse(value.ToJsonString(), CultureInfo.InvariantCulture);

    private static string Classic(string address)
        => XrplAddressCodec.IsValidXAddress(address)
            ? XrplAddressCodec.XAddressToClassicAddress(address).ClassicAddress
            : address;

    private static string Time(DateTimeOffset time) => time.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
}
