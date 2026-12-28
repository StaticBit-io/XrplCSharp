using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;

using static Xahau.Tests.Integration.QuoteWorld;

namespace Xahau.Tests.Integration
{
    /// <summary>What the cases over large books share: the makers, their offers and the numbers of a ladder.</summary>
    internal static class LargeBooks
    {
        /// <summary>What each offer of a ladder gives of USD: 16 digits, so that sums over many of them are cut.</summary>
        internal const string Give = "1.234567890123457";

        internal const decimal Gives = 1.234567890123457m;

        /// <summary>What the last offer of a ladder is taken for, a part of it.</summary>
        internal const decimal Part = 0.6m;

        /// <summary>The price of an offer of a ladder in drops.</summary>
        internal const long Price = 100_000;

        /// <summary>A book is read this deep, which is as deep as a market goes.</summary>
        internal static XahauMarketOptions Deep { get; } = new() { BookDepth = 400, MaxParallelRequests = 16 };

        /// <summary>An account with this many XAH; 200 pay the reserve of 400 offers and what a ladder costs.</summary>
        internal static async Task<Party> RichAsync(QuoteWorld world, ulong xah = 200)
            => await world.AccountWithAsync(xah * 1_000_000);

        /// <summary>A number cut to 16 digits, which an amount of a token has.</summary>
        internal static decimal Sixteen(decimal value)
        {
            int digits = 0;
            for (decimal rest = decimal.Truncate(Math.Abs(value)); rest >= 1; rest = decimal.Truncate(rest / 10))
                digits++;
            return decimal.Round(value, 16 - digits, MidpointRounding.ToZero);
        }

        /// <summary>
        /// A sum of two positive amounts of a token as the ledger makes it without fixUniversalNumber
        /// (IOUAmount.cpp:67-172): the digits of the smaller one that are below the last of the larger one are cut off
        /// first, then those of the sum beyond its sixteenth.
        /// </summary>
        internal static decimal Sum(decimal first, decimal second)
        {
            int decimals = Math.Min(Decimals(first), Decimals(second));
            return Sixteen(
                decimal.Round(first, decimals, MidpointRounding.ToZero)
                + decimal.Round(second, decimals, MidpointRounding.ToZero));

            // The last place of an amount of 1 and up, which has 16 digits.
            static int Decimals(decimal value)
            {
                int decimals = 16;
                for (decimal rest = decimal.Truncate(value); rest >= 1; rest = decimal.Truncate(rest / 10))
                    decimals--;
                return decimals;
            }
        }

        /// <summary>What <paramref name="count"/> offers of a ladder give, added one by one as a crossing does.</summary>
        internal static decimal GivenBy(int count)
            => Enumerable.Range(0, count).Aggregate(0m, (sum, _) => sum == 0 ? Gives : Sum(sum, Gives));

        /// <summary>What a taker asks for to take <paramref name="count"/> offers of a ladder, the last one in part.</summary>
        internal static decimal Wanted(int count) => Sixteen((count - 1) * Gives + Part);

        /// <summary>An amount of USD.</summary>
        internal static XahauAmount Usd(Party issuer, decimal value)
            => QuoteWorld.Usd(issuer, value.ToString(CultureInfo.InvariantCulture));

        /// <summary>The drops for <paramref name="Part"/> of an offer that gives <see cref="Gives"/> for a price.</summary>
        internal static long PartOf(long price) => (long)Math.Ceiling(Part * price / Gives);

        /// <summary>One maker, funded and holding USD, with as many offers of USD for drops as there are prices.</summary>
        internal static async Task<(Party Maker, string[] Offers)> OneOwnerAsync(
            QuoteWorld world, Party issuer, int count, Func<int, long> price, string held = Held)
        {
            Party maker = await RichAsync(world);
            await world.HoldAsync(issuer, held, [maker], "USD");
            return (maker, await OffersAsync(world, Enumerable.Range(0, count)
                .Select(i => (maker, Offer(maker, Drops(price(i)), QuoteWorld.Usd(issuer, Give))))
                .ToArray()));
        }

        /// <summary>As many makers as offers, each funded for one offer of USD for drops and holding USD.</summary>
        internal static async Task<(Party[] Makers, string[] Offers)> ManyOwnersAsync(
            QuoteWorld world, Party issuer, int count, Func<int, long> price)
        {
            Party[] makers = await world.CrowdAsync(count, 3_000_000);
            await world.HoldAsync(issuer, "100", makers, "USD");
            return (makers, await OffersAsync(world, makers
                .Select((maker, i) => (maker, Offer(maker, Drops(price(i)), QuoteWorld.Usd(issuer, Give))))
                .ToArray()));
        }

        /// <summary>Places offers in one ledger and gives their ids in the order given.</summary>
        internal static async Task<string[]> OffersAsync(QuoteWorld world, (Party Maker, OfferCreate Offer)[] offers)
        {
            uint[] sequences = await world.DoAsync(offers
                .Select(one => (one.Maker, (XahauTransaction)one.Offer))
                .ToArray());
            return offers.Select((one, i) => Id(one.Maker, sequences[i])).ToArray();
        }

        /// <summary>Makers give back every USD that they hold, so that their offers are unfunded; the lines stay.</summary>
        internal static Task GiveBackAsync(QuoteWorld world, Party issuer, Party[] makers, string held)
            => world.DoAsync(makers
                .Select(maker => (maker, (XahauTransaction)Pay(maker, issuer, QuoteWorld.Usd(issuer, held))))
                .ToArray());

        /// <summary>All offers taken whole, but the last in part.</summary>
        internal static (string, XahauOfferChange)[] TakenButTheLast(IReadOnlyList<string> offers)
            => offers.Select((id, i) =>
                    (id, i < offers.Count - 1 ? XahauOfferChange.Taken : XahauOfferChange.TakenInPart))
                .ToArray();

        internal static (string, XahauOfferChange)[] All(IEnumerable<string> offers, XahauOfferChange change)
            => offers.Select(id => (id, change)).ToArray();

        /// <summary>How many objects of a type the metadata of a transaction of the node say are deleted.</summary>
        internal static int Deleted(JsonObject transaction, string type)
            => (transaction["meta"] ?? transaction["metaData"])!["AffectedNodes"]!.AsArray()
                .Count(node => node!["DeletedNode"]?["LedgerEntryType"]?.GetValue<string>() == type);

        internal static string ResultOf(JsonObject transaction)
            => (transaction["meta"] ?? transaction["metaData"])!["TransactionResult"]!.GetValue<string>();

        /// <summary>A token amount of the answer of the node, as a number.</summary>
        internal static decimal Balance(JsonNode line) => decimal.Parse(
            line["balance"]!.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture);

        /// <summary>What an account holds on its line of a currency with an issuer, in the last validated ledger.</summary>
        internal static async Task<decimal> HeldAsync(Party holder, Party issuer, string currency = "USD")
        {
            JsonObject answer = await XahauStand.CallAsync("account_lines", new JsonObject
            {
                ["account"] = holder.Address, ["peer"] = issuer.Address, ["ledger_index"] = "validated",
            });
            JsonNode? line = answer["lines"]!.AsArray()
                .SingleOrDefault(one => one!["currency"]!.GetValue<string>() == currency);
            Assert.IsNotNull(line, $"no {currency} line: {answer.ToJsonString()}");
            return Balance(line);
        }
    }
}
