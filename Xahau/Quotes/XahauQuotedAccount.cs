using Xahau.Models.Common;

namespace Xahau.Quotes;

/// <summary>An account whose XAH, owner count or number changes, with the values after the transaction.</summary>
public sealed record XahauQuotedAccount
{
    internal XahauQuotedAccount(string account, bool isNew, XahauAmount balanceBefore, XahauAmount balance,
        uint ownerCount, uint sequence)
    {
        Account = account;
        IsNew = isNew;
        BalanceBefore = balanceBefore;
        Balance = balance;
        OwnerCount = ownerCount;
        Sequence = sequence;
    }

    /// <summary>The address.</summary>
    public string Account { get; }

    /// <summary>Whether the transaction makes the account.</summary>
    public bool IsNew { get; }

    /// <summary>Its XAH before; zero for a new account.</summary>
    public XahauAmount BalanceBefore { get; }

    /// <summary>Its XAH after.</summary>
    public XahauAmount Balance { get; }

    /// <summary>The number of objects that its reserve is for, after.</summary>
    public uint OwnerCount { get; }

    /// <summary>Its next <c>Sequence</c>, after.</summary>
    public uint Sequence { get; }
}
