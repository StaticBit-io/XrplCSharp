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
                    (unfunded, "5"), (expiring, "5"), (maker, "4"), (taker, "3"), (destination, "1"));

                uint expiration = await CloseTimeAsync() + 25;
                // By price: 400000, 450000, 500000 and 600000 drops for one.
                uint[] made = await world.DoAsync(
                    (unfunded, Offer(unfunded, Drops(2_000_000), Usd(issuer, "5"))),
                    (expiring, Offer(expiring, Drops(2_250_000), Usd(issuer, "5")) with { Expiration = expiration }),
                    (maker, Offer(maker, Drops(2_000_000), Usd(issuer, "4"))),
                    (taker, Offer(taker, Drops(1_800_000), Usd(issuer, "3"))));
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
                        // What is left: the maker's 4 USD, and the sender's own offer, which it comes to and removes.
                        (taker, Offer(taker, Usd(issuer, "6"), Drops(3_600_000), OfferCreateFlags.tfImmediateOrCancel)),
                    ],
                    [
                        Expect.Payment(null),
                        Expect.Offer(null, null),
                        Expect.Offer(null, null,
                            (gone, XahauOfferChange.Unfunded), (expired, XahauOfferChange.Expired)),
                        Expect.Offer(false, Drops(2_000_000),
                            (live, XahauOfferChange.Taken), (own, XahauOfferChange.SelfCrossed)),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual("tecPATH_PARTIAL", quotes[0].EngineResult);
                        Assert.AreEqual("tecUNFUNDED_OFFER", quotes[1].EngineResult);
                        Assert.AreEqual("tecKILLED", quotes[2].EngineResult);
                        Assert.AreEqual(Usd(issuer, "4"), quotes[3].Received);
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_ThreeTransactionsOfOneSenderEachOnTheOneBefore()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party taker) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "100"), (taker, "100"));
                uint made = (await world.DoAsync((maker, Offer(maker, Drops(4_000_000), Usd(issuer, "8")))))[0];
                uint sequence = await world.SequenceAsync(taker);
                string placed = Id(taker, sequence);

                return new QuoteScene(
                    [
                        // It sells at 1000000 drops for one, above everything, so it is only placed.
                        (taker, Offer(taker, Drops(2_000_000), Usd(issuer, "2"))),
                        (taker, Offer(taker, Usd(issuer, "2"), Drops(1_000_000))),
                        // It replaces the offer of the first transaction.
                        (taker, Offer(taker, Drops(2_400_000), Usd(issuer, "3")) with { OfferSequence = sequence }),
                    ],
                    [
                        Expect.Offer(false, Usd(issuer, "2")),
                        Expect.Offer(true, Drops(1_000_000), (Id(maker, made), XahauOfferChange.TakenInPart)),
                        Expect.Offer(false, Usd(issuer, "3"), (placed, XahauOfferChange.Cancelled)),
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
