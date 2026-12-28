using System.Collections.Generic;

using Xahau.Models.Transactions;

using Xrpl.Client.Exceptions;

namespace Xahau.Quotes;

/// <summary>A payment quoted with each way that was found, all on one market.</summary>
/// <remarks>
/// <para>
/// The quotes are <b>alternatives</b>: each is the payment alone on the ledger of <see cref="Market"/>, and they share
/// its offers. They cannot be added up, and only one of the transactions can be sent: all have the same number.
/// </para>
/// <para>
/// <see cref="Quotes"/> is what the node found, not all that there is, and not all of it where
/// <see cref="Unquoted"/> is not empty.
/// </para>
/// </remarks>
public sealed class XahauPathQuotes
{
    internal XahauPathQuotes(XahauMarket market, IReadOnlyList<XahauPaymentQuote> quotes, IReadOnlyList<XahauUnquotedPath> unquoted)
    {
        Market = market;
        Quotes = quotes;
        Unquoted = unquoted;
        BestFullDelivery = Best(quotes);
    }

    /// <summary>The market that every quote of <see cref="Quotes"/> is of.</summary>
    public XahauMarket Market { get; }

    /// <summary>
    /// The default path first, then in the order of the node. Not ranked. Empty when there is no way to try: the payment
    /// forbids the default path and the node found no other, or none of the ways could be quoted.
    /// </summary>
    public IReadOnlyList<XahauPaymentQuote> Quotes { get; }

    /// <summary>
    /// The ways that have no quote, with the reason: the library cannot say what the network would do with them. A way
    /// among them can be better than every one in <see cref="Quotes"/>.
    /// </summary>
    public IReadOnlyList<XahauUnquotedPath> Unquoted { get; }

    /// <summary>
    /// The one of <see cref="Quotes"/> with the smallest <see cref="XahauQuote.Spent"/> among those without a
    /// reservation that deliver <c>Amount</c> whole, the first of equal ones; null when there is none. Partial deliveries
    /// are never chosen: which of them is best is up to the caller. Every way has the reservations of a hook of the
    /// sender or the destination, so with such a hook this is null: see <see cref="XahauQuote.RequireSuccess"/>.
    /// </summary>
    public XahauPaymentQuote? BestFullDelivery { get; }

    private static XahauPaymentQuote? Best(IReadOnlyList<XahauPaymentQuote> quotes)
    {
        XahauPaymentQuote? best = null;
        foreach (XahauPaymentQuote quote in quotes)
        {
            // Delivered in full is known of a success alone. All spend the asset that the payment pays with.
            if (quote.IsDeliveredInFull == true && quote.Reservations.Count == 0
                && (best is null || quote.Spent! < best.Spent!))
            {
                best = quote;
            }
        }
        return best;
    }
}

/// <summary>A way of a payment that has no quote.</summary>
public sealed class XahauUnquotedPath
{
    internal XahauUnquotedPath(Payment transaction, XrplException error)
    {
        Transaction = transaction;
        Error = error;
    }

    /// <summary>The payment with this way in <c>Paths</c>, or without <c>Paths</c> for the default path.</summary>
    public Payment Transaction { get; }

    /// <summary>
    /// <see cref="XahauQuoteUnsupportedException"/> when the library cannot say what the network would do;
    /// <see cref="Xahau.Wallet.XahauTransactionException"/> when the wallet would not sign what the node proposed.
    /// </summary>
    public XrplException Error { get; }
}
