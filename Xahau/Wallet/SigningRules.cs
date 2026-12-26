using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Nodes;

using Xahau.Client;
using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Protocol;
using Xahau.Utils;

using Xrpl.BinaryCodec.Enums;

namespace Xahau.Wallet;

/// <summary>
/// What a transaction has to fulfil before anybody signs it. The fields and flags come from the table of the release. The
/// rules here and in <see cref="TypeRules"/> are written by hand after the code of the node, and each names the place.
/// </summary>
/// <remarks>
/// <para>
/// The places are those of commit <c>22678ca</c>, the one <c>source.json</c> names, below <c>src/xrpld/app/tx/detail</c>, and
/// for <c>STTx.cpp</c> and <c>STObject.cpp</c> below <c>src/libxrpl/protocol</c>.
/// </para>
/// <para>
/// Not here is what the node can only decide with a ledger. Of what it could refuse without one, the content of these is not
/// looked at yet: the code of a hook and the document of an <c>AppLoader</c>, and of the proof of an <c>Import</c> the signatures and hashes.
/// <see cref="TypeRules"/> marks each place with <c>CONTENT</c>, also where the content is checked. The checks have
/// to go there, and not into builders only, so that they hold for JSON and dictionaries too.
/// </para>
/// </remarks>
internal static class SigningRules
{
    /// <summary><c>maxMultiSigners</c>, <c>STTx.h:56</c>, with the amendment <c>ExpandedSignerList</c>.</summary>
    internal const int MaxSigners = 32;

    /// <summary><c>txMaxSizeBytes</c>, <c>Protocol.h:45</c>; <c>STTx.cpp:72</c> refuses more.</summary>
    private const int MaxTransactionBytes = 1024 * 1024;

    internal const string ZeroAccount = "rrrrrrrrrrrrrrrrrrrrrhoLvTp";

    /// <summary>The characters of URLs, <c>STTx.cpp:571-576</c>.</summary>
    private const string MemoCharacters =
        "0123456789-._~:/?#[]@!$&'()*+,;=%ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    /// <summary>Checks a transaction that is about to be signed.</summary>
    /// <param name="transaction">The transaction, from <see cref="TransactionInput.Copy"/>.</param>
    /// <param name="network">The network it has to be for.</param>
    /// <returns>
    /// The transaction with every value in one spelling and with classic addresses. It is what was checked, so it is what has
    /// to be signed, and not <paramref name="transaction"/>.
    /// </returns>
    /// <exception cref="XahauTransactionException">The transaction is refused.</exception>
    internal static JsonObject Check(JsonObject transaction, XahauNetwork network)
    {
        XahauTransactionFormat type = TransactionShape.SendableType(transaction);
        JsonObject result = TransactionShape.Canonical(transaction, type, network, IsMainnet(network.Id));

        // Transactor.cpp:72-80.
        long id = NetworkId(result, $"The field is missing. This is for network {network}, and nothing in the transaction says so.");
        if (id != network.Id)
        {
            throw XahauTransactionException.At(
                XahauRefusalReason.OtherNetwork, "NetworkID", $"The transaction is not for network {network}.");
        }

        CheckRules(result, type);
        return result;
    }

    /// <summary>
    /// Checks a transaction that was decoded from its bytes, for the network it names itself. The rules are those of
    /// <see cref="Check"/>; only what is about how somebody writes a value, and not about the value, does not apply.
    /// </summary>
    /// <exception cref="XahauTransactionException">The transaction is refused.</exception>
    internal static JsonObject CheckDecoded(JsonObject transaction)
    {
        JsonObject copy = TransactionInput.Copy(transaction);
        XahauTransactionFormat type = TransactionShape.SendableType(copy);
        bool isMainnet = copy["NetworkID"] is JsonValue given && given.TryGetValue(out long named) && IsMainnet(named);
        JsonObject result = TransactionShape.Canonical(copy, type, network: null, isMainnet);
        NetworkId(result, "The field is missing, so the transaction is for no network.");
        CheckRules(result, type);
        return result;
    }

    private static bool IsMainnet(long id) => id == XahauNetwork.Mainnet.Id;

    private static long NetworkId(JsonObject transaction, string problem)
        => transaction["NetworkID"]?.GetValue<long>()
            ?? throw XahauTransactionException.At(XahauRefusalReason.MissingNetwork, "NetworkID", problem);

    /// <summary>Encodes a checked transaction for a signature. What the codec says about a value stays out of the error.</summary>
    internal static string Encode(Func<string> encode)
    {
        try
        {
            return encode();
        }
        catch (Exception e) when (MemberReader.IsContent(e))
        {
            throw XahauTransactionException.Value(string.Empty, "The transaction has no binary form.");
        }
    }

    /// <summary>
    /// Reads the bytes that are about to be signed and compares them with what was checked. An error in between, here or in
    /// the codec, would otherwise become a valid signature of another transaction.
    /// </summary>
    /// <remarks>
    /// The <c>Signature</c> of a channel claim is not among the bytes that are signed (<c>notSigning</c> in
    /// <c>sfields.macro</c>). A transaction with such a field is compared with all of its bytes as well.
    /// </remarks>
    /// <param name="transaction">The transaction from <see cref="Check"/>.</param>
    /// <param name="fields">The bytes of its fields in hex, without what signing puts around them.</param>
    /// <exception cref="InvalidOperationException">They are not the same.</exception>
    internal static void RequireSame(JsonObject transaction, string fields)
    {
        JsonObject signed = transaction.DeepClone().AsObject();
        foreach ((string name, _) in transaction)
        {
            if (XahauProtocol.Definitions.TryGetField(name, out Field field) && !field.IsSigningField)
                signed.Remove(name);
        }
        Compare(signed, fields);
        if (signed.Count != transaction.Count)
            Compare(transaction, XahauBinary.Encode(transaction));
    }

    private static void Compare(JsonObject transaction, string fields)
    {
        JsonObject? read = XahauBinary.Decode(fields, out _);
        if (read is not null)
        {
            JsonObject copy = TransactionInput.Copy(read);
            read = TransactionShape.Canonical(copy, TransactionShape.SendableType(copy), network: null, isMainnet: false);
        }
        if (!JsonNode.DeepEquals(transaction, read))
        {
            throw new InvalidOperationException(
                "The bytes to sign do not say what the transaction says. Nothing was signed.");
        }
    }

    /// <summary>Refuses bytes that are more than the node takes.</summary>
    internal static void RequireSize(string blob)
    {
        if (blob.Length / 2 > MaxTransactionBytes)
        {
            throw new XahauTransactionException(
                XahauRefusalReason.Size,
                $"The transaction has {blob.Length / 2} bytes, and the node takes at most {MaxTransactionBytes}.");
        }
    }

    /// <summary>Refuses a key that is none: <c>publicKeyType</c> in <c>PublicKey.cpp</c>.</summary>
    internal static void RequirePublicKey(TransactionFields fields, string name)
    {
        string key = fields.Text(name);
        if (key.Length != 66 || !(key.StartsWith("ED", StringComparison.Ordinal)
            || key.StartsWith("02", StringComparison.Ordinal) || key.StartsWith("03", StringComparison.Ordinal)))
        {
            throw fields.Refuse(name, "The value is not a public key: 33 bytes that start with ED, 02 or 03.");
        }
    }

    internal static void RefuseZeroAccount(TransactionFields fields, string name)
    {
        if (fields.Text(name) == ZeroAccount)
            throw fields.Refuse(name, "This is the account of zeros.");
    }

    /// <summary>The parameters of a transaction and those of a hook.</summary>
    /// <param name="holder">The object that has them.</param>
    /// <param name="ofHook">
    /// Whether they are those of a hook: a name stands there once at most, and a value may be missing
    /// (<c>SetHook.cpp:116-205</c>). In a transaction every parameter has a value (<c>STTx.cpp:475-510</c>).
    /// </param>
    internal static void CheckHookParameters(TransactionFields holder, bool ofHook)
    {
        IReadOnlyList<TransactionFields> parameters = holder.List("HookParameters", "HookParameter");
        if (parameters.Count > 16)
            throw holder.Refuse("HookParameters", "There are at most 16 parameters.");

        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (TransactionFields parameter in parameters)
        {
            // Enum.h:64 and 70.
            if (parameter.Size("HookParameterName") > 32)
                throw parameter.Refuse("HookParameterName", "The name has more than 32 bytes.");
            if (parameter.Size("HookParameterValue") > 256)
                throw parameter.Refuse("HookParameterValue", "The value has more than 256 bytes.");
            if (!ofHook && !parameter.Has("HookParameterValue"))
                throw parameter.Refuse("HookParameterValue", "A parameter of a transaction needs a value.");
            if (ofHook && !names.Add(parameter.Text("HookParameterName")))
                throw parameter.Refuse("HookParameterName", "The name is there twice.");
        }
    }

    /// <summary><c>validateHookName</c>, <c>SetHook.cpp:664-678</c>.</summary>
    internal static void CheckHookName(TransactionFields holder)
    {
        int size = holder.Size("HookName");
        if (size is not 0 and (< 4 or > 16) || !IsNodeText(holder.Text("HookName")))
            throw holder.Refuse("HookName", "A name has from 4 to 16 bytes of UTF-8.");
    }

    /// <summary>A list of ids, each of them once.</summary>
    internal static void CheckIds(TransactionFields holder, string name, int most)
    {
        JsonArray ids = holder.Json[name]!.AsArray();
        HashSet<string> seen = new(StringComparer.Ordinal);
        if (ids.Count == 0 || ids.Count > most)
            throw holder.Refuse(name, $"There are from 1 to {most} ids.");
        foreach (JsonNode? id in ids)
        {
            if (!seen.Add(id!.GetValue<string>()))
                throw holder.Refuse(name, "An id is there twice.");
        }
    }

    /// <summary>
    /// <c>isValidUTF8</c>, <c>UTF8.cpp:24-103</c>: UTF-8 without U+FFFE and U+FFFF. Other characters that Unicode calls no
    /// characters are taken there.
    /// </summary>
    internal static bool IsNodeText(string hex)
        => HexText.Decode(hex) is string text && !text.Contains('\uFFFE') && !text.Contains('\uFFFF');

    private static void CheckRules(JsonObject transaction, XahauTransactionFormat type)
    {
        TransactionFields fields = new(transaction, string.Empty);
        CheckFlags(fields, type);
        CheckCommon(fields);
        CheckOrder(fields, type);
        TypeRules.Check(type.Name, fields);
    }

    /// <summary>
    /// <c>Transactor.cpp:93</c>, with the masks of <c>TxFlags.h</c>. <c>Invoke</c> and <c>Import</c> have none and take every
    /// flag (<c>Invoke.cpp:30-33</c>, <c>Import.cpp:128-131</c>); a hook can read them.
    /// </summary>
    private static void CheckFlags(TransactionFields fields, XahauTransactionFormat type)
    {
        if (type.Name is "Invoke" or "Import")
            return;
        uint allowed = AnyOf(XahauTransactionTable.Current.UniversalFlags.Values) | AnyOf(type.Flags.Values);
        if ((fields.Number("Flags") & ~allowed) != 0)
            throw fields.Refuse("Flags", $"There is a flag that {type.Name} does not have.");
    }

    internal static uint AnyOf(IEnumerable<uint> flags)
    {
        uint all = 0;
        foreach (uint flag in flags)
            all |= flag;
        return all;
    }

    /// <summary>What gives a transaction its place. Signing, pricing and sending all ask here.</summary>
    internal static TransactionOrder OrderOf(JsonObject transaction)
        => OrderOf(transaction, transaction["Sequence"]!.GetValue<long>());

    /// <summary>The same with another <c>Sequence</c> than the one the transaction has.</summary>
    internal static TransactionOrder OrderOf(JsonObject transaction, long sequence)
    {
        string type = transaction["TransactionType"]!.GetValue<string>();
        if (type == "SetManifest")
            return TransactionOrder.Manifest;
        if (transaction.ContainsKey("TicketSequence"))
            return TransactionOrder.Ticket;
        if (sequence != 0)
            return TransactionOrder.Sequence;
        if (transaction.ContainsKey("Time"))
            return TransactionOrder.Time;
        return type == "Import" && !transaction.ContainsKey("Issuer") ? TransactionOrder.FirstImport : TransactionOrder.Sequence;
    }

    /// <summary>Whether the fields fit what gives the transaction its place.</summary>
    private static void CheckOrder(TransactionFields fields, XahauTransactionFormat type)
    {
        TransactionOrder order = OrderOf(fields.Json);
        if (order == TransactionOrder.Ticket)
        {
            // Transactor.cpp:767-774.
            if (fields.Number("Sequence") != 0)
                throw fields.Refuse("Sequence", "With a TicketSequence the Sequence has to be 0.");
            // Stricter than the node on purpose, which answers tefNO_TICKET: a ticket has the number of a Sequence, and none is 0.
            if (fields.Number("TicketSequence") == 0)
                throw fields.Refuse("TicketSequence", "No ticket has the number 0.");
            // Transactor.cpp:280.
            if (fields.Has("AccountTxnID"))
                throw fields.Refuse("AccountTxnID", "The node takes no AccountTxnID together with a TicketSequence.");
            return;
        }
        if (order == TransactionOrder.Time)
        {
            // Stricter than the node on purpose, which takes it where JsonTx is enabled (Transactor.cpp:764): two of these are both
            // applied, so nothing that is said here about replacing a transaction, or about its number, would hold for it. Beside a
            // Sequence or a ticket the Time only limits how long the transaction is good.
            throw fields.Refuse(
                "Time",
                "Without a Sequence or a ticket the transaction is ordered by its Time. This library neither signs nor sends one, because "
                + "it cannot be replaced safely. Give it the next Sequence of the account, or a ticket.");
        }
        if (order == TransactionOrder.FirstImport)
        {
            // Import.cpp:1010-1012, temBAD_FEE.
            if (fields.Amount("Fee").Sign != 0)
                throw fields.Refuse("Fee", "It has to be 0 in a first import, which has the Sequence 0.");
        }
        // Transactor.cpp:717-767: no account has this number.
        else if (fields.Number("Sequence") == 0)
        {
            throw fields.Refuse(
                "Sequence",
                $"{type.Name} needs the next number of the account, or 0 with a TicketSequence. Only the first import of an account "
                + "that does not exist, without an Issuer, has 0 alone.");
        }
    }

    private static void CheckCommon(TransactionFields fields)
    {
        // Transactor.cpp:214.
        RefuseZeroAccount(fields, "Account");

        // Transactor.cpp:222.
        Quantity fee = fields.Amount("Fee");
        if (!fee.IsNative || fee.Sign < 0)
            throw fields.Refuse("Fee", "The fee is a number of drops of XAH, zero or more.");

        // Transactor.cpp:111 and 271; empty with several signers.
        if (fields.Size("SigningPubKey") > 0)
            RequirePublicKey(fields, "SigningPubKey");

        // Transactor.cpp:257-269: an empty one is refused here (fix20260929), and is allowed in a hook.
        if (fields.Has("HookName"))
        {
            if (fields.Size("HookName") == 0)
                throw fields.Refuse("HookName", "It is empty.");
            CheckHookName(fields);
        }
        // Transactor.cpp:200-208, JSONTxSignatures.h:125: the last millisecond of the year 9999.
        if (fields.Has("Time") && Convert.ToUInt64(fields.Text("Time"), 16) > 252_455_615_999_999)
            throw fields.Refuse("Time", "It is after the year 9999.");
        // CredentialHelpers.cpp:122-149.
        if (fields.Has("CredentialIDs"))
            CheckIds(fields, "CredentialIDs", 8);

        CheckHookParameters(fields, ofHook: false);
        CheckMemos(fields);
    }

    /// <summary><c>STTx.cpp:512-597</c>.</summary>
    private static void CheckMemos(TransactionFields fields)
    {
        if (!fields.Has("Memos"))
            return;

        // The node counts what is between the header of the array and its end marker, one byte each.
        string bytes = XahauBinary.Encode(new JsonObject { ["Memos"] = fields.Json["Memos"]!.DeepClone() });
        int size = bytes.Length / 2 - 2;
        if (size > 1024)
            throw fields.Refuse("Memos", "The memos together have more than 1024 bytes.");

        foreach (TransactionFields memo in fields.List("Memos", "Memo"))
        {
            foreach (string name in new[] { "MemoType", "MemoFormat" })
            {
                if (memo.Has(name)
                    && Encoding.Latin1.GetString(memo.Bytes(name)).AsSpan().IndexOfAnyExcept(MemoCharacters) >= 0)
                {
                    throw memo.Refuse(name, "The bytes have to be characters that a URL can have.");
                }
            }
        }
    }
}

/// <summary>What gives a transaction its place among those of its account.</summary>
internal enum TransactionOrder
{
    /// <summary>The next number of the account.</summary>
    Sequence,

    /// <summary>A number that was put aside. The <c>Sequence</c> is 0.</summary>
    Ticket,

    /// <summary>The time alone (<c>STTx::isTimeSequenced</c>, <c>STTx.cpp:202</c>). The <c>Sequence</c> is 0.</summary>
    Time,

    /// <summary>
    /// Nothing: the import that makes its account, the only transaction of one that does not exist (<c>Transactor.cpp:722</c>).
    /// The <c>Sequence</c> and the fee are 0.
    /// </summary>
    FirstImport,

    /// <summary>Nothing: a <c>SetManifest</c>, which depends on no number (<c>Transactor.cpp:739</c>). The <c>Sequence</c> is 0.</summary>
    Manifest,
}

/// <summary>The fields of a transaction, or of an object in it, in the spelling of <see cref="TransactionShape"/>.</summary>
/// <param name="Json">The object.</param>
/// <param name="Path">Its place, empty for the transaction itself.</param>
internal readonly record struct TransactionFields(JsonObject Json, string Path)
{
    internal bool Has(string name) => Json.ContainsKey(name);

    /// <summary>The text of a field, or an empty one when it is not there.</summary>
    internal string Text(string name) => Json[name]?.GetValue<string>() ?? string.Empty;

    /// <summary>The number of a field of up to 32 bits, or 0 when it is not there, as the node reads it.</summary>
    internal uint Number(string name) => (uint)(Json[name]?.GetValue<long>() ?? 0);

    /// <summary>The number of bytes of a field written in hex.</summary>
    internal int Size(string name) => Text(name).Length / 2;

    internal byte[] Bytes(string name) => Convert.FromHexString(Text(name));

    internal Quantity Amount(string name) => Quantity.Read(Json[name]!);

    /// <summary>The objects of an array without their wrappers; none when the array is not there.</summary>
    internal IReadOnlyList<TransactionFields> List(string name, string wrapper)
    {
        List<TransactionFields> result = new();
        if (Json[name] is JsonArray items)
        {
            foreach (JsonNode? item in items)
            {
                result.Add(new TransactionFields(
                    item![wrapper]!.AsObject(),
                    $"{TransactionInput.Join(Path, name)}[{result.Count}].{wrapper}"));
            }
        }
        return result;
    }

    internal XahauTransactionException Refuse(string name, string problem)
        => XahauTransactionException.Rule(TransactionInput.Join(Path, name), problem);
}

/// <summary>An amount as a number that can be compared.</summary>
/// <param name="Currency"><c>XAH</c>, 40 hex digits, or the 48 of a multi-purpose token.</param>
/// <param name="Issuer">The issuer; empty for XAH and for a multi-purpose token.</param>
/// <param name="Value">The number: drops, or the value of the token.</param>
internal readonly record struct Quantity(string Currency, string Issuer, LedgerNumber Value)
{
    internal bool IsNative => Currency == LedgerText.NativeCode;

    internal int Sign => Value.Mantissa == 0 ? 0 : Value.Negative ? -1 : 1;

    internal bool IsSameAsset(Quantity other) => Currency == other.Currency && Issuer == other.Issuer;

    internal bool IsMpt => Issuer.Length == 0 && !IsNative;

    internal static Quantity Read(JsonNode json)
    {
        if (json is not JsonObject token)
            return new Quantity(LedgerText.NativeCode, string.Empty, Whole(json));
        if (token["mpt_issuance_id"] is JsonNode id)
            return new Quantity(id.GetValue<string>(), string.Empty, Whole(token["value"]!));
        return new Quantity(
            token["currency"]!.GetValue<string>(),
            token["issuer"]!.GetValue<string>(),
            LedgerText.ParseIssued(token["value"]!.GetValue<string>()));
    }

    /// <summary>Whether a positive number is larger than another one.</summary>
    internal bool IsMoreThan(Quantity other)
    {
        (int exponent, ulong mantissa) = Scaled(Value);
        (int otherExponent, ulong otherMantissa) = Scaled(other.Value);
        return exponent != otherExponent ? exponent > otherExponent : mantissa > otherMantissa;
    }

    /// <summary>The number with a mantissa of 19 digits, which is as many as a multi-purpose token can have.</summary>
    private static (int Exponent, ulong Mantissa) Scaled(LedgerNumber number)
    {
        ulong mantissa = number.Mantissa;
        int exponent = number.Exponent;
        while (mantissa < 1_000_000_000_000_000_000)
        {
            mantissa *= 10;
            exponent--;
        }
        return (exponent, mantissa);
    }

    private static LedgerNumber Whole(JsonNode text)
    {
        long number = LedgerText.ParseDrops(text.GetValue<string>());
        // long.MinValue has no positive counterpart in a long.
        return new LedgerNumber(number < 0, number < 0 ? unchecked((ulong)-number) : (ulong)number, 0);
    }
}
