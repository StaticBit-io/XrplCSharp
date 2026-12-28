using System;
using System.Globalization;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;

using static Xahau.Tests.Integration.LargeBooks;
using static Xahau.Tests.Integration.QuoteStand;
using static Xahau.Tests.Integration.QuoteWorld;

// The scenarios of ReducedOffer_test.cpp of the node, where a crossing leaves an offer whose price was rounded. These run
// in the workflow xahau-stand-large.yml and not with the other stand tests.
namespace Xahau.Tests.Integration
{
    [TestClass]
    [TestCategory("Large")]
    public class TestIQuoteLargeReducedOffers
    {
        private static decimal Number(string value)
            => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);

        // testPartialCrossNewXrpIouQChange: the new offer is crossed and what is left of it placed, reduced. The sender of
        // drops asks a little less than 1 USD by these amounts. What the sender gave is cut to the fourteen decimals that its
        // balance of 10 keeps; what it still offers is the rest of 1.
        [TestMethod]
        [DataRow("0.999998765432109")]
        [DataRow("0.999997999999993")]
        [DataRow("0.999997281718171")]
        [DataRow("0.999996858407347")]
        [DataRow("0.999995000000001")]
        public async Task TestIQuoteLarge_ANewOfferIsPlacedReduced(string asked)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party sender) = (parties[0], parties[1]);
                await world.HoldAsync(issuer, "1", [maker], "USD");
                await world.HoldAsync(issuer, "10", [sender], "USD");
                string[] made = await OffersAsync(
                    world, [(maker, Offer(maker, QuoteWorld.Usd(issuer, asked), Drops(999_999)))]);

                decimal spent = decimal.Round(Number(asked), 14, MidpointRounding.ToZero);

                return new QuoteScene(
                    [(sender, Offer(sender, Drops(1_000_000), QuoteWorld.Usd(issuer, "1"), OfferCreateFlags.tfSell))],
                    [Expect.Offer(false, Usd(issuer, spent + (1 - Number(asked))), (made[0], XahauOfferChange.Taken))],
                    quotes => Assert.AreEqual(Usd(issuer, spent), quotes[0].Spent));
            });
        }

        // testPartialCrossOldXrpIouQChange: an offer in the ledger is taken in part, and what is left of it is reduced.
        [TestMethod]
        [DataRow("0.999998765432109")]
        [DataRow("0.999997999999993")]
        [DataRow("0.999997281718171")]
        [DataRow("0.999996858407347")]
        [DataRow("0.999996000000001")]
        public async Task TestIQuoteLarge_AnOldOfferIsLeftReduced(string asked)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party sender) = (parties[0], parties[1]);
                await world.HoldAsync(issuer, "10", [maker], "USD");
                await world.HoldAsync(issuer, "1", [sender], "USD");
                string[] made = await OffersAsync(
                    world, [(maker, Offer(maker, Drops(1_000_000), QuoteWorld.Usd(issuer, "1")))]);
                // A drop for each millionth of a USD, rounded up.
                long drops = (long)Math.Ceiling(Number(asked) * 1_000_000);

                return new QuoteScene(
                    [(sender, Offer(sender, QuoteWorld.Usd(issuer, asked), Drops(999_999)))],
                    [Expect.Offer(true, Drops(drops), (made[0], XahauOfferChange.TakenInPart))],
                    quotes => Assert.AreEqual(Drops(drops), quotes[0].Spent));
            });
        }

        // testUnderFundedXrpIouQChange: an offer of 2 drops for 1 USD whose owner holds less than 1 USD. It is taken for what
        // its owner holds, or removed when that is less than what a drop buys.
        [TestMethod]
        [DataRow("0.4500000000000001")]
        [DataRow("0.5000000000000001")]
        [DataRow("0.5250000000000001")]
        [DataRow("0.7499999999999999")]
        [DataRow("0.9000000000000001")]
        public async Task TestIQuoteLarge_AnUnderfundedOfferOfDropsDoesNotBlockTheBook(string held)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party taker) = (parties[0], parties[1]);
                await world.HoldAsync(issuer, held, [maker], "USD");
                await world.HoldAsync(issuer, "1", [taker], "USD");
                string[] made = await OffersAsync(
                    world, [(maker, Offer(maker, Drops(2), QuoteWorld.Usd(issuer, "1")))]);

                return new QuoteScene(
                    [(taker, Offer(taker, QuoteWorld.Usd(issuer, "1"), Drops(2)))],
                    [Underfunded(held, made[0])],
                    quotes => Assert.AreEqual("tesSUCCESS", quotes[0].EngineResult));
            });
        }

        // At 2 drops for 1 USD what is left of the owner's USD costs less than 2 drops, and the ledger cuts that to whole
        // drops: 1 drop, or none. With 1 drop the owner gives all it has and the rest of its offer is removed as unfunded;
        // with none the offer is removed as too small. The taker's offer of 2 drops for 1 USD is not filled, and what it
        // spent and still offers are 2 drops.
        private static Expect Underfunded(string held, string offer)
            => Expect.Offer(
                false, Drops(2), (offer, Number(held) * 2 < 1 ? XahauOfferChange.TooSmall : XahauOfferChange.Unfunded));

        // testUnderFundedIouIouQChange: the same between two tokens with amounts at the bottom of their range. The EUR that
        // the taker pays are too little to change its balance of 100, so that it spends nothing that shows; the maker gives all
        // it holds, and its offer is removed as unfunded. What the taker still offers is the rest of the USD at its own price,
        // rounded up to 16 digits. The scenario begins at a holding of 1 unit; holdings below 10 are not covered here.
        [TestMethod]
        [DataRow(10, "2956999958404839e-88")]
        [DataRow(25, "2956999896012098e-88")]
        [DataRow(50, "2956999792024195e-88")]
        public async Task TestIQuoteLarge_AnUnderfundedOfferOfTinyAmountsDoesNotBlockTheBook(int units, string rest)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party taker) = (parties[0], parties[1]);
                string Tiny(int mantissa, int exponent) => $"{mantissa}e{exponent}";
                XahauAmount eur = QuoteWorld.Eur(issuer, Tiny(2957, -76));
                XahauAmount usd = QuoteWorld.Usd(issuer, Tiny(7109, -76));
                await world.HoldAsync(issuer, Tiny(units, -81), [maker], "USD");
                await world.HoldAsync(issuer, "100", [taker], "EUR");
                await world.DoAsync((maker, Trust(maker, "EUR", issuer)), (taker, Trust(taker, "USD", issuer)));
                string[] made = await OffersAsync(world, [(maker, Offer(maker, eur, usd))]);

                return new QuoteScene(
                    [(taker, Offer(taker, usd, eur))],
                    [Expect.Offer(false, QuoteWorld.Eur(issuer, rest), (made[0], XahauOfferChange.Unfunded))],
                    quotes => Assert.AreEqual("tesSUCCESS", quotes[0].EngineResult));
            });
        }

        // testSellPartialCrossOldXrpIouQChange: a sale that takes a better offer whole and then a part of another, which is
        // left reduced.
        [TestMethod]
        [DataRow("1")]
        [DataRow("1.00000001")]
        [DataRow("1.000000010000001")]
        [DataRow("1.000000033000007")]
        [DataRow("1.000000500000009")]
        [DataRow("1.000000990000011")]
        public async Task TestIQuoteLarge_ASaleLeavesTheOldOfferReduced(string sold)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party old, Party better, Party seller) = (parties[0], parties[1], parties[2]);
                await world.HoldAsync(issuer, "1", [old, better], "USD");
                await world.HoldAsync(issuer, "10", [seller], "USD");
                string[] first = await OffersAsync(
                    world, [(old, Offer(old, QuoteWorld.Usd(issuer, "2"), Drops(3_382_562)))]);
                string[] second = await OffersAsync(
                    world, [(better, Offer(better, QuoteWorld.Usd(issuer, "0.97086565812384"), Drops(1_642_020)))]);

                return new QuoteScene(
                    [(seller, Offer(seller, Drops(1_642_020), QuoteWorld.Usd(issuer, sold), OfferCreateFlags.tfSell))],
                    [
                        Expect.Offer(
                            true, QuoteWorld.Usd(issuer, sold),
                            (second[0], XahauOfferChange.Taken), (first[0], XahauOfferChange.TakenInPart)),
                    ],
                    quotes => Assert.AreEqual(QuoteWorld.Usd(issuer, sold), quotes[0].Spent));
            });
        }
    }
}
