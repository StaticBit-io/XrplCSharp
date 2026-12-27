using Xahau.Models.Common;

namespace Xahau.Quotes;

/// <summary>An account whose XAH, owner count or number changes, with the values after the transaction.</summary>
/// <param name="Account">The address.</param>
/// <param name="IsNew">Whether the transaction makes the account.</param>
/// <param name="BalanceBefore">Its XAH before; zero for a new account.</param>
/// <param name="Balance">Its XAH after.</param>
/// <param name="OwnerCount">The number of objects that its reserve is for, after.</param>
/// <param name="Sequence">Its next <c>Sequence</c>, after.</param>
public sealed record XahauQuotedAccount(string Account, bool IsNew, XahauAmount BalanceBefore, XahauAmount Balance,
    uint OwnerCount, uint Sequence);
