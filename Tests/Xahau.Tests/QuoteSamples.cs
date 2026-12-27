// The programs that the API of Xahau.Quotes is checked against, so that CI compiles them. The guide shows the same texts.
using System.Collections.Generic;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Wallet;

namespace Xahau.Tests
{
    /// <summary>Not run here: they need a node with a market.</summary>
    internal static class QuoteSamples
    {
        /// <summary>Buy with a limit for everything that it can cost. The limit is in the transaction, not in the quote.</summary>
        internal static async Task BuyWithALimitAsync(
            XahauClient client, XahauWallet wallet, OfferCreate draft, XahauAmount limit, AutofillOptions options,
            XahauSubmitOptions submitOptions)
        {
            XahauMarket market = await XahauMarket.LoadAsync(client, [draft]);
            OfferCreate offer = await client.Autofill(draft with { TakerGets = market.LargestTakerGets(limit) }, options);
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
    }
}
