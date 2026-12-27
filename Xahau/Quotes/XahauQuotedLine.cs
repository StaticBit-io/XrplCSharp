using System;

using Xahau.Models.Common;

namespace Xahau.Quotes;

/// <summary>A trust line that changes, is made or is deleted.</summary>
/// <remarks>
/// The balances are as <see cref="Account"/> sees its own: amounts of the token with <see cref="Peer"/> as issuer,
/// positive when <see cref="Account"/> holds it and negative when it owes it. So they compare with any amount of that
/// token. In a quote <see cref="Account"/> is the low account of the ledger object; <see cref="SeenBy"/> gives the view
/// of the other one.
/// </remarks>
public sealed record XahauQuotedLine
{
    internal XahauQuotedLine(string account, string peer, string currency, XahauAmount? balanceBefore, XahauAmount? balance)
    {
        Account = account;
        Peer = peer;
        Currency = currency;
        BalanceBefore = balanceBefore;
        Balance = balance;
        CheckToken(balanceBefore);
        CheckToken(balance);
    }

    /// <summary>The account from whose side the balances are.</summary>
    public string Account { get; }

    /// <summary>The other account.</summary>
    public string Peer { get; }

    /// <summary>The currency code.</summary>
    public string Currency { get; }

    /// <summary>The balance before; null when the line is new.</summary>
    public XahauAmount? BalanceBefore { get; }

    /// <summary>The balance after; null when the line is deleted.</summary>
    public XahauAmount? Balance { get; }

    /// <summary>This line from the side of one of its two accounts.</summary>
    /// <param name="account"><see cref="Account"/> or <see cref="Peer"/>, as a classic address.</param>
    /// <exception cref="ArgumentNullException">The account is null.</exception>
    /// <exception cref="ArgumentException">It is neither of the two.</exception>
    public XahauQuotedLine SeenBy(string account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account == Account)
            return this;
        if (account != Peer)
            throw new ArgumentException("The account is neither of the two of this line.", nameof(account));
        return new XahauQuotedLine(
            Peer, Account, Currency, BalanceBefore?.Negated(Account), Balance?.Negated(Account));
    }

    private void CheckToken(XahauAmount? balance)
    {
        if (balance is not null
            && (balance.Issuer != Peer
                || LedgerText.CurrencyBytes(balance.Currency) != LedgerText.CurrencyBytes(Currency)))
        {
            throw new InvalidOperationException(
                "A balance of a line is an amount of its currency with the other account as issuer.");
        }
    }
}
