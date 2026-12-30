namespace Xahau.Models.Transactions;

/// <summary>Made by the network: a validator is put on or taken off the list of those that are offline.</summary>
public sealed class UNLModifyResponse : XahauTransactionResponse
{
    /// <summary>1 when the validator is put on the list, 0 when it is taken off.</summary>
    public byte? UNLModifyDisabling { get; init; }

    /// <summary>The ledger that the change belongs to.</summary>
    public uint? LedgerSequence { get; init; }

    /// <summary>The public key of the validator in hex.</summary>
    public string? UNLModifyValidator { get; init; }
}
