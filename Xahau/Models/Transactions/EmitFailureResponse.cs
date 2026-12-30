namespace Xahau.Models.Transactions;

/// <summary>Made by the network: an emitted transaction expired before it entered a ledger.</summary>
public sealed class EmitFailureResponse : XahauTransactionResponse
{
    /// <summary>The ledger that the transaction belongs to.</summary>
    public uint? LedgerSequence { get; init; }

    /// <summary>The id of the transaction that expired.</summary>
    public string? TransactionHash { get; init; }
}
