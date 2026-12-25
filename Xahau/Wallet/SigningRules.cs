using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Nodes;

using Xahau.Client;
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
/// Not here is what the node can only decide with a ledger, and four checks of content that belong to the builders of those
/// transactions: the code of a hook, the proof of an <c>Import</c>, the document of an <c>AppLoader</c>, and the condition of
/// an escrow and the signature of a channel claim.
/// </para>
/// </remarks>
internal static class SigningRules
{
    /// <summary><c>maxMultiSigners</c>, <c>STTx.h:56</c>, with the amendment <c>ExpandedSignerList</c>.</summary>
    internal const int MaxSigners = 32;

    /// <summary><c>txMaxSizeBytes</c>, <c>Protocol.h:45</c>; <c>STTx.cpp:72</c> refuses more.</summary>
    private const int MaxTransactionBytes = 1024 * 1024;

    private const string ZeroAccount = "rrrrrrrrrrrrrrrrrrrrrhoLvTp";

    /// <summary>The characters of URLs, <c>STTx.cpp:571-576</c>.</summary>
    private const string MemoCharacters =
        "0123456789-._~:/?#[]@!$&'()*+,;=%ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    /// <summary>Checks a transaction that is about to be signed.</summary>
    /// <param name="transaction">Whatever <see cref="TransactionInput"/> takes.</param>
    /// <param name="network">The network it has to be for.</param>
    /// <returns>
    /// A copy, with every value in one spelling and with classic addresses. It is what was checked, so it is what has to be
    /// signed, and not <paramref name="transaction"/>.
    /// </returns>
    /// <exception cref="XahauTransactionException">The transaction is refused.</exception>
    internal static JsonObject Check(object transaction, XahauNetwork network)
    {
        JsonObject copy = TransactionInput.Copy(transaction);
        XahauTransactionFormat type = TransactionShape.SendableType(copy);
        JsonObject result = TransactionShape.Canonical(copy, type, network);

        // Transactor.cpp:72-80.
        if (result["NetworkID"] is not JsonNode id)
        {
            throw XahauTransactionException.At(
                "NetworkID", $"The field is missing. This is for network {network}, and nothing in the transaction says so.");
        }
        if (id.GetValue<long>() != network.Id)
        {
            throw XahauTransactionException.At(
                "NetworkID", $"The transaction is for network {id.ToJsonString()}, and this is for network {network}.");
        }

        CheckRules(result, type);
        return result;
    }

    /// <summary>Checks a transaction that was decoded from its bytes, for the network it names itself.</summary>
    /// <exception cref="XahauTransactionException">The transaction is refused.</exception>
    internal static JsonObject CheckDecoded(JsonObject transaction)
    {
        JsonObject copy = TransactionInput.Copy(transaction);
        XahauTransactionFormat type = TransactionShape.SendableType(copy);
        JsonObject result = TransactionShape.Canonical(copy, type, network: null);
        if (!result.ContainsKey("NetworkID"))
            throw XahauTransactionException.At("NetworkID", "The field is missing, so the transaction is for no network.");
        CheckRules(result, type);
        return result;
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
        JsonObject? read = XahauBinary.Decode(fields, out string? error);
        if (read is not null)
        {
            JsonObject copy = TransactionInput.Copy(read);
            read = TransactionShape.Canonical(copy, TransactionShape.SendableType(copy), network: null);
        }
        if (!JsonNode.DeepEquals(transaction, read))
        {
            throw new InvalidOperationException(
                "The bytes to sign do not say what the transaction says. Nothing was signed. " + error);
        }
    }

    /// <summary>Refuses bytes that are more than the node takes.</summary>
    internal static void RequireSize(string blob)
    {
        if (blob.Length / 2 > MaxTransactionBytes)
        {
            throw new XahauTransactionException(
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
            throw holder.Refuse("HookParameters", $"There are {parameters.Count} parameters, and the node takes at most 16.");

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

    private static void CheckRules(JsonObject transaction, XahauTransactionFormat type)
    {
        TransactionFields fields = new(transaction, string.Empty);
        CheckFlags(fields, type);
        CheckCommon(fields);
        TypeRules.Check(type.Name, fields);
    }

    /// <summary><c>Transactor.cpp:93</c>, with the masks of <c>TxFlags.h</c>.</summary>
    private static void CheckFlags(TransactionFields fields, XahauTransactionFormat type)
    {
        uint allowed = 0;
        foreach (uint flag in XahauTransactionTable.Current.UniversalFlags.Values)
            allowed |= flag;
        foreach (uint flag in type.Flags.Values)
            allowed |= flag;

        uint others = fields.Number("Flags") & ~allowed;
        if (others != 0)
            throw fields.Refuse("Flags", $"{type.Name} has no flag 0x{others:X8}.");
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

        if (fields.Has("TicketSequence"))
        {
            // Transactor.cpp:767-774.
            if (fields.Number("Sequence") != 0)
                throw fields.Refuse("Sequence", "With a TicketSequence the Sequence has to be 0.");
            // Transactor.cpp:280.
            if (fields.Has("AccountTxnID"))
                throw fields.Refuse("AccountTxnID", "The node takes no AccountTxnID together with a TicketSequence.");
        }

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
            throw fields.Refuse("Memos", $"The memos have {size} bytes, and the node takes at most 1024.");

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
        => XahauTransactionException.At(TransactionInput.Join(Path, name), problem);
}

/// <summary>An amount as a number that can be compared.</summary>
/// <param name="Currency"><c>XAH</c>, or 40 hex digits.</param>
/// <param name="Issuer">The issuer; empty for XAH.</param>
/// <param name="Value">The number: drops, or the value of the token.</param>
internal readonly record struct Quantity(string Currency, string Issuer, LedgerNumber Value)
{
    internal bool IsNative => Issuer.Length == 0;

    internal int Sign => Value.Mantissa == 0 ? 0 : Value.Negative ? -1 : 1;

    internal bool IsSameAsset(Quantity other) => Currency == other.Currency && Issuer == other.Issuer;

    internal static Quantity Read(JsonNode json)
        => json is JsonObject token
            ? new Quantity(
                token["currency"]!.GetValue<string>(),
                token["issuer"]!.GetValue<string>(),
                LedgerText.ParseIssued(token["value"]!.GetValue<string>()))
            : new Quantity(LedgerText.NativeCode, string.Empty, Drops(LedgerText.ParseDrops(json.GetValue<string>())));

    /// <summary>Whether a positive number is larger than another one.</summary>
    internal bool IsMoreThan(Quantity other)
    {
        (int exponent, ulong mantissa) = Scaled(Value);
        (int otherExponent, ulong otherMantissa) = Scaled(other.Value);
        return exponent != otherExponent ? exponent > otherExponent : mantissa > otherMantissa;
    }

    /// <summary>The number with a mantissa of 18 digits, which the drops of all XAH there is have too.</summary>
    private static (int Exponent, ulong Mantissa) Scaled(LedgerNumber number)
    {
        ulong mantissa = number.Mantissa;
        int exponent = number.Exponent;
        while (mantissa < 100_000_000_000_000_000)
        {
            mantissa *= 10;
            exponent--;
        }
        return (exponent, mantissa);
    }

    private static LedgerNumber Drops(long drops) => new(drops < 0, (ulong)Math.Abs(drops), 0);
}
