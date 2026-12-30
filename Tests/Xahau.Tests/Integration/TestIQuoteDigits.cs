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
                uint[] made = await world.DoAsync(
                    (maker, Offer(maker, Drops(2_000_000), Usd(issuer, "1.999999999999999"))));

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, "1.999999999999999"), Drops(2_000_000)))],
                    [Expect.Offer(true, Drops(2_000_000), (Id(maker, made[0]), XahauOfferChange.Taken))],
                    quotes =>
                    {
                        Assert.AreEqual(999_999_999_999_999m, Line(quotes[0], maker, issuer).After);
                        Assert.AreEqual(1_000_000_000_000_001m, Line(quotes[0], taker, issuer).After);
                    });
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
                uint[] made = await world.DoAsync(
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
                    [
                        Expect.Offer(true, Drops(1), (Id(ten, made[0]), XahauOfferChange.Taken)),
                        Expect.Offer(false, Drops(10), (Id(ten, made[1]), XahauOfferChange.Taken)),
                        Expect.Offer(true, Drops(1_000_000), (Id(eleven, made[2]), XahauOfferChange.Taken)),
                        Expect.Payment(true),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual(Drops(1), quotes[0].Spent);
                        Assert.AreEqual(0.000000000011m, Line(quotes[2], eleven, issuer, "EUR").After);
                    });
            });
        }

        // 100 less a lock of 30.00000000000001 is 70 in 16 digits, and what spends all of it would leave the line with
        // 30, less than the lock: the node refuses that after its engine, and the library does not quote it.
        [TestMethod]
        public async Task TestIQuote_ALockThatASumOfSixteenDigitsCutsIsRefusedByBoth()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);
            Party issuer = await world.IssuerAsync();
            Party[] parties = await world.AccountsAsync(2);
            (Party maker, Party sender) = (parties[0], parties[1]);
            await world.IssueAsync(issuer, 0, "USD", (maker, "1"), (sender, "100"));
            await world.DoAsync(
                (maker, Offer(maker, Usd(issuer, "90"), Drops(9_000_000))),
                (sender, new EscrowCreate
                {
                    Account = sender.Address,
                    Destination = maker.Address,
                    Amount = Usd(issuer, "30.00000000000001"),
                    FinishAfter = await LedgerClock.NowAsync() + 3600,
                }));
            OfferCreate sell = Offer(
                sender, Drops(1), Usd(issuer, "100"),
                OfferCreateFlags.tfSell | OfferCreateFlags.tfImmediateOrCancel);

            XahauMarket market = await XahauMarket.LoadAsync(client, [sell]);
            XahauQuoteUnsupportedException refused = Assert.ThrowsExactly<XahauQuoteUnsupportedException>(
                () => market.Quote(sell with
                {
                    Fee = Drops(FeeDrops), Sequence = market.NextSequence(sender.Address), NetworkId = NetworkId,
                }));
            StringAssert.Contains(refused.Message, "a line would hold less than is locked on it");

            Assert.AreEqual("tecINVARIANT_FAILED", await world.ResultAsync(sender, sell));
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
                uint[] made = await world.DoAsync(
                    (maker, Offer(maker, Drops(1_000_000), Usd(issuer, "999.99999999999"))));

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, "999.99999999999"), Drops(1_000_000)))],
                    [Expect.Offer(true, Drops(1_000_000), (Id(maker, made[0]), XahauOfferChange.Taken))],
                    quotes => Assert.AreEqual(0m, Line(quotes[0], maker, issuer).After));
            });
        }
    }
}
