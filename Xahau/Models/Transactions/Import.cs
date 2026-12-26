namespace Xahau.Models.Transactions;

/// <summary>
/// <b>XRP that is burned on the XRP Ledger for this is not credited as XAH: whoever burns it for that loses it.</b> Takes over an
/// account from the XRP Ledger with a proof (XPOP) that a transaction is in a validated ledger there: it makes the account on
/// Xahau, or copies the regular key or the signer list.
/// </summary>
/// <remarks>
/// <para>
/// <b>What you get.</b> The first import makes the account with a small starting bonus, the base reserve and five times the reserve
/// of an object, whatever fee the transaction of the XRP Ledger paid. Later imports give nothing. Articles that say burned XRP
/// is turned into XAH describe the start of the network; the amendment <c>ZeroB2M</c> ended that.
/// </para>
/// <para>
/// <b>Keys.</b> A proof of a successful <c>SetRegularKey</c> or <c>SignerListSet</c> writes the regular key or the signer list into
/// the account on Xahau, and replaces or removes what it has there. <b>Whoever holds these keys then controls the account on
/// Xahau.</b> The node does not ask the keys that the account has on Xahau (<c>Transactor.cpp:1101-1105</c>), only that the
/// <c>Import</c> is signed with the key of the transaction in the proof. So somebody who has a key that could sign for the account
/// on the XRP Ledger can change the keys on Xahau.
/// </para>
/// <para>
/// <b>A later import can take away the last way to sign.</b> A proof that removes the signer list, removes the regular key or
/// sets one that nobody holds is carried out although the master key of the account is disabled: nobody can sign for it
/// afterwards. <c>SetRegularKey</c> and <c>SignerListSet</c> of Xahau refuse to remove the last way to sign, an import does not.
/// A regular key that nobody holds is taken in both ways: with a disabled master key and no signer list the account is lost.
/// </para>
/// <para>
/// <b>Look at the signer list afterwards.</b> When the balance does not pay the reserve for it, the import succeeds without it and
/// the old signers keep control.
/// </para>
/// <para>
/// <b>The master key.</b> When the first import is not signed with the master key, the account is made with that key disabled. If
/// the proof gives it no regular key and no signer list, nobody can ever use it; the wallet refuses such a first import.
/// </para>
/// <para>
/// <b>The transaction in the proof</b> is one of XRPL mainnet, without <c>NetworkID</c> and ticket, of the same account, with an
/// <c>OperationLimit</c> equal to the network id of Xahau, and with a <c>tesSUCCESS</c> or <c>tec</c> result. It is signed with the
/// key that signs the <c>Import</c>. A proof can be read with <see cref="Imports.XpopReader"/>, and what an import would do with
/// <see cref="Imports.ImportAnalysis"/>. This library does not make proofs, and burns nothing.
/// </para>
/// <para>
/// <b>The first import</b> is for an account that does not exist. It has no <see cref="Issuer"/>, the <c>Sequence</c> 0 and the
/// <c>Fee</c> 0, which <see cref="Client.XahauAutofill"/> fills in. For an account that exists, the <c>Sequence</c> and the fee are
/// those of any transaction; the base fee of an <c>Import</c> is ten times the usual one.
/// </para>
/// <para>
/// <b>How large a proof can be.</b> The node takes 512 KiB, but a request of a million bytes at most, in which the proof stands as
/// hex. So what gets through is a little less than 500,000 bytes, with several signers less still. The client refuses a larger
/// request with a <see cref="Xrpl.Client.Exceptions.RequestTooLargeException"/>, and nothing was submitted then. That is the first
/// request with the transaction in it: the one for the fee in autofill, or the submission when no fee is asked for, as with a first
/// import or a <c>Fee</c> of your own. Its limit is <see cref="Xrpl.Core.TransportOptions.MaxRequestBytes"/>; raise it only for a node that takes more.
/// </para>
/// <para>
/// <b>Several signers.</b> When the transaction in the proof is signed by several, <b>every one of them has to sign the
/// <c>Import</c></b>, with the same keys, also where fewer would reach the quorum (<c>temMALFORMED</c>).
/// </para>
/// <para>
/// <b>Once.</b> The account keeps the sequence number of the transaction of the XRP Ledger that was imported last, and a proof that
/// is not newer is refused with <c>tefPAST_IMPORT_SEQ</c>. A proof is good until the list of validators in it expires, see
/// <see cref="Imports.Xpop.Expires"/>.
/// </para>
/// <para>
/// <b>Waiting for the outcome.</b> <see cref="Client.XahauSubmit"/> waits for a first import as for any transaction, but it has no
/// number. That it was applied is certain when it is in a validated ledger; that it was not applied is certain only when there
/// was no account before it was submitted and no ledger up to its <c>LastLedgerSequence</c> has it. When the account existed, the
/// outcome can stay unknown.
/// </para>
/// </remarks>
public sealed record Import : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.Import;

    /// <summary>
    /// The proof (XPOP): JSON as bytes in hex. In a request there is room for a little less than 500,000 bytes, see the remarks. See
    /// <see cref="Imports.Xpop.Blob"/>.
    /// </summary>
    public required string Blob { get; init; }

    /// <summary>
    /// An account whose hooks are told of the import. It is not the sender and has to exist (<c>tecNO_ISSUER</c>), and with it
    /// the account of the sender has to exist too.
    /// </summary>
    public string? Issuer { get; init; }
}
