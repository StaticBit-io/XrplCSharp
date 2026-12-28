using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Methods;
using Xahau.Wallet;

using static Xahau.Tests.Integration.QuoteWorld;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// The samples of <see cref="QuoteSamples"/> that keep records, against submissions that are late, lost or
    /// unanswered. The node closes a ledger every few seconds.
    /// </summary>
    [TestClass]
    public class TestIQuoteOpenOrder
    {
        /// <summary>What one USD of the book costs, in drops of XAH.</summary>
        private const long Price = 500_000;

        private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

        [TestMethod]
        public async Task TestIOneOpenOrder_AnOrderThatReachesTheNodeFourLedgersLateIsTheOnlyOne()
        {
            await using Market market = await Market.OpenAsync(offered: "100");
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
            await using Market market = await Market.OpenAsync(offered: "100");
            using CancellationTokenSource stopped = new(Limit);
            Task<XahauResponse<SubmitResponse>>? delivery = null;
            IXahauClient dying = Faulty.Over(market.Client, (request, deliver) =>
            {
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
            Assert.IsNotNull(market.State().Pending, "the record is there before the node has the order");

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
            await using Market market = await Market.OpenAsync(offered: "100");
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
        public async Task TestIOneOpenOrder_WhatWasBoughtIsTakenOffWhatIsStillWanted()
        {
            await using Market market = await Market.OpenAsync(offered: "4");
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

        [TestMethod]
        [DataRow(2, DisplayName = "the answer of the second submission is lost")]
        [DataRow(1, DisplayName = "the answer of the first submission is lost")]
        public async Task TestIReplacingTwoOffers_WhatWasSentIsSettled(int lostAnswer)
        {
            await using Market market = await Market.OpenAsync(offered: "100");
            (Party maker, Party issuer) = (market.Maker, market.Issuer);
            uint bid = (await market.World.DoAsync((maker, Offer(maker, Usd(issuer, "1"), Drops(400_000)))))[0];
            uint ask = (await market.World.DoAsync((maker, Offer(maker, Drops(600_000), Usd(issuer, "1")))))[0];
            int submissions = 0;
            IXahauClient faulty = Faulty.Over(market.Client, async (_, deliver) =>
            {
                XahauResponse<SubmitResponse> answer = await deliver();
                return ++submissions == lostAnswer ? throw new TimeoutException("The answer did not come.") : answer;
            });
            string records = market.File("records");

            Task replacing = QuoteSamples.ReplaceTwoOffersAsync(
                faulty, new XahauWallet(maker.Key, market.Client.Network, maker.Address),
                Offer(maker, Usd(issuer, "1"), Drops(410_000)), Offer(maker, Drops(590_000), Usd(issuer, "1")),
                bid, ask, AutofillOptions.SignedBy(maker.Key), QuoteSamples.RecordsIn(records));

            if (lostAnswer == 2)
            {
                // Both were sent, and the wait finds both in the ledger.
                await replacing;
            }
            else
            {
                // The second was never sent, and the caller is told so.
                AggregateException error = await Assert.ThrowsAsync<AggregateException>(() => replacing);
                Assert.IsInstanceOfType<XahauOutcomeUnknownException>(error.InnerExceptions.Single());
            }
            Assert.AreEqual(lostAnswer == 2 ? 2 : 1, submissions);
            Assert.AreEqual(submissions, Directory.GetFiles(records, "*.json").Length, "a record for each that was sent");

            // The node has: the offer of the market itself, and the two of the case, of which the ask can be the old one.
            JsonObject offers = await XahauStand.CallAsync(
                "account_offers", new JsonObject { ["account"] = maker.Address, ["ledger_index"] = "validated" });
            string[] paid = offers["offers"]!.AsArray()
                .Select(offer => offer!["taker_pays"] is JsonValue drops ? drops.GetValue<string>() : null)
                .Where(drops => drops is not null)
                .Order()
                .ToArray()!;
            CollectionAssert.AreEqual(
                new[] { "50000000", lostAnswer == 2 ? "590000" : "600000" }.Order().ToArray(), paid);

            await QuoteSamples.SettleAsync(market.Client, records);
            Assert.AreEqual(0, Directory.GetFiles(records).Length);
        }

        private static async Task<uint> ValidatedAsync()
        {
            JsonObject answer = await XahauStand.CallAsync("ledger", new JsonObject { ["ledger_index"] = "validated" });
            return uint.Parse(answer["ledger_index"]!.ToString());
        }

        private static async Task LedgerAsync(uint index)
        {
            DateTimeOffset deadline = DateTimeOffset.UtcNow + Limit;
            while (await ValidatedAsync() < index)
            {
                Assert.IsTrue(DateTimeOffset.UtcNow < deadline, $"ledger {index} was not validated");
                await Task.Delay(TimeSpan.FromMilliseconds(500));
            }
        }

        private static Task<T> Later<T>(Func<Task<T>> action) => Task.Run(action);

        /// <summary>A maker that sells USD for XAH, and a taker without a line.</summary>
        private sealed class Market : IAsyncDisposable
        {
            private readonly string _folder = Directory.CreateTempSubdirectory("xahau-open-order").FullName;

            internal XahauClient Client { get; private init; } = null!;

            internal QuoteWorld World { get; private init; } = null!;

            internal Party Issuer { get; private set; } = null!;

            internal Party Maker { get; private set; } = null!;

            internal Party Taker { get; private set; } = null!;

            internal static async Task<Market> OpenAsync(string offered)
            {
                XahauClient client = await RpcStand.ConnectAsync();
                Market market = new() { Client = client, World = new QuoteWorld(client) };
                market.Issuer = await market.World.IssuerAsync();
                Party[] parties = await market.World.AccountsAsync(2);
                (market.Maker, market.Taker) = (parties[0], parties[1]);
                await market.World.IssueAsync(market.Issuer, 0, "USD", (market.Maker, "1000"));
                await market.OfferAsync(offered);
                return market;
            }

            internal Task<uint[]> OfferAsync(string usd)
                => World.DoAsync((Maker, Offer(Maker, Drops((long)(Price * decimal.Parse(usd))), Usd(Issuer, usd))));

            /// <summary>Runs the sample for 10 USD at the price of the book.</summary>
            internal async Task BuyTenAsync(
                Func<XahauSignature, XahauSubmitOptions, CancellationToken, Task> send,
                CancellationToken? stop = null, IXahauClient? client = null, uint distance = 20)
            {
                using CancellationTokenSource limit = new(Limit);
                await QuoteSamples.OneOpenOrderAsync(
                    client ?? Client, new XahauWallet(Taker.Key, Client.Network, Taker.Address), Usd(Issuer, "10"), Price,
                    File("order.json"), send,
                    AutofillOptions.SignedBy(Taker.Key) with { LastLedgerDistance = distance }, stop ?? limit.Token);
            }

            internal string File(string name) => Path.Combine(_folder, name);

            internal OpenOrder State()
                => JsonSerializer.Deserialize<OpenOrder>(System.IO.File.ReadAllText(File("order.json")))!;

            internal void AssertNothingLeft()
                => Assert.AreEqual(new OpenOrder(0, null), State());

            internal async Task<decimal> HeldAsync()
            {
                JsonObject answer = await XahauStand.CallAsync(
                    "account_lines", new JsonObject { ["account"] = Taker.Address, ["ledger_index"] = "validated" });
                JsonNode? line = answer["lines"]!.AsArray().SingleOrDefault();
                return line is null
                    ? 0
                    : decimal.Parse(line["balance"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);
            }

            public async ValueTask DisposeAsync()
            {
                World.Dispose();
                await Client.DisposeAsync();
                Directory.Delete(_folder, recursive: true);
            }
        }

        /// <summary>A client whose submissions go through the function of a test. All else goes to the client behind.</summary>
        public class Faulty : DispatchProxy
        {
            private IXahauClient _client = null!;
            private Func<SubmitRequest, Func<Task<XahauResponse<SubmitResponse>>>, Task<XahauResponse<SubmitResponse>>> _submit = null!;

            internal static IXahauClient Over(
                IXahauClient client,
                Func<SubmitRequest, Func<Task<XahauResponse<SubmitResponse>>>, Task<XahauResponse<SubmitResponse>>> submit)
            {
                IXahauClient proxy = Create<IXahauClient, Faulty>();
                ((Faulty)proxy)._client = client;
                ((Faulty)proxy)._submit = submit;
                return proxy;
            }

            /// <inheritdoc />
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
                => args is [SubmitRequest request, CancellationToken]
                    // Without the token of the caller: what is delivered later is not given up with the caller.
                    ? _submit(request, () => _client.Request<SubmitResponse>(request, CancellationToken.None))
                    : targetMethod!.Invoke(_client, args);
        }
    }
}
