using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Made by the network: records a validator that was active, or a publisher of validator lists.</summary>
public sealed class UNLReportResponse : XahauTransactionResponse
{
    /// <summary>The ledger that the transaction belongs to.</summary>
    public uint? LedgerSequence { get; init; }

    /// <summary>The validator that was active.</summary>
    public ActiveValidator? ActiveValidator { get; init; }

    /// <summary>The publisher of a validator list that imports are accepted from.</summary>
    public ImportVLKey? ImportVLKey { get; init; }
}
