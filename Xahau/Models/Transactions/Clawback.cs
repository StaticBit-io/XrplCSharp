using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Takes a token back from a holder. Only the account that issued it can do that.</summary>
/// <remarks>
/// The issuer needs the setting <see cref="AccountSetAsfFlag.asfAllowTrustLineClawback"/>. It can only be made while the account
/// owns nothing in the ledger, trust lines, offers and tickets included, and never together with
/// <see cref="AccountSetAsfFlag.asfNoFreeze"/>. It cannot be undone. Without it the node answers <c>tecNO_PERMISSION</c>.
/// </remarks>
public sealed record Clawback : XahauTransaction
{
    /// <summary>Creates the transaction.</summary>
    public Clawback()
        : base(XahauTransactionType.Clawback)
    {
    }

    /// <summary>
    /// What to take back. <b>In place of the issuer stands the holder</b>: <c>XahauAmount.Issued("USD", holder, "5")</c>. If the
    /// holder has less, everything is taken.
    /// </summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>A defect.</summary>
    public string? Holder { get; init; }
}
