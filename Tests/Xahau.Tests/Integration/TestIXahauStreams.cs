using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Methods;
using Xahau.Models.Subscriptions;
using Xahau.Models.Transactions;

using Xrpl.Tests;

using static Xahau.Tests.Integration.RpcStand;

namespace Xahau.Tests.Integration
{
    /// <summary>Subscriptions against the stand. The end of the connection is in <see cref="TestIXahauClient"/>.</summary>
    [TestClass]
    public class TestIXahauStreams
    {
        [TestMethod]
        public async Task TestIAccounts_AHookedPaymentArrivesProposedAndThenFinal()
        {
            TestAccount[] accounts = await Task.WhenAll(
                XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            (TestAccount sender, TestAccount hooked, TestAccount other) = (accounts[0], accounts[1], accounts[2]);
            await HookFixtures.InstallAsync(hooked.Address, hooked.Secret, HookFixture.Accept);
            await using XahauClient client = await ConnectAsync();
            Observed<TransactionStream> final = new();
            client.OnTransaction += Adding(final);
            Observed<ProposedTransactionStream> proposed = new();
            client.OnProposedTransaction += Adding(proposed);
            await CallAsync<SubscribeResponse>(client, new SubscribeRequest
            {
                Accounts = new[] { hooked.Address },
                AccountsProposed = new[] { hooked.Address },
            });

            await SubmitAsync(sender, "Payment", new JsonObject { ["Destination"] = other.Address, ["Amount"] = "3" });
            string hash = HashOf(await SubmitAsync(
                sender, "Payment", new JsonObject { ["Destination"] = hooked.Address, ["Amount"] = "7" }));

            TransactionStream message = await final.WaitAsync(_ => true);
            Assert.AreEqual(hash, message.Transaction.Hash, "the payment to another account came");
            AssertKnown(message);
            PaymentResponse payment = Assert.IsInstanceOfType<PaymentResponse>(message.Transaction);
            Assert.AreEqual("tesSUCCESS", message.EngineResult);
            Assert.AreEqual(XahauAmount.Native(7), payment.DeliveredAmount!.Amount);
            Assert.AreEqual(hooked.Address, payment.Meta!.HookExecutions!.Single().HookAccount);
            ProposedTransactionStream early = await proposed.WaitAsync(_ => true);
            Assert.AreEqual(hash, early.Transaction.Hash);
            Assert.IsNull(early.Transaction.DeliveredAmount);
            AssertKnown(early);
        }

        /// <summary>A node with the amendment XRPFees sends no <c>fee_ref</c>.</summary>
        [TestMethod]
        public async Task TestILedger_HasTheFeesInDropsAndNoFeeReference()
        {
            await using XahauClient client = await ConnectAsync();
            Observed<LedgerStream> ledgers = new();
            client.OnLedgerClosed += Adding(ledgers);

            SubscribeResponse answer = (await CallAsync<SubscribeResponse>(
                client, new SubscribeRequest { Streams = new[] { XahauStreams.Ledger } })).Result;
            LedgerStream closed = await ledgers.WaitAsync(_ => true);

            Assert.IsNotNull(answer.FeeBase);
            Assert.IsNull(answer.FeeRef);
            Assert.IsNotNull(closed.FeeBase);
            Assert.IsNull(closed.FeeRef);
        }

        [TestMethod]
        public async Task TestIBook_ItsOffersArriveUntilTheEnd()
        {
            (TestAccount issuer, TestAccount holder) = await IssuedAsync();
            JsonNode earlier = await SubmitAsync(holder, "OfferCreate", Offer(issuer, "1000000", "1"));
            await using XahauClient client = await ConnectAsync();
            Observed<TransactionStream> offers = new();
            client.OnTransaction += Adding(offers);
            Observed<LedgerStream> ledgers = new();
            client.OnLedgerClosed += Adding(ledgers);
            XahauBook[] books =
            {
                new()
                {
                    TakerPays = XahauIssue.Native,
                    TakerGets = XahauIssue.Issued("USD", issuer.Address),
                    Snapshot = true,
                    Both = true,
                },
            };

            SubscribeResponse answer = (await CallAsync<SubscribeResponse>(
                client, new SubscribeRequest { Books = books, Streams = new[] { XahauStreams.Ledger } })).Result;
            Assert.AreEqual(SequenceOf(earlier), answer.Bids!.Single().Sequence);
            Assert.AreEqual(0, answer.Asks!.Count);
            Assert.IsNotNull(answer.LedgerIndex);

            string hash = HashOf(await SubmitAsync(holder, "OfferCreate", Offer(issuer, "2000000", "1")));
            TransactionStream message = await offers.WaitAsync(_ => true);
            Assert.AreEqual(hash, message.Transaction.Hash);
            Assert.AreEqual("10", message.OwnerFunds);
            AssertKnown(message);

            await CallAsync<UnsubscribeResponse>(client, new UnsubscribeRequest { Books = books });
            JsonNode late = await SubmitAsync(holder, "OfferCreate", Offer(issuer, "3000000", "1"));
            // When the ledger after it is here, everything the node had to say about it has been said.
            uint index = late["ledger_index"]!.GetValue<uint>();
            await ledgers.WaitAsync(ledger => ledger.LedgerIndex > index);
            Assert.AreEqual(1, offers.Items.Count);
        }

        /// <summary>
        /// The node sends the offers of the direction opposite to the one that was named, while its snapshot has the named
        /// one. A book without a word about <c>Both</c> therefore means both.
        /// </summary>
        [TestMethod]
        public async Task TestIBook_OneSideAloneIsTheOpposite()
        {
            (TestAccount issuer, TestAccount holder) = await IssuedAsync();
            TestAccount taker = await XahauStand.FundAsync(50_000_000);
            JsonNode earlier = await SubmitAsync(holder, "OfferCreate", Offer(issuer, "3000000", "1"));
            await using XahauClient oneSided = await ConnectAsync();
            await using XahauClient standard = await ConnectAsync();
            Observed<TransactionStream> alone = new();
            oneSided.OnTransaction += Adding(alone);
            Observed<TransactionStream> all = new();
            standard.OnTransaction += Adding(all);
            Observed<LedgerStream>[] ledgers = { new(), new() };
            oneSided.OnLedgerClosed += Adding(ledgers[0]);
            standard.OnLedgerClosed += Adding(ledgers[1]);
            XahauBook book = new()
            {
                TakerPays = XahauIssue.Native,
                TakerGets = XahauIssue.Issued("USD", issuer.Address),
                Snapshot = true,
            };

            SubscribeResponse answer = (await CallAsync<SubscribeResponse>(
                standard, new SubscribeRequest { Books = new[] { book }, Streams = new[] { XahauStreams.Ledger } })).Result;
            book.Both = false;
            SubscribeResponse oneSide = (await CallAsync<SubscribeResponse>(
                oneSided, new SubscribeRequest { Books = new[] { book }, Streams = new[] { XahauStreams.Ledger } })).Result;
            Assert.AreEqual(SequenceOf(earlier), oneSide.Offers!.Single().Sequence);

            string named = HashOf(await SubmitAsync(holder, "OfferCreate", Offer(issuer, "2000000", "1")));
            JsonNode last = await SubmitAsync(taker, "OfferCreate", new JsonObject
            {
                ["TakerPays"] = Issued("1", issuer),
                ["TakerGets"] = "500000",
            });
            uint index = last["ledger_index"]!.GetValue<uint>();
            foreach (Observed<LedgerStream> closed in ledgers)
                await closed.WaitAsync(ledger => ledger.LedgerIndex > index);

            CollectionAssert.AreEqual(new[] { HashOf(last) }, alone.Items.Select(message => message.Transaction.Hash).ToArray());
            CollectionAssert.AreEqual(new[] { named, HashOf(last) }, all.Items.Select(message => message.Transaction.Hash).ToArray());
            Assert.AreEqual(SequenceOf(earlier), answer.Bids!.Single().Sequence);
        }

        [TestMethod]
        public async Task TestIPayments_SayWhatTheyDelivered()
        {
            (TestAccount issuer, TestAccount holder) = await IssuedAsync();
            await using XahauClient client = await ConnectAsync();
            Observed<TransactionStream> payments = new();
            client.OnTransaction += Adding(payments);
            await CallAsync<SubscribeResponse>(client, new SubscribeRequest { Accounts = new[] { holder.Address } });

            await SubmitAsync(issuer, "Payment", new JsonObject
            {
                ["Destination"] = holder.Address,
                ["Amount"] = Issued("2", issuer),
            });
            // The holder has 12 and takes no more than 100.
            await SubmitAsync(issuer, "Payment", new JsonObject
            {
                ["Destination"] = holder.Address,
                ["Amount"] = Issued("1000", issuer),
                ["Flags"] = 131072,
            });
            JsonNode failed = await XahauStand.SubmitAsync(
                new JsonObject
                {
                    ["TransactionType"] = "Payment",
                    ["Account"] = holder.Address,
                    ["Destination"] = issuer.Address,
                    ["Amount"] = Issued("500", issuer),
                },
                holder.Secret);

            await payments.WaitAsync(_ => true, occurrence: 3);
            XahauTransactionResponse[] received = payments.Items.Select(message => message.Transaction).ToArray();
            Assert.AreEqual(XahauAmount.Issued("USD", issuer.Address, "2"), received[0].DeliveredAmount!.Amount);
            Assert.AreEqual(XahauAmount.Issued("USD", issuer.Address, "88"), received[1].DeliveredAmount!.Amount);
            Assert.AreEqual("1000", ((PaymentResponse)received[1]).Amount!.Value);
            Assert.AreEqual("tesSUCCESS", payments.Items[1].EngineResult);
            Assert.AreEqual(HashOf(failed), received[2].Hash);
            StringAssert.StartsWith(payments.Items[2].EngineResult, "tec");
            Assert.AreEqual(true, received[2].Validated);
            Assert.IsNull(received[2].DeliveredAmount);
            foreach (TransactionStream message in payments.Items)
                AssertKnown(message);
        }

        /// <summary>As the documentation says: once for each kind of subscription, and not once for both accounts.</summary>
        [TestMethod]
        public async Task TestIOverlappingSubscriptions_SendATransactionTwice()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            await using XahauClient client = await ConnectAsync();
            Observed<string?> hashes = new();
            client.OnTransaction += message =>
            {
                hashes.Add(message.Transaction.Hash);
                return Task.CompletedTask;
            };
            Observed<LedgerStream> ledgers = new();
            client.OnLedgerClosed += Adding(ledgers);
            await CallAsync<SubscribeResponse>(client, new SubscribeRequest
            {
                Streams = new[] { XahauStreams.Ledger, XahauStreams.Transactions },
                Accounts = accounts.Select(account => account.Address).ToArray(),
            });

            JsonNode payment = await SubmitAsync(
                accounts[0], "Payment", new JsonObject { ["Destination"] = accounts[1].Address, ["Amount"] = "7" });
            uint index = payment["ledger_index"]!.GetValue<uint>();
            await ledgers.WaitAsync(ledger => ledger.LedgerIndex > index);

            Assert.AreEqual(2, hashes.Items.Count(hash => hash == HashOf(payment)));
        }

        [TestMethod]
        public async Task TestIStreams_AreKnownToTheLastMember()
        {
            await XahauStand.FundAsync(10_000_000);
            await using XahauClient client = await ConnectAsync();
            Observed<LedgerStream> ledgers = new();
            client.OnLedgerClosed += Adding(ledgers);
            Observed<BookChangesResponse> changes = new();
            client.OnBookChanges += Adding(changes);
            Observed<string> strange = new();
            client.OnUnknownStream += message => Add($"unknown: {message.Raw}");
            client.OnError += (error, code, text, data) => Add($"{error} {code} {text} {data}");

            SubscribeResponse answer = (await CallAsync<SubscribeResponse>(client, new SubscribeRequest
            {
                Streams = new[]
                {
                    XahauStreams.Ledger, XahauStreams.Server, XahauStreams.TransactionsProposed, XahauStreams.BookChanges,
                    XahauStreams.Validations, XahauStreams.Manifests, XahauStreams.Consensus, XahauStreams.PeerStatus,
                },
            })).Result;
            Assert.AreEqual("full", answer.ServerStatus);
            Assert.AreEqual(true, answer.StandAlone);
            Assert.IsNotNull(answer.LedgerIndex);

            LedgerStream second = await ledgers.WaitAsync(_ => true, occurrence: 2);
            Assert.AreEqual(ledgers.Items[0].LedgerIndex + 1, second.LedgerIndex);
            Assert.IsNotNull(second.TxnCount);
            AssertKnown<LedgerStream>(second.Raw);
            Assert.IsNotNull((await changes.WaitAsync(_ => true)).LedgerIndex);

            // What the documentation of XahauStreams.BookChanges says. When this fails, the node has learned it.
            XahauNodeException refused = await Assert.ThrowsExactlyAsync<XahauNodeException>(() => client.Request<UnsubscribeResponse>(
                new UnsubscribeRequest { Streams = new[] { XahauStreams.BookChanges } }).WaitAsync(Limit));
            Assert.AreEqual("malformedStream", refused.Error);
            await CallAsync<UnsubscribeResponse>(client, new UnsubscribeRequest { Streams = new[] { XahauStreams.Ledger } });
            Assert.AreEqual(0, strange.Items.Count, string.Join("\n", strange.Items));

            Task Add(string entry)
            {
                strange.Add(entry);
                return Task.CompletedTask;
            }
        }

        private static JsonObject Offer(TestAccount issuer, string pays, string gets)
            => new() { ["TakerPays"] = pays, ["TakerGets"] = Issued(gets, issuer) };

        private static Func<T, Task> Adding<T>(Observed<T> list) => item =>
        {
            list.Add(item);
            return Task.CompletedTask;
        };

        private static void AssertKnown(TransactionStreamBase message) => AssertKnown<XahauTransactionResponse>(
            message.Raw,
            "type", "status", "engine_result", "engine_result_code", "engine_result_message", "ledger_current_index", "owner_funds");

        /// <summary>Reads the message once more in strict mode, which has to know every member.</summary>
        private static void AssertKnown<T>(XahauRawJson raw, params string[] ofTheStream)
        {
            List<string> unknown = new();
            JsonSerializer.Deserialize<T>(raw.ToString(), XahauJsonOptions.CreateStrict(unknown));
            string[] unexpected = unknown.Except(ofTheStream).ToArray();
            Assert.AreEqual(0, unexpected.Length, string.Join("\n", unexpected) + "\n" + raw);
        }
    }
}
