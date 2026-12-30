namespace Xahau.Models.Transactions;

/// <summary>Made by the network: a validator's part of the random numbers of a ledger.</summary>
public sealed class EntropyResponse : XahauTransactionResponse
{
    /// <summary>The ledger that the transaction belongs to.</summary>
    public uint? LedgerSequence { get; init; }

    /// <summary>The validator's key in hex.</summary>
    public string? PublicKey { get; init; }

    /// <summary>The hash of the secret that the validator will reveal next, in hex.</summary>
    public string? NextRandomDigest { get; init; }

    /// <summary>The secret that it committed to before and reveals now, in hex.</summary>
    public string? RandomData { get; init; }
}
