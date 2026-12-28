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
    /// Quotes of accounts near their reserve that use a ticket or cancel an offer, against the stand: each of the two frees
    /// the reserve of one object before the crossing.
    /// </summary>
    [TestClass]
    public class TestIQuoteTickets
    {
        [TestMethod]
        public async Task TestIQuote_AUsedTicketFreesTheReserveThatTheCrossingSpends()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Scene scene = await MakeAsync(world, 1);
                // The line and the ticket. Once the ticket is used the reserve is that of the line.
                await world.LeaveAsync(scene.Taker, FeeDrops + Reserve(1) + 1_000_000, scene.Sink);

                return new QuoteScene(
                    [(scene.Taker, Crossing(scene) with { TicketSequence = scene.Ticket })],
                    [Expect.Offer(true, Drops(1_000_000), (scene.Offer, XahauOfferChange.TakenInPart))],
                    quotes => Assert.AreEqual(
                        1u, quotes[0].Accounts.Single(one => one.Account == scene.Taker.Address).OwnerCount));
            });
        }

        [TestMethod]
        public async Task TestIQuote_AUsedTicketFreesTheReserveThatPlacingNeedsAndGivesTheOfferItsId()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Scene scene = await MakeAsync(world, 1);
                // The reserve of the line and of the offer, which takes the place of the ticket, and one drop to sell, without
                // which preclaim refuses it.
                await world.LeaveAsync(scene.Taker, Reserve(2) + 1, scene.Sink);

                return new QuoteScene(
                    // It buys a token that nobody sells.
                    [(scene.Taker, Offer(scene.Taker, Eur(scene.Issuer, "1"), Drops(100_000))
                        with { TicketSequence = scene.Ticket })],
                    [Expect.Offer(false, Drops(100_000))],
                    quotes =>
                    {
                        XahauPlacedOffer? placed = ((XahauOfferQuote)quotes[0]).Placed;
                        Assert.IsNotNull(placed);
                        Assert.AreEqual(Id(scene.Taker, scene.Ticket), placed.OfferId, ignoreCase: true);
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_AUsedTicketDoesNotHelpPreclaim()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Scene scene = await MakeAsync(world, 1);
                // With the ticket still there nothing is left to sell, whatever using it would free.
                await world.LeaveAsync(scene.Taker, Reserve(2), scene.Sink);

                return new QuoteScene(
                    [(scene.Taker, Crossing(scene) with { TicketSequence = scene.Ticket })],
                    [Expect.Offer(null, null)],
                    quotes => Assert.AreEqual("tecUNFUNDED_OFFER", quotes[0].EngineResult));
            });
        }

        [TestMethod]
        public async Task TestIQuote_ATicketUsedTwiceIsNotApplied()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await NotAppliedAsync(client, async () =>
            {
                Scene scene = await MakeAsync(world, 1);

                return new QuoteScene(
                    [
                        (scene.Taker, Crossing(scene) with { TicketSequence = scene.Ticket }),
                        (scene.Taker, Offer(scene.Taker, Usd(scene.Issuer, "1"), Drops(500_000))
                            with { TicketSequence = scene.Ticket }),
                    ],
                    [
                        Expect.Offer(true, Drops(1_000_000), (scene.Offer, XahauOfferChange.TakenInPart)),
                        Expect.Offer(null, null),
                    ],
                    quotes => { });
            }, "tefNO_TICKET");
        }

        [TestMethod]
        public async Task TestIQuote_ACancelledOfferFreesTheReserveThatTheCrossingSpends()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party maker, Party taker, Party sink) = (parties[0], parties[1], parties[2]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "100"), (taker, Held));
                uint made = (await world.DoAsync(
                    (maker, Offer(maker, Drops(3_000_001), Usd(issuer, "7.123456789012345")))))[0];
                // Two offers of the taker, in the book of the other direction.
                uint[] own = await world.DoAsync(
                    (taker, Offer(taker, Usd(issuer, "1"), Drops(10_000))),
                    (taker, Offer(taker, Usd(issuer, "1"), Drops(20_000))));
                // It owns a line and two offers.
                await world.LeaveAsync(taker, 2_001_000, sink);
                string first = Id(taker, own[0]), second = Id(taker, own[1]), offer = Id(maker, made);
                OfferCreateFlags sell = OfferCreateFlags.tfImmediateOrCancel | OfferCreateFlags.tfSell;

                return new QuoteScene(
                    [
                        // Without the first cancelled 400000 drops would be free, not 600000.
                        (taker, Offer(taker, Usd(issuer, "1"), Drops(500_000), sell) with { OfferSequence = own[0] }),
                        // 1500000 drops are left. Without the second cancelled 99000 would be free, not 299000. It takes of
                        // what the first left of the maker's offer.
                        (taker, Offer(taker, Usd(issuer, "0.6"), Drops(300_000), sell) with { OfferId = second }),
                    ],
                    [
                        Expect.Offer(true, Drops(500_000),
                            (first, XahauOfferChange.Cancelled), (offer, XahauOfferChange.TakenInPart)),
                        Expect.Offer(false, Drops(299_000),
                            (second, XahauOfferChange.Cancelled), (offer, XahauOfferChange.TakenInPart)),
                    ],
                    quotes => { });
            });
        }

        // The node refuses an offer of XAH when the fee has used up what preclaim still saw, after it cancelled the offer
        // that the transaction names (CreateOffer.cpp:755-761, 1022-1042): the cancellation is undone with the rest.
        [TestMethod]
        public async Task TestIQuote_ATecFromTheCrossingLeavesTheNamedOffer()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party maker, Party taker, Party sink) = (parties[0], parties[1], parties[2]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "100"), (taker, Held));
                await world.IssueAsync(issuer, 0, "EUR", (maker, "100"), (taker, "10"));
                uint[] made = await world.DoAsync(
                    (maker, Offer(maker, Drops(3_000_001), Usd(issuer, "7.123456789012345"))),
                    // EUR for 2.37 USD.
                    (maker, Offer(maker, Usd(issuer, "7.123456789012345"), Eur(issuer, "3.000000000000001"))));
                // EUR for 1.41 USD. It gives a token and not XAH, which the taker has none of afterwards.
                uint sequence = (await world.DoAsync(
                    (taker, Offer(taker, Usd(issuer, "3.000000000000001"), Eur(issuer, "2.123456789012345")))))[0];
                // Two lines and an offer, and one drop that preclaim sees.
                await world.LeaveAsync(taker, Reserve(3) + 1, sink);
                string own = Id(taker, sequence), better = Id(maker, made[1]);

                return new QuoteScene(
                    [
                        // The fee leaves the reserve of the two lines once the offer is cancelled: nothing to sell.
                        (taker, Offer(taker, Usd(issuer, "2"), Drops(1_000_000))
                            with { OfferSequence = sequence, Fee = Drops(200_001) }),
                        // It buys EUR with USD and comes to its own offer first, which is still there.
                        (taker, Offer(taker, Eur(issuer, "1.111111111111111"), Usd(issuer, "3"),
                            OfferCreateFlags.tfImmediateOrCancel)),
                    ],
                    [
                        Expect.Offer(null, null),
                        // 1.111111111111111 at 7.123456789012345 for 3.000000000000001 is 2.638317329263831. The taker holds
                        // 1234.567890123457, so the digits past the twelfth decimal are cut before the difference.
                        Expect.Offer(true, Usd(issuer, "2.638317329263"),
                            (own, XahauOfferChange.SelfCrossed), (better, XahauOfferChange.TakenInPart)),
                    ],
                    quotes => Assert.AreEqual("tecUNFUNDED_OFFER", quotes[0].EngineResult));
            });
        }

        // A maker that sells USD for XAH, and a taker with a line and with tickets.
        private sealed record Scene(Party Issuer, Party Taker, Party Sink, string Offer, uint Ticket);

        private static async Task<Scene> MakeAsync(QuoteWorld world, uint tickets)
        {
            Party issuer = await world.IssuerAsync();
            Party[] parties = await world.AccountsAsync(3);
            (Party maker, Party taker, Party sink) = (parties[0], parties[1], parties[2]);
            await world.IssueAsync(issuer, 0, "USD", (maker, "100"), (taker, Held));
            // 421144 drops and a fraction for one.
            uint made = (await world.DoAsync(
                (maker, Offer(maker, Drops(3_000_001), Usd(issuer, "7.123456789012345")))))[0];
            uint created = (await world.DoAsync(
                (taker, new TicketCreate { Account = taker.Address, TicketCount = tickets })))[0];
            return new Scene(issuer, taker, sink, Id(maker, made), created + 1);
        }

        // It sells 1000000 drops for as much USD as they buy.
        private static OfferCreate Crossing(Scene scene)
            => Offer(
                scene.Taker, Usd(scene.Issuer, "2"), Drops(1_000_000),
                OfferCreateFlags.tfImmediateOrCancel | OfferCreateFlags.tfSell);
    }
}
