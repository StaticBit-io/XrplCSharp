using System;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Utils;

using static Xahau.Tests.Integration.QuoteStand;
using static Xahau.Tests.Integration.QuoteWorld;

namespace Xahau.Tests.Integration
{
    /// <summary>The cases of the locks with the issuer as the low account of every line with its holders.</summary>
    [TestClass]
    public class TestIQuoteLocksIssuerLow : QuoteLockCases
    {
        private protected override bool IssuerIsLow => true;
    }

    /// <summary>The same with the issuer as the high account, which turns the sign of each balance and lock.</summary>
    [TestClass]
    public class TestIQuoteLocksIssuerHigh : QuoteLockCases
    {
        private protected override bool IssuerIsLow => false;
    }

    /// <summary>Quotes on balances that token escrows and token channels have locked, against the stand.</summary>
    /// <remarks>
    /// The amounts are such that the balance less the lock is exact in sixteen digits. Where it is not, the library may
    /// refuse to quote a transaction that would spend all of it.
    /// </remarks>
    public abstract class QuoteLockCases
    {
        private const uint Hour = 3600;

        private protected abstract bool IssuerIsLow { get; }

        [TestMethod]
        [DataRow(true, DisplayName = "escrow")]
        [DataRow(false, DisplayName = "channel")]
        public async Task TestIQuote_AnOwnerGivesNoMoreThanItsLockLeaves(bool escrow)
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2, issuer, IssuerIsLow);
                (Party maker, Party taker) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 1_002_500_000, "USD", (maker, "100.0000000000001"), (taker, "1"));
                XahauAmount locked = Usd(issuer, "30.0000000000001");
                XahauTransaction locking = escrow
                    ? await EscrowAsync(maker, taker, locked)
                    : Channel(maker, taker, locked);
                uint[] made = await world.DoAsync(
                    (maker, locking), (maker, Offer(maker, Drops(9_000_001), Usd(issuer, "90"))));

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, "80"), Drops(12_000_000), OfferCreateFlags.tfImmediateOrCancel))],
                    // 70 are free, and at 1.0025 they give 69.82543640897755. Where what the owner has limits an offer, the drops for
                    // it are rounded down and not up (BookStep.cpp:813-826): 6982544 at 9000001 for 90.
                    [Expect.Offer(false, Drops(6_982_544), (Id(maker, made[1]), XahauOfferChange.Unfunded))],
                    quotes =>
                    {
                        (decimal before, decimal after) = Line(quotes[0], maker, issuer);
                        Assert.AreEqual(100.0000000000001m, before);
                        // The locked part stays, but for the digits that the arithmetic cuts.
                        Assert.IsTrue(after >= 30.0000000000001m && after < 30.000000001m, after.ToString());
                        Assert.IsTrue(Value(quotes[0].Received) < 70, $"{quotes[0].EngineResult} {quotes[0].Received}");
                        Assert.IsNull(quotes[0].Offers.Single().TakerGets, "All that was unlocked is gone, and the offer with it.");
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_ASenderSpendsNoMoreThanItsLocksLeave()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(3, issuer, IssuerIsLow);
                (Party sender, Party maker, Party destination) = (parties[0], parties[1], parties[2]);
                await world.IssueAsync(issuer, 0, "USD", (sender, "100.0000000000001"), (maker, "1"), (destination, "1"));
                uint[] made = await world.DoAsync(
                    (sender, await EscrowAsync(sender, maker, Usd(issuer, "30.0000000000001"))),
                    (sender, Channel(sender, maker, Usd(issuer, "20.0000000000001"))),
                    (maker, Offer(maker, Usd(issuer, "90"), Drops(9_000_001))));

                return new QuoteScene(
                    [
                        (sender, Pay(sender, destination, Usd(issuer, "20"))),
                        (sender, Offer(sender, Drops(8_000_000), Usd(issuer, "90"), OfferCreateFlags.tfImmediateOrCancel)),
                    ],
                    // 80.0000000000001 less 50.0000000000002 locked: all of the 29.9999999999999 is given.
                    [
                        Expect.Payment(true),
                        Expect.Offer(
                            false, Usd(issuer, "29.9999999999999"), (Id(maker, made[2]), XahauOfferChange.TakenInPart)),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual(Usd(issuer, "20"), quotes[0].Spent);
                        decimal spent = Value(quotes[1].Spent);
                        Assert.IsTrue(spent > 29.999999m && spent < 30.000001m, $"{quotes[1].EngineResult} {quotes[1].Spent}");
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_AHolderInTheMiddleOfAPathPassesOnNoMoreThanItsLockLeaves()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                // It issues a token of its own to the sender, and passes on what it holds of the issuer's.
                Party middle = (await world.AccountsAsync(1, issuer, IssuerIsLow))[0];
                await world.DoAsync(
                    (middle, new AccountSet { Account = middle.Address, SetFlag = AccountSetAsfFlag.asfDefaultRipple }));
                Party sender = (await world.AccountsAsync(1, middle, IssuerIsLow))[0];
                Party destination = (await world.AccountsAsync(1, issuer, IssuerIsLow))[0];
                await world.DoAsync(
                    (middle, Trust(middle, "USD", issuer)),
                    (sender, Trust(sender, "USD", middle)),
                    (destination, Trust(destination, "USD", issuer)));
                await world.DoAsync(
                    (issuer, Pay(issuer, middle, Usd(issuer, "100"))), (middle, Pay(middle, sender, Usd(middle, "100"))));
                await world.DoAsync((middle, await EscrowAsync(middle, destination, Usd(issuer, "30.0000000000001"))));

                return new QuoteScene(
                    [
                        (sender, Pay(sender, destination, Usd(issuer, "90")) with
                        {
                            SendMax = Usd(middle, "100"),
                            TypeFlags = PaymentFlags.tfPartialPayment,
                        }),
                    ],
                    [Expect.Payment(false)],
                    quotes =>
                    {
                        XahauQuote quote = quotes[0];
                        decimal delivered = Value(quote.Received);
                        Assert.IsTrue(delivered > 69.999999m && delivered < 70.000001m, $"{quote.EngineResult} {quote.Received}");
                    });
            });
        }

        // For the issuer a line with a lock is one with nothing on it (View.cpp:367-390, DirectStep.cpp:474-487): a step to
        // the holder can carry the whole limit, whatever the holder has, while check reads the balance (:443-456).
        [TestMethod]
        public async Task TestIQuote_TheIssuerPaysAHolderWithALockUpToItsLimit()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2, issuer, IssuerIsLow);
                (Party holder, Party other) = (parties[0], parties[1]);
                await world.DoAsync(
                    (holder, Trust(holder, "USD", issuer, "100")), (other, Trust(other, "USD", issuer)));
                await world.DoAsync((issuer, Pay(issuer, holder, Usd(issuer, "80.00000000000001"))));
                await world.DoAsync((holder, await EscrowAsync(holder, other, Usd(issuer, "30"))));

                Payment Partial(string value) => Pay(issuer, holder, Usd(issuer, value)) with
                {
                    TypeFlags = PaymentFlags.tfPartialPayment,
                };
                return new QuoteScene(
                    [
                        // Below the limit; then more than is left below it, which the lock lets through; then nothing.
                        (issuer, Partial("10")),
                        (issuer, Partial("50")),
                        (issuer, Partial("5")),
                    ],
                    [Expect.Payment(true), Expect.Payment(true), Expect.Payment(null)],
                    quotes =>
                    {
                        Assert.AreEqual(Usd(issuer, "10"), quotes[0].Received);
                        // Without the rule for the issuer's side it would be 9.99999999999999.
                        Assert.AreEqual(Usd(issuer, "50"), quotes[1].Received);
                        Assert.AreEqual(140m, Line(quotes[1], holder, issuer).After, "above the limit of 100");
                        Assert.AreEqual("tecPATH_DRY", quotes[2].EngineResult);
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_AWholeBalanceThatIsLockedIsNothingToSpend()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2, issuer, IssuerIsLow);
                (Party maker, Party sender) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "100"), (sender, "100"));
                uint made = (await world.DoAsync((maker, Offer(maker, Drops(9_000_001), Usd(issuer, "90")))))[0];
                await world.DoAsync(
                    (maker, Channel(maker, sender, Usd(issuer, "100"))),
                    (sender, await EscrowAsync(sender, maker, Usd(issuer, "100"))));

                return new QuoteScene(
                    [
                        (sender, Offer(sender, Drops(1_000_000), Usd(issuer, "10"))),
                        (sender, Offer(sender, Usd(issuer, "80"), Drops(12_000_000))),
                    ],
                    // Nothing is exchanged: the whole of the second is placed, and it costs its 12000000 drops.
                    [
                        Expect.Offer(null, null),
                        Expect.Offer(false, Drops(12_000_000), (Id(maker, made), XahauOfferChange.Unfunded)),
                    ],
                    quotes =>
                    {
                        Assert.AreEqual("tecUNFUNDED_OFFER", quotes[0].EngineResult);
                        Assert.AreEqual(0m, Value(quotes[1].Received));
                        Assert.IsNotNull(((XahauOfferQuote)quotes[1]).Placed);
                    });
            });
        }

        [TestMethod]
        public async Task TestIQuote_AReleasedLockCanBeSpentAgain()
        {
            await using XahauClient client = await RpcStand.ConnectAsync();
            using QuoteWorld world = new(client);

            await AppliedAsync(client, async () =>
            {
                Party issuer = await world.IssuerAsync();
                Party[] parties = await world.AccountsAsync(2, issuer, IssuerIsLow);
                (Party maker, Party taker) = (parties[0], parties[1]);
                await world.IssueAsync(issuer, 0, "USD", (maker, "100"), (taker, "1"));
                EscrowCreate escrow = (EscrowCreate)await EscrowAsync(maker, taker, Usd(issuer, "40"), after: 12);
                uint[] made = await world.DoAsync(
                    (maker, escrow), (maker, Channel(maker, taker, Usd(issuer, "60"))));
                OfferCreate sell = Offer(maker, Drops(9_000_000), Usd(issuer, "90"));
                XahauMarket locked = await XahauMarket.LoadAsync(client, [sell]);
                XahauQuote refused = locked.Quote(sell with
                {
                    Fee = Drops(FeeDrops), Sequence = locked.NextSequence(maker.Address), NetworkId = NetworkId,
                });
                Assert.AreEqual("tecUNFUNDED_OFFER", refused.EngineResult);

                await LedgerClock.WaitPastAsync(escrow.FinishAfter!.Value);
                await world.DoAsync(
                    (maker, new EscrowFinish { Account = maker.Address, Owner = maker.Address, OfferSequence = made[0] }),
                    // The destination of a channel closes it at once, and what is left goes back.
                    (taker, new PaymentChannelClaim
                    {
                        Account = taker.Address,
                        Channel = LedgerIds.PayChannel(maker.Address, taker.Address, made[1]),
                        TypeFlags = PaymentChannelClaimFlags.tfClose,
                    }));
                uint placed = (await world.DoAsync((maker, sell)))[0];

                return new QuoteScene(
                    [(taker, Offer(taker, Usd(issuer, "90"), Drops(9_000_000)))],
                    // 60 of the 90 at 100000 drops each, and the rest of the taker's offer placed: 9000000 drops in all.
                    [Expect.Offer(false, Drops(9_000_000), (Id(maker, placed), XahauOfferChange.Unfunded))],
                    quotes =>
                    {
                        // The escrow went to the taker and the channel back to the maker: 60 of the offer's 90.
                        Assert.AreEqual(Usd(issuer, "60"), quotes[0].Received);
                        Assert.AreEqual(0m, Line(quotes[0], maker, issuer).After);
                    });
            });
        }

        private static async Task<XahauTransaction> EscrowAsync(
            Party owner, Party destination, XahauAmount amount, uint after = 24 * Hour)
            => new EscrowCreate
            {
                Account = owner.Address,
                Destination = destination.Address,
                Amount = amount,
                FinishAfter = await LedgerClock.NowAsync() + after,
            };

        private static XahauTransaction Channel(Party owner, Party destination, XahauAmount amount)
            => new PaymentChannelCreate
            {
                Account = owner.Address,
                Destination = destination.Address,
                Amount = amount,
                SettleDelay = Hour,
                PublicKey = owner.Key.PublicKey,
            };
    }
}
