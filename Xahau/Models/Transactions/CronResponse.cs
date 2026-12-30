namespace Xahau.Models.Transactions;

/// <summary>Made by the network: the time of a scheduled run has come. The owner is a weak stakeholder of it.</summary>
public sealed class CronResponse : XahauTransactionResponse
{
    /// <summary>The account that scheduled the run.</summary>
    public string? Owner { get; init; }

    /// <summary>The ledger that the transaction belongs to.</summary>
    public uint? LedgerSequence { get; init; }
}
