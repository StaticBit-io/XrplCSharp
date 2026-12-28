using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;

using static Xahau.Tests.Integration.QuoteLineSteps;
using static Xahau.Tests.Integration.QuoteStand;
using static Xahau.Tests.Integration.QuoteWorld;

namespace Xahau.Tests.Integration
{
    /// <summary>The cases of the frozen lines with the issuer as the low account of every line with its holders.</summary>
    [TestClass]
    public class TestIQuoteFreezesIssuerLow : QuoteFreezeCases
    {
        private protected override bool IssuerIsLow => true;
    }

    /// <summary>The same with the issuer as the high account, which puts each flag on the other side of its line.</summary>
    [TestClass]
    public class TestIQuoteFreezesIssuerHigh : QuoteFreezeCases
    {
        private protected override bool IssuerIsLow => false;
    }

    /// <summary>The cases of the lines with the issuer as the low account of every line with its holders.</summary>
    [TestClass]
    public class TestIQuoteLinesIssuerLow : QuoteLineCases
    {
        private protected override bool IssuerIsLow => true;
    }

    /// <summary>The same with the issuer as the high account, which puts each flag on the other side of its line.</summary>
    [TestClass]
    public class TestIQuoteLinesIssuerHigh : QuoteLineCases
    {
        private protected override bool IssuerIsLow => false;
    }

    /// <summary>Quotes that a freeze decides, against the stand.</summary>
    public abstract class QuoteFreezeCases
    {
        private protected abstract bool IssuerIsLow { get; }

        [TestMethod]
        public async Task TestIQuote_AGlobalFreezeOfEitherToken()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party frozen = await world.IssuerAsync();
                Party other = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2, IssuerIsLow, frozen, other);
                (Party sender, Party peer) = (parties[0], parties[1]);
                await world.HoldAsync(frozen, "100", [sender], "USD");
                await world.DoAsync((peer, Trust(peer, "USD", frozen)));
                await world.HoldAsync(other, "100", [sender], "EUR");
                await world.DoAsync((frozen, new AccountSet
                {
                    Account = frozen.Address,
                    SetFlag = AccountSetAsfFlag.asfGlobalFreeze,
                }));

                return new QuoteScene(
                    [
                        (sender, Offer(sender, Usd(frozen, "10"), Drops(1_000_000))),
                        (sender, Offer(sender, Drops(1_000_000), Usd(frozen, "10"))),
                        (sender, Offer(sender, Eur(other, "10"), Usd(frozen, "10"))),
                        (sender, Pay(sender, peer, Usd(frozen, "1"))),
                        // Back to its issuer a token can still be paid.
                        (sender, Pay(sender, frozen, Usd(frozen, "1"))),
                    ],
                    [
                        Expect.Offer(null, null),
                        Expect.Offer(null, null),
                        Expect.Offer(null, null),
                        Expect.Payment(null),
                        Expect.Payment(true),
                    ],
                    quotes =>
                    {
                        CollectionAssert.AreEqual(
                            new[] { "tecFROZEN", "tecFROZEN", "tecFROZEN", "tecPATH_DRY", "tesSUCCESS" },
                            quotes.Select(quote => quote.EngineResult).ToArray());
                        Assert.AreEqual(99m, Line(quotes[4], sender, frozen).After);
                    });
            });
        }

        // The issuer's freeze stops what the holder sends to others; it does not stop what it receives.
        [TestMethod]
        public async Task TestIQuote_ALineThatTheIssuerFroze()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(4, issuer, IssuerIsLow);
                (Party sender, Party frozenMaker, Party maker, Party peer) = (parties[0], parties[1], parties[2], parties[3]);
                await world.HoldAsync(issuer, "100", [sender, frozenMaker, maker], "USD");
                await world.DoAsync((peer, Trust(peer, "USD", issuer)));
                uint[] made = await world.DoAsync(
                    (frozenMaker, Offer(frozenMaker, Drops(900_000), Usd(issuer, "10"))),
                    (maker, Offer(maker, Drops(1_000_000), Usd(issuer, "10"))));
                await world.DoAsync(
                    (issuer, Freeze(issuer, sender, TrustSetFlags.tfSetFreeze)),
                    (issuer, Freeze(issuer, frozenMaker, TrustSetFlags.tfSetFreeze)));

                return new QuoteScene(
                    [
                        (sender, Offer(sender, Drops(1_000_000), Usd(issuer, "10"))),
                        // The better offer is of an owner who may not send it: it is removed, and the next one taken.
                        (sender, Offer(sender, Usd(issuer, "10"), Drops(1_200_000))),
                        (sender, Pay(sender, peer, Usd(issuer, "1"))),
                        (sender, Pay(sender, issuer, Usd(issuer, "1"))),
                    ],
                    [
                        Expect.Offer(null, null),
                        Expect.Offer(true, Drops(1_000_000),
                            (Id(frozenMaker, made[0]), XahauOfferChange.Unfunded),
                            (Id(maker, made[1]), XahauOfferChange.Taken)),
                        Expect.Payment(null),
                        Expect.Payment(true),
                    ],
                    quotes =>
                    {
                        CollectionAssert.AreEqual(
                            new[] { "tecUNFUNDED_OFFER", "tesSUCCESS", "tecPATH_DRY", "tesSUCCESS" },
                            quotes.Select(quote => quote.EngineResult).ToArray());
                        Assert.AreEqual(Usd(issuer, "10"), quotes[1].Received);
                        Assert.AreEqual(109m, Line(quotes[3], sender, issuer).After);
                    });
            });
        }

        // A holder's freeze stops what comes to it through others; it can still send and sell.
        [TestMethod]
        public async Task TestIQuote_ALineThatTheHolderFroze()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3, issuer, IssuerIsLow);
                (Party sender, Party maker, Party peer) = (parties[0], parties[1], parties[2]);
                await world.HoldAsync(issuer, "100", [sender, maker], "USD", "EUR");
                await world.DoAsync((peer, Trust(peer, "USD", issuer)));
                uint[] made = await world.DoAsync(
                    (maker, Offer(maker, Drops(1_000_000), Usd(issuer, "10"))),
                    (maker, Offer(maker, Eur(issuer, "5"), Drops(500_000))));
                await world.DoAsync(
                    (sender, Freeze(sender, issuer, "USD", TrustSetFlags.tfSetFreeze, "1000")),
                    (sender, Freeze(sender, issuer, "EUR", TrustSetFlags.tfSetFreeze, "1000")));

                return new QuoteScene(
                    [
                        // Nothing can reach the line, so the book is not taken and the whole offer is placed.
                        (sender, Offer(sender, Usd(issuer, "10"), Drops(1_200_000))),
                        (sender, Offer(sender, Drops(500_000), Eur(issuer, "5"), OfferCreateFlags.tfImmediateOrCancel)),
                        (sender, Pay(sender, peer, Usd(issuer, "1"))),
                        (sender, Pay(sender, issuer, Usd(issuer, "1"))),
                    ],
                    [
                        Expect.Offer(false, Drops(1_200_000)),
                        Expect.Offer(true, Eur(issuer, "5"), (Id(maker, made[1]), XahauOfferChange.Taken)),
                        Expect.Payment(true),
                        Expect.Payment(true),
                    ],
                    quotes =>
                    {
                        Assert.IsNotNull(((XahauOfferQuote)quotes[0]).Placed);
                        Assert.AreEqual(0m, Value(quotes[0].Received));
                        Assert.AreEqual(500_000m, Value(quotes[1].Received));
                    });
            });
        }

        // A deep-frozen buyer is refused; a deep-frozen owner loses the offer that would give it the token as frozen, and
        // the one that would take it from it as unfunded.
        [TestMethod]
        public async Task TestIQuote_ADeepFreezeOfTheBuyerAndOfAnOwner()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(4, issuer, IssuerIsLow);
                (Party sender, Party frozen, Party maker, Party peer) = (parties[0], parties[1], parties[2], parties[3]);
                await world.HoldAsync(issuer, "100", [sender, frozen, maker], "USD");
                await world.HoldAsync(issuer, "100", [sender], "EUR");
                await world.DoAsync((peer, Trust(peer, "EUR", issuer)));
                uint[] made = await world.DoAsync(
                    (frozen, Offer(frozen, Usd(issuer, "10"), Drops(1_000_000))),
                    (frozen, Offer(frozen, Drops(1_100_000), Usd(issuer, "10"))),
                    (maker, Offer(maker, Usd(issuer, "10"), Drops(900_000))),
                    (maker, Offer(maker, Drops(1_200_000), Usd(issuer, "10"))));
                TrustSetFlags deep = TrustSetFlags.tfSetFreeze | TrustSetFlags.tfSetDeepFreeze;
                await world.DoAsync(
                    (issuer, Freeze(issuer, frozen, deep)),
                    (issuer, Freeze(issuer, sender, "EUR", deep)));

                return new QuoteScene(
                    [
                        (sender, Offer(sender, Drops(800_000), Usd(issuer, "10"),
                            OfferCreateFlags.tfSell | OfferCreateFlags.tfImmediateOrCancel)),
                        (sender, Offer(sender, Usd(issuer, "10"), Drops(1_300_000))),
                        (sender, Offer(sender, Eur(issuer, "10"), Drops(1_000_000))),
                        (sender, Pay(sender, peer, Eur(issuer, "1"))),
                    ],
                    [
                        Expect.Offer(true, Usd(issuer, "10"),
                            (Id(frozen, made[0]), XahauOfferChange.DeepFrozen),
                            (Id(maker, made[2]), XahauOfferChange.Taken)),
                        Expect.Offer(true, Drops(1_200_000),
                            (Id(frozen, made[1]), XahauOfferChange.Unfunded),
                            (Id(maker, made[3]), XahauOfferChange.Taken)),
                        Expect.Offer(null, null),
                        Expect.Payment(null),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual(900_000m, Value(quotes[0].Received));
                        Assert.AreEqual("tecFROZEN", quotes[2].EngineResult);
                        Assert.AreEqual("tecPATH_DRY", quotes[3].EngineResult);
                    });
            });
        }
    }

    /// <summary>Quotes that the flags, qualities and limit of a trust line decide, against the stand.</summary>
    public abstract class QuoteLineCases
    {
        private protected abstract bool IssuerIsLow { get; }

        [TestMethod]
        public async Task TestIQuote_RequireAuthWithWithoutAndWithoutALine()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2, issuer, IssuerIsLow);
                (Party sender, Party maker) = (parties[0], parties[1]);
                await world.DoAsync((issuer, new AccountSet
                {
                    Account = issuer.Address,
                    SetFlag = AccountSetAsfFlag.asfRequireAuth,
                }));
                await world.DoAsync(
                    (maker, Trust(maker, "USD", issuer)),
                    (maker, Trust(maker, "EUR", issuer)),
                    (maker, Trust(maker, "JPY", issuer)),
                    (sender, Trust(sender, "USD", issuer)),
                    (sender, Trust(sender, "EUR", issuer)));
                await world.DoAsync(
                    (issuer, Authorize(issuer, maker, "USD")),
                    (issuer, Authorize(issuer, maker, "EUR")),
                    (issuer, Authorize(issuer, maker, "JPY")),
                    (issuer, Authorize(issuer, sender, "USD")));
                await world.DoAsync(
                    (issuer, Pay(issuer, maker, Usd(issuer, "100"))),
                    (issuer, Pay(issuer, maker, Eur(issuer, "100"))),
                    (issuer, Pay(issuer, maker, Token("JPY", issuer, "100"))));
                uint[] made = await world.DoAsync(
                    (maker, Offer(maker, Drops(1_000_000), Usd(issuer, "10"))),
                    (maker, Offer(maker, Drops(1_000_000), Eur(issuer, "10"))),
                    (maker, Offer(maker, Drops(1_000_000), Token("JPY", issuer, "10"))));

                return new QuoteScene(
                    [
                        (sender, Offer(sender, Usd(issuer, "10"), Drops(1_000_000))),
                        (sender, Offer(sender, Eur(issuer, "10"), Drops(1_000_000))),
                        (sender, Offer(sender, Token("JPY", issuer, "10"), Drops(1_000_000))),
                    ],
                    [
                        Expect.Offer(true, Drops(1_000_000), (Id(maker, made[0]), XahauOfferChange.Taken)),
                        Expect.Offer(null, null),
                        Expect.Offer(null, null),
                    ],
                    quotes => CollectionAssert.AreEqual(
                        new[] { "tesSUCCESS", "tecNO_AUTH", "tecNO_LINE" },
                        quotes.Select(quote => quote.EngineResult).ToArray()));
            });
        }

        // Nothing ripples through an account that has NoRipple on both of its lines; with one side cleared it does.
        [TestMethod]
        public async Task TestIQuote_NoRippleOnBothSidesOfAnAccountInAPath()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                // Without DefaultRipple a line that others make with them has NoRipple on their side.
                Party[] middles = await world.AccountsAsync(2);
                (Party closed, Party open) = (middles[0], middles[1]);
                Party[] ends = await world.AccountsAsync(2, IssuerIsLow, closed, open);
                (Party sender, Party destination) = (ends[0], ends[1]);
                await world.DoAsync(
                    (sender, Trust(sender, "USD", closed)), (sender, Trust(sender, "USD", open)),
                    (destination, Trust(destination, "USD", closed)), (destination, Trust(destination, "USD", open)));
                await world.DoAsync(
                    (closed, Pay(closed, sender, Usd(closed, "10"))), (open, Pay(open, sender, Usd(open, "10"))));
                await world.DoAsync((open, new TrustSet
                {
                    Account = open.Address,
                    LimitAmount = Usd(destination, "0"),
                    TypeFlags = TrustSetFlags.tfClearNoRipple,
                }));

                return new QuoteScene(
                    [
                        (sender, Pay(sender, destination, Usd(closed, "1"))),
                        (sender, Pay(sender, destination, Usd(open, "1"))),
                    ],
                    [Expect.Payment(null), Expect.Payment(true)],
                    quotes =>
                    {
                        Assert.AreEqual("tecPATH_DRY", quotes[0].EngineResult);
                        Assert.AreEqual(1m, Line(quotes[1], destination, open).After);
                    });
            });
        }

        // QualityIn values what a holder receives (DirectStep.cpp:783-806) and QualityOut what it charges for passing on
        // its own debt (:766-780). Above 1 on the last step, and QualityOut below 1, change nothing.
        [TestMethod]
        public async Task TestIQuote_QualityInAndQualityOut()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party sender = (await world.AccountsAsync(1, issuer, IssuerIsLow))[0];
                Party[] holders = await world.AccountsAsync(2, issuer, IssuerIsLow);
                // On the same side of the sender as of the issuer: each of the two issues to them.
                Party[] middles = await world.AccountsAsync(2, IssuerIsLow, issuer, sender);
                (Party low, Party high) = (holders[0], holders[1]);
                (Party charging, Party cheap) = (middles[0], middles[1]);
                // Set before the lines of the two are made, which then let their debts pass through.
                await world.DoAsync(Ripple(charging), Ripple(cheap));
                await world.HoldAsync(issuer, "1000", [sender, low, high, charging, cheap], "USD");
                await world.DoAsync(
                    (low, new TrustSet
                    {
                        Account = low.Address,
                        LimitAmount = Usd(issuer, "100000"),
                        QualityIn = 990_000_000,
                    }),
                    (high, new TrustSet
                    {
                        Account = high.Address,
                        LimitAmount = Usd(issuer, "100000"),
                        QualityIn = 1_010_000_000,
                    }),
                    (charging, new TrustSet
                    {
                        Account = charging.Address,
                        LimitAmount = Usd(issuer, "100000"),
                        QualityOut = 1_010_000_000,
                    }),
                    (cheap, new TrustSet
                    {
                        Account = cheap.Address,
                        LimitAmount = Usd(issuer, "100000"),
                        QualityOut = 990_000_000,
                    }),
                    (charging, Trust(charging, "USD", sender)),
                    (cheap, Trust(cheap, "USD", sender)));

                const string Sent = "12.34567890123457";
                XahauTransaction Through(Party middle) => Pay(sender, issuer, Usd(issuer, Sent)) with
                {
                    SendMax = Token("USD", sender, "200"),
                    Paths = [[XahauPathStep.Create(middle.Address, null, null)]],
                    TypeFlags = PaymentFlags.tfNoRippleDirect,
                };
                return new QuoteScene(
                    [
                        (sender, Pay(sender, low, Usd(issuer, Sent)) with { SendMax = Usd(issuer, "200") }),
                        (sender, Pay(sender, high, Usd(issuer, Sent)) with { SendMax = Usd(issuer, "200") }),
                        (sender, Through(charging)),
                        (sender, Through(cheap)),
                    ],
                    [Expect.Payment(true), Expect.Payment(true), Expect.Payment(true), Expect.Payment(true)],
                    quotes =>
                    {
                        // At 99 % it takes 12.34567890123457 / 0.99, rounded up: 12.47038272851977. The sender's balance of
                        // 1000 has 12 decimals, and what it spends is cut to them; so is what the holder gets.
                        Assert.AreEqual(12.470382728519m, Value(quotes[0].Spent));
                        Assert.AreEqual(1012.470382728519m, Line(quotes[0], low, issuer).After);
                        // Above 1 the quality changes nothing on the last step: the same less its last two decimals.
                        Assert.AreEqual(12.3456789012345m, Value(quotes[1].Spent));
                        Assert.AreEqual(1012.345678901234m, Line(quotes[1], high, issuer).After);
                        // Times 1.01 and to 16 digits, of the sender's own token.
                        Assert.AreEqual(12.46913569024691m, Value(quotes[2].Spent));
                        Assert.AreEqual(12.34567890123457m, Value(quotes[3].Spent));
                        foreach (XahauQuote quote in quotes)
                            Assert.AreEqual(Usd(issuer, Sent), quote.Received);
                    });
            });
        }

        // A payment stops at the limit of a line; an offer does not.
        [TestMethod]
        public async Task TestIQuote_ALimitThatIsReached()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3, issuer, IssuerIsLow);
                (Party sender, Party holder, Party maker) = (parties[0], parties[1], parties[2]);
                await world.HoldAsync(issuer, "200", [sender], "USD");
                await world.HoldAsync(issuer, "100", [maker], "EUR");
                await world.DoAsync(
                    (holder, Trust(holder, "USD", issuer, "50")), (sender, Trust(sender, "EUR", issuer, "5")));
                // What it holds has more decimals than the limit less it can keep.
                await world.DoAsync((issuer, Pay(issuer, holder, Usd(issuer, "0.1234567890123457"))));
                uint made = (await world.DoAsync((maker, Offer(maker, Drops(1_000_000), Eur(issuer, "10")))))[0];

                return new QuoteScene(
                    [
                        (sender, Pay(sender, holder, Usd(issuer, "80"))),
                        (sender, Pay(sender, holder, Usd(issuer, "80")) with { TypeFlags = PaymentFlags.tfPartialPayment }),
                        (sender, Offer(sender, Eur(issuer, "10"), Drops(1_000_000))),
                    ],
                    [
                        Expect.Payment(null),
                        Expect.Payment(false),
                        Expect.Offer(true, Drops(1_000_000), (Id(maker, made), XahauOfferChange.Taken)),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual("tecPATH_PARTIAL", quotes[0].EngineResult);
                        // 50 less 0.1234567890123457 is cut to 14 decimals; the sender's balance of 200 keeps 13.
                        Assert.AreEqual(Usd(issuer, "49.87654321098766"), quotes[1].Received);
                        Assert.AreEqual(Usd(issuer, "49.8765432109876"), quotes[1].Spent);
                        Assert.AreEqual(50m, Line(quotes[1], holder, issuer).After);
                        Assert.AreEqual(10m, Line(quotes[2], sender, issuer, "EUR").After, "above the limit of 5");
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_ALineIsMadeAndOneBackAtItsDefaultsIsDeleted()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2, issuer, IssuerIsLow);
                (Party sender, Party maker) = (parties[0], parties[1]);
                Party nobody = await world.UnfundedAsync();
                await world.HoldAsync(issuer, "100", [maker], "USD");
                uint made = (await world.DoAsync((maker, Offer(maker, Drops(1_000_000), Usd(issuer, "10")))))[0];

                return new QuoteScene(
                    [
                        (sender, Offer(sender, Usd(issuer, "10"), Drops(1_000_000))),
                        (sender, Pay(sender, issuer, Usd(issuer, "10"))),
                        (sender, Offer(sender, Token("USD", nobody, "10"), Drops(1_000_000))),
                        (sender, Offer(sender, Drops(1_000_000), Token("USD", nobody, "10"))),
                    ],
                    [
                        Expect.Offer(true, Drops(1_000_000), (Id(maker, made), XahauOfferChange.Taken)),
                        Expect.Payment(true),
                        Expect.Offer(null, null),
                        Expect.Offer(null, null),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual((0m, 10m), Line(quotes[0], sender, issuer));
                        Assert.IsNull(quotes[0].Lines.Single(line => Is(line, sender)).SeenBy(sender.Address).BalanceBefore);
                        Assert.IsNull(quotes[1].Lines.Single(line => Is(line, sender)).SeenBy(sender.Address).Balance);
                        Assert.AreEqual("tecNO_ISSUER", quotes[2].EngineResult);
                        Assert.AreEqual("tecUNFUNDED_OFFER", quotes[3].EngineResult);
                    });
            });

            static bool Is(XahauQuotedLine line, Party holder)
                => line.Account == holder.Address || line.Peer == holder.Address;
        }

        private static (Party, XahauTransaction) Ripple(Party party)
            => (party, new AccountSet { Account = party.Address, SetFlag = AccountSetAsfFlag.asfDefaultRipple });
    }

    /// <summary>What the cases of the lines and of the freezes do to a line.</summary>
    internal static class QuoteLineSteps
    {
        internal static XahauTransaction Freeze(Party issuer, Party holder, TrustSetFlags flags)
            => Freeze(issuer, holder, "USD", flags);

        // One side of a line, with its limit: 0 is what the side of an issuer has.
        internal static XahauTransaction Freeze(
            Party by, Party other, string currency, TrustSetFlags flags, string limit = "0")
            => new TrustSet { Account = by.Address, LimitAmount = Token(currency, other, limit), TypeFlags = flags };

        internal static XahauTransaction Authorize(Party issuer, Party holder, string currency)
            => Freeze(issuer, holder, currency, TrustSetFlags.tfSetfAuth);
    }
}
