using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xahau.Json;
using Xahau.Models.Transactions;
using Xahau.Protocol;

using Xrpl.BinaryCodec;

namespace Xahau.Utils;

/// <summary>The binary form of transactions.</summary>
/// <remarks>
/// It is the only place in this library that writes through the codec. Values have to be brought into the form the codec
/// takes first, and a call elsewhere would leave that out.
/// </remarks>
public static class XahauBinary
{
    /// <summary>Every transaction has these fields (<c>TxFormats.cpp</c>).</summary>
    private static readonly string[] RequiredFields = { "TransactionType", "Account", "Fee", "Sequence", "SigningPubKey" };

    /// <summary>The header of the type field, which is always the first of a transaction.</summary>
    private const string TypeHeader = "12";

    /// <summary>The type field with the type <c>Payment</c>.</summary>
    private const string PaymentType = "120000";

    /// <summary>"TXN" and a zero byte: what the node puts before a transaction to calculate its id.</summary>
    private const string IdPrefix = "54584E00";

    /// <summary>Reads the bytes of a transaction.</summary>
    /// <param name="blob">The bytes in hex, such as <c>tx_blob</c> in an answer of a node.</param>
    /// <returns>
    /// <para>
    /// The transaction, with the hash calculated from the bytes. It is a <see cref="XahauTransactionUnknown"/> with
    /// <see cref="XahauTransactionUnknown.Blob"/> and <see cref="XahauTransactionUnknown.DecodeError"/> when the text is
    /// empty or not hex, the bytes are cut or have something after the transaction, or the definitions of this library
    /// do not have its type or one of its fields. In the case of the type, the fields are there nevertheless.
    /// </para>
    /// <para>
    /// Bytes cut exactly between two fields, after the fields that every transaction has, cannot be told from a whole
    /// transaction. Only the hash that a node states does that.
    /// </para>
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="blob"/> is <c>null</c>.</exception>
    public static XahauTransactionResponse ReadTransaction(string blob)
    {
        ArgumentNullException.ThrowIfNull(blob);
        return TransactionReader.Default.ReadBlob(blob, null, XahauJsonOptions.Default);
    }

    /// <summary>The bytes of a transaction in hex.</summary>
    /// <param name="transaction">
    /// A model, a dictionary or a JSON object. Members that are no fields, such as <c>hash</c> and <c>meta</c>, are left
    /// out.
    /// </param>
    internal static string Encode(object transaction) => XahauProtocol.Codec.Encode(Outgoing(transaction));

    /// <summary>The bytes that the only signer signs, in hex.</summary>
    /// <param name="transaction">A model, a dictionary or a JSON object without members that are no fields.</param>
    internal static string EncodeForSigning(object transaction)
        => XahauProtocol.Codec.EncodeForSigning(Outgoing(transaction));

    /// <summary>The bytes that one of several signers signs, in hex.</summary>
    /// <param name="transaction">A model, a dictionary or a JSON object without members that are no fields.</param>
    /// <param name="signer">The address of the signer.</param>
    internal static string EncodeForMultiSigning(object transaction, string signer)
        => XahauProtocol.Codec.EncodeForMultiSigning(Outgoing(transaction), signer);

    /// <summary>The id of a transaction with these bytes; <c>null</c> when they are not hex.</summary>
    internal static string? TransactionHash(string blob)
    {
        try
        {
            return Convert.ToHexString(SHA512.HashData(Convert.FromHexString(IdPrefix + blob)), 0, 32);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The type that bytes begin with: its name, or its number when the definitions have none.</summary>
    internal static string? TransactionTypeName(string blob)
    {
        if (!TryGetTypeCode(blob, out int code))
            return null;
        return XahauProtocol.Definitions.TryGetTransactionType(code, out string name)
            ? name
            : code.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Decodes a transaction.</summary>
    /// <param name="blob">The bytes in hex.</param>
    /// <param name="error">What is wrong, or <c>null</c>.</param>
    /// <returns>
    /// The fields. They can be there although something is wrong; <c>null</c> when they could not be decoded.
    /// </returns>
    internal static JsonObject? DecodeTransaction(string blob, out string? error)
    {
        JsonObject? fields = Decode(blob, out error);
        if (fields is null
            && TryGetTypeCode(blob, out int code)
            && !XahauProtocol.Definitions.TryGetTransactionType(code, out _))
        {
            // The codec does not look at which fields a type has, so any known type makes the fields of a new one
            // readable. The type is then written as the node writes one that it does not know.
            fields = Decode(string.Concat(PaymentType, blob.AsSpan(PaymentType.Length)), out _);
            if (fields is not null)
                fields["TransactionType"] = code;
            error = $"The definitions of this library have no transaction type {code}.";
            return fields;
        }

        foreach (string name in RequiredFields)
        {
            if (fields is not null && !fields.ContainsKey(name))
                error ??= $"The bytes are not a whole transaction: there is no {name}.";
        }
        return fields;
    }

    /// <summary>Decodes an object of any kind.</summary>
    /// <param name="blob">The bytes in hex.</param>
    /// <param name="error">Why it could not be decoded, or <c>null</c>.</param>
    /// <returns>The object, or <c>null</c> when it could not be decoded.</returns>
    internal static JsonObject? Decode(string blob, out string? error)
    {
        error = null;
        if (blob.Length == 0)
        {
            error = "There are no bytes.";
            return null;
        }
        try
        {
            JsonObject fields = XahauProtocol.Codec.Decode(blob).AsObject();
            if (!IsWhole(fields, blob))
            {
                error = "The bytes are not exactly one object: they end inside a field, go on after the end or have a "
                    + "field twice.";
                return null;
            }
            return fields;
        }
        catch (Exception e) when (MemberReader.IsContent(e))
        {
            error = $"The bytes cannot be decoded: {e.Message}";
            return null;
        }
    }

    /// <summary>
    /// Whether an object needs as many bytes as it was decoded from. The codec takes an object or array that ends
    /// without its end marker, stops at an end marker and lets a field replace an earlier one, all without an error.
    /// </summary>
    private static bool IsWhole(JsonObject fields, string blob)
    {
        try
        {
            return XahauProtocol.Codec.Encode(fields).Length == blob.Length;
        }
        catch (Exception e) when (MemberReader.IsContent(e))
        {
            // A value that the codec reads but does not write says nothing about the bytes around it.
            return true;
        }
    }

    private static bool TryGetTypeCode(string blob, out int code)
    {
        code = -1;
        return blob.Length >= PaymentType.Length
            && blob.StartsWith(TypeHeader, StringComparison.Ordinal)
            && int.TryParse(
                blob.AsSpan(TypeHeader.Length, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code);
    }

    private static JsonNode Outgoing(object transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (transaction is XahauTransactionUnknown)
            throw new InvalidOperationException("A transaction that could not be read into its class cannot be written.");
        return JsonSerializer.SerializeToNode(transaction, transaction.GetType(), XahauJsonOptions.Outgoing)!;
    }
}
