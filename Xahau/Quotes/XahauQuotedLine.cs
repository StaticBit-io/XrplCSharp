using Xahau.Models.Common;

namespace Xahau.Quotes;

/// <summary>A trust line that changes, is made or is deleted, seen from the low account of the ledger object.</summary>
/// <param name="Account">The low account of the line, from whose side the balances are.</param>
/// <param name="Peer">The other account.</param>
/// <param name="Currency">The currency code.</param>
/// <param name="BalanceBefore">The balance before; null when the line is new.</param>
/// <param name="Balance">The balance after; null when the line is deleted.</param>
public sealed record XahauQuotedLine(string Account, string Peer, string Currency, XahauAmount? BalanceBefore, XahauAmount? Balance);
