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
    /// The rules by which the node rounds token amounts, against the stand. Its arithmetic is the old one, without
    /// <c>fixUniversalNumber</c>: digits past the sixteenth are cut and not rounded, a sum is aligned to the larger
    /// exponent before it is added, and one of 10 units or less becomes zero.
    /// </summary>
    [TestClass]
    public class TestIQuoteDigits
    {
        [TestMethod]
        public async Task TestIQuote_TheStandHasTheOldArithmetic()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);
            Party[] parties = await world.AccountsAsync(2);
            XahauMarket market = await XahauMarket.LoadAsync(client, [Pay(parties[0], parties[1], Drops(1))]);

            Assert.IsTrue(market.Rules.Enabled.Count > 0);
            Assert.IsFalse(market.Rules.Enabled.Any(amendment => amendment.Name == "fixUniversalNumber"));
        }

        // The balances are 10^15, whose last digit counts units: of 1.999999999999999 that is added or taken off, one unit
        // is kept, before the sum.
        [TestMethod]
        public async Task TestIQuote_DigitsPastTheSixteenthAreCutBeforeASum()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party taker) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "1000000000000000"), (taker, "1000000000000000"));
                await world.DoAsync((maker, Offer(maker, Drops(2_000_000), Usd(issuer, "1.999999999999999"))));

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, "1.999999999999999"), Drops(2_000_000)))],
                    Unreserved(quotes =>
                    {
                        Assert.AreEqual(999_999_999_999_999m, Line(quotes[0], maker, issuer).After);
                        Assert.AreEqual(1_000_000_000_000_001m, Line(quotes[0], taker, issuer).After);
                    }));
            });
        }

        // An offer that sells for one drop and one that sells for ten; and, in the book of another token, an owner of 1000
        // that is left with 11 units of the sixteenth digit, which stays.
        [TestMethod]
        public async Task TestIQuote_OffersOfOneAndTenDropsAndAnOwnerLeftWithElevenUnits()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party ten, Party eleven, Party taker) = (parties[0], parties[1], parties[2]);
                await world.IssueAsync(issuer, 0, "USD", (ten, "1000"), (taker, "1"));
                await world.IssueAsync(issuer, 0, "EUR", (eleven, "1000"), (taker, "1"));
                await world.DoAsync(
                    (ten, Offer(ten, Drops(1), Usd(issuer, "0.000001234567890123456"))),
                    (ten, Offer(ten, Drops(10), Usd(issuer, "0.000009876543210987654"))),
                    (eleven, Offer(eleven, Drops(1_000_000), Eur(issuer, "999.999999999989"))));

                return new QuoteScene(
                    [
                        // One drop: the offer of one drop alone.
                        (taker, Offer(taker, Usd(issuer, "0.000001234567890123456"), Drops(1),
                            OfferCreateFlags.tfImmediateOrCancel)),
                        (taker, Offer(taker, Usd(issuer, "0.00002"), Drops(30), OfferCreateFlags.tfImmediateOrCancel)),
                        (taker, Offer(taker, Eur(issuer, "999.999999999989"), Drops(1_000_000),
                            OfferCreateFlags.tfImmediateOrCancel)),
                        (taker, Pay(taker, issuer, Eur(issuer, "1"))),
                    ],
                    Unreserved(quotes =>
                    {
                        Assert.AreEqual(Drops(1), quotes[0].Spent);
                        Assert.AreEqual(1, quotes[0].Offers.Count);
                        XahauQuotedOffer? whole = quotes[1].Offers.FirstOrDefault(offer => offer.Received == Drops(10));
                        Assert.IsNotNull(whole, string.Join(", ", quotes[1].Offers));
                        Assert.AreEqual(XahauOfferChange.Taken, whole.Change);
                        Assert.AreEqual(0.000000000011m, Line(quotes[2], eleven, issuer, "EUR").After);
                    }));
            });
        }

        [TestMethod]
        public async Task TestIQuote_AnOwnerLeftWithTenUnitsHasNothing()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party taker) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "1000"), (taker, "1"));
                await world.DoAsync((maker, Offer(maker, Drops(1_000_000), Usd(issuer, "999.99999999999"))));

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, "999.99999999999"), Drops(1_000_000)))],
                    Unreserved(quotes =>
                    {
                        Assert.AreEqual(XahauOfferChange.Taken, quotes[0].Offers.Single().Change);
                        Assert.AreEqual(0m, Line(quotes[0], maker, issuer).After);
                    }));
            });
        }
    }
}
