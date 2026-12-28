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
    /// <summary>Quotes over several books, and over the books that need care with their names, against the stand.</summary>
    [TestClass]
    public class TestIQuoteBooks
    {
        // For each pair the maker sells B for A directly, and sells XAH for A and B for XAH, which is the bridge.
        [TestMethod]
        public async Task TestIQuote_ABridgeThatIsWorseBetterOrTakenWithTheDirectBook()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party taker) = (parties[0], parties[1]);
                string[] sold = ["DWA", "DBA", "MXA"];
                string[] bought = ["DWB", "DBB", "MXB"];
                await world.HoldAsync(issuer, "100", [maker], [.. sold, .. bought]);
                await world.HoldAsync(issuer, "100", [taker], sold);
                XahauAmount A(int pair, string value) => Token(sold[pair], issuer, value);
                XahauAmount B(int pair, string value) => Token(bought[pair], issuer, value);
                uint[] made = await world.DoAsync(
                    // The direct book is at 1 A for B, the bridge at 1.25.
                    (maker, Offer(maker, A(0, "10"), B(0, "10"))),
                    (maker, Offer(maker, A(0, "10"), Drops(1_000_000))),
                    (maker, Offer(maker, Drops(1_000_000), B(0, "8"))),
                    // The direct book is at 1.25, the bridge at 0.8.
                    (maker, Offer(maker, A(1, "12.5"), B(1, "10"))),
                    (maker, Offer(maker, A(1, "8"), Drops(1_000_000))),
                    (maker, Offer(maker, Drops(1_000_000), B(1, "10"))),
                    // The direct book has a little more than 4 for 4, the bridge 8 at 1.25.
                    (maker, Offer(maker, A(2, "4"), B(2, "4.123456789012345"))),
                    (maker, Offer(maker, A(2, "10.00000000000003"), Drops(1_000_000))),
                    (maker, Offer(maker, Drops(1_000_000), B(2, "8"))));

                return new QuoteScene(
                    [
                        (taker, Offer(taker, B(0, "10"), A(0, "15"))),
                        (taker, Offer(taker, B(1, "10"), A(1, "15"))),
                        (taker, Offer(taker, B(2, "10"), A(2, "20"))),
                    ],
                    [
                        Expect.Offer(true, A(0, "10"), (Id(maker, made[0]), XahauOfferChange.Taken)),
                        Expect.Offer(true, A(1, "8"),
                            (Id(maker, made[4]), XahauOfferChange.Taken),
                            (Id(maker, made[5]), XahauOfferChange.Taken)),
                        // The direct offer whole, then 5.876543210987655 through the bridge: at 125000 drops each, 734568 drops
                        // rounded up, which cost 7.345680000000023, rounded up too. With the 4, cut to what the balance of
                        // 100 keeps.
                        Expect.Offer(true, A(2, "11.34568000000002"),
                            (Id(maker, made[6]), XahauOfferChange.Taken),
                            (Id(maker, made[7]), XahauOfferChange.TakenInPart),
                            (Id(maker, made[8]), XahauOfferChange.TakenInPart)),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual(A(0, "10"), quotes[0].Spent);
                        Assert.AreEqual(A(1, "8"), quotes[1].Spent);
                        Assert.AreEqual(A(2, "11.34568000000002"), quotes[2].Spent);
                        Assert.AreEqual(B(2, "10"), quotes[2].Received);
                    });
            });
        }

        // An offer of the sender on the other side is removed and not taken, also when the offer ends with tecKILLED.
        [TestMethod]
        public async Task TestIQuote_AnOfferRemovesItsOwnOnTheOtherSide()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party sender) = (parties[0], parties[1]);
                await world.HoldAsync(issuer, "100", [maker, sender], "SCA", "SCB");
                XahauAmount A(string value) => Token("SCA", issuer, value);
                XahauAmount B(string value) => Token("SCB", issuer, value);
                uint[] made = await world.DoAsync(
                    // The sender's own offers are better than the maker's.
                    (sender, Offer(sender, Drops(1_000_000), A("10"))),
                    (maker, Offer(maker, Drops(1_100_000), A("10.00000000000003"))),
                    (sender, Offer(sender, Drops(1_000_000), B("10"))));

                return new QuoteScene(
                    [
                        (sender, Offer(sender, A("7.123456789012345"), Drops(900_000))),
                        (sender, Offer(sender, B("10"), Drops(1_200_000), OfferCreateFlags.tfImmediateOrCancel)),
                    ],
                    [
                        // 7.123456789012345 at 1100000 drops for 10.00000000000003 is 783580.25 drops, rounded up.
                        Expect.Offer(true, Drops(783_581),
                            (Id(sender, made[0]), XahauOfferChange.SelfCrossed),
                            (Id(maker, made[1]), XahauOfferChange.TakenInPart)),
                        Expect.Offer(null, null, (Id(sender, made[2]), XahauOfferChange.SelfCrossed)),
                    ],
                    quotes =>
                    {
                        // The balance of 100 keeps 13 decimals of what comes to it.
                        Assert.AreEqual(A("7.1234567890123"), quotes[0].Received);
                        Assert.AreEqual("tecKILLED", quotes[1].EngineResult);
                    });
            });
        }

        // XRP is an ordinary code of a token on Xahau: the native asset is XAH.
        [TestMethod]
        public async Task TestIQuote_ATokenWithTheCodeXrpInABookAndAsAStepOfAPath()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3);
                (Party maker, Party taker, Party destination) = (parties[0], parties[1], parties[2]);
                await world.HoldAsync(issuer, "100", [maker], "XRP", "EUR");
                await world.HoldAsync(issuer, "100", [taker], "USD", "GBP");
                await world.DoAsync(
                    (maker, Trust(maker, "USD", issuer)), (maker, Trust(maker, "GBP", issuer)),
                    (destination, Trust(destination, "EUR", issuer)));
                XahauAmount Xrp(string value) => Token("XRP", issuer, value);
                uint[] made = await world.DoAsync(
                    (maker, Offer(maker, Drops(1_000_000), Xrp("10"))),
                    (maker, Offer(maker, Usd(issuer, "5"), Xrp("10"))),
                    (maker, Offer(maker, Token("GBP", issuer, "10.00000000000007"), Xrp("20"))),
                    (maker, Offer(maker, Xrp("20.00000000000003"), Eur(issuer, "7"))));

                return new QuoteScene(
                    [
                        (taker, Offer(taker, Xrp("10"), Drops(1_000_000))),
                        (taker, Offer(taker, Xrp("10"), Usd(issuer, "5"))),
                        (taker, Pay(taker, destination, Eur(issuer, "3.000000000000001")) with
                        {
                            SendMax = Token("GBP", issuer, "20"),
                            Paths = [[XahauPathStep.Create(null, "XRP", issuer.Address)]],
                            TypeFlags = PaymentFlags.tfNoRippleDirect,
                        }),
                    ],
                    [
                        Expect.Offer(true, Drops(1_000_000), (Id(maker, made[0]), XahauOfferChange.Taken)),
                        Expect.Offer(true, Usd(issuer, "5"), (Id(maker, made[1]), XahauOfferChange.Taken)),
                        Expect.Payment(true,
                            (Id(maker, made[2]), XahauOfferChange.TakenInPart),
                            (Id(maker, made[3]), XahauOfferChange.TakenInPart)),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual(Xrp("10"), quotes[0].Received);
                        Assert.AreEqual(Xrp("10"), quotes[1].Received);
                        // Back from the EUR: 8.571428571428586 of the token XRP, rounded up, and for them 4.285714285714324
                        // GBP, rounded up, of which the balance of 100 keeps 13 decimals.
                        Assert.AreEqual(Token("GBP", issuer, "4.2857142857143"), quotes[2].Spent);
                        Assert.AreEqual(Eur(issuer, "3.000000000000001"), quotes[2].Received);
                    });
            });
        }

        // A code of 40 digits, and one asset written as three characters in the book and as digits by the taker.
        [TestMethod]
        public async Task TestIQuote_ACurrencyWrittenInDigits()
        {
            const string Named = "4D79546F6B656E00000000000000000000000000";
            const string Dollar = "0000000000000000000000005553440000000000";
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2);
                (Party maker, Party taker) = (parties[0], parties[1]);
                await world.HoldAsync(issuer, "100", [maker], Named, "USD");
                uint[] made = await world.DoAsync(
                    (maker, Offer(maker, Drops(1_000_000), Token(Named, issuer, "10"))),
                    (maker, Offer(maker, Drops(2_000_000), Usd(issuer, "10"))));

                return new QuoteScene(
                    [
                        (taker, Offer(taker, Token(Named, issuer, "10"), Drops(1_000_000))),
                        (taker, Offer(taker, Token(Dollar, issuer, "10"), Drops(2_000_000))),
                    ],
                    [
                        Expect.Offer(true, Drops(1_000_000), (Id(maker, made[0]), XahauOfferChange.Taken)),
                        Expect.Offer(true, Drops(2_000_000), (Id(maker, made[1]), XahauOfferChange.Taken)),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual(10m, Value(quotes[0].Received));
                        Assert.AreEqual(10m, Value(quotes[1].Received));
                        Assert.AreEqual(90m, Line(quotes[1], maker, issuer).After);
                    });
            });
        }
    }
}
