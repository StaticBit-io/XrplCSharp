using System;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;

using static Xahau.Tests.Integration.LargeBooks;
using static Xahau.Tests.Integration.QuoteStand;
using static Xahau.Tests.Integration.QuoteWorld;

// Large books against the stand, the scenarios of CrossingLimits_test.cpp of the node scaled to what a quote takes: at most
// about 270 offers of different owners and 430 of one in one transaction, where the node takes 1,000 and more. These run in
// the workflow xahau-stand-large.yml and not with the other stand tests.
namespace Xahau.Tests.Integration
{
    /// <summary>One owner's ladder, crossed by offers.</summary>
    [TestClass]
    [TestCategory("Large")]
    public class TestIQuoteLargeCrossing
    {
        // testCrossingLimit: the taker buys all of the book but a part of the last offer. 400 is as deep as a book is read.
        [TestMethod]
        [DataRow(100)]
        [DataRow(200)]
        [DataRow(350)]
        [DataRow(400)]
        public async Task TestIQuoteLarge_ABookOfOneOwner(int count)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await RichAsync(world);
                await world.HoldAsync(issuer, "1", [taker], "USD");
                (Party _, string[] offers) = await OneOwnerAsync(world, issuer, count, _ => Price);
                long drops = (count - 1) * Price + PartOf(Price);

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, Wanted(count)), Drops(2 * drops)))],
                    [Expect.Offer(true, Drops(drops), TakenButTheLast(offers))],
                    quotes => Assert.AreEqual(count, quotes[0].Offers.Count))
                { Options = Deep };
            });
        }

        // The same between two tokens, whose issuer takes 0.1 % on both sides: every fill is rounded.
        [TestMethod]
        // Each full offer costs 1.2 EUR. What they give of USD is added one by one, with the digits beyond the sixteenth cut, so
        // that more than the 0.6 is left for the last: for 100, 200 and 350 offers 0.6000000000015, 0.6000000000072 and
        // 0.6000000000157, which cost 0.5832000052502580, 0.5832000052557984 and 0.5832000052640604 EUR, rounded up. With
        // the thousandth, and of that the twelve decimals that the balance of 1234.567890123457 keeps.
        [DataRow(100, "119.502583205255")]
        [DataRow(200, "239.622583205261")]
        [DataRow(350, "419.802583205269")]
        public async Task TestIQuoteLarge_ABookOfOneOwnerBetweenTokensWithARate(int count, string cost)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                (Party maker, Party taker) = (await RichAsync(world), await RichAsync(world));
                await world.IssueAsync(issuer, 1_001_000_000, "USD", (maker, Held), (taker, "1"));
                await world.HoldAsync(issuer, Held, [maker, taker], "EUR");
                string[] offers = await OffersAsync(world, Enumerable.Range(0, count)
                    .Select(_ => (maker, Offer(maker, Eur(issuer, "1.2"), QuoteWorld.Usd(issuer, Give))))
                    .ToArray());

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, Wanted(count)), Eur(issuer, "1000")))],
                    [Expect.Offer(true, Eur(issuer, cost), TakenButTheLast(offers))],
                    quotes => Assert.AreEqual(count, quotes[0].Offers.Count))
                { Options = Deep };
            });
        }

        // testCrossingLimit: what one offer leaves of the book the next of the same ledger takes, and places nothing.
        [TestMethod]
        [DataRow(200, 150)]
        [DataRow(350, 200)]
        public async Task TestIQuoteLarge_TheRestOfABookIsTakenInTheSameLedger(int count, int first)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await RichAsync(world);
                await world.HoldAsync(issuer, "1", [taker], "USD");
                (Party _, string[] offers) = await OneOwnerAsync(world, issuer, count, _ => Price);
                // What the first ones give, added with the digits beyond the sixteenth cut, is short of what they offer, so
                // that the taker pays a drop into the next offer for the difference.
                decimal whole = Sixteen(first * Gives);
                long rest = (count - first) * Price - 1;

                return new QuoteScene(
                    [
                        (taker, Offer(taker, Usd(issuer, whole), Drops(2 * first * Price))),
                        // More than is left: it takes what there is and places nothing.
                        (taker, Offer(
                            taker, Usd(issuer, Sixteen((count - first + 50) * Gives)),
                            Drops(2 * rest + 100 * Price), OfferCreateFlags.tfImmediateOrCancel)),
                    ],
                    [
                        Expect.Offer(true, Drops(first * Price + 1), TakenButTheLast(offers.Take(first + 1).ToArray())),
                        Expect.Offer(false, Drops(rest), All(offers.Skip(first), XahauOfferChange.Taken)),
                    ],
                    quotes => Assert.AreEqual(count - first, quotes[1].Offers.Count))
                { Options = Deep };
            });
        }

        // Fill or kill over a whole book. What its offers give, added one by one with digits cut, fills the offer; their exact
        // product with the count is more than the ledger makes of them, and the offer is killed.
        [TestMethod]
        [DataRow(200, false)]
        [DataRow(200, true)]
        public async Task TestIQuoteLarge_FillOrKillOverAWholeBook(int count, bool isExactProduct)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await RichAsync(world);
                await world.HoldAsync(issuer, "1", [taker], "USD");
                (Party _, string[] offers) = await OneOwnerAsync(world, issuer, count, _ => Price);
                decimal wanted = isExactProduct ? Sixteen(count * Gives) : GivenBy(count);

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, wanted), Drops(2 * count * Price), OfferCreateFlags.tfFillOrKill))],
                    [
                        isExactProduct
                            ? Expect.Offer(null, null)
                            : Expect.Offer(true, Drops(count * Price), All(offers, XahauOfferChange.Taken)),
                    ],
                    quotes => Assert.AreEqual(isExactProduct ? "tecKILLED" : "tesSUCCESS", quotes[0].EngineResult))
                { Options = Deep };
            });
        }

        // Only a few of a large book are taken: the book is read page by page to its end all the same.
        [TestMethod]
        public async Task TestIQuoteLarge_AFewOfALargeBookAreTaken()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await RichAsync(world);
                await world.HoldAsync(issuer, "1", [taker], "USD");
                (Party _, string[] offers) = await OneOwnerAsync(world, issuer, 350, _ => Price);

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, Wanted(5)), Drops(1_000_000)))],
                    [Expect.Offer(true, Drops(4 * Price + PartOf(Price)), TakenButTheLast(offers.Take(5).ToArray()))],
                    quotes => Assert.AreEqual(5, quotes[0].Offers.Count))
                { Options = Deep };
            });
        }
    }

    /// <summary>Ladders of many owners, and payments through large books.</summary>
    [TestClass]
    [TestCategory("Large")]
    public class TestIQuoteLargeOwners
    {
        // Each owner asks a drop more than the one before, so that the order of the book is known. 250 owners are a little
        // under the bound on the bytes of the metadata, which is reached at about 270.
        [TestMethod]
        [DataRow(100)]
        [DataRow(200)]
        [DataRow(250)]
        public async Task TestIQuoteLarge_ABookOfManyOwners(int count)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await RichAsync(world);
                await world.HoldAsync(issuer, "1", [taker], "USD");
                (Party[] _, string[] offers) = await ManyOwnersAsync(world, issuer, count, i => Price + i);
                long drops = Enumerable.Range(0, count - 1).Sum(i => Price + i) + PartOf(Price + count - 1);

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, Wanted(count)), Drops(2 * drops)))],
                    [Expect.Offer(true, Drops(drops), TakenButTheLast(offers))],
                    quotes => Assert.AreEqual(count, quotes[0].Offers.Count))
                { Options = Deep };
            });
        }

        // A payment in XAH for USD takes the ladder as an offer does.
        [TestMethod]
        [DataRow(100)]
        [DataRow(350)]
        public async Task TestIQuoteLarge_APaymentThroughABookOfOneOwner(int count)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await RichAsync(world);
                Party destination = (await world.AccountsAsync(1))[0];
                await world.HoldAsync(issuer, "1", [destination], "USD");
                (Party _, string[] offers) = await OneOwnerAsync(world, issuer, count, _ => Price);
                long drops = (count - 1) * Price + PartOf(Price);

                return new QuoteScene(
                    [
                        (taker, Pay(taker, destination, Usd(issuer, Wanted(count))) with
                        {
                            SendMax = Drops(2 * drops),
                        }),
                    ],
                    [Expect.Payment(true, TakenButTheLast(offers))],
                    quotes => Assert.AreEqual(Drops(drops), quotes[0].Spent))
                { Options = Deep };
            });
        }

        // The limit ends the payment one drop into the offer after half of the book.
        [TestMethod]
        public async Task TestIQuoteLarge_APartialPaymentStopsAtItsLimitInAMiddleOfABook()
        {
            const int Count = 200;
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await RichAsync(world);
                Party destination = (await world.AccountsAsync(1))[0];
                await world.HoldAsync(issuer, "1", [destination], "USD");
                (Party _, string[] offers) = await OneOwnerAsync(world, issuer, Count, _ => Price);
                long limit = Count / 2 * Price + 1;

                return new QuoteScene(
                    [
                        (taker, Pay(taker, destination, Usd(issuer, Sixteen(Count * Gives))) with
                        {
                            SendMax = Drops(limit),
                            TypeFlags = PaymentFlags.tfPartialPayment,
                        }),
                    ],
                    [Expect.Payment(false, TakenButTheLast(offers.Take(Count / 2 + 1).ToArray()))],
                    quotes => Assert.AreEqual(Drops(limit), quotes[0].Spent))
                { Options = Deep };
            });
        }
    }

    /// <summary>Unfunded offers in front of a ladder: testStepLimit and testStepAndCrossingLimit.</summary>
    [TestClass]
    [TestCategory("Large")]
    public class TestIQuoteLargeUnfunded
    {
        // The owner holds what one offer gives, so that the others are unfunded once the first is taken: the taker takes it,
        // removes the rest and goes on to the offer behind them.
        [TestMethod]
        [DataRow(100)]
        [DataRow(200)]
        [DataRow(350)]
        public async Task TestIQuoteLarge_OneOwnersOffersBecomeUnfundedByTheFirst(int count)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await RichAsync(world);
                await world.HoldAsync(issuer, "1", [taker], "USD");
                (Party _, string[] offers) = await OneOwnerAsync(world, issuer, count, _ => Price, Give);
                (Party _, string[] behind) = await OneOwnerAsync(world, issuer, 1, _ => Price + 1);
                long drops = Price + PartOf(Price + 1);

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, Sixteen(Gives + Part)), Drops(1_000_000)))],
                    [
                        Expect.Offer(true, Drops(drops),
                        [
                            (offers[0], XahauOfferChange.Taken),
                            .. All(offers.Skip(1), XahauOfferChange.Unfunded),
                            (behind[0], XahauOfferChange.TakenInPart),
                        ]),
                    ],
                    quotes => Assert.AreEqual(Drops(drops), quotes[0].Spent))
                { Options = Deep };
            });
        }

        // Owners who gave away what their offers give, in front of the one who holds it.
        [TestMethod]
        [DataRow(100)]
        [DataRow(200)]
        public async Task TestIQuoteLarge_UnfundedOffersOfManyOwnersAreRemovedInFront(int count)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await RichAsync(world);
                await world.HoldAsync(issuer, "1", [taker], "USD");
                (Party[] owners, string[] offers) = await ManyOwnersAsync(world, issuer, count, _ => Price);
                await GiveBackAsync(world, issuer, owners, "100");
                (Party _, string[] behind) = await OneOwnerAsync(world, issuer, 1, _ => Price + 1);

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, Part), Drops(1_000_000)))],
                    [
                        Expect.Offer(true, Drops(PartOf(Price + 1)),
                        [
                            .. All(offers, XahauOfferChange.Unfunded),
                            (behind[0], XahauOfferChange.TakenInPart),
                        ]),
                    ],
                    quotes => Assert.AreEqual(count + 1, quotes[0].Offers.Count))
                { Options = Deep };
            });
        }

        // tecKILLED removes what was unfunded before the transaction, and nothing that became unfunded by it.
        [TestMethod]
        [DataRow(350, true)]
        [DataRow(350, false)]
        public async Task TestIQuoteLarge_AKilledOfferRemovesWhatWasUnfundedBeforeIt(int count, bool isEmptyBefore)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await RichAsync(world);
                await world.HoldAsync(issuer, "1", [taker], "USD");
                (Party maker, string[] offers) = await OneOwnerAsync(world, issuer, count, _ => Price, Give);
                if (isEmptyBefore)
                    await GiveBackAsync(world, issuer, [maker], Give);

                return new QuoteScene(
                    [
                        (taker, Offer(
                            taker, Usd(issuer, Sixteen(2 * Gives)), Drops(1_000_000), OfferCreateFlags.tfFillOrKill)),
                    ],
                    [Expect.Offer(null, null, isEmptyBefore ? All(offers, XahauOfferChange.Unfunded) : [])],
                    quotes => Assert.AreEqual("tecKILLED", quotes[0].EngineResult))
                { Options = Deep };
            });
        }

        // testStepAndCrossingLimit: one owner's funded ladder, another's ladder of which only the first offer is funded, and
        // a third's funded ladder.
        [TestMethod]
        [DataRow(100, 50, 50)]
        [DataRow(100, 150, 100)]
        public async Task TestIQuoteLarge_FundedAndUnfundedLaddersOfThreeOwners(int first, int second, int third)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await RichAsync(world);
                await world.HoldAsync(issuer, "1", [taker], "USD");
                (Party _, string[] front) = await OneOwnerAsync(world, issuer, first, _ => Price);
                (Party _, string[] middle) = await OneOwnerAsync(world, issuer, second, _ => Price + 1, Give);
                (Party _, string[] back) = await OneOwnerAsync(world, issuer, third, _ => Price + 2);
                long drops = first * Price + (Price + 1) + (third - 1) * (Price + 2) + PartOf(Price + 2);
                decimal wanted = Sixteen((first + 1 + third - 1) * Gives + Part);

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, wanted), Drops(2 * drops)))],
                    [
                        Expect.Offer(true, Drops(drops),
                        [
                            .. All(front, XahauOfferChange.Taken),
                            (middle[0], XahauOfferChange.Taken),
                            .. All(middle.Skip(1), XahauOfferChange.Unfunded),
                            .. TakenButTheLast(back),
                        ]),
                    ],
                    quotes => Assert.AreEqual(first + second + third, quotes[0].Offers.Count))
                { Options = Deep };
            });
        }
    }

    /// <summary>Bridges over XAH with large legs, and books of several prices.</summary>
    [TestClass]
    [TestCategory("Large")]
    public class TestIQuoteLargeBridge
    {
        // What an offer of the first leg asks of EUR for Price drops: what a part of it costs is exact.
        private const decimal Rate = 1.2m;

        private static XahauAmount Eur(Party issuer) => QuoteWorld.Eur(issuer, "1.2");

        private static async Task<(Party Maker, string[] Offers)> FirstLegAsync(QuoteWorld world, Party issuer, int count)
        {
            Party maker = await RichAsync(world);
            await world.HoldAsync(issuer, "1", [maker], "EUR");
            return (maker, await OffersAsync(world, Enumerable.Range(0, count)
                .Select(_ => (maker, Offer(maker, Eur(issuer), Drops(Price))))
                .ToArray()));
        }

        private static async Task<(Party Maker, string[] Offers)> SecondLegAsync(
            QuoteWorld world, Party issuer, int count, long price, string held = Held)
        {
            Party maker = await RichAsync(world);
            await world.HoldAsync(issuer, held, [maker], "USD");
            return (maker, await OffersAsync(world, Enumerable.Range(0, count)
                .Select(_ => (maker, Offer(maker, Drops(price), QuoteWorld.Usd(issuer, Give))))
                .ToArray()));
        }

        private static async Task<Party> BuyerAsync(QuoteWorld world, Party issuer)
        {
            Party taker = await RichAsync(world);
            await world.HoldAsync(issuer, "1", [taker], "USD");
            await world.HoldAsync(issuer, Held, [taker], "EUR");
            return taker;
        }

        private static XahauAmount Eur(Party issuer, decimal value)
            => QuoteWorld.Eur(issuer, value.ToString(System.Globalization.CultureInfo.InvariantCulture));

        // Both legs as long as each other, and the last offer of each taken in part.
        [TestMethod]
        [DataRow(100)]
        [DataRow(150)]
        public async Task TestIQuoteLarge_ABridgeOfTwoLongLegs(int count)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await BuyerAsync(world, issuer);
                (Party _, string[] first) = await FirstLegAsync(world, issuer, count);
                (Party _, string[] second) = await SecondLegAsync(world, issuer, count, Price);
                decimal cost = (count - 1) * Rate + PartOf(Price) * Rate / Price;

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, Wanted(count)), QuoteWorld.Eur(issuer, "1000")))],
                    [Expect.Offer(true, Eur(issuer, cost), [.. TakenButTheLast(first), .. TakenButTheLast(second)])],
                    quotes => Assert.AreEqual(2 * count, quotes[0].Offers.Count))
                { Options = Deep };
            });
        }

        // A payment in EUR through the bridge as a path.
        [TestMethod]
        public async Task TestIQuoteLarge_APaymentThroughABridgeOfTwoLongLegs()
        {
            const int Count = 150;
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await BuyerAsync(world, issuer);
                Party destination = (await world.AccountsAsync(1))[0];
                await world.HoldAsync(issuer, "1", [destination], "USD");
                (Party _, string[] first) = await FirstLegAsync(world, issuer, Count);
                (Party _, string[] second) = await SecondLegAsync(world, issuer, Count, Price);
                decimal cost = (Count - 1) * Rate + PartOf(Price) * Rate / Price;

                return new QuoteScene(
                    [
                        (taker, Pay(taker, destination, Usd(issuer, Wanted(Count))) with
                        {
                            SendMax = QuoteWorld.Eur(issuer, "1000"),
                            Paths = [[XahauPathStep.Create(null, "XAH", null)]],
                            TypeFlags = PaymentFlags.tfNoRippleDirect,
                        }),
                    ],
                    [Expect.Payment(true, [.. TakenButTheLast(first), .. TakenButTheLast(second)])],
                    quotes => Assert.AreEqual(Eur(issuer, cost), quotes[0].Spent))
                { Options = Deep };
            });
        }

        // testAutoBridgedLimitsFlowCross scaled: in the second leg an owner who funds one offer only, between two ladders of
        // another. The second case has a better offer of the direct book in front, which is taken before the bridge.
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestIQuoteLarge_ABridgeWithUnfundedOffersAndTheDirectBook(bool hasBetterDirect)
        {
            const int Unfunded = 80;
            const int Front = 40;
            const int Back = 30;
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await BuyerAsync(world, issuer);
                // The legs of the first are longer than what the second consumes of it.
                (Party _, string[] first) = await FirstLegAsync(world, issuer, Front + 1 + Back + 2);
                (Party _, string[] front) = await SecondLegAsync(world, issuer, Front, Price);
                (Party _, string[] unfunded) = await SecondLegAsync(world, issuer, Unfunded, Price + 1, Give);
                (Party _, string[] back) = await SecondLegAsync(world, issuer, Back, Price + 2);
                Party direct = await RichAsync(world);
                await world.HoldAsync(issuer, Held, [direct], "USD");
                await world.HoldAsync(issuer, "1", [direct], "EUR");
                string[] worse = await OffersAsync(
                    world, [(direct, Offer(direct, QuoteWorld.Eur(issuer, "2"), QuoteWorld.Usd(issuer, Give)))]);
                string[] better = hasBetterDirect
                    ? await OffersAsync(
                        world, [(direct, Offer(direct, QuoteWorld.Eur(issuer, "0.1"), QuoteWorld.Usd(issuer, Give)))])
                    : [];

                long drops = Front * Price + (Price + 1) + (Back - 1) * (Price + 2) + PartOf(Price + 2);
                int legs = (int)(drops / Price);
                decimal cost = legs * Rate + (drops - legs * Price) * Rate / Price + (hasBetterDirect ? 0.1m : 0);
                decimal wanted = Sixteen((Front + 1 + Back - 1 + (hasBetterDirect ? 1 : 0)) * Gives + Part);

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, wanted), QuoteWorld.Eur(issuer, "1000")))],
                    [
                        Expect.Offer(true, Eur(issuer, cost),
                        [
                            .. TakenButTheLast(first.Take(legs + 1).ToArray()),
                            .. All(front, XahauOfferChange.Taken),
                            (unfunded[0], XahauOfferChange.Taken),
                            .. All(unfunded.Skip(1), XahauOfferChange.Unfunded),
                            .. TakenButTheLast(back),
                            .. All(better, XahauOfferChange.Taken),
                        ]),
                    ],
                    quotes => Assert.IsFalse(quotes[0].Offers.Any(one => one.OfferId == worse[0])))
                { Options = Deep };
            });
        }

        // testOfferOverflow: several prices in one book, each a ladder, taken up to a part of the last offer of the worst.
        [TestMethod]
        [DataRow(6, 30)]
        [DataRow(6, 60)]
        public async Task TestIQuoteLarge_SeveralPricesInOneBook(int prices, int each)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party taker = await RichAsync(world);
                await world.HoldAsync(issuer, "1", [taker], "USD");
                // Placed from the worst price to the best: the book has to order them.
                long PriceOf(int i) => Price + 1_000 * (prices - 1 - i / each);
                (Party _, string[] offers) = await OneOwnerAsync(world, issuer, prices * each, PriceOf);
                string[] byPrice = Enumerable.Range(0, offers.Length)
                    .OrderBy(PriceOf)
                    .Select(i => offers[i])
                    .ToArray();
                long worst = Price + 1_000 * (prices - 1);
                long drops = Enumerable.Range(0, prices - 1).Sum(i => each * (Price + 1_000 * i))
                    + (each - 1) * worst + PartOf(worst);

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, Wanted(prices * each)), Drops(2 * drops)))],
                    [Expect.Offer(true, Drops(drops), TakenButTheLast(byPrice))],
                    quotes => Assert.AreEqual(prices * each, quotes[0].Offers.Count))
                { Options = Deep };
            });
        }
    }

    /// <summary>
    /// Transactions that change more than a ledger takes from one: the quote is refused, and the node's result stands beside
    /// it. In each the bound on the bytes of the metadata is the one that is reached: the bound on objects, 11 for each offer
    /// of 5,200 in all, takes about 470 offers.
    /// </summary>
    [TestClass]
    [TestCategory("Large")]
    public class TestIQuoteLargeAboveBound
    {
        // Bytes: 2,130 for each offer and an account and a line for each owner, about 270 owners.
        [TestMethod]
        public async Task TestIQuoteLarge_ManyOwnersAreAboveTheBoundOnBytes()
        {
            const int Count = 350;
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            Party issuer = await world.IssuerAsync();
            Party taker = await RichAsync(world);
            await world.HoldAsync(issuer, "1", [taker], "USD");
            (Party[] _, string[] _) = await ManyOwnersAsync(world, issuer, Count, _ => Price);

            System.Text.Json.Nodes.JsonObject ledger = await AboveBoundAsync(
                client, taker, Offer(taker, Usd(issuer, Sixteen(Count * Gives)), Drops(2 * Count * Price)));

            Assert.AreEqual("tesSUCCESS", ResultOf(ledger));
            Assert.AreEqual(Count, Deleted(ledger, "Offer"));
            Assert.AreEqual(Sum(1, GivenBy(Count)), await HeldAsync(taker, issuer));
        }

        // Bytes: about 430 offers of one owner. A book is read 400 deep, so they are in the two legs of a bridge.
        [TestMethod]
        public async Task TestIQuoteLarge_OneOwnersBridgeIsAboveTheBoundOnBytes()
        {
            const int Count = 215;
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            Party issuer = await world.IssuerAsync();
            Party taker = await RichAsync(world);
            await world.HoldAsync(issuer, "1", [taker], "USD");
            await world.HoldAsync(issuer, Held, [taker], "EUR");
            Party maker = await RichAsync(world);
            await world.HoldAsync(issuer, "1", [maker], "EUR");
            await world.HoldAsync(issuer, Held, [maker], "USD");
            await OffersAsync(world, Enumerable.Range(0, Count)
                .Select(_ => (maker, Offer(maker, QuoteWorld.Eur(issuer, "1.2"), Drops(Price))))
                .ToArray());
            await OffersAsync(world, Enumerable.Range(0, Count)
                .Select(_ => (maker, Offer(maker, Drops(Price), QuoteWorld.Usd(issuer, Give))))
                .ToArray());

            System.Text.Json.Nodes.JsonObject ledger = await AboveBoundAsync(
                client, taker, Offer(taker, Usd(issuer, Sixteen(Count * Gives)), QuoteWorld.Eur(issuer, "1000")));

            Assert.AreEqual("tesSUCCESS", ResultOf(ledger));
            Assert.AreEqual(2 * Count, Deleted(ledger, "Offer"));
            Assert.AreEqual(Sum(1, GivenBy(Count)), await HeldAsync(taker, issuer));
        }

        // Bytes: a bridge with 150 owners on each side.
        [TestMethod]
        public async Task TestIQuoteLarge_ABridgeOfManyOwnersIsAboveTheBoundOnBytes()
        {
            const int Count = 150;
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            Party issuer = await world.IssuerAsync();
            Party taker = await RichAsync(world);
            await world.HoldAsync(issuer, "1", [taker], "USD");
            await world.HoldAsync(issuer, Held, [taker], "EUR");
            Party[] first = await world.CrowdAsync(Count, 3_000_000);
            await world.HoldAsync(issuer, "1", first, "EUR");
            await OffersAsync(world, first
                .Select(maker => (maker, Offer(maker, QuoteWorld.Eur(issuer, "1.2"), Drops(Price))))
                .ToArray());
            await ManyOwnersAsync(world, issuer, Count, _ => Price);

            System.Text.Json.Nodes.JsonObject ledger = await AboveBoundAsync(
                client, taker, Offer(taker, Usd(issuer, Sixteen(Count * Gives)), QuoteWorld.Eur(issuer, "1000")));

            Assert.AreEqual("tesSUCCESS", ResultOf(ledger));
            Assert.AreEqual(2 * Count, Deleted(ledger, "Offer"));
            Assert.AreEqual(Sum(1, GivenBy(Count)), await HeldAsync(taker, issuer));
        }

        // Bytes: a tecKILLED that removes the unfunded offers of 400 owners.
        [TestMethod]
        public async Task TestIQuoteLarge_AKilledOfferThatRemovesManyIsAboveTheBoundOnBytes()
        {
            const int Count = 400;
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            Party issuer = await world.IssuerAsync();
            Party taker = await RichAsync(world);
            await world.HoldAsync(issuer, "1", [taker], "USD");
            (Party[] owners, string[] _) = await ManyOwnersAsync(world, issuer, Count, _ => Price);
            await GiveBackAsync(world, issuer, owners, "100");

            System.Text.Json.Nodes.JsonObject ledger = await AboveBoundAsync(
                client, taker, Offer(taker, Usd(issuer, Part), Drops(1_000_000), OfferCreateFlags.tfFillOrKill));

            Assert.AreEqual("tecKILLED", ResultOf(ledger));
            Assert.AreEqual(Count, Deleted(ledger, "Offer"));
        }
    }
}
