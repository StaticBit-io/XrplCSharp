using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

using Xahau.Client;
using Xahau.Models.Transactions;
using Xahau.Utils;

using Xrpl.AddressCodec;
using Xrpl.Core;

namespace Xahau.Wallet;

/// <summary>Signs transactions for one account on one network.</summary>
/// <remarks>
/// <para>
/// <b>What is refused.</b> No signature is made for a transaction that does not name the wallet's network in
/// <c>NetworkID</c>, is of a type that nobody can send, has a field or flag its type does not have, lacks one it needs, or
/// that the node would refuse before it looks at the ledger. The wallet fills in nothing: a missing <c>Fee</c> or
/// <c>NetworkID</c> is an error. An X-address becomes the classic address, and its tag goes into <c>SourceTag</c> or
/// <c>DestinationTag</c>. A transaction that has a signature is not signed again.
/// </para>
/// <para>
/// <b>What is taken.</b> A transaction as an object with an interface, as a <see cref="JsonObject"/> or as a dictionary. All
/// three become one copy at the start, and that copy is checked and signed. Values are texts, integers, nested
/// dictionaries and lists, and amounts as <c>XahauAmount</c>. Amounts in <see cref="double"/>, <see cref="float"/> or
/// <see cref="decimal"/> are refused.
/// </para>
/// <para>
/// <b>The key.</b> It belongs to the caller, who disposes it; signing then throws <see cref="ObjectDisposedException"/>. The
/// wallet has no member that gives it away, and it is not in <see cref="ToString"/> or in JSON. All members can be used
/// from several threads.
/// </para>
/// <para>
/// <b>The same key on two networks.</b> The signature of a transaction is good for one network only, because the network is
/// in it. That of a payment channel claim is not: use different keys for channels on mainnet and testnet.
/// </para>
/// </remarks>
public sealed class XahauWallet
{
    private readonly LedgerKey _key;

    /// <summary>Creates a wallet.</summary>
    /// <param name="key">The key to sign with. The wallet does not dispose it.</param>
    /// <param name="network">The only network whose transactions it signs.</param>
    /// <param name="account">
    /// The classic address of the account, when <paramref name="key"/> is its regular key. Null for the account the key itself
    /// makes. Whether the account has this regular key is not checked: only the ledger knows it.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> or <paramref name="network"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="account"/> is not a classic address.</exception>
    public XahauWallet(LedgerKey key, XahauNetwork network, string? account = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(network);
        // The value stays out of the message: the argument beside it is a key, and the two may be mixed up.
        if (account is not null && !XrplCodec.IsValidClassicAddress(account))
            throw new ArgumentException("The account is not a classic address.", nameof(account));

        _key = key;
        Network = network;
        Account = account ?? key.DerivedAddress;
    }

    /// <summary>The network whose transactions this wallet signs.</summary>
    public XahauNetwork Network { get; }

    /// <summary>The account it signs for, a classic address. With a regular key it differs from the address of the key.</summary>
    public string Account { get; }

    /// <summary>The public key, hex: 33 bytes.</summary>
    public string PublicKey => _key.PublicKey;

    /// <summary>Signs a transaction of <see cref="Account"/> as its only signer.</summary>
    /// <param name="transaction">The complete transaction, without a signature.</param>
    /// <exception cref="ArgumentNullException"><paramref name="transaction"/> is null.</exception>
    /// <exception cref="XahauTransactionException">The transaction is refused; nothing was signed.</exception>
    /// <exception cref="ObjectDisposedException">The key has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The signature that the key made does not fit its public key, or the bytes to sign differ from the transaction.
    /// </exception>
    public XahauSignature Sign(IXahauTransaction transaction) => SignAlone(Json(transaction));

    /// <inheritdoc cref="Sign(IXahauTransaction)" />
    public XahauSignature Sign(JsonObject transaction) => SignAlone(transaction);

    /// <inheritdoc cref="Sign(IXahauTransaction)" />
    public XahauSignature Sign(IReadOnlyDictionary<string, object> transaction) => SignAlone(transaction);

    /// <summary>Signs a transaction of another account as one of its signers.</summary>
    /// <remarks>
    /// All signers sign the same transaction, <c>Fee</c> and <c>Sequence</c> included. <see cref="Combine"/> makes the one to
    /// send from the parts.
    /// </remarks>
    /// <param name="transaction">The complete transaction, without a signature and without <c>Signers</c>.</param>
    /// <returns>The transaction with this one signer. Its hash is that of the part.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transaction"/> is null.</exception>
    /// <exception cref="XahauTransactionException">
    /// The transaction is refused, or it is one of <see cref="Account"/> itself; nothing was signed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The key has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The signature that the key made does not fit its public key, or the bytes to sign differ from the transaction.
    /// </exception>
    public XahauSignature SignFor(IXahauTransaction transaction) => SignPart(Json(transaction));

    /// <inheritdoc cref="SignFor(IXahauTransaction)" />
    public XahauSignature SignFor(JsonObject transaction) => SignPart(transaction);

    /// <inheritdoc cref="SignFor(IXahauTransaction)" />
    public XahauSignature SignFor(IReadOnlyDictionary<string, object> transaction) => SignPart(transaction);

    /// <summary>Makes one transaction from the parts that several signers signed.</summary>
    /// <remarks>
    /// Every signature is verified. Whether the signers are on the list of the account, and whether their weight is enough,
    /// only the ledger knows.
    /// </remarks>
    /// <param name="blobs">
    /// The <see cref="XahauSignature.Blob"/> of each part, in any order. A part may have several signers already.
    /// </param>
    /// <returns>The transaction to send, with the signers in the order the node asks for, and its hash.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="blobs"/> or one of them is null.</exception>
    /// <exception cref="ArgumentException">There is no part.</exception>
    /// <exception cref="XahauTransactionException">
    /// A part cannot be read, has no signer or a single signature, or is another transaction than the first; an account signed
    /// twice or signed for itself; there are more than 32 signers; or a signature is wrong.
    /// </exception>
    public static XahauSignature Combine(params string[] blobs)
    {
        ArgumentNullException.ThrowIfNull(blobs);
        if (blobs.Length == 0)
            throw new ArgumentException("There is no part to combine.", nameof(blobs));

        JsonObject? whole = null;
        SortedDictionary<string, JsonNode> signers = new(StringComparer.Ordinal);
        for (int i = 0; i < blobs.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(blobs[i], nameof(blobs));
            string part = $"part {i + 1}";
            JsonObject transaction = ReadPart(blobs[i], part);
            JsonArray added = (JsonArray)transaction["Signers"]!;
            transaction.Remove("Signers");

            if (whole is null)
                whole = transaction;
            else if (!JsonNode.DeepEquals(whole, transaction))
                throw NotTheSame(whole, transaction, part);

            foreach (JsonNode? element in added)
            {
                TransactionFields signer = new(element!["Signer"]!.AsObject(), "Signers");
                string account = signer.Text("Account");
                Verify(whole, signer, account, part);
                // STTx.cpp:421-426: ascending by the bytes of the account, each one once.
                if (!signers.TryAdd(Convert.ToHexString(XrplCodec.DecodeAccountID(account)), element!.DeepClone()))
                    throw XahauTransactionException.At("Signers", $"{account} signed twice; {part} has it again.");
            }
        }

        if (signers.Count > SigningRules.MaxSigners)
        {
            throw XahauTransactionException.At(
                "Signers", $"There are {signers.Count} signers, and the node takes at most {SigningRules.MaxSigners}.");
        }
        whole!["Signers"] = new JsonArray(signers.Values.ToArray());
        return Finish(whole);
    }

    /// <summary>The account and the network; never a secret.</summary>
    public override string ToString() => $"{nameof(XahauWallet)} {Account} on {Network}";

    private static JsonObject Json(IXahauTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        JsonObject json = transaction.ToJson()
            ?? throw new XahauTransactionException($"{transaction.GetType().Name} gave no JSON.");
        JsonObject copy = TransactionInput.Copy(json);
        string expected = transaction.TransactionType.ToString();
        if (SigningTypeName(copy) != expected)
        {
            throw XahauTransactionException.At(
                "TransactionType", $"{transaction.GetType().Name} says it is {expected}, and its JSON says something else.");
        }
        return copy;
    }

    // Refuses the types that cannot be sent as well, before anything is said about the difference.
    private static string SigningTypeName(JsonObject copy) => TransactionShape.SendableType(copy).Name;

    private XahauSignature SignAlone(object transaction)
    {
        JsonObject prepared = Prepare(transaction, PublicKey);
        if (new TransactionFields(prepared, string.Empty).Text("Account") != Account)
        {
            throw XahauTransactionException.At(
                "Account", $"The transaction is of another account, and this wallet signs for {Account}. "
                + $"To sign it as one of several signers, use {nameof(SignFor)}.");
        }

        string message = XahauBinary.EncodeForSigning(prepared);
        // The bytes are 4 of a prefix and then the fields.
        SigningRules.RequireSame(prepared, message[8..]);
        prepared["TxnSignature"] = Signature(message);
        return Finish(prepared);
    }

    private XahauSignature SignPart(object transaction)
    {
        JsonObject prepared = Prepare(transaction, string.Empty);
        // STTx.cpp:417.
        if (new TransactionFields(prepared, string.Empty).Text("Account") == Account)
        {
            throw XahauTransactionException.At(
                "Account", $"{Account} cannot be one of the signers of its own transaction. Use {nameof(Sign)}.");
        }

        string message = XahauBinary.EncodeForMultiSigning(prepared, Account);
        // After the fields there are the 20 bytes of the signer.
        SigningRules.RequireSame(prepared, message[8..^40]);
        prepared["Signers"] = new JsonArray(new JsonObject
        {
            ["Signer"] = new JsonObject
            {
                ["Account"] = Account,
                ["SigningPubKey"] = PublicKey.ToUpperInvariant(),
                ["TxnSignature"] = Signature(message),
            },
        });
        return Finish(prepared);
    }

    /// <param name="transaction">The transaction as it was given.</param>
    /// <param name="signingPubKey">What <c>SigningPubKey</c> has to be: the key, or empty with several signers.</param>
    private JsonObject Prepare(object transaction, string signingPubKey)
    {
        JsonObject copy = TransactionInput.Copy(transaction);
        // First, so that somebody who signs a type that cannot be signed is told that and not something about a field.
        TransactionShape.SendableType(copy);
        foreach ((string name, string reason) in TransactionShape.Refused)
        {
            if (copy.ContainsKey(name))
                throw XahauTransactionException.At(name, reason);
        }
        foreach (string name in new[] { "TxnSignature", "Signers" })
        {
            if (copy.ContainsKey(name))
                throw XahauTransactionException.At(name, "The transaction is signed already, and it is not signed again.");
        }
        if (copy["SigningPubKey"] is JsonNode given
            && !(given is JsonValue value && value.TryGetValue(out string? key)
                && string.Equals(key, signingPubKey, StringComparison.OrdinalIgnoreCase)))
        {
            throw XahauTransactionException.At("SigningPubKey", signingPubKey.Length == 0
                ? "The field has to be empty when there are several signers."
                : "The transaction names another key than the one of this wallet.");
        }
        copy["SigningPubKey"] = signingPubKey;
        return SigningRules.Check(copy, Network);
    }

    private string Signature(string message)
    {
        // The whole transaction is checked at the end; this is before there is a signature.
        SigningRules.RequireSize(message);
        byte[] bytes = Convert.FromHexString(message);
        byte[] signature = _key.Sign(bytes);
        // A pair is taken as given and an external signer is foreign code, so neither is sure to fit the public key.
        if (!LedgerKey.Verify(PublicKey, bytes, signature))
            throw new InvalidOperationException("The signature that the key made does not fit its public key.");
        return Convert.ToHexString(signature);
    }

    private static XahauSignature Finish(JsonObject transaction)
    {
        string blob = XahauBinary.Encode(transaction);
        SigningRules.RequireSize(blob);
        return new XahauSignature(blob, XahauBinary.TransactionHash(blob)!);
    }

    private static JsonObject ReadPart(string blob, string part)
    {
        JsonObject? fields = XahauBinary.DecodeTransaction(blob, out string? error);
        if (fields is null || error is not null)
            throw new XahauTransactionException($"{part} is no transaction. {error}");

        JsonObject transaction = SigningRules.CheckDecoded(fields);
        // STTx.cpp:384: one signature and several exclude each other.
        if (transaction.ContainsKey("TxnSignature") || transaction["SigningPubKey"]!.GetValue<string>().Length > 0)
            throw XahauTransactionException.At("TxnSignature", $"{part} is signed by one signer alone. Make it with {nameof(SignFor)}.");
        if (transaction["Signers"] is not JsonArray { Count: > 0 })
            throw XahauTransactionException.At("Signers", $"{part} has no signer.");
        return transaction;
    }

    private static XahauTransactionException NotTheSame(JsonObject whole, JsonObject other, string part)
    {
        string name = whole.Select(member => member.Key).Union(other.Select(member => member.Key))
            .First(member => !JsonNode.DeepEquals(whole[member], other[member]));
        return XahauTransactionException.At(name, $"{part} is another transaction than the first part.");
    }

    private static void Verify(JsonObject transaction, TransactionFields signer, string account, string part)
    {
        if (account == transaction["Account"]!.GetValue<string>())
            throw XahauTransactionException.At("Signers", $"{account} signed its own transaction in {part}.");
        SigningRules.RequirePublicKey(signer, "SigningPubKey");

        byte[] message = Convert.FromHexString(XahauBinary.EncodeForMultiSigning(transaction, account));
        bool isRight;
        try
        {
            isRight = LedgerKey.Verify(signer.Text("SigningPubKey"), message, signer.Bytes("TxnSignature"));
        }
        catch (ArgumentException)
        {
            // Bytes that begin like a key and are no point of the curve.
            isRight = false;
        }
        if (!isRight)
            throw XahauTransactionException.At("Signers", $"The signature of {account} in {part} is wrong.");
    }
}
