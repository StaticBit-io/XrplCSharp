using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

using Xahau.Client;
using Xahau.Imports;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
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
/// that the node would refuse before it looks at the ledger. The wallet fills in one field, <c>SigningPubKey</c>, and no
/// other: a missing <c>Fee</c> or <c>NetworkID</c> is an error. An X-address becomes the classic address, and its tag goes into <c>SourceTag</c> or
/// <c>DestinationTag</c>. A transaction that has a signature is not signed again.
/// </para>
/// <para>
/// <b>What is taken.</b> A transaction as an object with an interface, as a <see cref="JsonObject"/> or as a dictionary. All
/// three become one copy at the start, and that copy is checked and signed. The caller must not change the object while the
/// method runs: the copy could then have one field from before the change and another from after it, and no check can tell.
/// Changes after the method has returned do nothing. Values are texts, integers, nested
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
/// in it. That of a payment channel claim (<see cref="SignClaim"/>) is not: use different keys for channels on mainnet and
/// testnet.
/// </para>
/// </remarks>
public sealed class XahauWallet
{
    /// <summary>The bytes of the longest signature there is, one of secp256k1 in DER.</summary>
    private const int LongestSignature = 72;

    private readonly LedgerKey _key;

    /// <summary>Creates a wallet.</summary>
    /// <param name="key">The key to sign with. The wallet does not dispose it.</param>
    /// <param name="network">The only network whose transactions it signs.</param>
    /// <param name="account">
    /// The classic address of the account, when <paramref name="key"/> is its regular key. Null for the account the key itself
    /// makes. Whether the account has this regular key is not checked: only the ledger knows it.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> or <paramref name="network"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="account"/> is not a classic address, or is the account of zeros, which signs nothing.
    /// </exception>
    public XahauWallet(LedgerKey key, XahauNetwork network, string? account = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(network);
        // The value stays out of the message: the argument beside it is a key, and the two may be mixed up.
        if (account is not null && !XrplCodec.IsValidClassicAddress(account))
            throw new ArgumentException("The account is not a classic address.", nameof(account));
        // STTx.cpp:407-422 and Transactor.cpp:214.
        if (account == SigningRules.ZeroAccount)
            throw new ArgumentException("The account of zeros signs nothing.", nameof(account));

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
    /// <remarks>
    /// <c>SigningPubKey</c> is the only field that is filled in, with <see cref="PublicKey"/>. It may be there already when it
    /// is empty or that key. The transaction must not be changed while the method runs, see the remarks of the class.
    /// </remarks>
    /// <param name="transaction">The complete transaction, without a signature.</param>
    /// <exception cref="ArgumentNullException"><paramref name="transaction"/> is null.</exception>
    /// <exception cref="XahauTransactionException">The transaction is refused; nothing was signed.</exception>
    /// <exception cref="ObjectDisposedException">The key has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The signature that the key made does not fit its public key or is not in the form that the node takes, or the bytes to
    /// sign differ from the transaction.
    /// </exception>
    public XahauSignature Sign(IXahauTransaction transaction) => SignAlone(Json(transaction));

    /// <inheritdoc cref="Sign(IXahauTransaction)" />
    public XahauSignature Sign(JsonObject transaction) => SignAlone(TransactionInput.Copy(transaction));

    /// <inheritdoc cref="Sign(IXahauTransaction)" />
    public XahauSignature Sign(IReadOnlyDictionary<string, object> transaction) => SignAlone(TransactionInput.Copy(transaction));

    /// <summary>Signs a transaction of another account as one of its signers.</summary>
    /// <remarks>
    /// All signers sign the same transaction, <c>Fee</c> and <c>Sequence</c> included. <see cref="Combine"/> makes the one to
    /// send from the parts. <c>SigningPubKey</c> is the only field that is filled in: it is empty with several signers. The
    /// transaction must not be changed while the method runs, see the remarks of the class.
    /// </remarks>
    /// <param name="transaction">The complete transaction, without a signature and without <c>Signers</c>.</param>
    /// <returns>The transaction with this one signer. Its hash is that of the part.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transaction"/> is null.</exception>
    /// <exception cref="XahauTransactionException">
    /// The transaction is refused, or it is one of <see cref="Account"/> itself; nothing was signed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The key has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The signature that the key made does not fit its public key or is not in the form that the node takes, or the bytes to
    /// sign differ from the transaction.
    /// </exception>
    public XahauSignature SignFor(IXahauTransaction transaction) => SignPart(Json(transaction));

    /// <inheritdoc cref="SignFor(IXahauTransaction)" />
    public XahauSignature SignFor(JsonObject transaction) => SignPart(TransactionInput.Copy(transaction));

    /// <inheritdoc cref="SignFor(IXahauTransaction)" />
    public XahauSignature SignFor(IReadOnlyDictionary<string, object> transaction) => SignPart(TransactionInput.Copy(transaction));

    /// <summary>Makes one transaction from the parts that several signers signed.</summary>
    /// <remarks>
    /// Every signature is verified. Whether the signers are on the list of the account, and whether their weight is enough,
    /// only the ledger knows. An <c>Import</c> is different: <b>every signer of the transaction in its proof has to sign</b>,
    /// and nobody else, whatever the quorum.
    /// </remarks>
    /// <param name="blobs">
    /// The <see cref="XahauSignature.Blob"/> of each part, in any order. A part may have several signers already.
    /// </param>
    /// <returns>The transaction to send, with the signers in the order the node asks for, and its hash.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="blobs"/> or one of them is null.</exception>
    /// <exception cref="ArgumentException">There is no part.</exception>
    /// <exception cref="XahauTransactionException">
    /// A part cannot be read or is not written as the node writes it, has no signer or a single signature, or is another
    /// transaction than the first; an account signed twice or signed for itself; there are more than 32 signers; a
    /// signature is wrong or not in the form that the node takes; or the signers of an <c>Import</c> are not those of its proof.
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
                    throw BadPart("Signers", $"{account} signed twice; {part} has it again.");
            }
        }

        if (signers.Count > SigningRules.MaxSigners)
        {
            throw BadPart(
                "Signers", $"There are {signers.Count} signers, and the node takes at most {SigningRules.MaxSigners}.");
        }
        whole!["Signers"] = new JsonArray(signers.Values.ToArray());
        if (SignersOfProofProblem(whole) is string problem)
            throw BadPart("Signers", problem);
        return Finish(whole);
    }

    /// <summary>
    /// Signs a claim on a payment channel: the destination of the channel can then take up to <paramref name="amount"/> out of
    /// it, in all. It is money given away: to take it back you have to close the channel, or stop the claim with a hook on your
    /// account.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The amount is a total</b>, from the start of the channel, and not an addition to what was claimed or paid before:
    /// after a claim for 1, a claim for 3 pays 2 more. Only the largest one counts. Keep the last one you signed, and sign the
    /// next one as that plus what is now to be paid.
    /// </para>
    /// <para>
    /// <b>The channel is the object of a validated ledger</b>, read by the id that you know is your channel, such as with
    /// <c>XahauLedgerEntrySelector.Index</c>. The claim is for that id, and the amount is checked against what that object
    /// says.
    /// </para>
    /// <para>
    /// <b>A claim holds no network id.</b> The same accounts and sequence give the same channel id on mainnet and testnet, and
    /// a claim of the one is then good on the other. Use different keys for channels on the two networks; the
    /// <see cref="Network"/> of the wallet cannot protect you here. <see cref="Account"/> plays no part either: the key of the
    /// channel signs.
    /// </para>
    /// </remarks>
    /// <param name="channel">
    /// The channel, with its <c>Index</c> or <c>LedgerIndex</c>, <c>Amount</c> and <c>PublicKey</c>, which has to be
    /// <see cref="PublicKey"/>.
    /// </param>
    /// <param name="amount">
    /// The total, in the currency and of the issuer of the channel; not negative and not above <c>Amount</c> of the channel.
    /// </param>
    /// <returns>The claim, to send to the destination.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="channel"/> or <paramref name="amount"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// The channel lacks one of the three, its key is another one, or the amount is not one that this channel can pay. The
    /// message says which. Nothing was signed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The key has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The signature that the key made does not fit its public key or is not in the form that the node takes.
    /// </exception>
    public ChannelClaim SignClaim(PayChannelEntry channel, XahauAmount amount)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(amount);
        (string id, XahauAmount held, string key) = Parts(channel);
        if (!string.Equals(key, PublicKey, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The channel has another PublicKey than the key of this wallet, and the node pays no claim of another key.",
                nameof(channel));
        }
        if (Problem(held, amount) is string problem)
            throw new ArgumentException(problem, nameof(amount));

        string signature = Signature(XahauBinary.EncodeForSigningClaim(id, amount));
        return new ChannelClaim { ChannelId = id, Amount = amount, Signature = signature };
    }

    /// <summary>
    /// Whether a claim is one that the key of this channel signed for it, in its currency and within its amount. For the
    /// destination, before it gives anything in return.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Read the channel yourself</b>, from a validated ledger, by <see cref="ChannelClaim.ChannelId"/>. An object that the
    /// sender of the claim gave you says whatever he likes.
    /// </para>
    /// <para><b><c>true</c> does not say that you will be paid.</b> Before you rely on a claim, look at the channel:</para>
    /// <list type="bullet">
    /// <item><description><c>Destination</c> is you, and <c>Account</c> is who you think pays.</description></item>
    /// <item><description>
    /// <b>The hooks of <c>Account</c></b> run on your <see cref="PaymentChannelClaim"/> and can reject it
    /// (<c>tecHOOK_REJECTED</c>), also hooks that he installs after he signed the claim. Look at the hooks of his account, and
    /// take a claim early when it matters.
    /// </description></item>
    /// <item><description>
    /// <c>Balance</c>, what was paid already, is below the amount of the claim: you get the difference only. A claim for less
    /// than one that was used is worth nothing.
    /// </description></item>
    /// <item><description>
    /// <c>Expiration</c> and <c>CancelAfter</c>: after either, the claim pays nothing, although its transaction succeeds.
    /// </description></item>
    /// <item><description>
    /// <c>SettleDelay</c>: the seconds you have when the sender asks to close. With 0 he can take the money back before your
    /// claim arrives. Watch <c>Expiration</c>, or take each claim at once. <b>Do not accept a channel whose delay is longer than
    /// the wallet itself would create</b>, see <see cref="PaymentChannelCreate.SettleDelay"/>.
    /// </description></item>
    /// <item><description>
    /// For a token: the transfer fee (<c>TransferRate</c>) is taken from what you claim; a freeze, a ban on rippling or a
    /// missing authorization by the issuer stops the claim; and without a trust line you need the reserve for one.
    /// </description></item>
    /// </list>
    /// <para>Any of this can change with the next ledger: take a claim that matters to you at once.</para>
    /// </remarks>
    /// <param name="channel">
    /// The channel, with its <c>Index</c> or <c>LedgerIndex</c>, <c>Amount</c> and <c>PublicKey</c>.
    /// </param>
    /// <param name="claim">The claim that was received.</param>
    /// <returns>
    /// <c>false</c> when the claim is for another channel, another currency or issuer, for a negative amount or more than the
    /// channel holds, or its signature is not the one of the channel's key in the form that the node takes.
    /// </returns>
    /// <exception cref="ArgumentNullException">An argument or a member of the claim is null.</exception>
    /// <exception cref="ArgumentException">The channel lacks one of the three members, or they are not what a ledger has.</exception>
    public static bool VerifyClaim(PayChannelEntry channel, ChannelClaim claim)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(claim.ChannelId);
        ArgumentNullException.ThrowIfNull(claim.Amount);
        ArgumentNullException.ThrowIfNull(claim.Signature);
        (string id, XahauAmount held, string key) = Parts(channel);

        return string.Equals(id, claim.ChannelId, StringComparison.OrdinalIgnoreCase)
            && Problem(held, claim.Amount) is null
            && IsClaimSignature(key, XahauBinary.EncodeForSigningClaim(id, claim.Amount), claim.Signature);
    }

    /// <summary>Whether a signature over the bytes of a claim is one that the node takes.</summary>
    internal static bool IsClaimSignature(string publicKey, string preimage, string signature)
        => HexText.Bytes(signature) is byte[] bytes && SignatureProblem(publicKey, preimage, bytes) is null;

    private static (string Id, XahauAmount Amount, string PublicKey) Parts(PayChannelEntry channel)
    {
        string? id = channel.Id;
        if (id is null || id.Length != 64 || HexText.Bytes(id) is null)
            throw new ArgumentException("The channel has no id of 64 hex digits.", nameof(channel));
        if (channel.Amount is null || channel.PublicKey is null)
            throw new ArgumentException("The channel lacks its Amount or its PublicKey.", nameof(channel));
        // The form that publicKeyType of the node takes (PublicKey.cpp).
        if (HexText.Bytes(channel.PublicKey) is not { Length: 33 } key || key[0] is not (0xED or 0x02 or 0x03))
            throw new ArgumentException("The PublicKey of the channel is not a public key: 33 bytes that start with ED, 02 or 03.", nameof(channel));
        return (id, channel.Amount, channel.PublicKey);
    }

    /// <summary>Why a channel cannot pay a total, or null when it can.</summary>
    private static string? Problem(XahauAmount held, XahauAmount claimed)
    {
        if (!claimed.IsSameAsset(held))
            return $"The claim is for {claimed}, and the channel holds {held}: the currency and the issuer have to be the same.";
        if (claimed.IsNegative)
            return "The amount of a claim is not negative.";
        return claimed.IsAbove(held) ? $"The claim is for {claimed}, and the channel holds {held}." : null;
    }

    /// <summary>
    /// Checks the signature of a transaction that is to be sent, whoever made it: one, or those of several signers, and every one
    /// verifies and is in the form that the node takes. Those of an <c>Import</c> are the ones of its proof. Whether the key belongs
    /// to the account, only the ledger knows.
    /// </summary>
    /// <param name="transaction">The transaction, checked and in the spelling of <see cref="SigningRules"/>.</param>
    /// <exception cref="XahauTransactionException">It is not signed like that.</exception>
    internal static void RequireSigned(JsonObject transaction)
    {
        RequireSignatures(transaction);
        if (SignersOfProofProblem(transaction) is string problem)
            throw XahauTransactionException.At(XahauRefusalReason.OtherSigner, "Blob", problem);
    }

    /// <summary>
    /// Why the node refuses an <c>Import</c> because of who has signed it, and <c>null</c> for any other transaction. The proof has
    /// been read by the rules.
    /// </summary>
    private static string? SignersOfProofProblem(JsonObject signed)
    {
        if (signed["TransactionType"]!.GetValue<string>() != "Import")
            return null;
        Xpop proof = XpopReader.Read(signed["Blob"]!.GetValue<string>());
        return signed["Signers"] is JsonArray signers
            ? ImportAnalysis.CombinedSignersProblem(proof, signers)
            : ImportAnalysis.OuterSignerProblem(proof, signed["SigningPubKey"]!.GetValue<string>(), signer: null);
    }

    private static void RequireSignatures(JsonObject transaction)
    {
        // STTx.cpp:384: one signature and several exclude each other.
        string publicKey = transaction["SigningPubKey"]!.GetValue<string>();
        bool isAlone = transaction["TxnSignature"] is JsonNode given && given.GetValue<string>().Length > 0;
        if (transaction["Signers"] is not JsonArray signers)
        {
            if (!isAlone || publicKey.Length == 0)
                throw BadSignature("TxnSignature", "The transaction is not signed.");
            if (SignatureProblem(
                publicKey, XahauBinary.EncodeForSigning(transaction), new TransactionFields(transaction, string.Empty).Bytes("TxnSignature"))
                is string problem)
                throw BadSignature("TxnSignature", $"The signature {problem}.");
            return;
        }

        if (transaction.ContainsKey("TxnSignature") || publicKey.Length > 0)
            throw BadSignature("TxnSignature", "One signature and several exclude each other.");
        if (signers.Count is 0 or > SigningRules.MaxSigners)
            throw BadSignature("Signers", $"There are {signers.Count} signers, and the node takes from 1 to {SigningRules.MaxSigners}.");
        JsonObject whole = transaction.DeepClone().AsObject();
        whole.Remove("Signers");
        string previous = string.Empty;
        foreach (JsonNode? element in signers)
        {
            TransactionFields signer = new(element!["Signer"]!.AsObject(), "Signers");
            string account = signer.Text("Account");
            if (SignerProblem(whole, signer, account) is string problem)
                throw BadSignature("Signers", problem + ".");
            // STTx.cpp:421-426.
            string id = Convert.ToHexString(XrplCodec.DecodeAccountID(account));
            if (string.CompareOrdinal(id, previous) <= 0)
                throw BadSignature("Signers", "The signers have to be in ascending order, each of them once.");
            previous = id;
        }
    }

    /// <summary>Applies the rules that <see cref="Sign(IXahauTransaction)"/> has for the transaction, without a key.</summary>
    /// <remarks>
    /// For telling a user of a mistake early. <c>NetworkID</c>, <c>Sequence</c>, <c>LastLedgerSequence</c> and <c>Fee</c>, which
    /// autofill fills in, may be missing; what is there is checked. The first problem is reported. That a transaction passes does
    /// not mean that it will succeed. Not covered: what only the ledger knows, such as the balance; whether a key can sign for the
    /// account; and content that the library does not look at yet, which is the code of a hook and the document of an
    /// <c>AppLoader</c>; of the proof of an <c>Import</c> the signatures and hashes. The size is checked with room for one signature.
    /// </remarks>
    /// <param name="transaction">The transaction, without a signature.</param>
    /// <param name="network">The network it is for.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="XahauTransactionException">The wallet would refuse the transaction.</exception>
    public static void Check(IXahauTransaction transaction, XahauNetwork network) => CheckUnsigned(Json(transaction), network);

    /// <inheritdoc cref="Check(IXahauTransaction, XahauNetwork)" />
    public static void Check(JsonObject transaction, XahauNetwork network)
        => CheckUnsigned(TransactionInput.Copy(transaction), network);

    /// <inheritdoc cref="Check(IXahauTransaction, XahauNetwork)" />
    public static void Check(IReadOnlyDictionary<string, object> transaction, XahauNetwork network)
        => CheckUnsigned(TransactionInput.Copy(transaction), network);

    /// <summary>The account and the network; never a secret.</summary>
    public override string ToString() => $"{nameof(XahauWallet)} {Account} on {Network}";

    /// <summary>The JSON of a transaction, read once and copied. Its type has to be the one the object names.</summary>
    internal static JsonObject Json(IXahauTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        string expected = transaction.TransactionType.ToString();
        JsonObject json = transaction.ToJson()
            ?? throw XahauTransactionException.Value(string.Empty, $"{transaction.GetType().Name} gave no JSON.");
        JsonObject copy = TransactionInput.Copy(json);
        // Refuses the types that cannot be sent as well, before anything is said about the difference.
        if (TransactionShape.SendableType(copy).Name != expected)
        {
            throw XahauTransactionException.Rule(
                "TransactionType", $"{transaction.GetType().Name} says it is {expected}, and its JSON says something else.");
        }
        return copy;
    }

    /// <summary>
    /// Adds the fields that every transaction needs and that autofill can supply, where they are missing, with values that break
    /// no rule. The rest can then be checked before the real ones are known.
    /// </summary>
    internal static void AddMissing(JsonObject json, XahauNetwork network)
    {
        if (!json.ContainsKey("NetworkID"))
            json["NetworkID"] = (long)network.Id;
        // Not 0: only a first import has that number, for which the rules refuse more, and whether it is one is known only when the
        // number is filled in. A ticket takes the place of the number, which then is 0.
        if (!json.ContainsKey("Sequence"))
            json["Sequence"] = json.ContainsKey("TicketSequence") ? 0L : 1L;
        if (!json.ContainsKey("Fee"))
            json["Fee"] = "0";
    }

    private static void CheckUnsigned(JsonObject copy, XahauNetwork network)
    {
        ArgumentNullException.ThrowIfNull(network);
        AddMissing(copy, network);
        // Nobody signs here, so a key that the transaction names is no other one than expected. The rules look at its form.
        string key = copy["SigningPubKey"] is JsonValue given && given.TryGetValue(out string? named) ? named : string.Empty;
        JsonObject prepared = Prepare(copy, key, network);

        // Room for the largest key and signature, because it is not known which will be used.
        if (key.Length == 0)
            prepared["SigningPubKey"] = new string('0', 66);
        prepared["TxnSignature"] = new string('0', 2 * LongestSignature);
        SigningRules.RequireSize(SigningRules.Encode(() => XahauBinary.Encode(prepared)));
    }

    private XahauSignature SignAlone(JsonObject copy)
    {
        JsonObject prepared = Prepare(copy, PublicKey, Network);
        if (prepared["Account"]!.GetValue<string>() != Account)
        {
            throw XahauTransactionException.At(
                XahauRefusalReason.OtherSigner,
                "Account",
                $"The transaction is of another account, and this wallet signs for {Account}. "
                + $"To sign it as one of several signers, use {nameof(SignFor)}.");
        }
        RequireSignerOfProof(prepared, signer: null);

        string message = SigningRules.Encode(() => XahauBinary.EncodeForSigning(prepared));
        // The bytes are 4 of a prefix and then the fields.
        SigningRules.RequireSame(prepared, message[8..]);

        void Add(string signature) => prepared["TxnSignature"] = signature;
        Add(Placeholder());
        SigningRules.RequireSize(XahauBinary.Encode(prepared));
        Add(Signature(message));
        return Finish(prepared);
    }

    private XahauSignature SignPart(JsonObject copy)
    {
        JsonObject prepared = Prepare(copy, string.Empty, Network);
        // STTx.cpp:417.
        if (prepared["Account"]!.GetValue<string>() == Account)
        {
            throw XahauTransactionException.At(
                XahauRefusalReason.OtherSigner,
                "Account",
                $"{Account} cannot be one of the signers of its own transaction. Use {nameof(Sign)}.");
        }
        RequireSignerOfProof(prepared, Account);

        string message = SigningRules.Encode(() => XahauBinary.EncodeForMultiSigning(prepared, Account));
        // After the fields there are the 20 bytes of the signer.
        SigningRules.RequireSame(prepared, message[8..^40]);

        void Add(string signature) => prepared["Signers"] = new JsonArray(new JsonObject
        {
            ["Signer"] = new JsonObject
            {
                ["Account"] = Account,
                ["SigningPubKey"] = PublicKey.ToUpperInvariant(),
                ["TxnSignature"] = signature,
            },
        });
        Add(Placeholder());
        SigningRules.RequireSize(XahauBinary.Encode(prepared));
        Add(Signature(message));
        return Finish(prepared);
    }

    /// <summary>
    /// An <c>Import</c> has to be signed as the transaction in its proof is, so another key is refused before it signs. The rules
    /// have read the proof already.
    /// </summary>
    private void RequireSignerOfProof(JsonObject prepared, string? signer)
    {
        if (prepared["TransactionType"]!.GetValue<string>() == "Import"
            && ImportAnalysis.OuterSignerProblem(XpopReader.Read(prepared["Blob"]!.GetValue<string>()), PublicKey, signer)
                is string problem)
        {
            throw XahauTransactionException.At(XahauRefusalReason.OtherSigner, "Blob", problem);
        }
    }

    /// <summary>
    /// As many bytes as the longest signature of the key. With it the size is known before the key, or a foreign signer, is
    /// used. A secp256k1 signature is often a byte or two shorter.
    /// </summary>
    private string Placeholder() => new('0', 2 * CanonicalSignature.MaxLength(PublicKey));

    /// <summary>Checks a transaction that has no signature yet and gives it in the form that is signed.</summary>
    /// <param name="copy">The transaction, already in JSON of our own. It is changed.</param>
    /// <param name="signingPubKey">What <c>SigningPubKey</c> becomes: the key, or empty with several signers.</param>
    /// <param name="network">The network it has to be for.</param>
    internal static JsonObject Prepare(JsonObject copy, string signingPubKey, XahauNetwork network)
    {
        // First, so that somebody who signs a type that cannot be signed is told that and not something about a field.
        TransactionShape.SendableType(copy);
        foreach ((string name, string reason) in TransactionShape.Refused)
        {
            if (copy.ContainsKey(name))
                throw XahauTransactionException.Field(name, reason);
        }
        foreach (string name in new[] { "TxnSignature", "Signers" })
        {
            if (copy.ContainsKey(name))
            {
                throw XahauTransactionException.At(
                    XahauRefusalReason.AlreadySigned, name, "The transaction is signed already, and it is not signed again.");
            }
        }
        if (copy["SigningPubKey"] is JsonNode given
            && !(given is JsonValue value && value.TryGetValue(out string? key)
                && (key.Length == 0 || string.Equals(key, signingPubKey, StringComparison.OrdinalIgnoreCase))))
        {
            throw XahauTransactionException.At(XahauRefusalReason.OtherSigner, "SigningPubKey", signingPubKey.Length == 0
                ? "The field has to be empty when there are several signers."
                : "The transaction names another key than the one that is to sign it.");
        }
        copy["SigningPubKey"] = signingPubKey;
        return SigningRules.Check(copy, network);
    }

    private string Signature(string message)
    {
        byte[] bytes = Convert.FromHexString(message);
        byte[] signature = _key.Sign(bytes);
        // An external signer is foreign code, so its signature is not sure to fit.
        if (!CanonicalSignature.Is(PublicKey, signature) || !LedgerKey.Verify(PublicKey, bytes, signature))
        {
            throw new InvalidOperationException(
                "The signature that the key made does not fit its public key, or is not in the canonical form.");
        }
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
        // The error stays out: it can hold what is in the bytes.
        if (fields is null || error is not null)
            throw BadPart(string.Empty, $"{part} is not a whole transaction in hex.");
        // Reading may take bytes that it does not write, and the signatures are verified over written ones.
        if (!string.Equals(SigningRules.Encode(() => XahauBinary.Encode(fields)), blob, StringComparison.OrdinalIgnoreCase))
            throw BadPart(string.Empty, $"{part} is not written as the node writes a transaction.");

        JsonObject transaction = SigningRules.CheckDecoded(fields);
        // STTx.cpp:384: one signature and several exclude each other.
        if (transaction.ContainsKey("TxnSignature") || transaction["SigningPubKey"]!.GetValue<string>().Length > 0)
            throw BadPart("TxnSignature", $"{part} is signed by one signer alone. Make it with {nameof(SignFor)}.");
        if (transaction["Signers"] is not JsonArray { Count: > 0 })
            throw BadPart("Signers", $"{part} has no signer.");
        return transaction;
    }

    private static XahauTransactionException BadPart(string path, string problem)
        => XahauTransactionException.At(XahauRefusalReason.Part, path, problem);

    private static XahauTransactionException NotTheSame(JsonObject whole, JsonObject other, string part)
    {
        string name = whole.Select(member => member.Key).Union(other.Select(member => member.Key))
            .First(member => !JsonNode.DeepEquals(whole[member], other[member]));
        return BadPart(name, $"{part} is another transaction than the first part.");
    }

    private static void Verify(JsonObject transaction, TransactionFields signer, string account, string part)
    {
        if (SignerProblem(transaction, signer, account) is string problem)
            throw BadPart("Signers", $"{problem}, in {part}.");
    }

    private static XahauTransactionException BadSignature(string path, string problem)
        => XahauTransactionException.At(XahauRefusalReason.Signature, path, problem);

    /// <summary>What is wrong with one of several signers, as the beginning of a sentence; null when nothing is.</summary>
    /// <param name="transaction">The transaction without <c>Signers</c>.</param>
    /// <param name="signer">The signer.</param>
    /// <param name="account">Its address.</param>
    private static string? SignerProblem(JsonObject transaction, TransactionFields signer, string account)
    {
        if (account == transaction["Account"]!.GetValue<string>())
            return $"{account} signed its own transaction";
        // STTx.cpp:407-422: the node begins with the account of zeros and takes only larger ones.
        if (account == SigningRules.ZeroAccount)
            return $"{account}, the account of zeros, is a signer";
        string? problem = SignatureProblem(
            signer.Text("SigningPubKey"), XahauBinary.EncodeForMultiSigning(transaction, account), signer.Bytes("TxnSignature"));
        return problem is null ? null : $"The signature of {account} {problem}";
    }

    /// <summary>What is wrong with a signature, as the end of a sentence; null when nothing is.</summary>
    internal static string? SignatureProblem(string publicKey, string message, byte[] signature)
    {
        bool isRight;
        try
        {
            isRight = LedgerKey.Verify(publicKey, Convert.FromHexString(message), signature);
        }
        catch (ArgumentException)
        {
            // Bytes that are no public key, or begin like one and are no point of the curve.
            isRight = false;
        }
        if (!isRight)
            return "is wrong";
        return CanonicalSignature.Is(publicKey, signature) ? null : "is not in the canonical form, and the node refuses it";
    }
}
