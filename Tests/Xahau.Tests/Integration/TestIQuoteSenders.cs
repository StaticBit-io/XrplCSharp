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
    /// Plans of two senders, against the stand. The node orders them by a hash, so a case can take several attempts to land in
    /// its order; they are apart from the other classes for the time that costs.
    /// </summary>
    [TestClass]
    public class TestIQuoteSenders
    {
        [TestMethod]
        public async Task TestIQuote_TwoSendersOnOneBook()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                (Party issuer, Party[] makers, Party taker) = await world.TradersAsync(1_002_500_000, 2);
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
        public async Task TestIQuote_OneAccountPlacesAndAnotherTakes()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                (Party issuer, Party[] makers, _) = await world.TradersAsync(1_002_000_000, 2);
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
    }
}
