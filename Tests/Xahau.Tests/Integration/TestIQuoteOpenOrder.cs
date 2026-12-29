using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Methods;
using Xahau.Wallet;

using static Xahau.Tests.Integration.OrderMarket;
using static Xahau.Tests.Integration.QuoteWorld;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// <see cref="QuoteSamples.OneOpenOrderAsync"/> against submissions that are late, lost or unanswered. The node
    /// closes a ledger every few seconds.
    /// </summary>
    [TestClass]
    public class TestIQuoteOpenOrder
    {
        [TestMethod]
        public async Task TestIOneOpenOrder_AnOrderThatReachesTheNodeFourLedgersLateIsTheOnlyOne()
        {
            await using OrderMarket market = await OrderMarket.OpenAsync(offered: "100");
            int orders = 0;
            uint sentAt = 0;
            Task<XahauResponse<SubmitResponse>>? delivery = null;
            IXahauClient late = Faulty.Over(market.Client, (request, deliver) =>
            {
                delivery = Later(async () =>
                {
                    sentAt = await ValidatedAsync();
                    await LedgerAsync(sentAt + 4);
                    return await deliver();
                });
                throw new TimeoutException("The answer did not come.");
            });
            uint sequence = await market.World.SequenceAsync(market.Taker);

            await market.BuyTenAsync((signed, record, stop) =>
            {
                orders++;
                return late.Submit(signed, record, stop);
            });

            Assert.AreEqual(1, orders, "one order, not one for each ledger");
            Assert.AreEqual("tesSUCCESS", (await delivery!).Result.EngineResult);
            Assert.AreEqual(sequence + 1, await market.World.SequenceAsync(market.Taker));
            Assert.AreEqual(10m, await market.HeldAsync());
            Assert.IsTrue(
                (await XahauStand.AccountAsync(market.Taker.Address))["PreviousTxnLgrSeq"]!.GetValue<uint>() > sentAt + 4,
                "it was applied after it was held back");
            market.AssertNothingLeft();
        }

        [TestMethod]
        public async Task TestIOneOpenOrder_AfterARestartTheStoredOrderIsFollowedAndNoOtherIsMade()
        {
            await using OrderMarket market = await OrderMarket.OpenAsync(offered: "100");
            using CancellationTokenSource stopped = new(Limit);
            Task<XahauResponse<SubmitResponse>>? delivery = null;
            XahauPendingTransaction? stored = null;
            IXahauClient dying = Faulty.Over(market.Client, (request, deliver) =>
            {
                // Read here: afterwards the sample could have written it too late.
                stored = market.State().Pending;
                delivery = Later(async () =>
                {
                    await LedgerAsync(await ValidatedAsync() + 4);
                    return await deliver();
                });
                // The program ends while the order is on its way.
                stopped.Cancel();
                throw new TimeoutException("The answer did not come.");
            });
            uint sequence = await market.World.SequenceAsync(market.Taker);

            await Assert.ThrowsAsync<OperationCanceledException>(() => market.BuyTenAsync(
                (signed, record, stop) => dying.Submit(signed, record, stop), stopped.Token));
            Assert.IsNotNull(stored, "the record is there before the node has the order");

            await using XahauClient again = await RpcStand.ConnectAsync();
            await market.BuyTenAsync(
                (_, _, _) => throw new AssertFailedException("no second order"), client: again);

            Assert.AreEqual("tesSUCCESS", (await delivery!).Result.EngineResult);
            Assert.AreEqual(sequence + 1, await market.World.SequenceAsync(market.Taker));
            Assert.AreEqual(10m, await market.HeldAsync());
            market.AssertNothingLeft();
        }

        [TestMethod]
        public async Task TestIOneOpenOrder_AnOrderThatExpiresIsReplacedOnlyThen()
        {
            await using OrderMarket market = await OrderMarket.OpenAsync(offered: "100");
            XahauPendingTransaction? lost = null;
            IXahauClient lossy = Faulty.Over(
                market.Client, (_, _) => throw new TimeoutException("The node never got it."));
            int orders = 0;
            uint sequence = await market.World.SequenceAsync(market.Taker);

            await market.BuyTenAsync(
                async (signed, record, stop) =>
                {
                    orders++;
                    if (orders == 1)
                    {
                        try
                        {
                            await lossy.Submit(signed, record, stop);
                        }
                        finally
                        {
                            lost = market.State().Pending;
                        }
                        return;
                    }
                    Assert.IsTrue(await ValidatedAsync() >= lost!.LastLedgerSequence, "only when the first cannot come");
                    await market.Client.Submit(signed, record, stop);
                },
                distance: 6);

            Assert.AreEqual(2, orders);
            Assert.AreEqual(sequence + 1, await market.World.SequenceAsync(market.Taker), "the number of the lost one");
            Assert.AreEqual(10m, await market.HeldAsync());
            market.AssertNothingLeft();
        }

        [TestMethod]
        public async Task TestIOneOpenOrder_AnOutcomeThatCannotBeToldStopsTheLoopAndKeepsTheRecord()
        {
            await using OrderMarket market = await OrderMarket.OpenAsync(offered: "100");
            int orders = 0;

            InvalidOperationException stopped = await Assert.ThrowsAsync<InvalidOperationException>(
                () => market.BuyTenAsync(
                    async (signed, record, stop) =>
                    {
                        orders++;
                        // Another program of the account takes the number while the order is being made.
                        await market.World.DoAsync((market.Taker, Pay(market.Taker, market.Maker, Drops(1))));
                        await market.Client.Submit(signed, record, stop);
                    },
                    distance: 6));

            Assert.IsInstanceOfType<XahauOutcomeUnknownException>(stopped.InnerException);
            Assert.AreEqual(1, orders);
            Assert.IsNotNull(market.State().Pending, "the record stays");
            Assert.AreEqual(10m, market.State().Wanted);
            Assert.AreEqual(0m, await market.HeldAsync());
        }

        [TestMethod]
        public async Task TestIOneOpenOrder_WhatWasBoughtIsTakenOffWhatIsStillWanted()
        {
            await using OrderMarket market = await OrderMarket.OpenAsync(offered: "4");
            int orders = 0;

            Task buying = market.BuyTenAsync((signed, record, stop) =>
            {
                orders++;
                return market.Client.Submit(signed, record, stop);
            });
            DateTimeOffset deadline = DateTimeOffset.UtcNow + Limit;
            while (await market.HeldAsync() != 4m)
            {
                Assert.IsFalse(buying.IsCompleted, buying.Exception?.ToString());
                Assert.IsTrue(DateTimeOffset.UtcNow < deadline, "the first order was not applied");
                await Task.Delay(TimeSpan.FromSeconds(1));
            }
            // Nothing is left in the book: the loop sends nothing while its quote says that nothing is bought.
            await LedgerAsync(await ValidatedAsync() + 2);
            Assert.AreEqual(1, orders);
            await market.OfferAsync("20");
            await buying;

            Assert.AreEqual(2, orders);
            Assert.AreEqual(10m, await market.HeldAsync(), "6 more, not 10");
            market.AssertNothingLeft();
        }
    }
}
