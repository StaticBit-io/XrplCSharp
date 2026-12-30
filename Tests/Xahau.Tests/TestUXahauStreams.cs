using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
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

using Xrpl.AddressCodec;
using Xrpl.Core;
using Xrpl.Tests;

namespace Xahau.Tests
{
    /// <summary>
    /// The messages of subscriptions. Those in <c>Fixtures/Responses/streams</c> were recorded on 2026-12-25: the ones with
    /// <c>_v1</c> or <c>_gateway</c> at xahau.network, which answers in version 1 whatever is asked for, the others at
    /// xahau-test.net in version 2. Keys, signatures and names of servers and validators are replaced or taken out.
    /// </summary>
    [TestClass]
    public class TestUXahauStreams
    {
        private const string Account = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string TestnetInfo = "{\"info\":{\"network_id\":21338},\"native_currency_code\":\"XAH\"}";
        private const string Manifest =
            "{\"type\":\"manifestReceived\",\"master_key\":\"m\",\"signing_key\":\"s\",\"seq\":4,\"signature\":\"00\","
            + "\"master_signature\":\"01\",\"domain\":\"example.com\",\"manifest\":\"02\"}";
        private const string PeerStatus =
            "{\"type\":\"peerStatusChange\",\"status\":\"CONNECTED\",\"action\":\"CLOSING_LEDGER\",\"date\":851522840,"
            + "\"ledger_hash\":\"AB\",\"ledger_index\":9,\"ledger_index_min\":3,\"ledger_index_max\":9}";
        private const string PathFind =
            "{\"type\":\"path_find\",\"id\":\"5b0ff1d5-5f3b-4c51-b5b3-0a1c3f6d2f11\",\"alternatives\":[],\"full_reply\":true}";

        /// <summary>What stands around a transaction and has members of its own in the stream classes.</summary>
        private static readonly string[] AroundATransaction =
        {
            "type", "status", "engine_result", "engine_result_code", "engine_result_message", "ledger_current_index", "owner_funds",
        };

        [TestMethod]
        [DataRow("ledger", typeof(LedgerStream))]
        [DataRow("ledger_gateway", typeof(LedgerStream))]
        [DataRow("server", typeof(ServerStatusStream))]
        [DataRow("consensus", typeof(ConsensusStream))]
        [DataRow("validation", typeof(ValidationStream))]
        [DataRow("validation_v1", typeof(ValidationStream))]
        [DataRow("book_changes", typeof(BookChangesResponse))]
        [DataRow("subscribe", typeof(SubscribeResponse))]
        [DataRow("subscribe_gateway", typeof(SubscribeResponse))]
        [DataRow("transaction", typeof(XahauTransactionResponse))]
        [DataRow("transaction_v1", typeof(XahauTransactionResponse))]
        [DataRow("transaction_proposed", typeof(XahauTransactionResponse))]
        [DataRow("transaction_proposed_v1", typeof(XahauTransactionResponse))]
        public void TestUStrictMode_KnowsEveryMember(string fixture, Type type)
        {
            List<string> unknown = new();

            object? message = JsonSerializer.Deserialize(Text(fixture), type, XahauJsonOptions.CreateStrict(unknown));

            Assert.IsNotNull(message);
            string[] unexpected = type == typeof(XahauTransactionResponse)
                ? unknown.Except(AroundATransaction).ToArray()
                : unknown.ToArray();
            Assert.AreEqual(0, unexpected.Length, string.Join("\n", unexpected));
        }

        /// <summary>The members of the node's source that no recorded message has.</summary>
        [TestMethod]
        public void TestUValidation_ReadsBothFormsOfTheFees()
        {
            ValidationStream old = Read<ValidationStream>(
                "{\"type\":\"validationReceived\",\"base_fee\":10.0,\"reserve_base\":1000000,\"reserve_inc\":200000,\"load_fee\":256,"
                + "\"server_version\":\"1745990410175512576\",\"close_time\":5,\"amendments\":[\"AB\"],\"ledger_index\":\"7\"}");

            Assert.AreEqual(10m, old.BaseFee);
            Assert.AreEqual(1_000_000L, old.ReserveBase);
            Assert.AreEqual(7u, old.LedgerIndex);
            Assert.AreEqual("AB", old.Amendments!.Single());
            Assert.AreEqual(10m, Read<ValidationStream>("{\"base_fee\":10}").BaseFee);
        }

        /// <summary>Every kind of message in one connection, with broken ones in between: all arrive, in their order.</summary>
        [TestMethod]
        public async Task TestUEveryKindOfMessage_ArrivesInOrder()
        {
            using ScriptedNode node = Node();
            using XahauClient client = Client(node);
            Observed<string> seen = Record(client);
            await Within(client.Connect());
            NodeSession session = await node.SessionAsync(0);
            (string Message, string Expected)[] script =
            {
                (Text("ledger"), "ledger 15229884"),
                (Text("transaction"), "final A590EF682FD9043B3B902D01D08393ABD4D8D068462F3B610E4A99FBD881DE63"),
                ("{\"type\":\"cut", "error badMessage"),
                (Text("transaction_proposed_v1"), "proposed C473D84BB242FA7CB691BC04A59B344C5DB5A347D98992B17E3CF36CA163823E"),
                (Text("transaction_v1"), "final C473D84BB242FA7CB691BC04A59B344C5DB5A347D98992B17E3CF36CA163823E"),
                ("{\"type\":\"transaction\",\"validated\":true,\"hash\":\"AB\",\"tx_json\":{\"TransactionType\":\"Teleport\"}}", "final AB"),
                ("{\"type\":\"ledgerClosed\",\"ledger_index\":[\"no index\"]}", "error badMessage"),
                (Text("server"), "server full"),
                ("{\"type\":\"moonPhase\",\"phase\":\"full\"}", "unknown moonPhase"),
                (Text("validation_v1"), "validation 28061717"),
                (Manifest, "manifest 4"),
                ("[]", "error badMessage"),
                (Text("consensus"), "consensus establish"),
                (PeerStatus, "peer CONNECTED"),
                (Text("book_changes"), "book changes 15229884"),
                ("{\"type\":\"error\",\"error\":\"tooBusy\"}", "tooBusy "),
                (PathFind, "path True"),
                (Text("transaction_proposed"), "proposed A2136C2DE7FEA8FE3F3715EDBEA3C4003F2B1B9292200ED7024540E1EB8198C7"),
                ("{\"no\":\"type\"}", "unknown "),
                (Text("ledger_gateway"), "ledger 28061717"),
            };

            foreach ((string message, _) in script)
                await session.SendAsync(message);

            await seen.WaitAsync(entry => entry == "ledger 28061717");
            CollectionAssert.AreEqual(script.Select(step => step.Expected).ToArray(), seen.Items.ToArray(), string.Join("\n", seen.Items));
            Assert.AreEqual(0, client.DroppedStreamMessages);
            Assert.AreEqual(0, client.FallbackDispatchedStreamMessages);
        }

        [TestMethod]
        public async Task TestUPayment_ArrivesWithItsHooksAndWhatItDelivered()
        {
            (TransactionStream message, _) = await ReceiveAsync(Text("transaction"));

            PaymentResponse payment = Assert.IsInstanceOfType<PaymentResponse>(message.Transaction);
            Assert.AreEqual("tesSUCCESS", message.EngineResult);
            Assert.AreEqual(0, message.EngineResultCode);
            Assert.AreEqual("closed", message.Status);
            Assert.AreEqual(true, payment.Validated);
            Assert.AreEqual(15229884u, payment.LedgerIndex);
            Assert.IsNotNull(payment.CloseTime);
            Assert.AreEqual(XahauAmount.Native(800_000), payment.DeliveredAmount!.Amount);
            Assert.AreEqual("joined", payment.Meta!.HookExecutions!.Single().ReturnText);
            Assert.AreEqual(payment.Destination, payment.Meta.HookExecutions!.Single().HookAccount);
            Assert.AreEqual(Text("transaction"), message.Raw.ToString());
        }

        [TestMethod]
        public async Task TestUOffer_HasTheFundsOfItsOwner()
        {
            (TransactionStream message, _) = await ReceiveAsync(Text("transaction_v1"));

            Assert.IsInstanceOfType<OfferCreateResponse>(message.Transaction);
            Assert.AreEqual("3001.999995686897", message.OwnerFunds);
            Assert.AreEqual(28061721u, message.Transaction.LedgerIndex);
        }

        /// <summary>
        /// Only the word of the node makes a transaction final, and nothing else has a delivered amount. A message without
        /// that word is reported too: whoever waits for final ones would not learn that it came.
        /// </summary>
        [TestMethod]
        [DataRow("\"validated\":false,", 0)]
        [DataRow("\"validated\":\"true\",", 1)]
        [DataRow("\"validated\":1,", 1)]
        [DataRow("\"validated\":null,", 1)]
        [DataRow("\"status\":\"closed\",", 1)]
        [DataRow("\"validated\":false,\"meta\":{\"TransactionResult\":\"tesSUCCESS\",\"delivered_amount\":\"5\"},", 0)]
        public async Task TestUProposedTransaction_IsNeverTakenForAFinalOne(string members, int reports)
        {
            string message = $"{{\"type\":\"transaction\",{members}\"engine_result\":\"tesSUCCESS\",\"ledger_current_index\":8,"
                + "\"hash\":\"AB\",\"tx_json\":{\"TransactionType\":\"Payment\",\"DeliverMax\":\"5\"}}";

            (_, ProposedTransactionStream proposed) = await ReceiveAsync(message, isFinal: false, reports);

            Assert.AreEqual("AB", proposed.Transaction.Hash);
            Assert.AreNotEqual(true, proposed.Transaction.Validated);
            Assert.IsNull(proposed.Transaction.DeliveredAmount);
            Assert.IsNull(proposed.Transaction.Meta);
            Assert.AreEqual(8u, proposed.LedgerCurrentIndex);
            Assert.AreEqual(message, proposed.Raw.ToString());
        }

        /// <summary>A member of another kind than expected must not cost the application the payment.</summary>
        [TestMethod]
        [DataRow("\"engine_result_code\":\"0\"")]
        [DataRow("\"engine_result_code\":4294967296")]
        [DataRow("\"status\":7")]
        [DataRow("\"warning\":7")]
        [DataRow("\"error\":false")]
        [DataRow("\"id\":\"5b0ff1d5-5f3b-4c51-b5b3-0a1c3f6d2f11\"")]
        [DataRow("\"id\":7,\"error_message\":{}")]
        public async Task TestUValidatedTransaction_ArrivesWhateverIsAroundIt(string member)
        {
            (TransactionStream message, _) = await ReceiveAsync(
                $"{{\"type\":\"transaction\",{member},\"validated\":true,\"hash\":\"AB\",\"tx_json\":{{\"TransactionType\":\"Payment\"}}}}");

            Assert.IsInstanceOfType<PaymentResponse>(message.Transaction);
            Assert.AreEqual("AB", message.Transaction.Hash);
            Assert.IsNull(message.EngineResultCode);
        }

        [TestMethod]
        public async Task TestUUnknownTransactionType_ArrivesWithItsHashAndText()
        {
            const string message = "{\"type\":\"transaction\",\"validated\":true,\"ledger_index\":9,\"hash\":\"AB\","
                + "\"tx_json\":{\"TransactionType\":\"Teleport\",\"Account\":\"" + Account + "\",\"Beam\":[1]}}";

            (TransactionStream received, _) = await ReceiveAsync(message);

            XahauTransactionUnknown unknown = Assert.IsInstanceOfType<XahauTransactionUnknown>(received.Transaction);
            Assert.AreEqual("Teleport", unknown.TransactionTypeName);
            Assert.AreEqual("AB", unknown.Hash);
            Assert.AreEqual(9u, unknown.LedgerIndex);
            Assert.IsNull(unknown.DecodeError);
            Assert.AreEqual(1, unknown.Raw!.Value.GetProperty("Beam")[0].GetInt32());
            Assert.AreEqual(message, received.Raw.ToString());
        }

        /// <summary>
        /// The search runs on another thread of the node than the request, so an update with its id can come first.
        /// </summary>
        [TestMethod]
        public async Task TestUPathFindUpdate_NeitherEndsARequestNorIsLost()
        {
            using ScriptedNode node = Node(async (session, request) =>
            {
                if (request.Command != "path_find")
                {
                    await session.AnswerAsync(request);
                    return;
                }
                await session.SendAsync($"{{\"type\":\"path_find\",\"id\":\"{request.Id}\",\"alternatives\":[],\"full_reply\":true}}");
                await session.SendAsync($"{{\"type\":\"path_find\",\"id\":\"{request.Id}\",\"error\":\"internal\",\"error_code\":73}}");
                await session.AnswerAsync(request, $"{{\"id\":\"{request.Id}\",\"alternatives\":[],\"full_reply\":false}}");
                await session.SendAsync($"{{\"type\":\"path_find\",\"id\":\"{request.Id}\",\"full_reply\":true}}");
            });
            using XahauClient client = Client(node);
            Observed<XahauPathFindUpdate> updates = new();
            client.OnPathFind += Adding(updates);
            Observed<string> errors = Errors(client);
            await Within(client.Connect());

            PathFindResponse answer = (await Within(client.Request<PathFindResponse>(new PathFindCreateRequest()))).Result;
            await updates.WaitAsync(_ => true, occurrence: 3);

            Assert.AreEqual(false, answer.FullReply);
            Assert.AreEqual("internal", updates.Items[1].Error);
            StringAssert.Contains(updates.Items[1].Raw.ToString(), "\"error_code\":73");
            foreach (XahauPathFindUpdate update in updates.Items)
                Assert.AreEqual(answer.Id!.Value.GetString(), update.Id!.Value.GetString());
            Assert.AreEqual(0, errors.Items.Count, string.Join("\n", errors.Items));
        }

        /// <summary>A late answer is over and done with; anything else that nobody knows is shown.</summary>
        [TestMethod]
        public async Task TestULateAnswer_IsNoUnknownMessage()
        {
            const string id = "5b0ff1d5-5f3b-4c51-b5b3-0a1c3f6d2f11";
            using ScriptedNode node = Node();
            using XahauClient client = Client(node);
            Observed<UnknownStream> unknown = new();
            client.OnUnknownStream += Adding(unknown);
            await Within(client.Connect());
            NodeSession session = await node.SessionAsync(0);

            await session.AnswerAsync(id);
            await session.SendAsync($"{{\"id\":\"{id}\",\"status\":\"success\",\"result\":{{}}}}");
            await session.FailAsync(new NodeRequest(id, "x", ""), "late");
            await session.SendAsync($"{{\"type\":\"moonPhase\", \"id\":\"{id}\",\"value\":\"as it came\"}}");

            await unknown.WaitAsync(_ => true);
            Assert.AreEqual("moonPhase", unknown.Items.Single().Type);
            Assert.AreEqual($"{{\"type\":\"moonPhase\", \"id\":\"{id}\",\"value\":\"as it came\"}}", unknown.Items[0].Raw.ToString());
        }

        /// <summary>
        /// Each handler of an event is awaited, and none can take the event from another or the next event from all.
        /// </summary>
        [TestMethod]
        [DataRow("throws")]
        [DataRow("fails")]
        [DataRow("cancelled")]
        [DataRow("null")]
        public async Task TestUFailingHandler_IsReportedAndTheRestGoesOn(string way)
        {
            using ScriptedNode node = Node();
            using XahauClient client = Client(node);
            Observed<string> seen = new();
            client.OnLedgerClosed += _ => way switch
            {
                "throws" => throw new InvalidOperationException("broken"),
                "fails" => FailAsync(new InvalidOperationException("broken")),
                "cancelled" => FailAsync(new TaskCanceledException("broken")),
                _ => null!,
            };
            client.OnLedgerClosed += async ledger =>
            {
                seen.Add($"begin {ledger.LedgerIndex}");
                await Task.Delay(20);
                seen.Add($"end {ledger.LedgerIndex}");
            };
            client.OnError += (_, code, _, data) =>
            {
                seen.Add($"{code} {JsonNode.Parse((string)data)!["ledger_index"]}");
                throw new InvalidOperationException("the handler of errors too");
            };
            await Within(client.Connect());
            NodeSession session = await node.SessionAsync(0);

            await session.SendAsync(Ledger(1));
            await session.SendAsync(Ledger(2));

            await seen.WaitAsync(entry => entry == "end 2");
            Assert.AreEqual(
                "streamHandlerError 1,begin 1,end 1,streamHandlerError 2,begin 2,end 2", string.Join(",", seen.Items));
        }

        /// <summary>
        /// A slow handler holds up the other events and not the answers. What does not fit into the queue is lost, the
        /// oldest first, and is counted.
        /// </summary>
        [TestMethod]
        public async Task TestUSlowHandler_LosesTheOldestAndSaysSo()
        {
            using ScriptedNode node = Node();
            TransportOptions options = Quick();
            options.StreamMessageQueueCapacity = 2;
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, options);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Observed<uint?> begun = new();
            Observed<string> seen = new();
            client.OnLedgerClosed += async ledger =>
            {
                begun.Add(ledger.LedgerIndex);
                seen.Add($"{ledger.LedgerIndex}");
                await release.Task;
            };
            client.OnError += (_, code, _, data) =>
            {
                seen.Add($"{code} {data}");
                return Task.CompletedTask;
            };
            await Within(client.Connect());
            NodeSession session = await node.SessionAsync(0);
            await session.SendAsync(Ledger(1));
            await begun.WaitAsync(index => index == 1);

            for (uint index = 2; index <= 6; index++)
                await session.SendAsync(Ledger(index));
            // Its answer comes after them on the same connection.
            await Within(client.Request<JsonElement>("fee"));

            Assert.AreEqual(1, begun.Items.Count, "the next event did not wait");
            Assert.AreEqual(3, client.DroppedStreamMessages);
            release.SetResult();
            await begun.WaitAsync(index => index == 6);
            // Told before the first message after the gap, and once.
            Assert.AreEqual("1,streamMessagesDropped 3,5,6", string.Join(",", seen.Items));
        }

        /// <summary>A handler can await a request: its answer does not wait for the handler.</summary>
        [TestMethod]
        public async Task TestUHandler_CanAskTheNode()
        {
            using ScriptedNode node = Node((session, request) => session.AnswerAsync(request, "{\"asked\":true}"));
            using XahauClient client = Client(node);
            Observed<bool> answers = new();
            client.OnLedgerClosed += async _ =>
                answers.Add((await client.Request<JsonElement>("fee")).Result.GetProperty("asked").GetBoolean());
            await Within(client.Connect());

            await (await node.SessionAsync(0)).SendAsync(Ledger(1));

            Assert.IsTrue(await answers.WaitAsync(_ => true));
        }

        /// <summary>
        /// After a reconnect the application subscribes again, and only on an admitted connection. Nothing of the old
        /// connection arrives any more, and nothing the new node says before it is admitted.
        /// </summary>
        [TestMethod]
        public async Task TestUReconnect_SubscribesAfterTheAdmissionOnly()
        {
            using ScriptedNode node = new((session, request) => (request.Command, session.Index) switch
            {
                ("server_info", 0) => session.AnswerAsync(request, TestnetInfo),
                ("server_info", _) => Task.CompletedTask,
                _ => session.AnswerAsync(request),
            });
            using XahauClient client = Client(node);
            Observed<string> seen = new();
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            client.OnConnected += async () =>
            {
                seen.Add("connected");
                await client.Request<SubscribeResponse>(new SubscribeRequest { Streams = new[] { XahauStreams.Ledger } });
                seen.Add("subscribed");
            };
            client.OnLedgerClosed += async ledger =>
            {
                seen.Add($"ledger {ledger.LedgerIndex}");
                if (ledger.LedgerIndex == 1)
                    await release.Task;
            };
            await Within(client.Connect());
            await seen.WaitAsync(entry => entry == "subscribed");
            NodeSession first = await node.SessionAsync(0);
            await first.SendAsync(Ledger(1));
            await seen.WaitAsync(entry => entry == "ledger 1");
            await first.SendAsync(Ledger(2));
            await Within(client.Request<JsonElement>("fee"));

            first.Drop();
            NodeSession second = await node.SessionAsync(1);
            NodeRequest question = await second.ReceivedAsync("server_info");
            await second.SendAsync(Ledger(3));
            release.SetResult();
            await Task.Delay(100);
            Assert.AreEqual("connected,subscribed,ledger 1", string.Join(",", seen.Items), "before the admission");

            await second.AnswerAsync(question, TestnetInfo);
            await seen.WaitAsync(entry => entry == "subscribed", occurrence: 2);
            await second.SendAsync(Ledger(4));
            await seen.WaitAsync(entry => entry == "ledger 4");

            Assert.AreEqual(
                "connected,subscribed,ledger 1,connected,subscribed,ledger 4", string.Join(",", seen.Items));
            Assert.AreEqual("server_info,subscribe", second.Commands);
        }

        /// <summary>
        /// The client keeps no list of subscriptions: whatever the node sends arrives, twice too, and after the end of a
        /// subscription.
        /// </summary>
        [TestMethod]
        public async Task TestUSubscriptions_ArePassedOnAsTheyAre()
        {
            using ScriptedNode node = Node(async (session, request) =>
            {
                await session.SendAsync(Ledger(1));
                await session.AnswerAsync(request);
                await session.SendAsync(Ledger(1));
            });
            using XahauClient client = Client(node);
            Observed<uint?> ledgers = new();
            client.OnLedgerClosed += ledger =>
            {
                ledgers.Add(ledger.LedgerIndex);
                return Task.CompletedTask;
            };
            await Within(client.Connect());
            string[] streams = { XahauStreams.Ledger };

            await Within(client.Request<SubscribeResponse>(new SubscribeRequest { Streams = streams }));
            await Within(client.Request<SubscribeResponse>(new SubscribeRequest { Streams = streams }));
            await Within(client.Request<UnsubscribeResponse>(new UnsubscribeRequest { Streams = streams }));

            await ledgers.WaitAsync(_ => true, occurrence: 6);
            Assert.AreEqual("server_info,subscribe,subscribe,unsubscribe", (await node.SessionAsync(0)).Commands);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestURequests_AreWrittenAsTheNodeReadsThem(bool subscribe)
        {
            using ScriptedNode node = Node();
            using XahauClient client = Client(node);
            await Within(client.Connect());
            string address = XrplAddressCodec.ClassicAddressToXAddress(Account, null, isTest: true);
            XahauSubscriptionRequest request = subscribe ? new SubscribeRequest() : new UnsubscribeRequest();
            request.Streams = new[] { XahauStreams.Transactions, "one-of-tomorrow" };
            request.Accounts = new[] { address, Account };
            request.AccountsProposed = new[] { address };
            request.Books = new[]
            {
                new XahauBook
                {
                    TakerPays = XahauIssue.Native,
                    TakerGets = XahauIssue.Issued("USD", Account),
                    Taker = address,
                    Snapshot = true,
                    Both = true,
                },
            };

            await Within(client.Request<JsonElement>(request));

            JsonObject sent = JsonNode.Parse((await node.SessionAsync(0)).Texts.Items[1])!.AsObject();
            sent.Remove("id");
            string expected = $$"""
                {"command":"{{(subscribe ? "subscribe" : "unsubscribe")}}","api_version":2,"streams":["transactions","one-of-tomorrow"],
                "accounts":["{{Account}}","{{Account}}"],"accounts_proposed":["{{Account}}"],
                "books":[{"taker_pays":{"currency":"XAH"},"taker_gets":{"currency":"USD","issuer":"{{Account}}"},
                "taker":"{{Account}}","snapshot":true,"both":true}]}
                """;
            Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(expected), sent), sent.ToJsonString());

            request.Accounts = new[] { XrplAddressCodec.ClassicAddressToXAddress(Account, 7, isTest: true) };
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => Within(client.Request<JsonElement>(request)));
        }

        /// <summary>The class of an answer that comes through the stream too.</summary>
        [TestMethod]
        public async Task TestUBookChanges_KeepTheirMessage()
        {
            using ScriptedNode node = Node();
            using XahauClient client = Client(node);
            Observed<BookChangesResponse> changes = new();
            client.OnBookChanges += Adding(changes);
            await Within(client.Connect());

            await (await node.SessionAsync(0)).SendAsync(Text("book_changes"));

            Assert.AreEqual(Text("book_changes"), (await changes.WaitAsync(_ => true)).Raw.ToString());
            Assert.IsTrue(Read<BookChangesResponse>(Text("book_changes")).Raw.IsEmpty);
        }

        /// <summary>One side alone gives the opposite direction, so nobody gets it without asking.</summary>
        [TestMethod]
        public void TestUBook_MeansBothSides()
            => Assert.AreEqual("{\"both\":true}", JsonSerializer.Serialize(new XahauBook(), XahauJsonOptions.Default));

        [TestMethod]
        public void TestUSnapshot_HasTheOffersOfBothSides()
        {
            const string offer = "{\"TakerPays\":\"10\",\"TakerGets\":{\"currency\":\"USD\",\"issuer\":\"" + Account
                + "\",\"value\":\"1\"},\"quality\":\"10\"}";

            SubscribeResponse answer = Read<SubscribeResponse>($"{{\"offers\":[{offer},7],\"bids\":[{offer}],\"asks\":[],\"ledger_index\":5}}");

            Assert.AreEqual(XahauAmount.Native(10), answer.Offers![0].FundedTakerPays);
            Assert.IsNotNull(answer.Offers[1].DecodeError);
            Assert.AreEqual(1, answer.Bids!.Count);
            Assert.AreEqual(0, answer.Asks!.Count);
            Assert.AreEqual(5u, answer.LedgerIndex);
        }

        /// <summary>Warnings come with answers and with stream messages, and a broken handler for them costs no event.</summary>
        [TestMethod]
        public async Task TestUWarnings_HaveAnEvent()
        {
            const string warnings = "\"warning\":\"load\",\"warnings\":[{\"id\":1004,\"message\":\"blocked\"}],\"secret\":\"hidden\"";
            using ScriptedNode node = Node((session, request) => session.SendAsync(
                $"{{\"id\":\"{request.Id}\",\"status\":\"success\",\"type\":\"response\",{warnings},\"result\":{{}}}}"));
            using XahauClient client = Client(node);
            Observed<string> seen = new();
            client.OnServerWarning += (list, message) =>
            {
                seen.Add($"{list.Single().Id} {list[0].Message} {message}");
                return Task.CompletedTask;
            };
            client.OnWarning += (_, _) => throw new InvalidOperationException("broken");
            Observed<string> errors = new();
            client.OnError += (_, code, message, data) =>
            {
                errors.Add($"{code}|{message}|{data}");
                return Task.CompletedTask;
            };
            Observed<uint?> ledgers = new();
            client.OnLedgerClosed += ledger =>
            {
                ledgers.Add(ledger.LedgerIndex);
                return Task.CompletedTask;
            };
            await Within(client.Connect());

            XahauResponse<JsonElement> answer = await Within(client.Request<JsonElement>("fee"));
            await seen.WaitAsync(_ => true);
            await (await node.SessionAsync(0)).SendAsync($"{{\"type\":\"ledgerClosed\",\"ledger_index\":3,{warnings}}}");
            await ledgers.WaitAsync(index => index == 3);

            Assert.AreEqual(1004L, answer.Warnings.Single().Id);
            Assert.AreEqual(2, seen.Items.Count);
            foreach (string entry in seen.Items)
            {
                StringAssert.StartsWith(entry, "1004 blocked {");
                Assert.IsFalse(entry.Contains("hidden", StringComparison.Ordinal), entry);
            }
            await errors.WaitAsync(entry => entry.StartsWith("streamHandlerError|", StringComparison.Ordinal), occurrence: 2);
            foreach (string entry in errors.Items)
            {
                StringAssert.Contains(entry, "\"secret\":\"<masked>\"");
                Assert.IsFalse(entry.Contains("hidden", StringComparison.Ordinal), entry);
            }
        }

        /// <summary>
        /// No report shows a secret: neither the message it is about, readable or not, nor the text of an exception that
        /// quotes one. The third message is read by the transport and not by the dispatch.
        /// </summary>
        [TestMethod]
        [DataRow("{\"type\":\"ledgerClosed\",\"ledger_index\":[1],\"secret\":\"hidden\"}", "badMessage")]
        [DataRow("{\"type\":\"ledgerClosed\",\"ledger_index\":1,\"secret\":\"hidden\"}", "streamHandlerError")]
        [DataRow("{\"id\":\"x\",\"status\":7,\"secret\":\"hidden\"}", "badMessage")]
        [DataRow("{\"type\":\"ledgerClosed\",\"\\u0073ecret\":\"hidden\"", "badMessage")]
        public async Task TestUReports_ShowNoSecret(string message, string expected)
        {
            using ScriptedNode node = Node();
            using XahauClient client = Client(node);
            client.OnLedgerClosed += ledger => throw new InvalidOperationException($"cannot use {ledger.Raw}");
            Observed<string> errors = new();
            client.OnError += (_, code, text, data) =>
            {
                errors.Add($"{code}|{text}|{data}");
                return Task.CompletedTask;
            };
            await Within(client.Connect());

            await (await node.SessionAsync(0)).SendAsync(message);

            string entry = await errors.WaitAsync(_ => true);
            StringAssert.StartsWith(entry, expected + "|");
            Assert.IsFalse(entry.Contains("hidden", StringComparison.Ordinal), entry);
        }

        /// <summary>
        /// A handler can close the client or move it. Closing is the end of the message too: the handlers after it do not
        /// run. In every case nothing more of the old connection arrives.
        /// </summary>
        [TestMethod]
        [DataRow("disconnect")]
        [DataRow("disconnect and wait")]
        [DataRow("dispose")]
        [DataRow("dispose and wait")]
        [DataRow("change server")]
        public async Task TestUHandler_CanCloseTheClient(string way)
        {
            using ScriptedNode node = Node();
            using ScriptedNode other = Node();
            using XahauClient client = Client(node);
            Observed<string> seen = new();
            TaskCompletionSource queued = new(TaskCreationOptions.RunContinuationsAsynchronously);
            client.OnLedgerClosed += async ledger =>
            {
                seen.Add($"first {ledger.LedgerIndex}");
                await queued.Task;
                switch (way)
                {
                    case "disconnect": await client.Disconnect(); break;
                    case "disconnect and wait": await client.DisconnectAndWaitAsync(Observed<int>.Limit); break;
                    case "dispose": client.Dispose(); break;
                    case "dispose and wait": await client.DisposeAsync(); break;
                    default: await client.ChangeServer(other.Url); break;
                }
                seen.Add("done");
            };
            client.OnLedgerClosed += ledger =>
            {
                seen.Add($"second {ledger.LedgerIndex}");
                return Task.CompletedTask;
            };
            await Within(client.Connect());
            NodeSession session = await node.SessionAsync(0);
            await session.SendAsync(Ledger(1));
            await session.SendAsync(Ledger(2));
            await Within(client.Request<JsonElement>("fee"));
            queued.SetResult();

            await seen.WaitAsync(entry => entry == "done");
            await Within(session.Left.Task);
            await Task.Delay(100);

            bool moved = way == "change server";
            Assert.AreEqual(moved ? "first 1,done,second 1" : "first 1,done", string.Join(",", seen.Items));
            Assert.AreEqual(moved, client.IsConnected());
        }

        /// <summary>What is told before a message is told before its handlers: closing there stops them as well.</summary>
        [TestMethod]
        [DataRow("error")]
        [DataRow("warning")]
        [DataRow("server warning")]
        public async Task TestUReport_CanCloseTheClientBeforeTheMessage(string from)
        {
            using ScriptedNode node = Node();
            using XahauClient client = Client(node);
            Observed<string> seen = new();
            client.OnProposedTransaction += _ => Add("transaction");
            client.OnError += (_, _, _, _) => from == "error" ? CloseAsync() : Task.CompletedTask;
            client.OnWarning += (_, _) => from == "warning" ? CloseAsync() : Task.CompletedTask;
            client.OnServerWarning += (_, _) => from == "server warning" ? CloseAsync() : Task.CompletedTask;
            await Within(client.Connect());
            NodeSession session = await node.SessionAsync(0);

            // It does not say whether it is validated, which is reported.
            await session.SendAsync(
                "{\"type\":\"transaction\",\"warning\":\"load\",\"warnings\":[{\"id\":1,\"message\":\"blocked\"}],"
                + "\"tx_json\":{\"TransactionType\":\"Payment\"}}");

            await seen.WaitAsync(entry => entry == "closed");
            await Within(session.Left.Task);
            await Task.Delay(100);
            Assert.AreEqual(1, seen.Items.Count, string.Join(",", seen.Items));

            async Task CloseAsync()
            {
                await client.Disconnect();
                await Add("closed");
            }

            Task Add(string entry)
            {
                seen.Add(entry);
                return Task.CompletedTask;
            }
        }

        /// <summary>A hook sent it: no proposed message came before, and the parent is named.</summary>
        [TestMethod]
        public async Task TestUEmittedPayment_ArrivesWithItsParent()
        {
            const string message = "{\"type\":\"transaction\",\"validated\":true,\"engine_result\":\"tesSUCCESS\",\"hash\":\"AB\","
                + "\"meta\":{\"AffectedNodes\":[],\"TransactionIndex\":1,\"TransactionResult\":\"tesSUCCESS\",\"delivered_amount\":\"5\"},"
                + "\"tx_json\":{\"TransactionType\":\"Payment\",\"Account\":\"" + Account + "\",\"DeliverMax\":\"5\",\"Sequence\":0,"
                + "\"EmitDetails\":{\"EmitGeneration\":1,\"EmitBurden\":\"1\",\"EmitParentTxnID\":\"CD\",\"EmitNonce\":\"BB\","
                + "\"EmitHookHash\":\"CC\"}}}";

            (TransactionStream received, _) = await ReceiveAsync(message);

            PaymentResponse payment = Assert.IsInstanceOfType<PaymentResponse>(received.Transaction);
            Assert.IsTrue(payment.IsEmitted);
            Assert.AreEqual("CD", payment.EmitDetails!.EmitParentTxnId);
            Assert.AreEqual(XahauAmount.Native(5), payment.DeliveredAmount!.Amount);
        }

        private static async Task<(TransactionStream Final, ProposedTransactionStream Proposed)> ReceiveAsync(
            string message, bool isFinal = true, int reports = 0)
        {
            using ScriptedNode node = Node();
            using XahauClient client = Client(node);
            Observed<TransactionStream> final = new();
            Observed<ProposedTransactionStream> proposed = new();
            Observed<LedgerStream> ledgers = new();
            client.OnTransaction += Adding(final);
            client.OnProposedTransaction += Adding(proposed);
            client.OnLedgerClosed += Adding(ledgers);
            Observed<string> errors = Errors(client);
            await Within(client.Connect());
            NodeSession session = await node.SessionAsync(0);

            await session.SendAsync(message);
            await session.SendAsync(Ledger(1));
            await ledgers.WaitAsync(_ => true);

            Assert.AreEqual(reports, errors.Items.Count(code => code == "badMessage"));
            Assert.AreEqual(reports, errors.Items.Count, string.Join("\n", errors.Items));
            Assert.AreEqual(isFinal ? 1 : 0, final.Items.Count);
            Assert.AreEqual(isFinal ? 0 : 1, proposed.Items.Count);
            return (final.Items.FirstOrDefault()!, proposed.Items.FirstOrDefault()!);
        }

        /// <summary>Attaches to every event of the messages and to OnError.</summary>
        private static Observed<string> Record(XahauClient client)
        {
            Observed<string> seen = new();
            client.OnLedgerClosed += message => Add($"ledger {message.LedgerIndex}");
            client.OnTransaction += message => Add($"final {message.Transaction.Hash}");
            client.OnProposedTransaction += message => Add($"proposed {message.Transaction.Hash}");
            client.OnServerStatus += message => Add($"server {message.ServerStatus}");
            client.OnValidationReceived += message => Add($"validation {message.LedgerIndex}");
            client.OnManifestReceived += message => Add($"manifest {message.Seq}");
            client.OnConsensusPhase += message => Add($"consensus {message.Consensus}");
            client.OnPeerStatusChange += message => Add($"peer {message.Status}");
            client.OnBookChanges += message => Add($"book changes {message.LedgerIndex}");
            client.OnPathFind += message => Add($"path {message.FullReply}");
            client.OnUnknownStream += message => Add($"unknown {message.Type}");
            client.OnError += (error, code, _, _) => Add($"{error} {code}");
            return seen;

            Task Add(string entry)
            {
                seen.Add(entry);
                return Task.CompletedTask;
            }
        }

        private static Observed<string> Errors(XahauClient client)
        {
            Observed<string> errors = new();
            client.OnError += (_, code, _, _) =>
            {
                errors.Add(code);
                return Task.CompletedTask;
            };
            return errors;
        }

        private static Func<T, Task> Adding<T>(Observed<T> list) => item =>
        {
            list.Add(item);
            return Task.CompletedTask;
        };

        private static async Task FailAsync(Exception error)
        {
            await Task.Yield();
            throw error;
        }

        private static string Ledger(uint index) => $"{{\"type\":\"ledgerClosed\",\"ledger_index\":{index}}}";

        private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, XahauJsonOptions.Default)!;

        private static string Text(string fixture) => File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "Responses", "streams", fixture + ".json"), Encoding.UTF8).Trim();

        private static ScriptedNode Node(Func<NodeSession, NodeRequest, Task>? others = null) =>
            new((session, request) => request.Command == "server_info"
                ? session.AnswerAsync(request, TestnetInfo)
                : others?.Invoke(session, request) ?? session.AnswerAsync(request));

        private static XahauClient Client(ScriptedNode node) => new(node.Url, XahauNetwork.Testnet, Quick());

        private static TransportOptions Quick() => new()
        {
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(10),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(50),
            UseCustomPing = false,
        };

        private static Task Within(Task task) => task.WaitAsync(Observed<int>.Limit);

        private static Task<T> Within<T>(Task<T> task) => task.WaitAsync(Observed<int>.Limit);
    }
}
