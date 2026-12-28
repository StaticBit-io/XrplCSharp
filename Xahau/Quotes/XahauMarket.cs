using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Engine;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes.Loading;
using Xahau.Wallet;

namespace Xahau.Quotes;

/// <summary>
/// The state of accounts, lines and offers at one validated ledger. Immutable; quotes on it may run side by side.
/// </summary>
/// <remarks>It is the state of that ledger and does not follow the network: load again for each ledger.</remarks>
public sealed class XahauMarket
{
    private readonly XahauNetwork _network;

    internal XahauMarket(
        XahauMarketLedger ledger, XahauMarketRules rules, IEnumerable<XahauTransaction> applied, XahauNetwork network,
        MarketState state)
    {
        Base = ledger;
        Rules = rules;
        Applied = applied.ToList().AsReadOnly();
        _network = network;
        State = state;
    }

    /// <summary>What was loaded, or what a quote left of it.</summary>
    internal MarketState State { get; }

    /// <summary>The market that an applied transaction leaves.</summary>
    internal XahauMarket Follow(XahauTransaction transaction, MarketState after)
        => new(Base, Rules, Applied.Append(transaction), _network, after);

    /// <summary>Loads what the transactions can touch. They need neither Fee nor a number yet. Only offers and payments.</summary>
    /// <param name="client">The client.</param>
    /// <param name="transactions">The transactions that are going to be quoted.</param>
    /// <param name="options">The ledger and the limits; null for the defaults.</param>
    /// <param name="cancellationToken">Ends the call early.</param>
    /// <exception cref="ArgumentNullException">The client or the list is null.</exception>
    /// <exception cref="ArgumentException">
    /// The list is empty or has another type than an offer or a payment, or
    /// <see cref="XahauMarketOptions.MaxBookDepth"/> is below <see cref="XahauMarketOptions.BookDepth"/>.
    /// </exception>
    /// <exception cref="XahauTransactionException">The wallet would not sign one of the transactions.</exception>
    /// <exception cref="XahauQuoteUnsupportedException">
    /// The amendments of the ledger need behaviour that the library does not have.
    /// </exception>
    /// <exception cref="XahauMarketLoadException">
    /// An answer was about another ledger or object than asked, or about a ledger that is not validated, or
    /// <see cref="XahauMarketOptions.MaxRequests"/> does not reach to the amendments and fees of the ledger.
    /// </exception>
    /// <exception cref="XahauNodeException">The node refused a request, as for a ledger it does not have.</exception>
    /// <exception cref="Xrpl.Client.Exceptions.XrplException">There was no usable answer: no connection, or no time.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static Task<XahauMarket> LoadAsync(IXahauClient client, IReadOnlyList<XahauTransaction> transactions,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(transactions);
        options ??= new XahauMarketOptions();
        options.CheckDepths();

        // Looked at once: the list is the caller's and may change while the market loads.
        XahauTransaction[] given = transactions.ToArray();
        if (given.Length == 0 || given.Any(transaction => transaction is not (OfferCreate or Payment)))
            throw new ArgumentException("A market is loaded for offers and payments, one at least.", nameof(transactions));
        XahauNetwork network = client.Network;
        foreach (XahauTransaction transaction in given)
            XahauWallet.Check(transaction, network);

        return Load();

        async Task<XahauMarket> Load()
        {
            LedgerReader reader = await LedgerReader.OpenAsync(client, options, cancellationToken).ConfigureAwait(false);
            MarketState state = await MarketLoader.LoadAsync(reader, given, options, cancellationToken).ConfigureAwait(false);
            return new XahauMarket(reader.Ledger, state.Context.MarketRules, Array.Empty<XahauTransaction>(), network, state);
        }
    }

    /// <summary>The validated ledger that was loaded, also on a market that follows a quote.</summary>
    public XahauMarketLedger Base { get; }

    /// <summary>The ledger that quotes on this market are about: the one after <see cref="Base"/>.</summary>
    public uint ForLedger => Base.Index + 1;

    /// <summary>The amendments of <see cref="Base"/>, which decide about <see cref="ForLedger"/>.</summary>
    public XahauMarketRules Rules { get; }

    /// <summary>
    /// The transactions quoted since <see cref="Base"/>, in their order. When it is not empty, this state is in no ledger.
    /// </summary>
    public IReadOnlyList<XahauTransaction> Applied { get; }

    /// <summary>
    /// The next <c>Sequence</c> of a loaded account, counting <see cref="Applied"/>. It does not know of transactions
    /// that are on their way to the network.
    /// </summary>
    /// <param name="account">The address, classic or an X-address, whose tag is not looked at.</param>
    /// <exception cref="ArgumentNullException">The account is null.</exception>
    /// <exception cref="ArgumentException">The account was not loaded, or is not in the ledger.</exception>
    public uint NextSequence(string account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return State.Account(EngineOrders.Classic(account).Address)?.Sequence
            ?? throw new ArgumentException("This account was not loaded, or is not in the ledger.", nameof(account));
    }

    /// <summary>
    /// What the account holds, locked amounts included; zero without a line; null when it was not loaded. It is
    /// <b>not what can be spent</b>: reserve, locks and freezes are not taken off.
    /// </summary>
    /// <remarks>
    /// The amount of a token is the line between the account and the issuer of <paramref name="asset"/> as the account
    /// sees it: negative when the account is the side that owes, as the issuing side of a line is. Zero for the issuer
    /// asked about its own token, which it has no line for.
    /// </remarks>
    /// <param name="account">The address, classic or an X-address, whose tag is not looked at.</param>
    /// <param name="asset">XAH or a token.</param>
    /// <exception cref="ArgumentNullException">The account or the asset is null.</exception>
    /// <exception cref="ArgumentException">The account is no address.</exception>
    public XahauAmount? BalanceOf(string account, XahauIssue asset) => State.BalanceOf(account, asset);

    /// <summary>The price at which the ledger would order this offer, tick size included.</summary>
    /// <param name="offer">The offer; it needs neither <c>Fee</c> nor a number.</param>
    /// <exception cref="ArgumentNullException">The offer is null.</exception>
    /// <exception cref="Xahau.Wallet.XahauTransactionException">The wallet would not sign it.</exception>
    /// <exception cref="InvalidOperationException">
    /// An issuer, and so its tick size, is not known; or the offer has no price, as when the tick size rounds a side of
    /// it to nothing.
    /// </exception>
    public XahauQuality QualityOf(OfferCreate offer)
    {
        ArgumentNullException.ThrowIfNull(offer);
        XahauWallet.Check(offer, _network);
        return QuoteMapping.Quality(State, offer);
    }

    /// <summary>
    /// The largest <c>TakerGets</c> of an offer that takes no more than <paramref name="total"/> from its sender,
    /// transfer fees included, however often it is taken in part. At the transfer rate of <see cref="Base"/>: a later
    /// change of the rate is not covered. XAH as it is. <b>Changing <c>TakerGets</c> alone changes the price</b> unless
    /// <c>TakerPays</c> is changed in proportion; for a price limit use the smaller of this and your own
    /// <c>TakerGets</c>.
    /// </summary>
    /// <remarks>
    /// The margin is for the rounding of each debit, not of the balance. Where <c>fixUniversalNumber</c> is enabled the
    /// ledger rounds the balance to nearest at each debit, so an offer that is taken in many parts from a balance much
    /// larger than <paramref name="total"/> can cost a unit of the balance's sixteenth digit for each part on top.
    /// </remarks>
    /// <param name="total">The most that may leave the sender.</param>
    /// <exception cref="ArgumentNullException">The total is null.</exception>
    /// <exception cref="ArgumentException">The total is negative.</exception>
    /// <exception cref="InvalidOperationException">The issuer of the token, and so its transfer rate, was not loaded.</exception>
    public XahauAmount LargestTakerGets(XahauAmount total)
    {
        ArgumentNullException.ThrowIfNull(total);
        return QuoteMapping.LargestTakerGets(State, total);
    }

    /// <summary>What an offer would do in <see cref="ForLedger"/>.</summary>
    /// <param name="offer">The transaction, with <c>Fee</c> and <c>Sequence</c> or <c>TicketSequence</c>.</param>
    /// <exception cref="ArgumentNullException">The transaction is null.</exception>
    /// <exception cref="ArgumentException">
    /// It has no <c>Fee</c>, or neither <c>Sequence</c> nor <c>TicketSequence</c>.
    /// </exception>
    /// <exception cref="Xahau.Wallet.XahauTransactionException">The wallet would not sign it.</exception>
    /// <exception cref="XahauQuoteUnsupportedException">
    /// The library cannot say what it would do: it has an <c>AccountTxnID</c>, may be too large for a ledger, or is
    /// beyond the engine.
    /// </exception>
    public XahauOfferQuote Quote(OfferCreate offer)
    {
        Check(offer);
        return QuoteMapping.Offer(this, offer);
    }

    /// <summary>What a payment would do in <see cref="ForLedger"/>.</summary>
    /// <param name="payment">The transaction, with <c>Fee</c> and <c>Sequence</c> or <c>TicketSequence</c>.</param>
    /// <exception cref="ArgumentNullException">The transaction is null.</exception>
    /// <exception cref="ArgumentException">
    /// It has no <c>Fee</c>, or neither <c>Sequence</c> nor <c>TicketSequence</c>.
    /// </exception>
    /// <exception cref="Xahau.Wallet.XahauTransactionException">The wallet would not sign it.</exception>
    /// <exception cref="XahauQuoteUnsupportedException">
    /// The library cannot say what it would do: it has an <c>AccountTxnID</c>, may be too large for a ledger, or is
    /// beyond the engine.
    /// </exception>
    public XahauPaymentQuote Quote(Payment payment)
    {
        Check(payment);
        return QuoteMapping.Payment(this, payment);
    }

    /// <summary>What an offer or a payment would do in <see cref="ForLedger"/>.</summary>
    /// <param name="transaction">An <see cref="OfferCreate"/> or a <see cref="Payment"/>.</param>
    /// <exception cref="ArgumentNullException">The transaction is null.</exception>
    /// <exception cref="ArgumentException">
    /// It has no <c>Fee</c>, or neither <c>Sequence</c> nor <c>TicketSequence</c>, or it is no offer or payment.
    /// </exception>
    /// <exception cref="Xahau.Wallet.XahauTransactionException">The wallet would not sign it.</exception>
    /// <exception cref="XahauQuoteUnsupportedException">
    /// The library cannot say what it would do: it has an <c>AccountTxnID</c>, may be too large for a ledger, or is
    /// beyond the engine.
    /// </exception>
    public XahauQuote Quote(XahauTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction switch
        {
            OfferCreate offer => Quote(offer),
            Payment payment => Quote(payment),
            _ => throw new ArgumentException("Only offers and payments are quoted.", nameof(transaction)),
        };
    }

    // What a quote asks of a transaction before it looks at the ledger. A missing Fee and number come first: the rules
    // of the wallet fill them in with values that are no one's.
    private void Check(XahauTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (transaction.Fee is null)
            throw new ArgumentException("A quote needs the Fee: it lowers what can be spent.", nameof(transaction.Fee));
        if (transaction.Sequence is null && transaction.TicketSequence is null)
        {
            throw new ArgumentException(
                "A quote needs a Sequence or a TicketSequence: the number is in the id of an offer.",
                nameof(transaction.Sequence));
        }
        XahauWallet.Check(transaction, _network);
        // The ledger holds the hash of the transaction before, which a plan cannot know before it is signed.
        if (transaction.AccountTxnId is not null)
            throw new XahauQuoteUnsupportedException("A transaction with an AccountTxnID cannot be quoted.");
    }
}
