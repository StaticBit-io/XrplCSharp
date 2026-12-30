namespace Xahau.Models.Transactions;

/// <summary>Sets or removes the second key that can sign for the sender.</summary>
public sealed class SetRegularKeyResponse : XahauTransactionResponse
{
    /// <summary>The address of the key; absent to remove it.</summary>
    public string? RegularKey { get; init; }
}
