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
    /// <returns>An object of its own, which later changes of the transaction do not touch.</returns>
    JsonObject ToJson();
}
