using System.Collections.Generic;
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
    /// <summary>Quotes of payments, against the stand.</summary>
    [TestClass]
    public class TestIQuotePayments
    {
        // A destination that requires it takes a payment only from whom it authorized, except XAH while both its balance
        // and the amount are no more than the base reserve of 1 XAH (Payment.cpp:582-606).
        [TestMethod]
        public async Task TestIQuote_DepositAuthorizationItsPreauthorizationAndTheExceptionForAPoorDestination()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party sender, Party closed, Party open) = (parties[0], parties[1], parties[2]);
                // Its fee leaves it below the base reserve.
                Party poor = await world.AccountWithAsync(1_000_000);
                await world.HoldAsync(issuer, "100", [sender], "USD");
                await world.DoAsync((closed, Trust(closed, "USD", issuer)), (open, Trust(open, "USD", issuer)));
                await world.DoAsync(
                    (closed, DepositAuth(closed)), (open, DepositAuth(open)), (poor, DepositAuth(poor)));
                await world.DoAsync((open, new DepositPreauth { Account = open.Address, Authorize = sender.Address }));

                return new QuoteScene(
                    [
                        (sender, Pay(sender, closed, Drops(1_000_000))),
                        (sender, Pay(sender, closed, Usd(issuer, "1"))),
                        (sender, Pay(sender, open, Drops(1_000_000))),
                        (sender, Pay(sender, open, Usd(issuer, "1"))),
                        (sender, Pay(sender, poor, Drops(1_000_001))),
                        (sender, Pay(sender, poor, Drops(1_000_000))),
                    ],
                    [
                        Expect.Payment(null), Expect.Payment(null), Expect.Payment(true), Expect.Payment(true),
                        Expect.Payment(null), Expect.Payment(true),
                    ],
                    quotes => CollectionAssert.AreEqual(
                        new[]
                        {
                            "tecNO_PERMISSION", "tecNO_PERMISSION", "tesSUCCESS", "tesSUCCESS", "tecNO_PERMISSION",
                            "tesSUCCESS",
                        },
                        quotes.Select(quote => quote.EngineResult).ToArray()));
            });
        }

        [TestMethod]
        public async Task TestIQuote_ANewAccountNeedsTheBaseReserve()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party sender = (await world.AccountsAsync(1))[0];
                Party made = await world.UnfundedAsync();
                Party missing = await world.UnfundedAsync();
                await world.HoldAsync(issuer, "10", [sender], "USD");

                return new QuoteScene(
                    [
                        (sender, Pay(sender, made, Drops(999_999))),
                        (sender, Pay(sender, made, Drops(1_000_000))),
                        // A token makes no account.
                        (sender, Pay(sender, missing, Usd(issuer, "1"))),
                    ],
                    [Expect.Payment(null), Expect.Payment(true), Expect.Payment(null)],
                    quotes =>
                    {
                        CollectionAssert.AreEqual(
                            new[] { "tecNO_DST_INSUF_NATIVE", "tesSUCCESS", "tecNO_DST" },
                            quotes.Select(quote => quote.EngineResult).ToArray());
                        XahauQuotedAccount account = quotes[1].Accounts.Single(one => one.Account == made.Address);
                        Assert.IsTrue(account.IsNew);
                        Assert.AreEqual(Drops(1_000_000), account.Balance);
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_DeliverMinMissedAndMet()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party sender, Party maker, Party destination) = (parties[0], parties[1], parties[2]);
                await world.HoldAsync(issuer, "100", [maker], "USD");
                await world.DoAsync((destination, Trust(destination, "USD", issuer)));
                uint made = (await world.DoAsync((maker, Offer(maker, Drops(1_000_000), Usd(issuer, "10")))))[0];

                XahauTransaction AtLeast(string minimum) => Pay(sender, destination, Usd(issuer, "20")) with
                {
                    SendMax = Drops(3_000_000),
                    DeliverMin = Usd(issuer, minimum),
                    TypeFlags = PaymentFlags.tfPartialPayment,
                };
                return new QuoteScene(
                    // The book has 10.
                    [(sender, AtLeast("10.00000000000001")), (sender, AtLeast("10"))],
                    [Expect.Payment(null), Expect.Payment(false, (Id(maker, made), XahauOfferChange.Taken))],
                    quotes =>
                    {
                        Assert.AreEqual("tecPATH_PARTIAL", quotes[0].EngineResult);
                        Assert.AreEqual(Usd(issuer, "10"), quotes[1].Received);
                        Assert.AreEqual(Drops(1_000_000), quotes[1].Spent);
                    });
            });
        }

        // tfLimitQuality takes only offers at least as good as SendMax over Amount: 125000 drops for one here, between the
        // two offers of each book.
        [TestMethod]
        public async Task TestIQuote_LimitQualityLeavesTheWorseOffer()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party sender, Party maker, Party destination) = (parties[0], parties[1], parties[2]);
                await world.HoldAsync(issuer, "100", [maker], "LQA", "LQB");
                await world.DoAsync(
                    (destination, Trust(destination, "LQA", issuer)), (destination, Trust(destination, "LQB", issuer)));
                uint[] made = await world.DoAsync(
                    (maker, Offer(maker, Drops(1_000_000), Token("LQA", issuer, "10"))),
                    (maker, Offer(maker, Drops(2_000_000), Token("LQA", issuer, "10"))),
                    (maker, Offer(maker, Drops(1_000_000), Token("LQB", issuer, "10"))),
                    (maker, Offer(maker, Drops(2_000_000), Token("LQB", issuer, "9.876543210987653"))));

                XahauTransaction Partial(string code, PaymentFlags flags)
                    => Pay(sender, destination, Token(code, issuer, "20")) with
                    {
                        SendMax = Drops(2_500_000),
                        TypeFlags = PaymentFlags.tfPartialPayment | flags,
                    };
                return new QuoteScene(
                    [(sender, Partial("LQA", PaymentFlags.tfLimitQuality)), (sender, Partial("LQB", PaymentFlags.None))],
                    [
                        Expect.Payment(false, (Id(maker, made[0]), XahauOfferChange.Taken)),
                        Expect.Payment(false,
                            (Id(maker, made[2]), XahauOfferChange.Taken),
                            (Id(maker, made[3]), XahauOfferChange.TakenInPart)),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual(Token("LQA", issuer, "10"), quotes[0].Received);
                        Assert.AreEqual(Drops(1_000_000), quotes[0].Spent);
                        // The 1500000 left after the first offer buy of the second 1500000 / 202499.9999772188, rounded down:
                        // 7.407407408240738, and the sum is cut to 16 digits.
                        Assert.AreEqual(Token("LQB", issuer, "17.40740740824073"), quotes[1].Received);
                        Assert.AreEqual(Drops(2_500_000), quotes[1].Spent);
                    });
            });
        }

        // Each path gives one of the six that are wanted, so every one of them is needed.
        [TestMethod]
        public async Task TestIQuote_SixPaths()
        {
            string[] codes = ["PA1", "PA2", "PA3", "PA4", "PA5", "PA6"];
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party sender, Party maker, Party destination) = (parties[0], parties[1], parties[2]);
                await world.HoldAsync(issuer, "10", [maker], [.. codes, "EUR"]);
                await world.DoAsync((destination, Trust(destination, "EUR", issuer)));
                uint[] made = await world.DoAsync(codes
                    .SelectMany((code, i) => new[]
                    {
                        (maker, (XahauTransaction)Offer(maker, Drops(100_000 + 1_000 * i), Token(code, issuer, "1"))),
                        (maker, Offer(maker, Token(code, issuer, "1"), Eur(issuer, "1"))),
                    })
                    .ToArray());

                return new QuoteScene(
                    [
                        (sender, Pay(sender, destination, Eur(issuer, "6")) with
                        {
                            SendMax = Drops(2_000_000),
                            Paths = codes
                                .Select(code => new[] { XahauPathStep.Create(null, code, issuer.Address) })
                                .ToArray(),
                            TypeFlags = PaymentFlags.tfNoRippleDirect,
                        }),
                    ],
                    [Expect.Payment(true, made.Select(one => (Id(maker, one), XahauOfferChange.Taken)).ToArray())],
                    // 600000 and 0, 1000, and so on to 5000.
                    quotes => Assert.AreEqual(Drops(615_000), quotes[0].Spent));
            });
        }

        // To oneself in another currency the balances show both numbers. In one code, here the sender's own CHF for the
        // issuer's, they show only the difference of its lines, so the two numbers are what the offers gave and got.
        [TestMethod]
        public async Task TestIQuote_APaymentToOneselfThroughTwoBooks()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party sender, Party maker) = (parties[0], parties[1]);
                await world.HoldAsync(issuer, "100", [sender], "USD", "CHF");
                XahauAmount Own(string value) => Token("CHF", sender, value);
                await world.HoldAsync(issuer, "100", [maker], "EUR", "CHF");
                await world.DoAsync((maker, Trust(maker, "USD", issuer)), (sender, Trust(sender, "EUR", issuer)));
                XahauAmount Chf(string value) => Token("CHF", issuer, value);
                uint[] made = await world.DoAsync(
                    (maker, Offer(maker, Usd(issuer, "10"), Drops(500_000))),
                    (maker, Offer(maker, Drops(500_000), Eur(issuer, "5"))),
                    // It wants the sender's own CHF, not the issuer's.
                    (maker, Offer(maker, Own("10"), Drops(1_000_000))),
                    (maker, Offer(maker, Drops(1_000_000), Chf("12"))));

                IReadOnlyList<IReadOnlyList<XahauPathStep>> throughXah = [[XahauPathStep.Create(null, "XAH", null)]];
                return new QuoteScene(
                    [
                        (sender, Pay(sender, sender, Eur(issuer, "5")) with
                        {
                            SendMax = Usd(issuer, "20"),
                            Paths = throughXah,
                        }),
                        (sender, Pay(sender, sender, Chf("12")) with
                        {
                            SendMax = Own("10"),
                            Paths = throughXah,
                            TypeFlags = PaymentFlags.tfNoRippleDirect,
                        }),
                    ],
                    [
                        Expect.Payment(true,
                            (Id(maker, made[0]), XahauOfferChange.Taken),
                            (Id(maker, made[1]), XahauOfferChange.Taken)),
                        Expect.Payment(true,
                            (Id(maker, made[2]), XahauOfferChange.Taken),
                            (Id(maker, made[3]), XahauOfferChange.Taken)),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual(Usd(issuer, "10"), quotes[0].Spent);
                        Assert.AreEqual(Eur(issuer, "5"), quotes[0].Received);
                        Assert.AreEqual(Own("10"), quotes[1].Spent);
                        Assert.AreEqual(Chf("12"), quotes[1].Received);
                        Assert.AreEqual(112m, Line(quotes[1], sender, issuer, "CHF").After);
                    });
            });
        }

        // The sender's own token for itself, through XAH: no direct step is made, since the sender is the issuer at both
        // ends. One maker buys its CHF at 100000 drops, the other sells it at 125000.
        [TestMethod]
        public async Task TestIQuote_APaymentToOneselfInItsOwnToken()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party sender = await world.IssuerAsync();
                Party[] makers = await world.AccountsAsync(2);
                (Party buys, Party sells) = (makers[0], makers[1]);
                XahauAmount Chf(string value) => Token("CHF", sender, value);
                await world.DoAsync((sells, Trust(sells, "CHF", sender)));
                await world.DoAsync((sender, Pay(sender, sells, Chf("8"))));
                uint[] made = await world.DoAsync(
                    (buys, Offer(buys, Chf("10"), Drops(1_000_000))),
                    (sells, Offer(sells, Drops(1_000_000), Chf("8"))));

                return new QuoteScene(
                    [
                        (sender, Pay(sender, sender, Chf("8")) with
                        {
                            SendMax = Chf("10"),
                            Paths = [[XahauPathStep.Create(null, "XAH", null)]],
                            TypeFlags = PaymentFlags.tfNoRippleDirect,
                        }),
                    ],
                    [
                        Expect.Payment(true,
                            (Id(buys, made[0]), XahauOfferChange.Taken),
                            (Id(sells, made[1]), XahauOfferChange.Taken)),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual(Chf("10"), quotes[0].Spent);
                        Assert.AreEqual(Chf("8"), quotes[0].Received);
                        Assert.AreEqual(10m, Line(quotes[0], buys, sender, "CHF").After);
                        Assert.AreEqual(0m, Line(quotes[0], sells, sender, "CHF").After);
                    });
            });
        }

        // XAH is sent, so no direct step comes first: the books are XAH for USD, USD for GBP and GBP for USD, and the third
        // is refused only because a second book would give USD (BookStep.cpp, check): no fee is taken.
        [TestMethod]
        public async Task TestIQuote_APathThatVisitsABookTwiceIsNotApplied()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await NotAppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party sender, Party destination) = (parties[0], parties[1]);
                await world.DoAsync((destination, Trust(destination, "EUR", issuer)));

                return new QuoteScene(
                    [
                        (sender, Pay(sender, destination, Eur(issuer, "1")) with
                        {
                            SendMax = Drops(1_000_000),
                            Paths =
                            [
                                [
                                    XahauPathStep.Create(null, "USD", issuer.Address),
                                    XahauPathStep.Create(null, "GBP", issuer.Address),
                                    XahauPathStep.Create(null, "USD", issuer.Address),
                                ],
                            ],
                        }),
                    ],
                    [Expect.Payment(null)],
                    quotes => { });
            }, "temBAD_PATH_LOOP");
        }

        private static XahauTransaction DepositAuth(Party party)
            => new AccountSet { Account = party.Address, SetFlag = AccountSetAsfFlag.asfDepositAuth };
    }
}
