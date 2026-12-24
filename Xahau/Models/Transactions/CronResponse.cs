namespace Xahau.Models.Transactions;

/// <summary>Made by the network: the time of a scheduled run has come, and the hooks of its owner are called.</summary>
public sealed class CronResponse : XahauTransactionResponse
{
    /// <summary>The account that scheduled the run.</summary>
    public string? Owner { get; init; }

    /// <summary>The ledger that the transaction belongs to.</summary>
    public uint? LedgerSequence { get; init; }
}
