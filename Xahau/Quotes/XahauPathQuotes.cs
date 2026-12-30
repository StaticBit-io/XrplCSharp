using System;
using System.Collections.Generic;
using System.Linq;

using Xahau.Engine;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Utils;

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
    internal XahauPathQuotes(
        Payment payment, XahauMarket market, IReadOnlyList<XahauPaymentQuote> quotes,
        IReadOnlyList<XahauUnquotedPath> unquoted)
    {
        Market = market;
        Quotes = quotes;
        Unquoted = unquoted;
        BestFullDelivery = Best(payment, quotes);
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
    /// reservation that deliver <c>Amount</c> whole, the first of equal ones; null when there is none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It is the best of those that are exact, not of all the ways.</b> One in <see cref="Unquoted"/>, or one whose
    /// quote has <see cref="XahauReservationKind.NotEnoughLoaded"/>, as past the greatest depth of a book or without
    /// requests left, can be better: look at both to know whether some were left out. Partial deliveries are never
    /// chosen: which of them is best is up to the caller. Every way has the reservations of a hook of the sender or the
    /// destination, so with such a hook this is null: see <see cref="XahauQuote.RequireSuccess"/>.
    /// </para>
    /// <para>
    /// <b>Also null when the full deliveries do not all pay with the token of one issuer.</b> With a <c>SendMax</c> in
    /// the sender's own name the sender pays with any of the tokens of the code that it holds, and
    /// <see cref="XahauQuote.Spent"/> adds them one for one, so that 9 of an issuer whose token is worth much to the
    /// sender would read as cheaper than 10 of one whose token is worth little. Whose tokens a way takes is read from
    /// <see cref="XahauQuote.Lines"/>, the sender's own issue counting as one of its own. It cannot be told, and this is
    /// null too, when a way takes an offer of the sender's own. Name the issuer in <c>SendMax</c> to have the ways
    /// ranked.
    /// </para>
    /// </remarks>
    public XahauPaymentQuote? BestFullDelivery { get; }

    private static XahauPaymentQuote? Best(Payment payment, IReadOnlyList<XahauPaymentQuote> quotes)
    {
        string sender = EngineOrders.Classic(payment.Account).Address;
        XahauAmount paid = payment.SendMax ?? payment.Amount;
        string? currency = paid.IsNative ? null : LedgerText.CurrencyBytes(paid.Currency);

        XahauPaymentQuote? best = null;
        string? issuer = null;
        foreach (XahauPaymentQuote quote in quotes)
        {
            // Delivered in full is known of a success alone.
            if (quote.IsDeliveredInFull != true || quote.Reservations.Count != 0)
                continue;

            // XAH is one asset; of a token the amounts of two ways compare only when both pay with the same one.
            if (currency is not null)
            {
                if (PayingIssuer(quote, sender, currency) is not { } with || (issuer is not null && with != issuer))
                    return null;
                issuer = with;
            }

            if (best is null || quote.Spent! < best.Spent!)
                best = quote;
        }
        return best;
    }

    // Whose tokens of the code leave the sender: the peer's where the sender holds less of them, its own where it owes
    // more. Null unless that is one issuer, and when an offer of the sender's own is taken: then Spent is what the
    // engine counted, and the lines show what came back to the sender too.
    private static string? PayingIssuer(XahauPaymentQuote quote, string sender, string currency)
    {
        // By what it gave and got, not by its change: one that is taken as far as the funds go is removed as unfunded.
        if (quote.Offers.Any(offer => offer.Owner == sender && (offer.Paid.Value != "0" || offer.Received.Value != "0")))
        {
            return null;
        }

        HashSet<string> issuers = new(StringComparer.Ordinal);
        foreach (XahauQuotedLine line in quote.Lines)
        {
            if ((line.Account != sender && line.Peer != sender) || LedgerText.CurrencyBytes(line.Currency) != currency)
                continue;

            XahauQuotedLine seen = line.SeenBy(sender);
            bool held = seen.BalanceBefore is { IsNegative: false, Value: not "0" };
            bool falls = seen.Balance is null ? held
                : seen.BalanceBefore is null ? seen.Balance.IsNegative
                : seen.Balance < seen.BalanceBefore;
            if (!falls)
                continue;
            if (held)
                issuers.Add(seen.Peer);
            if (seen.Balance is { IsNegative: true })
                issuers.Add(sender);
        }
        return issuers.Count == 1 ? issuers.First() : null;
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
