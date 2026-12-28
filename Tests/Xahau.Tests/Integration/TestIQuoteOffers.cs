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
    /// <summary>Quotes of offers by their tick size, flags, expiry and what they cancel, against the stand.</summary>
    [TestClass]
    public class TestIQuoteOffers
    {
        // The rate of an offer, what it asks for over what it gives, is rounded up to the tick size; a buy then gives
        // less and a sell asks for more (CreateOffer.cpp:1064-1105). Both offers here would take the maker's without it.
        [TestMethod]
        [DataRow((byte)5, 2_999_914L, "7.0002", DisplayName = "tick size 5")]
        [DataRow((byte)15, 2_999_999L, "7.00000000000002", DisplayName = "tick size 15")]
        public async Task TestIQuote_ATickSizeRoundsABuyAndASell(byte tickSize, long buyGives, string sellWants)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party sender) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "100"), (sender, "100"));
                // Placed before the tick size, so that its price is exactly that of the two that follow.
                await world.DoAsync((maker, Offer(maker, Drops(3_000_000), Usd(issuer, "7"))));
                await world.DoAsync((issuer, new AccountSet { Account = issuer.Address, TickSize = tickSize }));

                return new QuoteScene(
                    [
                        (sender, Offer(sender, Usd(issuer, "7"), Drops(3_000_000))),
                        (sender, Offer(sender, Usd(issuer, "7"), Drops(3_000_000), OfferCreateFlags.tfSell)),
                    ],
                    // Neither takes the maker's: the whole of each is placed, and costs what it gives.
                    [Expect.Offer(false, Drops(buyGives)), Expect.Offer(false, Drops(3_000_000))],
                    quotes =>
                    {
                        XahauPlacedOffer buy = ((XahauOfferQuote)quotes[0]).Placed!;
                        Assert.AreEqual(Usd(issuer, "7"), buy.TakerPays);
                        Assert.AreEqual(Drops(buyGives), buy.TakerGets);
                        XahauPlacedOffer sell = ((XahauOfferQuote)quotes[1]).Placed!;
                        Assert.AreEqual(Usd(issuer, sellWants), sell.TakerPays);
                        Assert.AreEqual(Drops(3_000_000), sell.TakerGets);
                    });
            });
        }

        // Each part has a book of its own, in a currency of its own, with two offers of the maker: 10 at 90000 drops
        // each and 10 at 100000.
        [TestMethod]
        public async Task TestIQuote_TheFlagsOfAnOffer()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party taker) = (parties[0], parties[1]);
                string[] codes = ["PAS", "PSL", "SEL", "IOC", "FKS"];
                await world.HoldAsync(issuer, "20", [maker], [.. codes, "FKT"]);
                await world.HoldAsync(issuer, "20", [taker], "FOK", "FOR");
                uint[] made = await world.DoAsync(codes
                    .SelectMany(code => new[]
                    {
                        (maker, (XahauTransaction)Offer(maker, Drops(900_000), Token(code, issuer, "10"))),
                        (maker, Offer(maker, Drops(1_000_000), Token(code, issuer, "10"))),
                    })
                    .ToArray());
                // For fill or kill without tfSell the taker asks for drops, of which one short is exact: these two give
                // 1900000 of them for 10 of the token each.
                uint[] giving = await world.DoAsync(
                    (maker, Offer(maker, Token("FOK", issuer, "10"), Drops(1_000_000))),
                    (maker, Offer(maker, Token("FOK", issuer, "10"), Drops(900_000))));
                // Two books of which a fill or kill takes a part of the second offer, so that something is rounded: one
                // that gives drops, and one that gives the token.
                uint[] parted = await world.DoAsync(
                    (maker, Offer(maker, Token("FOR", issuer, "10.00000000000003"), Drops(1_000_000))),
                    (maker, Offer(maker, Token("FOR", issuer, "10.00000000000007"), Drops(900_000))),
                    (maker, Offer(maker, Drops(900_000), Token("FKT", issuer, "9.999999999999997"))),
                    (maker, Offer(maker, Drops(1_000_000), Token("FKT", issuer, "10.00000000000007"))));
                // The better and the worse offer of a book, and the reason for each of the two being taken whole.
                (string, XahauOfferChange)[] Both(int book) =>
                [
                    (Id(maker, made[2 * book]), XahauOfferChange.Taken),
                    (Id(maker, made[2 * book + 1]), XahauOfferChange.Taken),
                ];
                XahauTransaction Buy(string code, string value, long drops, OfferCreateFlags flags)
                    => Offer(taker, Token(code, issuer, value), Drops(drops), flags);

                return new QuoteScene(
                    [
                        // The second offer has exactly the price of this one, which a passive offer does not take.
                        (taker, Buy("PAS", "20", 2_000_000, OfferCreateFlags.tfPassive)),
                        (taker, Buy("PSL", "20", 2_000_000, OfferCreateFlags.tfPassive | OfferCreateFlags.tfSell)),
                        // Gives all of it, and gets 20 for the 15 that it asks.
                        (taker, Buy("SEL", "15", 1_900_000, OfferCreateFlags.tfSell)),
                        (taker, Buy("IOC", "30", 3_000_000,
                            OfferCreateFlags.tfImmediateOrCancel | OfferCreateFlags.tfFullyCanonicalSig)),
                        // The book is empty now: nothing is exchanged.
                        (taker, Buy("IOC", "10", 1_000_000, OfferCreateFlags.tfImmediateOrCancel)),
                        // One drop more than the book has, and then exactly what it has.
                        (taker, Offer(taker, Drops(1_900_001), Token("FOK", issuer, "30"), OfferCreateFlags.tfFillOrKill)),
                        (taker, Offer(taker, Drops(1_900_000), Token("FOK", issuer, "30"), OfferCreateFlags.tfFillOrKill)),
                        // With tfSell all that is given has to go: the book takes 1900000 drops and not one more.
                        (taker, Buy("FKS", "1", 1_900_001, OfferCreateFlags.tfFillOrKill | OfferCreateFlags.tfSell)),
                        (taker, Buy("FKS", "1", 1_900_000, OfferCreateFlags.tfFillOrKill | OfferCreateFlags.tfSell)),
                        (taker, Offer(taker, Drops(1_850_000), Token("FOR", issuer, "30"), OfferCreateFlags.tfFillOrKill)),
                        (taker, Buy("FKT", "1", 1_850_000, OfferCreateFlags.tfFillOrKill | OfferCreateFlags.tfSell)),
                    ],
                    [
                        // 900000 taken and 10 left at 100000 to be placed.
                        Expect.Offer(false, Drops(1_900_000), (Id(maker, made[0]), XahauOfferChange.Taken)),
                        // 900000 taken and the 1100000 that are left to be given placed.
                        Expect.Offer(false, Drops(2_000_000), (Id(maker, made[2]), XahauOfferChange.Taken)),
                        Expect.Offer(true, Drops(1_900_000), Both(2)),
                        Expect.Offer(false, Drops(1_900_000), Both(3)),
                        Expect.Offer(null, null),
                        Expect.Offer(null, null),
                        Expect.Offer(true, Token("FOK", issuer, "20"),
                            (Id(maker, giving[0]), XahauOfferChange.Taken),
                            (Id(maker, giving[1]), XahauOfferChange.Taken)),
                        Expect.Offer(null, null),
                        Expect.Offer(true, Drops(1_900_000), Both(4)),
                        // The first offer whole and 850000 drops of the second at its rate, 1.111111111111119e-5 for a drop,
                        // rounded up: 9.444444444444512. The balance of 20 less both leaves 0.555555555555458, so
                        // 19.444444444444542 are spent, which the forecast rounds up.
                        Expect.Offer(true, Token("FOR", issuer, "19.44444444444455"),
                            (Id(maker, parted[0]), XahauOfferChange.Taken),
                            (Id(maker, parted[1]), XahauOfferChange.TakenInPart)),
                        Expect.Offer(true, Drops(1_850_000),
                            (Id(maker, parted[2]), XahauOfferChange.Taken),
                            (Id(maker, parted[3]), XahauOfferChange.TakenInPart)),
                    ],
                    quotes =>
                    {
                        CollectionAssert.AreEqual(
                            new[]
                            {
                                "tesSUCCESS", "tesSUCCESS", "tesSUCCESS", "tesSUCCESS", "tecKILLED", "tecKILLED",
                                "tesSUCCESS", "tecKILLED", "tesSUCCESS", "tesSUCCESS", "tesSUCCESS",
                            },
                            quotes.Select(quote => quote.EngineResult).ToArray());
                        XahauPlacedOffer passive = ((XahauOfferQuote)quotes[0]).Placed!;
                        Assert.AreEqual(Token("PAS", issuer, "10"), passive.TakerPays);
                        Assert.AreEqual(Drops(1_000_000), passive.TakerGets);
                        XahauPlacedOffer selling = ((XahauOfferQuote)quotes[1]).Placed!;
                        Assert.AreEqual(Token("PSL", issuer, "11"), selling.TakerPays);
                        Assert.AreEqual(Drops(1_100_000), selling.TakerGets);
                        Assert.AreEqual(Token("SEL", issuer, "20"), quotes[2].Received);
                        Assert.IsNull(((XahauOfferQuote)quotes[3]).Placed);
                        // What is spent is cut to 16 digits and not rounded up.
                        Assert.AreEqual(Token("FOR", issuer, "19.44444444444454"), quotes[9].Spent);
                        // 950000 drops at 1000000 for 10.00000000000007 give 9.500000000000066, rounded down.
                        Assert.AreEqual(Token("FKT", issuer, "19.50000000000006"), quotes[10].Received);
                    });
            });
        }

        // An offer expires when its time is not after the close of the parent ledger (View.cpp, hasExpired): the
        // transaction is refused before it does anything, and an offer in the book is removed by whoever gets to it.
        [TestMethod]
        public async Task TestIQuote_AnExpiredOfferIsRefusedOrRemoved()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party sender) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "100"), (sender, "100"));
                uint own = (await world.DoAsync((sender, Offer(sender, Usd(issuer, "1"), Drops(100)))))[0];
                uint expiring = await LedgerClock.NowAsync() + 20;
                uint[] made = await world.DoAsync(
                    (maker, Offer(maker, Drops(900_000), Usd(issuer, "10")) with { Expiration = expiring }),
                    (maker, Offer(maker, Drops(1_000_000), Usd(issuer, "10"))));
                await LedgerClock.WaitPastAsync(expiring);
                uint now = await LedgerClock.NowAsync();

                // Given the close time of the parent of the quoted ledger by the harness, and one second more.
                XahauTransaction atTheEdge = Offer(sender, Usd(issuer, "1"), Drops(10_001));
                XahauTransaction pastIt = Offer(sender, Usd(issuer, "1"), Drops(10_002));

                return new QuoteScene(
                    [
                        // Refused before it is applied, so the offer that it names stays.
                        (sender, Offer(sender, Usd(issuer, "1"), Drops(10_000)) with
                        {
                            Expiration = now - 100,
                            OfferSequence = own,
                        }),
                        (sender, Offer(sender, Usd(issuer, "1"), Drops(10_000)) with { Expiration = now + 3600 }),
                        (sender, atTheEdge),
                        (sender, pastIt),
                        (sender, Offer(sender, Usd(issuer, "10"), Drops(1_000_000), OfferCreateFlags.tfImmediateOrCancel)),
                    ],
                    [
                        Expect.Offer(null, null),
                        Expect.Offer(false, Drops(10_000)),
                        Expect.Offer(null, null),
                        Expect.Offer(false, Drops(10_002)),
                        Expect.Offer(true, Drops(1_000_000),
                            (Id(maker, made[0]), XahauOfferChange.Expired),
                            (Id(maker, made[1]), XahauOfferChange.Taken)),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual("tecEXPIRED", quotes[0].EngineResult);
                        Assert.IsNotNull(((XahauOfferQuote)quotes[1]).Placed);
                        Assert.AreEqual("tecEXPIRED", quotes[2].EngineResult);
                        Assert.IsNotNull(((XahauOfferQuote)quotes[3]).Placed);
                        Assert.AreEqual(Usd(issuer, "10"), quotes[4].Received);
                    })
                {
                    AtParentClose = (draft, close) => ReferenceEquals(draft, atTheEdge)
                        ? (OfferCreate)draft with { Expiration = close }
                        : ReferenceEquals(draft, pastIt) ? (OfferCreate)draft with { Expiration = close + 1 } : draft,
                };
            });
        }

        [TestMethod]
        public async Task TestIQuote_AnOfferCancelsItsOwnByNumberOrByIdAndNobodyElses()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party sender, Party other) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 0, "USD", (sender, "100"), (other, "100"));
                uint[] made = await world.DoAsync(
                    (sender, Offer(sender, Usd(issuer, "1"), Drops(100))),
                    (sender, Offer(sender, Usd(issuer, "1"), Drops(101))),
                    (other, Offer(other, Usd(issuer, "1"), Drops(102))),
                    // Its number is one that the account has used and that no offer has.
                    (sender, new AccountSet { Account = sender.Address }));

                XahauTransaction Replace(uint? sequence = null, string? id = null)
                    => Offer(sender, Usd(issuer, "1"), Drops(10_000)) with { OfferSequence = sequence, OfferId = id };
                return new QuoteScene(
                    [
                        (sender, Replace(sequence: made[0])),
                        (sender, Replace(id: Id(sender, made[1]))),
                        (sender, Replace(id: Id(other, made[2]))),
                        (sender, Replace(sequence: made[3])),
                        (sender, Replace(id: Id(other, 999_999))),
                    ],
                    [
                        Expect.Offer(false, Drops(10_000), (Id(sender, made[0]), XahauOfferChange.Cancelled)),
                        Expect.Offer(false, Drops(10_000), (Id(sender, made[1]), XahauOfferChange.Cancelled)),
                        Expect.Offer(null, null),
                        Expect.Offer(false, Drops(10_000)),
                        Expect.Offer(false, Drops(10_000)),
                    ],
                    quotes => Assert.AreEqual("tecNO_PERMISSION", quotes[2].EngineResult));
            });
        }

        // An offer of a token of its own against the same code of another issuer: with that issuer as the owner of the
        // offer in the book, both are exchanged on the one line between the two, whose balance shows the difference alone.
        [TestMethod]
        public async Task TestIQuote_AnOfferWhoseTwoAssetsShareOneLine()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party sender = await world.IssuerAsync();
                uint made = (await world.DoAsync(
                    (issuer, Offer(issuer, Token("USD", sender, "8"), Usd(issuer, "10")))))[0];

                return new QuoteScene(
                    [(sender, Offer(sender, Usd(issuer, "10"), Token("USD", sender, "8")))],
                    [Expect.Offer(true, Token("USD", sender, "8"), (Id(issuer, made), XahauOfferChange.Taken))],
                    quotes =>
                    {
                        Assert.AreEqual(Token("USD", sender, "8"), quotes[0].Spent);
                        Assert.AreEqual(Usd(issuer, "10"), quotes[0].Received);
                        // Ten come and eight go on the same line: the sender holds two.
                        Assert.AreEqual(2m, Line(quotes[0], sender, issuer).After);
                    });
            });
        }
    }
}
