using System.Collections.Generic;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Sets, replaces or deletes the list of accounts that can sign together for the sender.</summary>
/// <remarks>
/// <b>You can lose the account.</b> The ledger does not check that anybody can sign for the accounts in the list. Send a
/// transaction that was signed by several of them before you disable the master key. The new list replaces the old one as a
/// whole. The node refuses to delete the last way to sign, with <c>tecNO_ALTERNATIVE_KEY</c>.
/// </remarks>
public sealed record SignerListSet : XahauTransaction
{
    /// <summary>Creates the transaction.</summary>
    public SignerListSet()
        : base(XahauTransactionType.SignerListSet)
    {
    }

    /// <summary>
    /// The weight that the signatures have to reach together, at most that of all signers. 0 deletes the list; then there are no
    /// <see cref="SignerEntries"/>.
    /// </summary>
    public required uint SignerQuorum { get; init; }

    /// <summary>
    /// The signers, from 1 to 32, each with an <see cref="SignerEntry.Account"/> and a <see cref="SignerEntry.SignerWeight"/> above
    /// 0. The accounts need not exist in the ledger. The sender cannot be one of them.
    /// </summary>
    [WrappedList("SignerEntry")]
    public IReadOnlyList<SignerEntry>? SignerEntries { get; init; }
}
