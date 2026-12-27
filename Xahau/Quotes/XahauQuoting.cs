using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Transactions;

namespace Xahau.Quotes;

/// <summary>Quotes in one call: loading and quoting together.</summary>
public static partial class XahauQuoting
{
    /// <summary>Loads and quotes, and loads deeper at the same ledger while that helps and the limits allow it.</summary>
    /// <param name="client">The client.</param>
    /// <param name="offer">The transaction, with <c>Fee</c> and <c>Sequence</c> or <c>TicketSequence</c>.</param>
    /// <param name="options">The ledger and the limits; null for the defaults.</param>
    /// <param name="cancellationToken">Ends the call early.</param>
    /// <exception cref="ArgumentNullException">The client or a transaction is null.</exception>
    /// <exception cref="ArgumentException">
    /// A <c>Fee</c> is missing, or both <c>Sequence</c> and <c>TicketSequence</c>, or
    /// <see cref="XahauMarketOptions.MaxBookDepth"/> is below <see cref="XahauMarketOptions.BookDepth"/>.
    /// </exception>
    /// <exception cref="Xahau.Wallet.XahauTransactionException">The wallet would not sign a transaction.</exception>
    /// <exception cref="XahauQuoteUnsupportedException">
    /// The library cannot say what the network would do: by the amendments of the ledger, or by the transaction.
    /// </exception>
    /// <exception cref="XahauMarketLoadException">
    /// An answer was about another ledger or object than asked, or about a ledger that is not validated.
    /// </exception>
    /// <exception cref="XahauNodeException">The node refused a request, as for a ledger it does not have.</exception>
    /// <exception cref="Xrpl.Client.Exceptions.XrplException">There was no usable answer: no connection, or no time.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static Task<XahauOfferQuote> QuoteAsync(this IXahauClient client, OfferCreate offer,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default)
    {
        options?.CheckDepths();
        throw new NotImplementedException();
    }

    /// <summary>Loads and quotes, and loads deeper at the same ledger while that helps and the limits allow it.</summary>
    /// <param name="client">The client.</param>
    /// <param name="payment">The transaction, with <c>Fee</c> and <c>Sequence</c> or <c>TicketSequence</c>.</param>
    /// <param name="options">The ledger and the limits; null for the defaults.</param>
    /// <param name="cancellationToken">Ends the call early.</param>
    /// <exception cref="ArgumentNullException">The client or a transaction is null.</exception>
    /// <exception cref="ArgumentException">
    /// A <c>Fee</c> is missing, or both <c>Sequence</c> and <c>TicketSequence</c>, or
    /// <see cref="XahauMarketOptions.MaxBookDepth"/> is below <see cref="XahauMarketOptions.BookDepth"/>.
    /// </exception>
    /// <exception cref="Xahau.Wallet.XahauTransactionException">The wallet would not sign a transaction.</exception>
    /// <exception cref="XahauQuoteUnsupportedException">
    /// The library cannot say what the network would do: by the amendments of the ledger, or by the transaction.
    /// </exception>
    /// <exception cref="XahauMarketLoadException">
    /// An answer was about another ledger or object than asked, or about a ledger that is not validated.
    /// </exception>
    /// <exception cref="XahauNodeException">The node refused a request, as for a ledger it does not have.</exception>
    /// <exception cref="Xrpl.Client.Exceptions.XrplException">There was no usable answer: no connection, or no time.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static Task<XahauPaymentQuote> QuoteAsync(this IXahauClient client, Payment payment,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default)
    {
        options?.CheckDepths();
        throw new NotImplementedException();
    }

    /// <summary>
    /// A plan for one ledger, each on the state after the one before. The list ends at the first quote without an
    /// <see cref="XahauQuote.After"/>, which is one whose result is not known. It goes on also after a failure: call
    /// <see cref="XahauQuote.RequireSuccess"/> on each step. That every step succeeds here does not mean that the ledger
    /// takes all of them or none.
    /// </summary>
    /// <param name="client">The client.</param>
    /// <param name="transactions">The transactions, in the order in which the ledger is to take them.</param>
    /// <param name="options">The ledger and the limits; null for the defaults.</param>
    /// <param name="cancellationToken">Ends the call early.</param>
    /// <exception cref="ArgumentNullException">The client or a transaction is null.</exception>
    /// <exception cref="ArgumentException">
    /// A <c>Fee</c> is missing, or both <c>Sequence</c> and <c>TicketSequence</c>, or
    /// <see cref="XahauMarketOptions.MaxBookDepth"/> is below <see cref="XahauMarketOptions.BookDepth"/>, or the list is empty or has another type than an offer or a payment.
    /// </exception>
    /// <exception cref="Xahau.Wallet.XahauTransactionException">The wallet would not sign a transaction.</exception>
    /// <exception cref="XahauQuoteUnsupportedException">
    /// The library cannot say what the network would do: by the amendments of the ledger, or by the transaction.
    /// </exception>
    /// <exception cref="XahauMarketLoadException">
    /// An answer was about another ledger or object than asked, or about a ledger that is not validated.
    /// </exception>
    /// <exception cref="XahauNodeException">The node refused a request, as for a ledger it does not have.</exception>
    /// <exception cref="Xrpl.Client.Exceptions.XrplException">There was no usable answer: no connection, or no time.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static Task<IReadOnlyList<XahauQuote>> QuoteAsync(this IXahauClient client, IReadOnlyList<XahauTransaction> transactions,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default)
    {
        options?.CheckDepths();
        throw new NotImplementedException();
    }
}
