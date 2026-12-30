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
    /// <summary>
    /// Crossings of several offers and several transactions in one ledger, whose amounts depend on how the node rounds,
    /// against the stand. The single rules of its arithmetic are in <see cref="TestIQuoteDigits"/>.
    /// </summary>
    [TestClass]
    public class TestIQuoteRounding
    {
        [TestMethod]
        public async Task TestIQuote_SeveralOffersInOneCrossingAndTheRestInTheNext()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                (Party issuer, Party[] makers, Party taker) = await world.TradersAsync(1_002_500_000, 2);
                uint[] made = await world.DoAsync(
                    (makers[0], Offer(makers[0], Drops(3_000_001), Usd(issuer, "7.123456789012345"))),
                    (makers[1], Offer(makers[1], Drops(5_000_003), Usd(issuer, "11.98765432109876"))),
                    (makers[0], Offer(makers[0], Drops(7_000_007), Usd(issuer, "13.33333333333333"))));

                return new QuoteScene(
                    [
                        (taker, Offer(taker, Usd(issuer, "15.00000000000001"), Drops(9_000_000))),
                        (taker, Offer(taker, Usd(issuer, "10.7"), Drops(20_000_000))),
                    ],
                    [
                        // The best offer whole, 5000003 drops, and 3.01234567890125 of the next: 1268632 drops.
                        Expect.Offer(true, Drops(6_268_635),
                            (Id(makers[1], made[1]), XahauOfferChange.Taken),
                            (Id(makers[0], made[0]), XahauOfferChange.TakenInPart)),
                        // The rest of that one, 1731369 drops, and 6.588888889888905 at 7000007 for 13.33333333333333:
                        // 3459171 drops.
                        Expect.Offer(true, Drops(5_190_540),
                            (Id(makers[0], made[0]), XahauOfferChange.Taken),
                            (Id(makers[0], made[2]), XahauOfferChange.TakenInPart)),
                    ],
                    quotes => { });
            });
        }

        [TestMethod]
        public async Task TestIQuote_AnOwnerIsDebitedInSeveralPassesUntilNothingIsLeft()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                (Party issuer, Party[] makers, Party taker) = await world.TradersAsync(1_001_700_000, 2);
                (Party one, Party two) = (makers[0], makers[1]);
                await world.DoAsync((one, Pay(one, issuer, Usd(issuer, "1184.567890123457"))));
                uint[] made = await world.DoAsync(
                    (one, Offer(one, Drops(1_000_001), Usd(issuer, "7.777777777777777"))),
                    (one, Offer(one, Drops(6_283), Usd(issuer, "0.0314159265358979"))),
                    (one, Offer(one, Drops(54_366), Usd(issuer, "0.2718281828459045"))),
                    (one, Offer(one, Drops(9_000_001), Usd(issuer, "39.99999999999999"))),
                    (one, Offer(one, Drops(9_000_001), Usd(issuer, "19.99999999999999"))),
                    (two, Offer(two, Drops(9_900_001), Usd(issuer, "19.99999999999999"))));

                return new QuoteScene(
                    [
                        (taker, Offer(taker, Usd(issuer, "41.23456789012345"), Drops(30_000_000))),
                        (taker, Offer(taker, Usd(issuer, "21.23456789012345"), Drops(15_000_000))),
                    ],
                    [
                        // The three best whole, 1060650 drops, and 33.1535460029638706 of the fourth: 7459549 drops.
                        Expect.Offer(true, Drops(8_520_199),
                            (Id(one, made[0]), XahauOfferChange.Taken),
                            (Id(one, made[1]), XahauOfferChange.Taken),
                            (Id(one, made[2]), XahauOfferChange.Taken),
                            (Id(one, made[3]), XahauOfferChange.TakenInPart)),
                        // The rest of the fourth, 1540452 drops. At 1.0017 the owner then has 1.834122367607316 to give,
                        // which empties the fifth for 825355 drops, rounded down since what the owner has limits it, and
                        // 12.553991525480015 of the other owner's cost 6214227.
                        Expect.Offer(true, Drops(8_580_034),
                            (Id(one, made[3]), XahauOfferChange.Taken),
                            (Id(one, made[4]), XahauOfferChange.Unfunded),
                            (Id(two, made[5]), XahauOfferChange.TakenInPart)),
                    ],
                    quotes =>
                    {
                        XahauQuotedLine[] lines = quotes
                            .SelectMany(quote => quote.Lines)
                            .Where(line => line.Account == one.Address || line.Peer == one.Address)
                            .ToArray();
                        Assert.IsTrue(lines.Length > 0);
                        Assert.AreEqual(0m, Value(lines[^1].SeenBy(one.Address).Balance), "nothing is left");
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_TokenAgainstTokenDirectlyAndThroughXah()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(4);
                (Party m0, Party m1, Party m2, Party taker) = (parties[0], parties[1], parties[2], parties[3]);
                await world.IssueAsync(issuer, 1_002_000_000, "USD",
                    (m0, Held), (m1, Held), (m2, Held), (taker, Held));
                await world.IssueAsync(issuer, 0, "EUR", (m0, Held), (m1, Held), (m2, Held), (taker, Held));
                uint[] made = await world.DoAsync(
                    (m0, Offer(m0, Usd(issuer, "10.1"), Eur(issuer, "9.777777777777777"))),
                    (m0, Offer(m0, Usd(issuer, "10.7"), Eur(issuer, "9.777777777777777"))),
                    (m0, Offer(m0, Drops(3_000_001), Eur(issuer, "9.1"))),
                    (m1, Offer(m1, Usd(issuer, "3.333333333333333"), Drops(1_000_003))),
                    (m1, Offer(m1, Usd(issuer, "30.33333333333333"), Drops(8_800_000))),
                    (m2, Offer(m2, Drops(1_000_001), Eur(issuer, "3.222222222222222"))));

                return new QuoteScene(
                    [
                        (taker, Offer(taker, Eur(issuer, "21.01234567890123"), Usd(issuer, "25"))),
                        (taker, Offer(taker, Eur(issuer, "9"), Usd(issuer, "11.5"), OfferCreateFlags.tfSell)),
                    ],
                    // By price: the direct offer at 10.1, the bridge of the offer of 1000001 drops, the direct offer at 10.7,
                    // then what is left of it before the bridges at 1.0989 and more.
                    [
                        // 10.1, then 3.333326666686667 for the 1000001 drops that buy 3.222222222222222 EUR, then
                        // 8.768055555433962 for the 8.012345678901231 EUR still missing: 22.201382222120629 in all, and
                        // 0.2 % on it: 22.24578498656488, of which the balance of over 1000 keeps twelve decimals.
                        Expect.Offer(true, Usd(issuer, "22.245784986564"),
                            (Id(m0, made[0]), XahauOfferChange.Taken),
                            (Id(m2, made[5]), XahauOfferChange.Taken),
                            (Id(m1, made[3]), XahauOfferChange.TakenInPart),
                            (Id(m0, made[1]), XahauOfferChange.TakenInPart)),
                        // All of the 11.5 is sold, and 0.2 % with it, in three parts: the 1.931944444566038 and the
                        // 0.000006666646666 that are left of the two offers, and 9.568048888787296 for the third. Each
                        // part with its fee is taken off a balance of over 1000, which keeps twelve decimals:
                        // 1.935808333455 + 0.000006679979 + 9.587184986564, and not 11.523.
                        Expect.Offer(true, Usd(issuer, "11.522999999998"),
                            (Id(m0, made[1]), XahauOfferChange.Taken),
                            (Id(m1, made[3]), XahauOfferChange.Taken),
                            (Id(m1, made[4]), XahauOfferChange.TakenInPart),
                            (Id(m0, made[2]), XahauOfferChange.TakenInPart)),
                    ],
                    quotes =>
                    {
                        XahauQuotedOffer[] taken = quotes.SelectMany(quote => quote.Offers).ToArray();
                        Assert.IsTrue(taken.Any(offer => offer.Received.IsNative), "a leg into XAH");
                        Assert.IsTrue(taken.Any(offer => offer.Paid.IsNative), "a leg out of XAH");
                        Assert.IsTrue(
                            taken.Any(offer => !offer.Paid.IsNative && !offer.Received.IsNative), "the direct book");
                        Assert.IsTrue(taken.Count(offer => offer.Owner == m0.Address) >= 2, "one owner at several prices");
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_PlaceCrossWhatWasPlacedAndCrossBack()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                (Party issuer, _, Party taker) = await world.TradersAsync(1_002_000_000, 0);
                uint next = await world.SequenceAsync(taker);
                return new QuoteScene(
                    [
                        (taker, Offer(taker, Usd(issuer, "10.10101010101010"), Drops(7_000_001))),
                        (taker, Offer(taker, Drops(3_000_000), Usd(issuer, "9.090909090909091"))),
                        (taker, Offer(taker, Usd(issuer, "1"), Drops(333_333))),
                    ],
                    [
                        Expect.Offer(false, Drops(7_000_001)),
                        // 9.090909090909091 at 1.002, rounded up.
                        Expect.Offer(false, Usd(issuer, "9.10909090909091"), (Id(taker, next), XahauOfferChange.SelfCrossed)),
                        Expect.Offer(false, Drops(333_333), (Id(taker, next + 1), XahauOfferChange.SelfCrossed)),
                    ],
                    quotes => { });
            });
        }
    }
}
