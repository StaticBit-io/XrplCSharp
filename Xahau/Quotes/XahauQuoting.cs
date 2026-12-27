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
    /// <param name="cancellationToken">Gives up.</param>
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
    /// <param name="cancellationToken">Gives up.</param>
    public static Task<XahauPaymentQuote> QuoteAsync(this IXahauClient client, Payment payment,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default)
    {
        options?.CheckDepths();
        throw new NotImplementedException();
    }

    /// <summary>
    /// A plan for one ledger, each on the state after the one before. The list ends at the first quote without an
    /// <see cref="XahauQuote.After"/>. That every step succeeds here does not mean that the ledger takes all of them or
    /// none.
    /// </summary>
    /// <param name="client">The client.</param>
    /// <param name="transactions">The transactions, in the order in which the ledger is to take them.</param>
    /// <param name="options">The ledger and the limits; null for the defaults.</param>
    /// <param name="cancellationToken">Gives up.</param>
    public static Task<IReadOnlyList<XahauQuote>> QuoteAsync(this IXahauClient client, IReadOnlyList<XahauTransaction> transactions,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default)
    {
        options?.CheckDepths();
        throw new NotImplementedException();
    }
}
