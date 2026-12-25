using System.Text.Json.Nodes;

namespace Xahau.Models.Transactions;

/// <summary>A transaction that is being made, for <see cref="Wallet.XahauWallet"/> to sign.</summary>
/// <remarks>
/// The classes that end in <c>Response</c> are for reading and do not have this interface: they can hold what no node
/// would take. It has nothing in common with <c>ITransactionRequest</c> of the package <c>Xrpl</c>, so a transaction of
/// one network cannot be given to a wallet of the other.
/// </remarks>
public interface IXahauTransaction
{
    /// <summary>The type of the transaction.</summary>
    XahauTransactionType TransactionType { get; }

    /// <summary>
    /// All fields that are set, <c>TransactionType</c> included, with the names and in the forms of the node's JSON. The
    /// wallet calls it once for a signature, and checks and signs what it got.
    /// </summary>
    /// <remarks>
    /// A field that is not set is left out, and not written with <c>null</c> or a default such as 0: whatever is there counts as
    /// given. <see cref="Client.XahauAutofill"/> fills in <c>NetworkID</c>, <c>Sequence</c>, <c>LastLedgerSequence</c> and
    /// <c>Fee</c> only when they are not there, so a class needs properties for them that can be null.
    /// </remarks>
    /// <returns>An object of its own, which later changes of the transaction do not touch.</returns>
    JsonObject ToJson();

    /// <summary>
    /// Makes a copy with these four fields set to the values given. <see cref="Client.XahauAutofill"/> calls it, also for a field
    /// that was there already, with the value it had. Everything else stays as it is.
    /// </summary>
    /// <param name="fields">The values.</param>
    /// <returns>Another object of the same class, never this one, which is not changed.</returns>
    IXahauTransaction WithFilled(XahauFilledFields fields);
}
