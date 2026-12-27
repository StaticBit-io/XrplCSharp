using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;

namespace Xahau.Quotes;

/// <summary>
/// The state of accounts, lines and offers at one validated ledger. Immutable; quotes on it may run side by side.
/// </summary>
public sealed class XahauMarket
{
    internal XahauMarket(XahauMarketLedger ledger, XahauMarketRules rules, IEnumerable<XahauTransaction> applied)
    {
        Base = ledger;
        Rules = rules;
        Applied = applied.ToList().AsReadOnly();
    }

    /// <summary>Loads what the transactions can touch. They need neither Fee nor a number yet. Only offers and payments.</summary>
    /// <param name="client">The client.</param>
    /// <param name="transactions">The transactions that are going to be quoted.</param>
    /// <param name="options">The ledger and the limits; null for the defaults.</param>
    /// <param name="cancellationToken">Gives up.</param>
    public static Task<XahauMarket> LoadAsync(IXahauClient client, IReadOnlyList<XahauTransaction> transactions,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default)
    {
        options?.CheckDepths();
        throw new NotImplementedException();
    }

    /// <summary>The validated ledger that was loaded, also on a market that follows a quote.</summary>
    public XahauMarketLedger Base { get; }

    /// <summary>The ledger that quotes on this market are about: the one after <see cref="Base"/>.</summary>
    public uint ForLedger => Base.Index + 1;

    /// <summary>The amendments of <see cref="Base"/>, which decide about <see cref="ForLedger"/>.</summary>
    public XahauMarketRules Rules { get; }

    /// <summary>
    /// The transactions quoted since <see cref="Base"/>, in their order. Not empty: this state is in no ledger.
    /// </summary>
    public IReadOnlyList<XahauTransaction> Applied { get; }

    /// <summary>The next <c>Sequence</c> of a loaded account, counting <see cref="Applied"/>.</summary>
    /// <param name="account">The address.</param>
    /// <exception cref="ArgumentException">The account was not loaded.</exception>
    public uint NextSequence(string account) => throw new NotImplementedException();

    /// <summary>What the account holds, locked amounts included; zero without a line; null when it was not loaded.</summary>
    /// <param name="account">The address.</param>
    /// <param name="asset">XAH or a token.</param>
    public XahauAmount? BalanceOf(string account, XahauIssue asset) => throw new NotImplementedException();

    /// <summary>The price at which the ledger would order this offer, tick size included.</summary>
    /// <param name="offer">The offer.</param>
    /// <exception cref="InvalidOperationException">An issuer, and so its tick size, is not known.</exception>
    public XahauQuality QualityOf(OfferCreate offer) => throw new NotImplementedException();

    /// <summary>
    /// The largest <c>TakerGets</c> of an offer that takes no more than <paramref name="total"/> from its sender,
    /// transfer fees included, however often it is taken in part. At the transfer rate of <see cref="Base"/>: a later
    /// change of the rate is not covered. XAH as it is.
    /// </summary>
    /// <param name="total">The most that may leave the sender.</param>
    public XahauAmount LargestTakerGets(XahauAmount total) => throw new NotImplementedException();

    /// <summary>What an offer would do in <see cref="ForLedger"/>.</summary>
    /// <param name="offer">The transaction, with <c>Fee</c> and <c>Sequence</c> or <c>TicketSequence</c>.</param>
    public XahauOfferQuote Quote(OfferCreate offer) => throw new NotImplementedException();

    /// <summary>What a payment would do in <see cref="ForLedger"/>.</summary>
    /// <param name="payment">The transaction, with <c>Fee</c> and <c>Sequence</c> or <c>TicketSequence</c>.</param>
    public XahauPaymentQuote Quote(Payment payment) => throw new NotImplementedException();

    /// <summary>What an offer or a payment would do in <see cref="ForLedger"/>.</summary>
    /// <param name="transaction">An <see cref="OfferCreate"/> or a <see cref="Payment"/>.</param>
    public XahauQuote Quote(XahauTransaction transaction) => throw new NotImplementedException();
}
