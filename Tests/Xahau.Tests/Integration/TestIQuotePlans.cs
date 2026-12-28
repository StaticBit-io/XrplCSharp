using System;
using System.Text.Json.Nodes;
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
    /// Plans of several transactions in one ledger, against the stand: what a <c>tec</c> leaves for the next one, and
    /// transactions that rest on what the earlier ones did. Plans of two senders that place and take are in
    /// <see cref="TestIQuoteSenders"/>.
    /// </summary>
    [TestClass]
    public class TestIQuotePlans
    {
        [TestMethod]
        public async Task TestIQuote_ATecLeavesTheOffersThatATecKilledRemoves()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(5);
                (Party unfunded, Party expiring, Party maker, Party taker, Party destination) =
                    (parties[0], parties[1], parties[2], parties[3], parties[4]);
                await world.IssueAsync(issuer, 0, "USD",
                    (unfunded, "5"), (expiring, "5"), (maker, "5.123456789012345"), (taker, Held), (destination, "1"));

                uint expiration = await CloseTimeAsync() + 25;
                // By price: 400000, 450000, just below 500000 and just below 600000 drops for one.
                uint[] made = await world.DoAsync(
                    (unfunded, Offer(unfunded, Drops(2_000_000), Usd(issuer, "5"))),
                    (expiring, Offer(expiring, Drops(2_250_000), Usd(issuer, "5")) with { Expiration = expiration }),
                    (maker, Offer(maker, Drops(1_999_999), Usd(issuer, "4.000000000000007"))),
                    (taker, Offer(taker, Drops(1_799_999), Usd(issuer, "3"))));
                await world.DoAsync((unfunded, Pay(unfunded, issuer, Usd(issuer, "5"))));
                await ClosedAsync(expiration);
                string gone = Id(unfunded, made[0]), expired = Id(expiring, made[1]), live = Id(maker, made[2]),
                    own = Id(taker, made[3]);

                return new QuoteScene(
                    [
                        // Only 7 of the 10 can be had: an ordinary tec, which removes nothing.
                        (taker, Pay(taker, destination, Usd(issuer, "10")) with { SendMax = Drops(6_000_000) }),
                        // The sender has no GBP, so preclaim refuses it and it cancels nothing.
                        (taker, Offer(taker, Drops(1_000_000), Token("GBP", issuer, "1"))
                            with { OfferSequence = made[3] }),
                        // It asks for 10 at 500000 and is killed. That removes what it found unfunded and expired, and
                        // neither cancels the named offer nor keeps what it took.
                        (taker, Offer(taker, Usd(issuer, "10"), Drops(5_000_000), OfferCreateFlags.tfFillOrKill)
                            with { OfferSequence = made[3] }),
                        // What is left: the maker's offer, and the sender's own, which it comes to and removes. Before what
                        // it gets is added to the 1234.567890123457 it holds, its digits past the twelfth decimal are cut.
                        (taker, Offer(taker, Usd(issuer, "6.000000000000001"), Drops(3_600_000),
                            OfferCreateFlags.tfImmediateOrCancel)),
                    ],
                    [
                        Expect.Payment(null),
                        Expect.Offer(null, null),
                        Expect.Offer(null, null,
                            (gone, XahauOfferChange.Unfunded), (expired, XahauOfferChange.Expired)),
                        Expect.Offer(false, Drops(1_999_999),
                            (live, XahauOfferChange.Taken), (own, XahauOfferChange.SelfCrossed)),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual("tecPATH_PARTIAL", quotes[0].EngineResult);
                        Assert.AreEqual("tecUNFUNDED_OFFER", quotes[1].EngineResult);
                        Assert.AreEqual("tecKILLED", quotes[2].EngineResult);
                        // The maker gives 4.000000000000007, of which the taker's line keeps 4.
                        Assert.AreEqual(Usd(issuer, "4"), quotes[3].Received);
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_TheSecondSellsWhatTheFirstBoughtAndTheThirdReplacesWhatItPlaced()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party taker) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 1_002_500_000, "USD", (maker, "100"));
                await world.IssueAsync(issuer, 0, "EUR", (maker, "100"), (taker, "1"));
                // The taker holds no USD until it buys some.
                await world.DoAsync((taker, Trust(taker, "USD", issuer)));
                uint[] made = await world.DoAsync(
                    (maker, Offer(maker, Drops(3_000_001), Usd(issuer, "7.123456789012345"))),
                    (maker, Offer(maker, Usd(issuer, "11.98765432109876"), Eur(issuer, "9.000000000000007"))));
                uint sequence = await world.SequenceAsync(taker);
                string placed = Id(taker, sequence);

                return new QuoteScene(
                    [
                        // It takes the maker's offer whole and places the rest, at 500000 drops for one.
                        (taker, Offer(taker, Usd(issuer, "9.000000000000001"), Drops(4_500_000))),
                        // It sells 5 of the USD it has just got, and the issuer takes 0.25 % on top.
                        (taker, Offer(taker, Eur(issuer, "3"), Usd(issuer, "5"),
                            OfferCreateFlags.tfImmediateOrCancel | OfferCreateFlags.tfSell)),
                        // It replaces what the first one placed.
                        (taker, Offer(taker, Usd(issuer, "1.500000000000001"), Drops(700_000))
                            with { OfferSequence = sequence }),
                    ],
                    [
                        // 3000001 drops, and 1.876543210987656 left to buy at 4500000 for 9.000000000000001, rounded up:
                        // 938272 drops.
                        Expect.Offer(false, Drops(3_938_273), (Id(maker, made[0]), XahauOfferChange.Taken)),
                        Expect.Offer(true, Usd(issuer, "5.0125"), (Id(maker, made[1]), XahauOfferChange.TakenInPart)),
                        Expect.Offer(false, Drops(700_000), (placed, XahauOfferChange.Cancelled)),
                    ],
                    quotes => Assert.AreEqual(placed, ((XahauOfferQuote)quotes[0]).Placed!.OfferId, ignoreCase: true));
            });
        }

        // Program 2 of the guide as a plan: two offers of one's own are replaced in one ledger.
        [TestMethod]
        [DataRow(false, DisplayName = "both old offers are there")]
        [DataRow(true, DisplayName = "one was taken meanwhile")]
        public async Task TestIQuote_TwoOffersAreReplaced(bool isTaken)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party taker) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "100"), (taker, "1"));
                uint[] old = await world.DoAsync(
                    (maker, Offer(maker, Usd(issuer, "1"), Drops(400_000))),
                    (maker, Offer(maker, Drops(600_000), Usd(issuer, "1"))));
                string bid = Id(maker, old[0]), ask = Id(maker, old[1]);

                (Party, XahauTransaction)[] replace =
                [
                    (maker, Offer(maker, Usd(issuer, "1"), Drops(410_000)) with { OfferSequence = old[0] }),
                    (maker, Offer(maker, Drops(590_000), Usd(issuer, "1")) with { OfferSequence = old[1] }),
                ];
                Expect bidReplaced = Expect.Offer(false, Drops(410_000), (bid, XahauOfferChange.Cancelled));
                // In the same ledger and before them another account takes the old offer to sell.
                return isTaken
                    ? new QuoteScene(
                        [(taker, Offer(taker, Usd(issuer, "1"), Drops(600_000))), .. replace],
                        [
                            Expect.Offer(true, Drops(600_000), (ask, XahauOfferChange.Taken)),
                            bidReplaced,
                            // There is nothing left to cancel, which is no error.
                            Expect.Offer(false, Usd(issuer, "1")),
                        ],
                        quotes => Assert.IsNotNull(((XahauOfferQuote)quotes[2]).Placed))
                    : new QuoteScene(
                        replace,
                        [bidReplaced, Expect.Offer(false, Usd(issuer, "1"), (ask, XahauOfferChange.Cancelled))],
                        quotes => Assert.IsNotNull(((XahauOfferQuote)quotes[1]).Placed));
            });
        }

        // The close time of the validated ledger, which is the parent's close time of the next one.
        private static async Task<uint> CloseTimeAsync()
        {
            JsonObject answer = await XahauStand.CallAsync("ledger", new JsonObject { ["ledger_index"] = "validated" });
            return answer["ledger"]!["close_time"]!.GetValue<uint>();
        }

        // Until a ledger has closed at or after this time: from then on an offer that ends then is expired.
        private static async Task ClosedAsync(uint time)
        {
            DateTimeOffset deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(90);
            while (await CloseTimeAsync() < time)
            {
                Assert.IsTrue(DateTimeOffset.UtcNow < deadline, $"No ledger closed at {time} within 90 s.");
                await Task.Delay(500);
            }
        }
    }
}
