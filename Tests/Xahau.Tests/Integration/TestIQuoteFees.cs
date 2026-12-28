using System;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;

using static Xahau.Tests.Integration.QuoteStand;
using static Xahau.Tests.Integration.QuoteWorld;

namespace Xahau.Tests.Integration
{
    /// <summary>Quotes with transfer fees, against the stand.</summary>
    [TestClass]
    public class TestIQuoteFees
    {
        [TestMethod]
        [DataRow(1_001_000_000u, DisplayName = "0.1 %")]
        [DataRow(1_002_500_000u, DisplayName = "0.25 %")]
        [DataRow(2_000_000_000u, DisplayName = "100 %")]
        public async Task TestIQuote_AnOfferAndAPaymentPayTheTransferFee(uint rate)
        {
            // 2.5 at the rate.
            string sold = rate == 1_001_000_000u ? "2.5025" : rate == 1_002_500_000u ? "2.50625" : "5";
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party maker, Party taker, Party destination) = (parties[0], parties[1], parties[2]);
                await world.IssueAsync(issuer, rate, "USD",
                    (maker, "1234.567890123457"), (taker, "1234.567890123457"), (destination, "1"));
                uint[] made = await world.DoAsync(
                    (maker, Offer(maker, Drops(3_000_001), Usd(issuer, "7.123456789012345"))),
                    (maker, Offer(maker, Drops(5_000_003), Usd(issuer, "11.98765432109876"))),
                    // It buys the token too, below the price it sells at.
                    (maker, Offer(maker, Usd(issuer, "10"), Drops(4_000_000))));

                return new QuoteScene(
                    [
                        (taker, Offer(taker, Usd(issuer, "15.00000000000001"), Drops(9_000_000),
                            OfferCreateFlags.tfImmediateOrCancel)),
                        (taker, Offer(taker, Drops(1_000_000), Usd(issuer, "20"),
                            OfferCreateFlags.tfImmediateOrCancel)),
                        (taker, Pay(taker, destination, Usd(issuer, "5.000000000000001")) with
                        {
                            SendMax = Usd(issuer, "100"),
                        }),
                    ],
                    [
                        // The better offer whole, 5000003 drops, and 3.01234567890125 of the other at 3000001 for
                        // 7.123456789012345, rounded up to 1268632 drops.
                        Expect.Offer(true, Drops(6_268_635),
                            (Id(maker, made[1]), XahauOfferChange.Taken),
                            (Id(maker, made[0]), XahauOfferChange.TakenInPart)),
                        // 1000000 drops at 4000000 for 10 are 2.5, and the sender pays the rate on them.
                        Expect.Offer(true, Usd(issuer, sold), (Id(maker, made[2]), XahauOfferChange.TakenInPart)),
                        Expect.Payment(true),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual(Usd(issuer, sold), quotes[1].Spent);
                        // The maker pays the fee on top of what its offers give.
                        (decimal before, decimal after) = Line(quotes[0], maker, issuer);
                        decimal given = quotes[0].Offers.Sum(offer => Value(offer.Paid));
                        AssertAbout(given * rate / 1_000_000_000, before - after, "the maker's balance");
                        AssertAbout(5.000000000000001m * rate / 1_000_000_000, Value(quotes[2].Spent), "Spent");
                        Assert.AreEqual(5.000000000000001m, Value(quotes[2].Received));
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_NoTransferFeeForAnOfferOfTheIssuerAndForAPaymentToIt()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party holder = (await world.AccountsAsync(1))[0];
                await world.IssueAsync(issuer, 1_002_500_000, "USD", (holder, "100"));
                uint[] made = await world.DoAsync(
                    (issuer, Offer(issuer, Drops(3_000_001), Usd(issuer, "7.123456789012345"))));

                return new QuoteScene(
                    [
                        (holder, Offer(holder, Usd(issuer, "3.000000000000001"), Drops(1_400_000),
                            OfferCreateFlags.tfImmediateOrCancel)),
                        (holder, Pay(holder, issuer, Usd(issuer, "11.11111111111111"))),
                    ],
                    [
                        // 3.000000000000001 at 3000001 for 7.123456789012345, rounded up.
                        Expect.Offer(true, Drops(1_263_432), (Id(issuer, made[0]), XahauOfferChange.TakenInPart)),
                        Expect.Payment(true),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual(3.000000000000001m, Value(quotes[0].Offers[0].Paid));
                        AssertAbout(3.000000000000001m, Value(quotes[0].Received), "Received from the issuer");
                        // What is paid back to the issuer arrives whole.
                        AssertAbout(11.11111111111111m, Value(quotes[1].Spent), "Spent");
                        Assert.AreEqual(Usd(issuer, "11.11111111111111"), quotes[1].Received);
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_NoTransferFeeWhenTheIssuerSends()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party destination) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 1_002_500_000, "USD", (maker, "100"), (destination, "1"));
                uint[] made = await world.DoAsync(
                    (maker, Offer(maker, Drops(3_000_001), Usd(issuer, "7.123456789012345"))));

                return new QuoteScene(
                    [
                        (issuer, Offer(issuer, Usd(issuer, "3.000000000000001"), Drops(1_400_000),
                            OfferCreateFlags.tfImmediateOrCancel)),
                        (issuer, Pay(issuer, destination, Usd(issuer, "11.11111111111111"))),
                    ],
                    [
                        Expect.Offer(true, Drops(1_263_432), (Id(maker, made[0]), XahauOfferChange.TakenInPart)),
                        Expect.Payment(true),
                    ],
                    quotes =>
                    {
                        (decimal before, decimal after) = Line(quotes[0], maker, issuer);
                        AssertAbout(Value(quotes[0].Offers.Single().Paid), before - after, "the maker pays no fee to the issuer");
                        AssertAbout(11.11111111111111m, Value(quotes[1].Spent), "Spent");
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_ABridgeHasTheFeeOfEachOfItsIssuers()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party dollars = await world.IssuerAsync();
                Party euros = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(4);
                (Party buyer, Party seller, Party taker, Party destination) =
                    (parties[0], parties[1], parties[2], parties[3]);
                await world.IssueAsync(dollars, 1_001_000_000, "USD", (buyer, "1"), (taker, "100"));
                await world.IssueAsync(euros, 1_002_500_000, "EUR", (seller, "100"), (taker, "1"), (destination, "1"));
                uint[] made = await world.DoAsync(
                    (buyer, Offer(buyer, Usd(dollars, "20"), Drops(10_000_001))),
                    (seller, Offer(seller, Drops(9_000_007), Eur(euros, "19.99999999999999"))));

                return new QuoteScene(
                    [
                        (taker, Offer(taker, Eur(euros, "5.000000000000001"), Usd(dollars, "20"),
                            OfferCreateFlags.tfImmediateOrCancel)),
                        (taker, Pay(taker, destination, Eur(euros, "3.000000000000001")) with
                        {
                            SendMax = Usd(dollars, "20"),
                            Paths =
                            [
                                [
                                    XahauPathStep.Create(null, "XAH", null),
                                    XahauPathStep.Create(null, "EUR", euros.Address),
                                ],
                            ],
                        }),
                    ],
                    [
                        // 2250002 drops buy the euros at 9000007 for 19.99999999999999; 4.500003549999646 USD buy them at
                        // 20 for 10000001 drops; the sender pays 0.1 % on those. Each rounded up: 4.504503553549646. It
                        // holds 100, whose sixteenth digit is the thirteenth decimal, so the rest is cut off the sum.
                        Expect.Offer(true, Usd(dollars, "4.5045035535496"),
                            (Id(buyer, made[0]), XahauOfferChange.TakenInPart),
                            (Id(seller, made[1]), XahauOfferChange.TakenInPart)),
                        Expect.Payment(true,
                            (Id(buyer, made[0]), XahauOfferChange.TakenInPart),
                            (Id(seller, made[1]), XahauOfferChange.TakenInPart)),
                    ],
                    quotes =>
                    {
                        foreach (XahauQuote quote in quotes)
                        {
                            Assert.AreEqual(2, quote.Offers.Count);
                            XahauQuotedOffer selling = quote.Offers.Single(offer => offer.Owner == seller.Address);
                            XahauQuotedOffer buying = quote.Offers.Single(offer => offer.Owner == buyer.Address);
                            (decimal before, decimal after) = Line(quote, seller, euros, "EUR");
                            // In a crossing the owner pays the fee on top of its offer; in a payment the sender pays it,
                            // and the offer gives it.
                            if (quote is XahauOfferQuote)
                                AssertAbout(Value(selling.Paid) * 1.0025m, before - after, "the fee of the euros");
                            else
                                AssertAbout(3.000000000000001m * 1.0025m, before - after, "the fee of the euros");
                            AssertAbout(Value(buying.Received) * 1.001m, Value(quote.Spent), "the fee of the dollars");
                        }
                    });
            });
        }

        // Program 1: a maker that may give no more than a total in all, however often its offer is taken in part.
        private const string Total = "100.0000000000001";
        private const uint Rate = 1_002_500_000;

        [TestMethod]
        public async Task TestIQuote_TheLargestTakerGetsIsPlaced()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                (Party issuer, Party maker, _, OfferCreate offer) = await LargestAsync(client, world);
                return new QuoteScene(
                    [(maker, offer)],
                    // All of it is placed: 100.0000000000001 / 1.0025 less a part in 10^12 is 99.75062344129685, and that at
                    // the rate, rounded up, is what it can cost.
                    [Expect.Offer(false, Usd(issuer, "99.9999999999001"))],
                    quotes =>
                    {
                        XahauOfferQuote quote = (XahauOfferQuote)quotes[0];
                        Assert.AreEqual(offer.TakerGets, quote.Placed!.TakerGets);
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_ALargestTakerGetsTakenInThreePartsCostsNoMoreThanTheTotal()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                (Party issuer, Party maker, Party holder, OfferCreate offer) = await LargestAsync(client, world);
                string placed = Id(maker, (await world.DoAsync((maker, offer)))[0]);
                OfferCreate Part(string usd) => Offer(
                    holder, Usd(issuer, usd), Drops(15_000_000), OfferCreateFlags.tfImmediateOrCancel);
                return new QuoteScene(
                    [(holder, Part("33.33333333333333")), (holder, Part("33.33333333333333")), (holder, Part("50"))],
                    // The offer asks 9975063 drops for 99.75062344129685: a third is 3333334 drops, rounded up, twice, and
                    // the rest of the 9975063 is 3308395.
                    [
                        Expect.Offer(true, Drops(3_333_334), (placed, XahauOfferChange.TakenInPart)),
                        Expect.Offer(true, Drops(3_333_334), (placed, XahauOfferChange.TakenInPart)),
                        Expect.Offer(false, Drops(3_308_395), (placed, XahauOfferChange.Taken)),
                    ],
                    quotes =>
                    {
                        decimal gave = quotes.Sum(quote =>
                        {
                            (decimal before, decimal after) = Line(quote, maker, issuer);
                            return before - after;
                        });
                        Assert.IsTrue(gave <= 100.0000000000001m, $"{gave} left the maker");
                        Assert.IsTrue(gave > 99.9999999m, $"{gave} left the maker");
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_TheIssuerTakesTheRestOfALargestTakerGetsWithoutAFee()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                (Party issuer, Party maker, Party holder, OfferCreate offer) = await LargestAsync(client, world);
                string placed = Id(maker, (await world.DoAsync((maker, offer)))[0]);
                await world.DoAsync((holder, Offer(
                    holder, Usd(issuer, "33.33333333333333"), Drops(15_000_000), OfferCreateFlags.tfImmediateOrCancel)));
                return new QuoteScene(
                    [(issuer, Offer(issuer, Usd(issuer, "100"), Drops(40_000_000), OfferCreateFlags.tfImmediateOrCancel))],
                    // What a third left of the 9975063 drops.
                    [Expect.Offer(false, Drops(6_641_729), (placed, XahauOfferChange.Taken))],
                    quotes =>
                    {
                        XahauQuotedOffer taken = quotes[0].Offers.Single();
                        (decimal before, decimal after) = Line(quotes[0], maker, issuer);
                        AssertAbout(Value(taken.Paid), before - after, "no fee on what the issuer takes");
                        Assert.IsTrue(1000m - after <= 100.0000000000001m, $"{1000m - after} left the maker in all");
                    });
            });
        }

        // An issuer with a rate, a maker with 1000 of its token, and the maker's offer of the largest TakerGets for the total
        // at 0.1 XAH for one.
        private static async Task<(Party Issuer, Party Maker, Party Holder, OfferCreate Offer)> LargestAsync(
            IXahauClient client, QuoteWorld world)
        {
            Party issuer = await world.IssuerAsync();
            Party[] parties = await world.AccountsAsync(2);
            (Party maker, Party holder) = (parties[0], parties[1]);
            await world.IssueAsync(issuer, Rate, "USD", (maker, "1000"), (holder, "1"));

            OfferCreate draft = Offer(maker, Drops(10_000_000), Usd(issuer, "100"));
            XahauMarket market = await XahauMarket.LoadAsync(client, [draft]);
            XahauAmount largest = market.LargestTakerGets(Usd(issuer, Total));
            Assert.IsTrue(largest < draft.TakerGets);
            OfferCreate offer = draft with
            {
                TakerPays = Drops((long)Math.Ceiling(Value(largest) * 100_000)),
                TakerGets = largest,
            };
            return (issuer, maker, holder, offer);
        }

        // Each part that is taken rounds in the sixteenth digit of the balance, which is 1e-12 for those of over a thousand.
        private static void AssertAbout(decimal expected, decimal actual, string what)
            => Assert.IsTrue(Math.Abs(expected - actual) <= 0.00000000002m, $"{what}: expected about {expected}, got {actual}");
    }
}
