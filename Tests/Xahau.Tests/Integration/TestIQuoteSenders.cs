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
                uint[] made = await world.DoAsync(
                    (makers[0], Offer(makers[0], Drops(3_000_001), Usd(issuer, "7.123456789012345"))),
                    (makers[0], Offer(makers[0], Drops(7_000_007), Usd(issuer, "13.33333333333333"))));

                return new QuoteScene(
                    [
                        // It asks 909091 drops for one, which the second does not pay.
                        (taker, Offer(taker, Drops(3_000_000), Usd(issuer, "3.3"))),
                        (makers[1], Offer(makers[1], Usd(issuer, "2.2222222222222"), Drops(1_700_000))),
                    ],
                    // The first only places; the second takes of the book that was there before it.
                    [
                        // 3.3 at 1.0025.
                        Expect.Offer(false, Usd(issuer, "3.30825")),
                        // 2.2222222222222 at 3000001 for 7.123456789012345, rounded up.
                        Expect.Offer(true, Drops(935_876), (Id(makers[0], made[0]), XahauOfferChange.TakenInPart)),
                    ],
                    quotes => Assert.IsNotNull(((XahauOfferQuote)quotes[0]).Placed));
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
                string placed = Id(makers[0], await world.SequenceAsync(makers[0]));
                return new QuoteScene(
                    [
                        (makers[0], Offer(makers[0], Drops(1_234_567), Usd(issuer, "4.321"))),
                        (makers[1], Offer(makers[1], Usd(issuer, "4"), Drops(1_300_000))),
                    ],
                    [
                        // 4.321 at 1.002.
                        Expect.Offer(false, Usd(issuer, "4.329642")),
                        // 4 at 1234567 for 4.321, rounded up.
                        Expect.Offer(true, Drops(1_142_854), (placed, XahauOfferChange.TakenInPart)),
                    ],
                    quotes => { });
            });
        }
    }
}
