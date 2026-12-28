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
                (Party issuer, Party[] makers, Party taker) = await TradersAsync(world, 1_002_500_000, 2);
                await world.DoAsync(
                    (makers[0], Offer(makers[0], Drops(3_000_001), Usd(issuer, "7.123456789012345"))),
                    (makers[1], Offer(makers[1], Drops(5_000_003), Usd(issuer, "11.98765432109876"))),
                    (makers[0], Offer(makers[0], Drops(7_000_007), Usd(issuer, "13.33333333333333"))));

                return new QuoteScene(
                    [
                        (taker, Offer(taker, Usd(issuer, "15.00000000000001"), Drops(9_000_000))),
                        (taker, Offer(taker, Usd(issuer, "10.7"), Drops(20_000_000))),
                    ],
                    Unreserved(quotes =>
                    {
                        Assert.AreEqual(2, quotes[0].Offers.Count);
                        XahauQuotedOffer left = quotes[0].Offers.Single(offer => offer.Change == XahauOfferChange.TakenInPart);
                        Assert.IsTrue(quotes[1].Offers.Any(offer => offer.OfferId == left.OfferId));
                        Assert.IsTrue(quotes[1].Offers.Count >= 2);
                    }));
            });
        }

        [TestMethod]
        public async Task TestIQuote_TwoSendersOnOneBook()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                (Party issuer, Party[] makers, Party taker) = await TradersAsync(world, 1_002_500_000, 2);
                await world.DoAsync(
                    (makers[0], Offer(makers[0], Drops(3_000_001), Usd(issuer, "7.123456789012345"))),
                    (makers[0], Offer(makers[0], Drops(7_000_007), Usd(issuer, "13.33333333333333"))));

                return new QuoteScene(
                    [
                        (taker, Offer(taker, Drops(1_000_003), Usd(issuer, "3.3"))),
                        (makers[1], Offer(makers[1], Usd(issuer, "2.2222222222222"), Drops(1_700_000))),
                    ],
                    Unreserved(quotes =>
                    {
                        // The first only places; the second takes of the book that was there before it.
                        Assert.IsNotNull(((XahauOfferQuote)quotes[0]).Placed);
                        Assert.AreEqual(XahauOfferChange.TakenInPart, quotes[1].Offers.Single().Change);
                    }));
            });
        }

        [TestMethod]
        public async Task TestIQuote_AnOwnerIsDebitedInSeveralPassesUntilNothingIsLeft()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                (Party issuer, Party[] makers, Party taker) = await TradersAsync(world, 1_001_700_000, 2);
                (Party one, Party two) = (makers[0], makers[1]);
                await world.DoAsync((one, Pay(one, issuer, Usd(issuer, "1184.567890123457"))));
                await world.DoAsync(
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
                    Unreserved(quotes =>
                    {
                        XahauQuotedLine[] lines = quotes
                            .SelectMany(quote => quote.Lines)
                            .Where(line => line.Account == one.Address || line.Peer == one.Address)
                            .ToArray();
                        Assert.IsTrue(lines.Length > 0);
                        Assert.AreEqual(0m, Value(lines[^1].SeenBy(one.Address).Balance), "nothing is left");
                        Assert.IsTrue(quotes.SelectMany(quote => quote.Offers)
                            .Any(offer => offer.Change == XahauOfferChange.Unfunded));
                    }));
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
                await world.DoAsync(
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
                    Unreserved(quotes =>
                    {
                        XahauQuotedOffer[] taken = quotes.SelectMany(quote => quote.Offers).ToArray();
                        Assert.IsTrue(taken.Any(offer => offer.Received.IsNative), "a leg into XAH");
                        Assert.IsTrue(taken.Any(offer => offer.Paid.IsNative), "a leg out of XAH");
                        Assert.IsTrue(
                            taken.Any(offer => !offer.Paid.IsNative && !offer.Received.IsNative), "the direct book");
                        Assert.IsTrue(taken.Count(offer => offer.Owner == m0.Address) >= 2, "one owner at several prices");
                    }));
            });
        }

        [TestMethod]
        public async Task TestIQuote_PlaceCrossWhatWasPlacedAndCrossBack()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                (Party issuer, _, Party taker) = await TradersAsync(world, 1_002_000_000, 0);
                return new QuoteScene(
                    [
                        (taker, Offer(taker, Usd(issuer, "10.10101010101010"), Drops(7_000_001))),
                        (taker, Offer(taker, Drops(3_000_000), Usd(issuer, "9.090909090909091"))),
                        (taker, Offer(taker, Usd(issuer, "1"), Drops(333_333))),
                    ],
                    Unreserved(quotes =>
                    {
                        string placed = ((XahauOfferQuote)quotes[0]).Placed!.OfferId;
                        XahauQuotedOffer own = quotes[1].Offers.Single();
                        Assert.AreEqual(placed, own.OfferId);
                        Assert.AreEqual(XahauOfferChange.SelfCrossed, own.Change);
                        Assert.AreEqual(XahauOfferChange.SelfCrossed, quotes[2].Offers.Single().Change);
                    }));
            });
        }

        [TestMethod]
        public async Task TestIQuote_OneAccountPlacesAndAnotherTakes()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                (Party issuer, Party[] makers, _) = await TradersAsync(world, 1_002_000_000, 2);
                return new QuoteScene(
                    [
                        (makers[0], Offer(makers[0], Drops(1_234_567), Usd(issuer, "4.321"))),
                        (makers[1], Offer(makers[1], Usd(issuer, "4"), Drops(1_300_000))),
                    ],
                    Unreserved(quotes =>
                    {
                        XahauQuotedOffer taken = quotes[1].Offers.Single();
                        Assert.AreEqual(((XahauOfferQuote)quotes[0]).Placed!.OfferId, taken.OfferId);
                        Assert.AreEqual(XahauOfferChange.TakenInPart, taken.Change);
                    }));
            });
        }

        private const string Held = "1234.567890123457";

        // An issuer, makers and a taker, each with 1234.567890123457 USD.
        private static async Task<(Party Issuer, Party[] Makers, Party Taker)> TradersAsync(
            QuoteWorld world, uint rate, int makers)
        {
            Party issuer = await world.IssuerAsync();
            Party[] parties = await world.AccountsAsync(makers + 1);
            await world.IssueAsync(issuer, rate, "USD", parties.Select(party => (party, Held)).ToArray());
            return (issuer, parties[..makers], parties[makers]);
        }
    }
}
