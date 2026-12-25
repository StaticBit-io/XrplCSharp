namespace Xahau.Models.Transactions;

/// <summary>
/// Allows an account to pay the sender, or takes that back. It matters while the sender has the setting
/// <see cref="AccountSetAsfFlag.asfDepositAuth"/>.
/// </summary>
/// <remarks>
/// Set <see cref="Authorize"/> or <see cref="Unauthorize"/>, not both. Permissions by credential wait for the amendment
/// <c>Credentials</c>.
/// </remarks>
public sealed record DepositPreauth : XahauTransaction
{
    /// <summary>Creates the transaction.</summary>
    public DepositPreauth()
        : base(XahauTransactionType.DepositPreauth)
    {
    }

    /// <summary>The account to allow. It has to exist, and each permission adds to the reserve of the sender.</summary>
    public string? Authorize { get; init; }

    /// <summary>The account whose permission ends.</summary>
    public string? Unauthorize { get; init; }
}
