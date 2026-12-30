using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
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
    /// The programs of <see cref="QuoteSamples"/> that replace two offers and that pay once, when answers are lost or
    /// the program dies.
    /// </summary>
    [TestClass]
    public class TestIQuoteRestarts
    {
        [TestMethod]
        public async Task TestIPayOnce_AfterARunThatDiedBeforeItsWaitNothingIsPaidAgain()
        {
            await using OrderMarket market = await OrderMarket.OpenAsync(offered: "100");
            (Party payer, Party issuer) = (market.Taker, market.Issuer);
            Party destination = (await market.World.AccountsAsync(1))[0];
            await market.World.IssueAsync(issuer, 0, "USD", (destination, "1"));
            uint before = await market.World.SequenceAsync(payer);
            string records = market.File("payment");
            int submissions = 0;
            bool isDead = false;
            IXahauClient dying = Faulty.Over(
                market.Client,
                async (_, deliver) =>
                {
                    XahauResponse<SubmitResponse> answer = await deliver();
                    submissions++;
                    isDead = true;
                    return answer;
                },
                () => isDead);
            Task<bool> Run(IXahauClient client, long limit = 3_000_000) => QuoteSamples.PayOnceAsync(
                client, new XahauWallet(payer.Key, market.Client.Network, payer.Address),
                Pay(payer, destination, Usd(issuer, "5")), Drops(limit),
                AutofillOptions.SignedBy(payer.Key), records);

            // Five USD cost more than this: there is no way to pay, and nothing is sent.
            Assert.IsFalse(await Run(market.Client, limit: 1_000));
            Assert.AreEqual(before, await market.World.SequenceAsync(payer));

            await Assert.ThrowsAsync<XahauOutcomeUnknownException>(() => Run(dying));
            IXahauClient counted = Faulty.Over(market.Client, (_, deliver) =>
            {
                submissions++;
                return deliver();
            });
            // The first of these learns that the payment is made, the second reads that it was.
            Assert.IsTrue(await Run(counted));
            Assert.IsTrue(await Run(counted));

            Assert.AreEqual(1, submissions);
            Assert.AreEqual(before + 1, await market.World.SequenceAsync(payer));
            JsonObject lines = await XahauStand.CallAsync(
                "account_lines", new JsonObject { ["account"] = destination.Address, ["ledger_index"] = "validated" });
            Assert.AreEqual("6", lines["lines"]!.AsArray().Single()!["balance"]!.GetValue<string>(), "5 once");
            Assert.AreEqual(0, Directory.GetFiles(records, "*.json").Length);
        }

        [TestMethod]
        [DataRow(2, DisplayName = "the answer of the second submission is lost")]
        [DataRow(1, DisplayName = "the answer of the first submission is lost")]
        public async Task TestIReplacingTwoOffers_WhatWasSentIsSettled(int lostAnswer)
        {
            await using OrderMarket market = await OrderMarket.OpenAsync(offered: "100");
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

            List<XahauTransactionOutcome> landed = new();
            await QuoteSamples.SettleAsync(market.Client, records, landed.Add);
            Assert.AreEqual(submissions, landed.Count, "the caller is told what landed");
            Assert.AreEqual(0, Directory.GetFiles(records).Length);
        }

        [TestMethod]
        public async Task TestIReplacingOpenOffers_AfterARunThatDiedBeforeItsWaitNothingIsSentAgain()
        {
            await using OrderMarket market = await OrderMarket.OpenAsync(offered: "100");
            (Party maker, Party issuer) = (market.Maker, market.Issuer);
            uint bid = (await market.World.DoAsync((maker, Offer(maker, Usd(issuer, "1"), Drops(400_000)))))[0];
            uint ask = (await market.World.DoAsync((maker, Offer(maker, Drops(600_000), Usd(issuer, "1")))))[0];
            uint before = await market.World.SequenceAsync(maker);
            string records = market.File("records");
            int submissions = 0;
            bool isDead = false;
            IXahauClient dying = Faulty.Over(
                market.Client,
                async (_, deliver) =>
                {
                    XahauResponse<SubmitResponse> answer = await deliver();
                    isDead = ++submissions == 2;
                    return answer;
                },
                () => isDead);
            Task Run(IXahauClient client) => QuoteSamples.ReplaceOpenOffersAsync(
                client, new XahauWallet(maker.Key, market.Client.Network, maker.Address),
                Offer(maker, Usd(issuer, "1"), Drops(410_000)), Offer(maker, Drops(590_000), Usd(issuer, "1")),
                bid, ask, AutofillOptions.SignedBy(maker.Key), records);

            // Both are sent, and the program learns of neither.
            await Assert.ThrowsAsync<AggregateException>(() => Run(dying));
            Assert.AreEqual(2, Directory.GetFiles(records, "*.json").Length);

            int again = 0;
            IXahauClient counted = Faulty.Over(market.Client, (_, deliver) =>
            {
                again++;
                return deliver();
            });
            InvalidOperationException applied =
                await Assert.ThrowsAsync<InvalidOperationException>(() => Run(counted));
            StringAssert.Contains(applied.Message, "An earlier run was applied");
            // The records are gone now: the offers that are open say the same.
            InvalidOperationException gone = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(counted));
            StringAssert.Contains(gone.Message, "is not open any more");

            Assert.AreEqual(0, again);
            Assert.AreEqual(before + 2, await market.World.SequenceAsync(maker), "one bid and one ask, not two of each");
        }
    }
}
