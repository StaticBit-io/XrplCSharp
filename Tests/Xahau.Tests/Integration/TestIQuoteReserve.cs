using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Transactions;
using Xahau.Quotes;

using static Xahau.Tests.Integration.QuoteStand;
using static Xahau.Tests.Integration.QuoteWorld;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// Quotes that the fee and the reserve decide, against the stand. The stand has a reserve of 1 XAH and 0.2 XAH for each
    /// object, and the fee here is 1000 drops.
    /// </summary>
    [TestClass]
    public class TestIQuoteReserve
    {
        /// <summary>What the offers of these cases sell for USD.</summary>
        private const long Sold = 1_000_000;

        [TestMethod]
        [DataRow(-1, "999999", "1.999998", false, DisplayName = "one drop less")]
        [DataRow(0, "1000000", "2", true, DisplayName = "exactly")]
        [DataRow(1, "1000000", "2", true, DisplayName = "one drop more")]
        public async Task TestIQuote_AnOfferSpendsTheXahAboveTheFeeAndTheReserve(
            int extra, string spent, string received, bool isFilled)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party maker, Party taker, Party sink) = (parties[0], parties[1], parties[2]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "100"), (taker, "1"));
                // 500000 drops for one.
                uint made = (await world.DoAsync((maker, Offer(maker, Drops(4_000_000), Usd(issuer, "8")))))[0];
                // The taker owns its line.
                await world.LeaveAsync(taker, FeeDrops + Reserve(1) + Sold + extra, sink);

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, "2"), Drops(Sold), OfferCreateFlags.tfImmediateOrCancel))],
                    [Expect.Offer(isFilled, Drops(long.Parse(spent)), (Id(maker, made), XahauOfferChange.TakenInPart))],
                    quotes =>
                    {
                        Assert.AreEqual(Drops(long.Parse(spent)), quotes[0].Spent);
                        Assert.AreEqual(Usd(issuer, received), quotes[0].Received);
                    });
            });
        }

        [TestMethod]
        [DataRow(-1, "tecINSUF_RESERVE_OFFER", DisplayName = "one drop less")]
        [DataRow(0, "tesSUCCESS", DisplayName = "exactly")]
        [DataRow(1, "tesSUCCESS", DisplayName = "one drop more")]
        public async Task TestIQuote_PlacingAnOfferCountsTheBalanceBeforeTheFee(int extra, string code)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party sender, Party sink) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 0, "USD", (sender, "1"));
                // The reserve for the line and for the offer, before the fee: after it the balance is below.
                await world.LeaveAsync(sender, Reserve(2) + extra, sink);
                bool isPlaced = code == "tesSUCCESS";

                return new QuoteScene(
                    [(sender, Offer(sender, Usd(issuer, "1"), Drops(100_000)))],
                    [Expect.Offer(isPlaced ? false : null, isPlaced ? Drops(100_000) : null)],
                    quotes =>
                    {
                        Assert.AreEqual(code, quotes[0].EngineResult);
                        Assert.AreEqual(isPlaced, ((XahauOfferQuote)quotes[0]).Placed is not null);
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_ALineThatTheCrossingMakesCountsForWhatIsLeftToSpend()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party maker, Party taker, Party sink) = (parties[0], parties[1], parties[2]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "100"));
                // The taker has a line of another token and none for USD.
                await world.IssueAsync(issuer, 0, "EUR", (taker, "1"));
                uint made = (await world.DoAsync((maker, Offer(maker, Drops(250_000), Usd(issuer, "0.5")))))[0];
                // One drop short of the reserve for two lines and an offer.
                await world.LeaveAsync(taker, Reserve(3) - 1, sink);

                return new QuoteScene(
                    // It takes the 0.5 there is for 250000 drops and would place the rest. With the new line what is left,
                    // 1348999 drops, is below the reserve of two lines: nothing of the rest is funded.
                    [(taker, Offer(taker, Usd(issuer, "4"), Drops(2_000_000)))],
                    [Expect.Offer(false, Drops(250_000), (Id(maker, made), XahauOfferChange.Taken))],
                    quotes =>
                    {
                        Assert.IsNull(((XahauOfferQuote)quotes[0]).Placed, "nothing is placed");
                        Assert.AreEqual(2u, quotes[0].Accounts.Single(one => one.Account == taker.Address).OwnerCount);
                    });
            });
        }

        [TestMethod]
        [DataRow(-1, false, "100000", DisplayName = "one drop short of the reserve for the rest")]
        [DataRow(0, true, "2000000", DisplayName = "the reserve for the rest")]
        public async Task TestIQuote_PlacingTheRestOfAnOfferCountsTheLineThatItsCrossingMade(
            int extra, bool isPlaced, string forecast)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party maker, Party taker, Party sink) = (parties[0], parties[1], parties[2]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "100"));
                await world.IssueAsync(issuer, 0, "EUR", (taker, "1"));
                uint made = (await world.DoAsync((maker, Offer(maker, Drops(100_000), Usd(issuer, "0.2")))))[0];
                // The reserve for two lines and an offer. What is left after taking for 100000 drops, 1498999 or one more, is
                // above the reserve of the two lines, so the rest is funded and only the reserve for placing decides.
                await world.LeaveAsync(taker, Reserve(3) + extra, sink);

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, "4"), Drops(2_000_000)))],
                    [Expect.Offer(false, Drops(long.Parse(forecast)), (Id(maker, made), XahauOfferChange.Taken))],
                    quotes => Assert.AreEqual(isPlaced, ((XahauOfferQuote)quotes[0]).Placed is not null));
            });
        }

        [TestMethod]
        public async Task TestIQuote_AFeeAboveTheBalanceIsNotApplied()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await NotAppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party sender = (await world.AccountsAsync(1))[0];
                await world.IssueAsync(issuer, 0, "USD", (sender, "10"));
                return new QuoteScene(
                    // The account has 50 XAH.
                    [(sender, Offer(sender, Drops(1_000_000), Usd(issuer, "1")) with { Fee = Drops(60_000_000) })],
                    [Expect.Offer(null, null)],
                    quotes => { });
            }, "terINSUF_FEE_B");
        }
    }
}
