using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

using Xahau.Client;
using Xahau.Models.Transactions;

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
        throw new NotImplementedException();
    }

    /// <summary>The account and the network; never a secret.</summary>
    public override string ToString() => $"{nameof(XahauWallet)} {Account} on {Network}";

    private static JsonObject Json(IXahauTransaction transaction) => throw new NotImplementedException();

    private XahauSignature SignAlone(object transaction) => throw new NotImplementedException();

    private XahauSignature SignPart(object transaction) => throw new NotImplementedException();
}
