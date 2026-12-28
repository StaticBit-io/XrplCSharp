// The programs that the API of Xahau.Quotes is checked against, so that CI compiles them. The guide shows the same texts.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Wallet;

namespace Xahau.Tests
{
    /// <summary>They need a node with a market: <c>TestIQuoteSamples</c> runs the first two on the stand.</summary>
    internal static class QuoteSamples
    {
        /// <summary>
        /// Buy at one's own price with a limit for everything that it can cost. The limit is in the transaction, not in
        /// the quote. <paramref name="atMyPrice"/> gives the offer at the price of <paramref name="draft"/> that gives
        /// this much: its <c>TakerPays</c> goes down in proportion.
        /// </summary>
        internal static async Task BuyWithALimitAsync(
            XahauClient client, XahauWallet wallet, OfferCreate draft, Func<XahauAmount, OfferCreate> atMyPrice,
            XahauAmount limit, AutofillOptions options, XahauSubmitOptions submitOptions)
        {
            XahauMarket market = await XahauMarket.LoadAsync(client, [draft]);
            XahauAmount largest = market.LargestTakerGets(limit);
            if (largest < draft.TakerGets)
                draft = atMyPrice(largest);
            OfferCreate offer = await client.Autofill(draft, options);
            XahauOfferQuote quote = market.Quote(offer).RequireSuccess();
            await client.SubmitAndWait(quote.Transaction, wallet, submitOptions);
        }

        /// <summary>Replace two offers of one's own in one ledger. Each can land without the other.</summary>
        internal static async Task ReplaceTwoOffersAsync(
            XahauClient client, XahauWallet wallet, OfferCreate newBid, OfferCreate newAsk, uint oldBid, uint oldAsk,
            AutofillOptions options, XahauSubmitOptions submitOptions)
        {
            OfferCreate bid = await client.Autofill(newBid with { OfferSequence = oldBid }, options);
            OfferCreate ask = await client.Autofill(newAsk with { OfferSequence = oldAsk, Sequence = bid.Sequence + 1 }, options);
            IReadOnlyList<XahauQuote> plan = await client.QuoteAsync([bid, ask]);
            foreach (XahauQuote step in plan)
                step.RequireSuccess();
            List<XahauSubmitResult> sent = [];
            foreach (XahauQuote step in plan)
                sent.Add(await client.Submit(step.Transaction, wallet, submitOptions));
            foreach (XahauSubmitResult one in sent)
                await client.WaitForOutcome(one.Pending);
        }

        /// <summary>
        /// Deliver an exact amount for the least, whatever the path. <paramref name="order"/> has no <c>Paths</c>, and
        /// <paramref name="limit"/> is the most that may be paid.
        /// </summary>
        internal static async Task<XahauPathQuotes> DeliverForTheLeastAsync(
            XahauClient client, XahauWallet wallet, Payment order, XahauAmount limit, AutofillOptions options,
            XahauSubmitOptions submitOptions)
        {
            Payment payment = await client.Autofill(order with { SendMax = limit }, options);
            XahauPathQuotes paths = await client.QuotePathsAsync(payment);
            if (paths.BestFullDelivery is { } best)
                await client.SubmitAndWait(best.Transaction, wallet, submitOptions);
            return paths;
        }
    }
}
