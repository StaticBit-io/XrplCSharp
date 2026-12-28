using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Engine;
using Xahau.Models.Common;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Quotes.Loading;
using Xahau.Utils;
using Xahau.Wallet;

namespace Xahau.Quotes;

public static partial class XahauQuoting
{
    /// <summary>
    /// Asks the node for the paths of a payment and quotes the payment with each of them, and with the default path, on
    /// one market.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The ledger is resolved first; <c>ripple_path_find</c> and the market are both of it. The node is asked for
    /// <c>Amount</c>, paid with the asset of <c>SendMax</c>. It is not told the limit, so a way that it lists can cost
    /// more than <c>SendMax</c>, which its quote shows. It is not asked for XAH sent as XAH, which takes no paths. Of its
    /// answer only the paths are used: its amounts are computed otherwise than a transaction computes them, so what a way
    /// costs is in its quote. A search that the node refuses, as one that is too busy, ends the call.
    /// </para>
    /// <para>
    /// <b>A token has to be paid with a <c>SendMax</c></b>, unless the sender is the issuer of <c>Amount</c>: without one
    /// the sender pays with any of its tokens of the code, of whatever issuer, one for one. A <c>SendMax</c> in the
    /// sender's own name says the same on purpose; ways that pay with different issuers are then not ranked, see
    /// <see cref="XahauPathQuotes.BestFullDelivery"/>. <see cref="XahauMarket.Quote(Payment)"/> and <c>QuoteAsync</c>
    /// quote a payment without <c>SendMax</c> as it is.
    /// </para>
    /// <para>
    /// The node lists a set of paths only when the sender's funds deliver the whole <c>Amount</c> over it <b>together
    /// with the default path</b>, and searches less when it is loaded. So a partial payment can be left with the default
    /// path alone, and no list is complete. With <c>tfNoRippleDirect</c> a proposal can rely on the default path, which
    /// the payment forbids: its quote then does not deliver in full.
    /// </para>
    /// <para>
    /// The default path is not tried with <c>tfNoRippleDirect</c>, nor for a payment to oneself in one currency, which
    /// needs paths. Each way is the payment with these <c>Paths</c> and everything else as given, its <c>Fee</c>
    /// included: the fee of a payment does not depend on its paths.
    /// </para>
    /// <para>
    /// A way that cannot be quoted is in <see cref="XahauPathQuotes.Unquoted"/> and takes nothing from the others. What
    /// stands in the way of all of them, as an amendment, is thrown.
    /// </para>
    /// </remarks>
    /// <param name="client">The client.</param>
    /// <param name="payment">
    /// The payment without <c>Paths</c>, with <c>Fee</c> and <c>Sequence</c> or <c>TicketSequence</c>.
    /// </param>
    /// <param name="options">The ledger and the limits; null for the defaults.</param>
    /// <param name="cancellationToken">Ends the call early.</param>
    /// <exception cref="ArgumentNullException">The client or the payment is null.</exception>
    /// <exception cref="ArgumentException">
    /// <c>Paths</c> is set, since it would be thrown away; <c>Amount</c> is a token, <c>SendMax</c> is missing and the
    /// sender is not the issuer; a <c>Fee</c> is missing, or both <c>Sequence</c> and
    /// <c>TicketSequence</c>; or <see cref="XahauMarketOptions.MaxBookDepth"/> is below
    /// <see cref="XahauMarketOptions.BookDepth"/>.
    /// </exception>
    /// <exception cref="XahauTransactionException">The wallet would not sign the payment.</exception>
    /// <exception cref="XahauQuoteUnsupportedException">
    /// The library cannot say what the network would do: by the amendments of the ledger, or by an <c>AccountTxnID</c>.
    /// </exception>
    /// <exception cref="XahauMarketLoadException">
    /// An answer was about another ledger, account or object than asked, or about a ledger that is not validated, or had a
    /// way that cannot be read; or <see cref="XahauMarketOptions.MaxRequests"/> does not reach to the search and to the
    /// amendments and fees of the ledger.
    /// </exception>
    /// <exception cref="XahauNodeException">
    /// The node refused a request: it has no such ledger, does not search paths, or finds the payment one that no path
    /// can make, as a token to an account that is not there.
    /// </exception>
    /// <exception cref="Xrpl.Client.Exceptions.XrplException">There was no usable answer: no connection, or no time.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static Task<XahauPathQuotes> QuotePathsAsync(this IXahauClient client, Payment payment,
        XahauMarketOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(payment);
        options ??= new XahauMarketOptions();
        options.CheckDepths();
        if (payment.Paths is not null)
            throw new ArgumentException("The paths are what is asked for: leave Paths null.", nameof(payment));

        XahauNetwork network = client.Network;
        bool needsPaths = PaysItselfInOneCurrency(payment);
        // The wallet refuses such a payment without paths, which it has not yet.
        XahauMarket.CheckToQuote(
            needsPaths ? payment with { Paths = [[XahauPathStep.Create(null, "XAH", null)]] } : payment, network);
        // Without a SendMax the most that leaves the sender is the value of Amount in any of its tokens of the code, one
        // for one (Payment.cpp:49-64): a limit of the number and not of the price.
        if (payment.SendMax is null && !payment.Amount.IsNative
            && payment.Amount.Issuer != EngineOrders.Classic(payment.Account).Address)
        {
            throw new ArgumentException(
                "Set SendMax in the token and issuer to pay with: without it any issuer's token of the code pays, one for one.",
                nameof(payment));
        }

        return PathsAsync(client, payment, needsPaths, network, options, cancellationToken);
    }

    // Payment.cpp:159-165: the currencies alone are compared, not the issuers.
    private static bool PaysItselfInOneCurrency(Payment payment)
    {
        if (payment.Account is null || payment.Destination is null || payment.Amount is null)
            return false;
        XahauAmount paid = payment.SendMax ?? payment.Amount;
        return !paid.IsNative && !payment.Amount.IsNative
            && EngineOrders.Classic(payment.Account).Address == EngineOrders.Classic(payment.Destination).Address
            && LedgerText.CurrencyBytes(paid.Currency) == LedgerText.CurrencyBytes(payment.Amount.Currency);
    }

    private static async Task<XahauPathQuotes> PathsAsync(
        IXahauClient client, Payment payment, bool needsPaths, XahauNetwork network, XahauMarketOptions options,
        CancellationToken cancellationToken)
    {
        LedgerReader reader = await LedgerReader.OpenAsync(client, options, cancellationToken).ConfigureAwait(false);
        bool noDefault = needsPaths || payment.TypeFlags?.HasFlag(PaymentFlags.tfNoRippleDirect) == true;

        // Every way in the order of the quotes, and why the wallet would not sign it.
        List<(Payment Payment, XahauTransactionException? Refusal)> ways = [];
        if (!noDefault)
            ways.Add((payment, null));

        // Payment.cpp:177-184: XAH sent as XAH takes no paths.
        if (!payment.Amount.IsNative || payment.SendMax is { IsNative: false })
        {
            foreach (IReadOnlyList<IReadOnlyList<XahauPathStep>> paths in
                await AskAsync(reader, payment, cancellationToken).ConfigureAwait(false))
            {
                // An empty set says that the default path does it, which is among the ways or is not allowed.
                if (paths.Count == 0 || ways.Any(way => way.Payment.Paths is { } tried && AreSame(tried, paths)))
                    continue;

                Payment proposed = payment with { Paths = paths };
                try
                {
                    XahauMarket.CheckToQuote(proposed, network);
                    ways.Add((proposed, null));
                }
                catch (XahauTransactionException refusal)
                {
                    ways.Add((proposed, refusal));
                }
            }
        }

        // With no way to try the market is that of the payment as given.
        XahauTransaction[] loaded = ways.Where(way => way.Refusal is null).Select(way => (XahauTransaction)way.Payment).ToArray();
        MarketState state = await MarketLoader
            .LoadAsync(reader, loaded.Length > 0 ? loaded : [payment], options, cancellationToken, areAlternatives: true)
            .ConfigureAwait(false);
        XahauMarket market = XahauMarket.Loaded(state, network);
        int depth = options.BookDepth;
        while (true)
        {
            List<XahauPaymentQuote> quotes = [];
            List<XahauUnquotedPath> unquoted = [];
            foreach ((Payment way, XahauTransactionException? refusal) in ways)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (refusal is not null)
                {
                    unquoted.Add(new XahauUnquotedPath(way, refusal));
                    continue;
                }

                try
                {
                    quotes.Add(market.Quote(way));
                }
                catch (XahauQuoteUnsupportedException error)
                {
                    unquoted.Add(new XahauUnquotedPath(way, error));
                }
            }

            List<MarketNeed> needs = quotes
                .Where(quote => quote.EngineResult is null)
                .SelectMany(quote => Wanted(market.State, quote.Missing))
                .Distinct()
                .ToList();
            if (await DeeperAsync(reader, market.State, needs, depth, options.MaxBookDepth, cancellationToken)
                    .ConfigureAwait(false) is not { } deeper)
            {
                return new XahauPathQuotes(payment, market, quotes.AsReadOnly(), unquoted.AsReadOnly());
            }
            (MarketState further, depth) = deeper;
            market = XahauMarket.Loaded(further, network);
        }
    }

    // The node takes send_max only where the destination amount is -1 (PathRequest.cpp:328-335), so what pays is named by
    // source_currencies, where no issuer stands for the sender and so for every issuer (PathRequest.cpp:380-395, 565-569).
    private static async Task<IReadOnlyList<IReadOnlyList<IReadOnlyList<XahauPathStep>>>> AskAsync(
        LedgerReader reader, Payment payment, CancellationToken cancellationToken)
    {
        string sender = EngineOrders.Classic(payment.Account).Address;
        XahauAmount paid = payment.SendMax ?? payment.Amount;
        string? issuer = paid.IsNative || paid.Issuer == sender ? null : paid.Issuer;
        RipplePathFindRequest request = new()
        {
            SourceAccount = sender,
            DestinationAccount = EngineOrders.Classic(payment.Destination).Address,
            DestinationAmount = payment.Amount,
            SourceCurrencies = [new XahauSourceCurrency(paid.IsNative ? "XAH" : paid.Currency, issuer)],
        };

        try
        {
            return await reader.PathsAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (RequestLimitException)
        {
            throw new XahauMarketLoadException(
                $"{nameof(XahauMarketOptions.MaxRequests)} does not reach to the search for paths.");
        }
    }

    private static bool AreSame(
        IReadOnlyList<IReadOnlyList<XahauPathStep>> one, IReadOnlyList<IReadOnlyList<XahauPathStep>> other)
        => one.Count == other.Count && one.Zip(other).All(pair => pair.First.SequenceEqual(pair.Second));
}
