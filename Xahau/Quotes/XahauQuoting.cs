using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Transactions;
using Xahau.Quotes.Loading;

namespace Xahau.Quotes;

/// <summary>Quotes in one call: loading and quoting together.</summary>
/// <remarks>
/// <para>
/// A quote that lacks something (<see cref="XahauReservationKind.NotEnoughLoaded"/>) is not given at once. What it
/// lacks is loaded at the same ledger, a book to twice the depth up to <see cref="XahauMarketOptions.MaxBookDepth"/>,
/// and the plan is quoted again from its first transaction. That ends when nothing is lacking, when what is lacking is
/// past that depth or cannot be had, or when <see cref="XahauMarketOptions.MaxRequests"/> are used up; the quote then
/// says that not enough was loaded.
/// </para>
/// <para>
/// <b>A transaction that may be too large for a ledger</b> (more than 5,200 objects or 918,744 bytes of metadata, by an
/// upper bound) has no quote: <see cref="XahauQuoteUnsupportedException"/>. It can come only once enough was read to
/// see it, and then there is no quote of the plan at all, of the steps before it neither. A plan reads for all its steps,
/// so one that refuses on what was loaded, as an offer that finds no reserve for its rest among very many offers, can do
/// so in a plan and not alone.
/// </para>
/// </remarks>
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
    /// An answer was about another ledger or object than asked, or about a ledger that is not validated, or
    /// <see cref="XahauMarketOptions.MaxRequests"/> does not reach to the amendments and fees of the ledger.
    /// </exception>
    /// <exception cref="XahauNodeException">The node refused a request, as for a ledger it does not have.</exception>
    /// <exception cref="Xrpl.Client.Exceptions.XrplException">There was no usable answer: no connection, or no time.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static Task<XahauOfferQuote> QuoteAsync(this IXahauClient client, OfferCreate offer,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(offer);
        return Only<XahauOfferQuote>(client.QuoteAsync(new XahauTransaction[] { offer }, options, cancellationToken));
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
    /// An answer was about another ledger or object than asked, or about a ledger that is not validated, or
    /// <see cref="XahauMarketOptions.MaxRequests"/> does not reach to the amendments and fees of the ledger.
    /// </exception>
    /// <exception cref="XahauNodeException">The node refused a request, as for a ledger it does not have.</exception>
    /// <exception cref="Xrpl.Client.Exceptions.XrplException">There was no usable answer: no connection, or no time.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static Task<XahauPaymentQuote> QuoteAsync(this IXahauClient client, Payment payment,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(payment);
        return Only<XahauPaymentQuote>(client.QuoteAsync(new XahauTransaction[] { payment }, options, cancellationToken));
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
    /// An answer was about another ledger or object than asked, or about a ledger that is not validated, or
    /// <see cref="XahauMarketOptions.MaxRequests"/> does not reach to the amendments and fees of the ledger.
    /// </exception>
    /// <exception cref="XahauNodeException">The node refused a request, as for a ledger it does not have.</exception>
    /// <exception cref="Xrpl.Client.Exceptions.XrplException">There was no usable answer: no connection, or no time.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static Task<IReadOnlyList<XahauQuote>> QuoteAsync(this IXahauClient client, IReadOnlyList<XahauTransaction> transactions,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(transactions);
        options ??= new XahauMarketOptions();
        options.CheckDepths();

        // Looked at once: the list is the caller's and may change while the market loads.
        XahauTransaction[] given = transactions.ToArray();
        foreach (XahauTransaction transaction in given)
            ArgumentNullException.ThrowIfNull(transaction, nameof(transactions));
        if (given.Length == 0 || given.Any(transaction => transaction is not (OfferCreate or Payment)))
            throw new ArgumentException("A quote is made for offers and payments, one at least.", nameof(transactions));
        XahauNetwork network = client.Network;
        // Before the first request: what cannot be quoted is not worth loading for.
        foreach (XahauTransaction transaction in given)
            XahauMarket.CheckToQuote(transaction, network);

        return PlanAsync(client, given, network, options, cancellationToken);
    }

    private static async Task<T> Only<T>(Task<IReadOnlyList<XahauQuote>> plan)
        where T : XahauQuote
        => (T)(await plan.ConfigureAwait(false))[0];

    // Loads, quotes one after the other, and while a quote lacks something loads it, at the same ledger, and begins
    // again with the first: what was read further can change what the earlier ones leave.
    private static async Task<IReadOnlyList<XahauQuote>> PlanAsync(
        IXahauClient client, XahauTransaction[] transactions, XahauNetwork network, XahauMarketOptions options,
        CancellationToken cancellationToken)
    {
        (ILedgerReader reader, XahauMarket market) = await XahauMarket
            .OpenAsync(client, transactions, network, options, cancellationToken)
            .ConfigureAwait(false);
        int depth = options.BookDepth;
        while (true)
        {
            List<XahauQuote> quotes = [];
            XahauMarket at = market;
            foreach (XahauTransaction transaction in transactions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                XahauQuote quote = at.Quote(transaction);
                quotes.Add(quote);
                if (quote.EngineResult is null)
                    break;
                at = quote.After;
            }

            XahauQuote last = quotes[^1];
            if (last.EngineResult is not null)
                return quotes.AsReadOnly();

            MarketState state = market.State;
            if (await DeeperAsync(reader, state, Wanted(state, last.Missing), depth, options.MaxBookDepth, cancellationToken)
                    .ConfigureAwait(false) is not { } deeper)
            {
                return quotes.AsReadOnly();
            }
            (MarketState further, depth) = deeper;
            market = XahauMarket.Loaded(further, network);
        }
    }

    // The next load for what quotes lack, a book at twice the depth; null when it would bring nothing: what is lacking
    // is past the greatest depth or cannot be had, or the requests are used up.
    private static async Task<(MarketState State, int Depth)?> DeeperAsync(
        ILedgerReader reader, MarketState state, IReadOnlyList<MarketNeed> needs, int depth, int maxDepth,
        CancellationToken cancellationToken)
    {
        bool readsFurther = needs.Any(need => BookOf(state, need) is not null);
        int next = readsFurther ? Math.Min(depth * 2, maxDepth) : depth;
        if (!needs.Any(need => CanBeHad(state, need, next)))
            return null;

        MarketState deeper = await MarketLoader.DeepenAsync(reader, state, needs, next, cancellationToken)
            .ConfigureAwait(false);
        // Nothing more was had: the same quotes would come again.
        return HasMore(deeper, state) ? (deeper, next) : null;
    }

    /// <summary>
    /// What a deeper load is asked for: what the quote lacks, and where the engine says that a book has to be read
    /// further without naming it, the end of every book read in part.
    /// </summary>
    internal static IReadOnlyList<MarketNeed> Wanted(MarketState state, IReadOnlyList<MarketNeed> missing)
        => missing.Count > 0
            ? missing
            : state.Books.Where(pair => !pair.Value.Part.IsWhole)
                .Select(pair => pair.Key with { Kind = MarketNeedKind.EndOfBook })
                .ToList();

    // What was read of the book that a need is about; null for another need, and for a book of which nothing was read.
    private static LoadedBook? BookOf(MarketState state, MarketNeed need)
        => need.Kind is MarketNeedKind.Book or MarketNeedKind.EndOfBook
            ? state.Books.GetValueOrDefault(need with { Kind = MarketNeedKind.Book })
            : null;

    /// <summary>
    /// Whether a load at this depth can bring what a need names: an object that is not there yet, or a book that was
    /// not read, or was read in part and less far.
    /// </summary>
    internal static bool CanBeHad(MarketState state, MarketNeed need, int depth)
    {
        if (need.Kind is not (MarketNeedKind.Book or MarketNeedKind.EndOfBook))
            return !state.Entries.ContainsKey(need);
        return BookOf(state, need) is not { } book || (!book.Part.IsWhole && book.Depth < depth);
    }

    private static bool HasMore(MarketState deeper, MarketState state)
        => deeper.Entries.Count > state.Entries.Count || deeper.Books.Any(pair =>
            !state.Books.TryGetValue(pair.Key, out LoadedBook? before)
            || pair.Value.Part.Offers.Count > before.Part.Offers.Count
            || (pair.Value.Part.IsWhole && !before.Part.IsWhole));
}
