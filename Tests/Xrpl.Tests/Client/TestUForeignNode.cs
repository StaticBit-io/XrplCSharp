#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec;
using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Client.Json;
using Xrpl.Models.Common;
using Xrpl.Models.Methods;
using Xrpl.Models.Transactions;
using Xrpl.Sugar;
using Xrpl.Wallet;

namespace Xrpl.Tests.ClientLib
{
    /// <summary>
    /// The client neither fills in nor sends transactions for Xahau, whether the transaction says so or the node, and
    /// costs a user of the XRP Ledger no request for it.
    /// </summary>
    [TestClass]
    public class TestUForeignNode
    {
        private const uint MainNetwork = 21337;

        private static readonly XrplWallet Sender = XrplWallet.FromSeed("sEdVJXQmtqNy1pp8uMqsqgxMGL9QdzP");
        private static readonly XrplWallet Other = XrplWallet.FromSeed("sEdTTqBarUA64vciRMqd1KwpBguQuXJ");

        private static string Info(uint? networkId = null, string? currency = null) =>
            "{\"info\":{\"build_version\":\"3.5.0\",\"load_factor\":1," +
            (networkId is uint id ? $"\"network_id\":{id}," : "") +
            "\"validated_ledger\":{\"age\":1,\"base_fee_xrp\":0.00001,\"reserve_base_xrp\":1,\"reserve_inc_xrp\":0.2,\"seq\":100," +
            "\"hash\":\"4482DEE5362332F54A4036ED57EE1767C9F33CF7CE5A6670355C16CECE381D46\"}}" +
            (currency is null ? "" : $",\"native_currency_code\":\"{currency}\"") + "}";

        private const string Account =
            "{\"account_data\":{\"Account\":\"rG1QQv2nh2gr7RCZ1P8YYcBUKCCN633jCn\",\"Balance\":\"1000000000\",\"Flags\":0," +
            "\"LedgerEntryType\":\"AccountRoot\",\"OwnerCount\":0,\"Sequence\":23},\"ledger_current_index\":101}";

        private const string Ledger =
            "{\"ledger\":{\"closed\":true,\"ledger_index\":\"100\"," +
            "\"ledger_hash\":\"0F7ED9F40742D8A513AE86029462B7A6768325583DF8EE21B7EC663019DD6A0F\"},\"ledger_index\":100,\"validated\":true}";

        private const string Submitted = "{\"engine_result\":\"tesSUCCESS\",\"engine_result_code\":0,\"engine_result_message\":\"applied\"}";

        private static Task AnswerAsync(NodeSession session, NodeRequest request, string info) => session.AnswerAsync(request, request.Command switch
        {
            "server_info" => info,
            "account_info" => Account,
            "ledger" => Ledger,
            "submit" or "submit_multisigned" => Submitted,
            _ => "{}",
        });

        /// <summary>A node whose sessions answer <c>server_info</c> with these, the last one for all that follow.</summary>
        private static ScriptedNode Node(params string[] infos) =>
            new ScriptedNode((session, request) => AnswerAsync(session, request, infos[Math.Min(session.Index, infos.Length - 1)]));

        private static XrplClient.ClientOptions Options() => new XrplClient.ClientOptions
        {
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(5),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(20),
            ConnectionAttemptTimeout = Observed<string>.Limit,
            ConnectionAcquisitionTimeout = Observed<string>.Limit,
            RequestTimeout = Observed<string>.Limit,
            RequestPolicy = RequestFailurePolicy.WaitForConnection,
            UseCustomPing = false,
        };

        private static async Task<XrplClient> ConnectAsync(ScriptedNode node)
        {
            XrplClient client = new XrplClient(node.Url, Options());
            await Within(client.Connect());
            return client;
        }

        private static Dictionary<string, object> Payment(uint? networkId = null)
        {
            Dictionary<string, object> tx = new Dictionary<string, object>
            {
                ["TransactionType"] = "Payment",
                ["Account"] = Sender.ClassicAddress,
                ["Destination"] = Other.ClassicAddress,
                ["Amount"] = "1000000",
            };
            if (networkId is uint id)
                tx["NetworkID"] = id;
            return tx;
        }

        /// <summary>A payment nothing is missing in, not signed by the library.</summary>
        private static Dictionary<string, object> Complete(uint? networkId = null)
        {
            Dictionary<string, object> tx = Payment(networkId);
            tx["Sequence"] = 5u;
            tx["Fee"] = "12";
            tx["LastLedgerSequence"] = 120u;
            return tx;
        }

        private static string Blob(uint? networkId = null)
        {
            Dictionary<string, object> tx = Complete(networkId);
            tx["SigningPubKey"] = Sender.PublicKey;
            tx["TxnSignature"] = "00";
            return XrplBinaryCodec.Encode(tx);
        }

        private static JsonObject BatchWithInner(uint networkId)
        {
            JsonArray inners = new JsonArray();
            foreach (uint sequence in new[] { 6u, 7u })
            {
                inners.Add(new JsonObject
                {
                    ["RawTransaction"] = new JsonObject
                    {
                        ["TransactionType"] = "Payment",
                        ["Account"] = Sender.ClassicAddress,
                        ["Destination"] = Other.ClassicAddress,
                        ["Amount"] = "1",
                        ["Flags"] = 0x40000000u,
                        ["Fee"] = "0",
                        ["Sequence"] = sequence,
                        ["SigningPubKey"] = "",
                        ["NetworkID"] = networkId,
                    },
                });
            }

            return new JsonObject
            {
                ["TransactionType"] = "Batch",
                ["Account"] = Sender.ClassicAddress,
                ["Flags"] = 0x00010000u,
                ["Fee"] = "100",
                ["Sequence"] = 5u,
                ["LastLedgerSequence"] = 120u,
                ["RawTransactions"] = inners,
            };
        }

        private static Dictionary<string, object> Dict(JsonObject tx) =>
            JsonSerializer.Deserialize<Dictionary<string, object>>(tx.ToJsonString(), XrplJsonOptions.Default)!;

        private static Payment Typed(uint? networkId = null) => new Payment
        {
            Account = Sender.ClassicAddress,
            Destination = Other.ClassicAddress,
            Amount = new Currency { CurrencyCode = "XRP", Value = "1000000" },
            NetworkID = networkId,
        };

        private static Dictionary<string, object> Command(string name, string field, object value) =>
            new Dictionary<string, object> { ["command"] = name, [field] = value };

        /// <summary>A request of an application, with the transaction as JSON, which the library has no model of.</summary>
        private sealed class SubmitJsonRequest : BaseRequest
        {
            public SubmitJsonRequest(string command) => Command = command;

            [System.Text.Json.Serialization.JsonPropertyName("tx_json")]
            public Dictionary<string, object>? Transaction { get; set; }
        }

        /// <summary>Every way to fill in or to send, by name, for a transaction with the given id.</summary>
        private static Dictionary<string, Func<XrplClient, uint?, Task>> Ways() => new Dictionary<string, Func<XrplClient, uint?, Task>>(StringComparer.Ordinal)
        {
            ["Autofill dictionary"] = (client, id) => client.Autofill(Payment(id)),
            ["Autofill typed"] = (client, id) => client.Autofill(Typed(id)),
            ["Submit dictionary"] = (client, id) => client.Submit(Payment(id), Sender),
            ["Submit dictionary, no autofill"] = (client, id) => client.Submit(Complete(id), Sender, autoFill: false),
            ["Submit typed"] = (client, id) => client.Submit(Typed(id), Sender),
            ["SubmitSugar.Submit"] = (client, id) => SubmitSugar.Submit(client, Payment(id), autofill: true, wallet: Sender),
            ["SubmitAndWait"] = (client, id) => client.SubmitAndWait(Payment(id), Sender),
            ["GetSignedTx"] = (client, id) => client.GetSignedTx(Payment(id), autofill: true, wallet: Sender),
            ["SubmitRequest"] = (client, id) => client.SubmitRequest(Blob(id), failHard: false),
            ["SubmitRequestAndWait"] = (client, id) => client.SubmitRequestAndWait(Blob(id), failHard: false),
            ["SubmitMulti"] = (client, id) => client.SubmitMulti(Payment(id), new[] { Other }),
            ["SubmitMulti typed"] = (client, id) => client.SubmitMulti(Typed(id), new[] { Other }),
            ["SubmitAndWaitSponsored"] = (client, id) =>
            {
                Dictionary<string, object> tx = Complete(id);
                tx["Sponsor"] = Other.ClassicAddress;
                tx["SponsorFlags"] = 1u;
                return client.SubmitAndWaitSponsored(tx, Sender, Other, autofill: false);
            },
            ["GRequest"] = (client, id) => client.GRequest<Submit, SubmitRequest>(new SubmitRequest { TxBlob = Blob(id) }),
            ["GRequest, lower case"] = (client, id) =>
                client.GRequest<Submit, SubmitRequest>(new SubmitRequest { TxBlob = Blob(id).ToLowerInvariant() }),
            ["AnyRequest"] = (client, id) => client.AnyRequest(new SubmitRequest { TxBlob = Blob(id) }),
            ["AnyRequest submit, JSON"] = (client, id) => client.AnyRequest(new SubmitJsonRequest("submit") { Transaction = Complete(id) }),
            ["AnyRequest submit_multisigned"] = (client, id) =>
                client.AnyRequest(new SubmitJsonRequest("submit_multisigned") { Transaction = Complete(id) }),
            ["Request submit, blob"] = (client, id) => client.Request(Command("submit", "tx_blob", Blob(id))),
            ["Request submit, dictionary"] = (client, id) => client.Request(Command("submit", "tx_json", Complete(id))),
            ["Request submit_multisigned, typed"] = (client, id) => client.Request(Command("submit_multisigned", "tx_json", Typed(id))),
            ["Request, command under another name"] = (client, id) =>
                client.Request(new Dictionary<string, object> { ["method"] = "submit", ["tx_blob"] = Blob(id) }),
            ["connection.Request"] = (client, id) => client.connection.Request(Command("submit", "tx_blob", Blob(id))),
            ["connection.GRequest"] = (client, id) =>
                client.connection.GRequest<Submit, SubmitRequest>(new SubmitRequest { TxBlob = Blob(id) }),
        };

        /// <summary>
        /// The node has an id of its own, which <c>Submit</c> would put into the transaction: the id the caller gave decides.
        /// </summary>
        [TestMethod]
        [DataRow(21337u)]
        [DataRow(21338u)]
        public async Task TestUTransactionForXahau_IsRefusedOnEveryWay(uint networkId)
        {
            using ScriptedNode node = Node(Info(5000));
            XrplClient client = await ConnectAsync(node);

            Dictionary<string, Func<XrplClient, uint?, Task>> ways = Ways();
            ways["SubmitMultiBatch, id in an inner transaction"] = (c, id) => c.SubmitMultiBatch(Dict(BatchWithInner(id!.Value)), new[] { Sender });
            ways["Autofill, id in an inner transaction"] = (c, id) => c.Autofill(Dict(BatchWithInner(id!.Value)));
            ways["SubmitRequest, id in an inner transaction"] = (c, id) =>
                c.SubmitRequest(XrplBinaryCodec.Encode(BatchWithInner(id!.Value)), failHard: false);
            List<string> wrong = await NotRefusedAsync(ways, client, networkId, networkId);

            Assert.IsEmpty(wrong, string.Join(Environment.NewLine, wrong));
            Assert.AreEqual("server_info", (await node.SessionAsync(0)).Commands, "nothing is asked for a transaction that is refused");
            await client.Disconnect();
        }

        /// <summary>The transactions name no network, so what the node says of itself decides.</summary>
        [TestMethod]
        [DataRow(21337u, null, DisplayName = "main network, whose public gateway names no currency")]
        [DataRow(21337u, "XAH", DisplayName = "main network")]
        [DataRow(21338u, "XAH", DisplayName = "test network")]
        [DataRow(5000u, "XAH", DisplayName = "a network with an id of its own")]
        [DataRow(null, "XAH", DisplayName = "no id")]
        public async Task TestUNodeOfXahau_GetsNoTransaction(uint? networkId, string? currency)
        {
            using ScriptedNode node = Node(Info(networkId, currency));
            XrplClient client = await ConnectAsync(node);

            List<string> wrong = await NotRefusedAsync(Ways(), client, transactionId: null, networkId, currency);

            Assert.IsEmpty(wrong, string.Join(Environment.NewLine, wrong));
            Assert.AreEqual("server_info", (await node.SessionAsync(0)).Commands);
            await client.Disconnect();
        }

        private static async Task<List<string>> NotRefusedAsync(
            Dictionary<string, Func<XrplClient, uint?, Task>> ways,
            XrplClient client,
            uint? transactionId,
            uint? expectedId,
            string? expectedCurrency = null)
        {
            List<string> wrong = new List<string>();
            foreach ((string name, Func<XrplClient, uint?, Task> way) in ways)
            {
                // Only the two that wait for a ledger would not end by themselves.
                using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    await way(client, transactionId).WaitAsync(limit.Token);
                    wrong.Add($"{name}: no exception");
                }
                catch (ForeignNetworkException refused)
                    when (refused.NetworkId == expectedId && refused.NativeCurrency == expectedCurrency && refused.Message.Contains("package Xahau"))
                {
                }
                catch (Exception other)
                {
                    wrong.Add($"{name}: {other.GetType().Name}: {other.Message}");
                }
            }

            return wrong;
        }

        /// <summary>
        /// What a client of the XRP Ledger sends while it connects, reads, fills in and submits. The list is the one from
        /// before the refusals.
        /// </summary>
        [TestMethod]
        [DataRow(null)]
        [DataRow(1u)]
        [DataRow(5000u)]
        public async Task TestUXrplNode_GetsTheSameRequestsAsBefore(uint? networkId)
        {
            using ScriptedNode node = Node(Info(networkId));
            XrplClient client = await ConnectAsync(node);
            NodeSession session = await node.SessionAsync(0);
            List<string> log = new List<string>();
            Note("connect");

            await Within(client.AccountInfo(new AccountInfoRequest(Sender.ClassicAddress)));
            Note("read");
            Dictionary<string, object> filled = await Within(client.Autofill(Payment()));
            Note("autofill");
            await Within(client.Submit(filled, Sender, autoFill: false));
            Note("submit");
            await Within(client.Submit(Payment(), Sender));
            Note("autofill and submit");
            await Within(client.Request(Command("submit", "tx_blob", Blob())));
            Note("raw submit");

            string expected = string.Join(Environment.NewLine, new[]
            {
                "connect: server_info[api_version]",
                "read: account_info[account,api_version]",
                "autofill: account_info[account,api_version,ledger_index] ledger[api_version,ledger_index] server_info[api_version]",
                "submit: submit[api_version,fail_hard,tx_blob]",
                "autofill and submit: account_info[account,api_version,ledger_index] ledger[api_version,ledger_index] server_info[api_version]"
                    + " submit[api_version,fail_hard,tx_blob]",
                "raw submit: submit[api_version,tx_blob]",
            });
            string actual = string.Join(Environment.NewLine, log);
            Console.WriteLine(actual);
            Assert.AreEqual(expected, actual);
            await client.Disconnect();

            // The requests of an autofill go out together, so within a step their order says nothing.
            void Note(string step)
            {
                int seen = _noted;
                NodeRequest[] all = session.Requests.Items.ToArray();
                _noted = all.Length;
                log.Add($"{step}: {string.Join(" ", all.Skip(seen).Select(Shape).Order(StringComparer.Ordinal))}");
            }
        }

        private int _noted;

        private static string Shape(NodeRequest request)
        {
            using JsonDocument document = JsonDocument.Parse(request.Text);
            IEnumerable<string> fields = document.RootElement.EnumerateObject()
                .Select(field => field.Name)
                .Where(name => name is not ("id" or "command"))
                .Order(StringComparer.Ordinal);
            return $"{request.Command}[{string.Join(",", fields)}]";
        }

        [TestMethod]
        public async Task TestUReadingFromANodeOfXahau_WorksAndWarnsOnceASession()
        {
            using ScriptedNode node = Node(Info(21337, "XAH"));
            XrplClient client = new XrplClient(node.Url, Options());
            Observed<string> warnings = new Observed<string>();
            client.OnWarning += (warning, message) =>
            {
                warnings.Add($"{warning}: {message}");
                return Task.CompletedTask;
            };

            await Within(client.Connect());
            Assert.AreEqual(MainNetwork, client.networkID);
            string text = await warnings.WaitAsync(_ => true);
            StringAssert.Contains(text, "21337");
            StringAssert.Contains(text, "package Xahau");
            StringAssert.Contains(text, "binary");

            Assert.AreEqual(23u, (await Within(client.AccountInfo(new AccountInfoRequest(Sender.ClassicAddress)))).Result.AccountData.Sequence);
            Assert.AreEqual(100u, await Within(client.GetLedgerIndex()));
            await Within(client.ServerInfo(new ServerInfoRequest()));
            await Within(client.Request(new Dictionary<string, object> { ["command"] = "server_info" }));
            Assert.AreEqual("server_info,account_info,ledger,server_info,server_info", (await node.SessionAsync(0)).Commands);

            // The next session says it again, as soon as an answer tells what the node is.
            (await node.SessionAsync(0)).Drop();
            await node.SessionAsync(1);
            await Within(client.AccountInfo(new AccountInfoRequest(Sender.ClassicAddress)));
            await Within(client.ServerInfo(new ServerInfoRequest()));
            await warnings.WaitAsync(_ => true, occurrence: 2);
            await Within(client.ServerInfo(new ServerInfoRequest()));
            await Assert.ThrowsExactlyAsync<ForeignNetworkException>(() => Within(client.SubmitRequest(Blob(), failHard: false)));

            Assert.AreEqual("account_info,server_info,server_info", (await node.SessionAsync(1)).Commands);
            Assert.HasCount(2, warnings.Items);
            await client.Disconnect();
        }

        [TestMethod]
        public async Task TestUSubmitThatWaitsForTheConnection_IsRefusedWhenTheNextNodeIsOfXahau()
        {
            TaskCompletionSource second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using ScriptedNode node = Node(Info(), Info(5000, "XAH"));
            node.Handshake = number => number == 0 ? Task.CompletedTask : second.Task;
            XrplClient client = await ConnectAsync(node);
            NodeSession first = await node.SessionAsync(0);

            first.Drop();
            await TestUReplacedSocket.WaitUntilAsync(() => !client.IsConnected());
            Task waiting = client.SubmitRequest(Blob(), failHard: false);
            second.SetResult();

            await Assert.ThrowsExactlyAsync<ForeignNetworkException>(() => Within(waiting));
            Assert.AreEqual("server_info", (await node.SessionAsync(1)).Commands);
            Assert.AreEqual("server_info", first.Commands);
            await client.Disconnect();
        }

        /// <summary>
        /// The node changes while the client asks it what it is, and right after the answer. Whatever the caller is told, no
        /// node of Xahau gets the transaction.
        /// </summary>
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUNodeThatChangesBetweenTheQuestionAndTheTransaction_GetsNothing(bool answersFirst)
        {
            for (int round = 0; round < 20; round++)
            {
                using ScriptedNode node = new ScriptedNode(async (session, request) =>
                {
                    if (session.Index > 0)
                    {
                        await AnswerAsync(session, request, Info(21337));
                        return;
                    }

                    if (request.Command == "server_info")
                    {
                        if (answersFirst)
                            await AnswerAsync(session, request, Info());
                        session.Drop();
                    }
                });
                Connection connection = new Connection(node.Url, Options());
                await Within(connection.Connect(CancellationToken.None));

                Task submit = connection.Request(Command("submit", "tx_blob", Blob()));
                Exception refused = await Assert.ThrowsAsync<Exception>(() => Within(submit));

                // After the answer the transaction can be on its way to the first node when that goes: the request then
                // fails as every request in flight does, with an exception that depends on who notices the end first.
                bool inFlight = answersFirst && refused is (DisconnectedException or OperationCanceledException);
                Assert.IsTrue(refused is ForeignNetworkException || inFlight, refused.ToString());
                await connection.Disconnect();
                Assert.IsFalse(node.Sessions.Items.Skip(1).Any(session => session.Commands.Contains("submit")));
            }
        }

        /// <summary>One question per session, asked by the first transaction and not by the reconnect.</summary>
        [TestMethod]
        public async Task TestUReconnect_AsksOnceAndOnlyForATransaction()
        {
            using ScriptedNode node = Node(Info(5000), Info(6000));
            XrplClient client = await ConnectAsync(node);
            Assert.AreEqual(5000u, client.networkID);

            (await node.SessionAsync(0)).Drop();
            NodeSession second = await node.SessionAsync(1);
            await Within(client.AccountInfo(new AccountInfoRequest(Sender.ClassicAddress)));
            Assert.AreEqual("account_info", second.Commands, "a client that only reads sends what it always sent");

            await Within(client.Submit(Complete(), Sender, autoFill: false));
            Assert.AreEqual(6000u, client.networkID);
            await Within(client.Submit(Complete(), Sender, autoFill: false));
            await Within(client.SubmitRequest(Blob(), failHard: false));

            Assert.AreEqual("account_info,server_info,submit,submit,submit", second.Commands);
            using JsonDocument sent = JsonDocument.Parse(second.Requests.Items[2].Text);
            JsonNode written = XrplBinaryCodec.Decode(sent.RootElement.GetProperty("tx_blob").GetString()!);
            Assert.AreEqual(6000u, written["NetworkID"]!.GetValue<uint>(), "the id of the node the transaction goes to");
            await client.Disconnect();
        }

        /// <summary>An id the application has set after the connection is its own business.</summary>
        [TestMethod]
        public async Task TestUReconnect_KeepsANetworkIdTheApplicationHasSet()
        {
            using ScriptedNode node = Node(Info(5000), Info(6000));
            XrplClient client = await ConnectAsync(node);
            client.SetNetworkId(7000);

            (await node.SessionAsync(0)).Drop();
            await node.SessionAsync(1);
            await Within(client.Submit(Complete(), Sender, autoFill: false));

            Assert.AreEqual(7000u, client.networkID);
            await client.Disconnect();
        }

        /// <summary>A node that does not say what it is stays usable.</summary>
        [TestMethod]
        [DataRow("error")]
        [DataRow("{}")]
        [DataRow("{\"info\":{}}")]
        [DataRow("{\"info\":null,\"native_currency_code\":7}")]
        [DataRow("{\"info\":{\"network_id\":\"none\"},\"native_currency_code\":\"XRP\"}")]
        public async Task TestUNodeThatDoesNotSayWhatItIs_GetsTheTransaction(string answer)
        {
            using ScriptedNode node = new ScriptedNode((session, request) => request.Command == "server_info" && answer == "error"
                ? session.FailAsync(request, "noPermission")
                : AnswerAsync(session, request, answer));
            Connection connection = new Connection(node.Url, Options());
            await Within(connection.Connect(CancellationToken.None));

            await Within(connection.Request(Command("submit", "tx_blob", Blob())));

            StringAssert.EndsWith((await node.SessionAsync(0)).Commands, "submit");
            await connection.Disconnect();
        }

        [TestMethod]
        public async Task TestUNodeThatNeverAnswersTheQuestion_GetsTheTransactionAndIsNotAskedAgain()
        {
            using ScriptedNode node = new ScriptedNode((session, request) =>
                request.Command == "server_info" ? Task.CompletedTask : AnswerAsync(session, request, "{}"));
            XrplClient.ClientOptions options = Options();
            options.RequestTimeout = TimeSpan.FromSeconds(1);
            Connection connection = new Connection(node.Url, options);
            await Within(connection.Connect(CancellationToken.None));

            await Within(connection.Request(Command("submit", "tx_blob", Blob())));
            await Within(connection.Request(Command("submit", "tx_blob", Blob())));

            NodeSession session = await node.SessionAsync(0);
            StringAssert.EndsWith(session.Commands, "submit,submit");
            Assert.IsLessThanOrEqualTo(1, session.Requests.Items.Count(request => request.Command == "server_info"));
            await connection.Disconnect();
        }

        /// <summary>Bytes the XRPL codec cannot read say nothing, even with the id of Xahau among them.</summary>
        [TestMethod]
        [DataRow("not a blob")]
        [DataRow("2100005359")]
        [DataRow("12000021000053598114AABB", DisplayName = "an account that is cut off")]
        public async Task TestUBlobThatCannotBeRead_IsSentAsBefore(string blob)
        {
            // The second one is an object with a network id and nothing else, and the codec reads it.
            bool readable = blob == "2100005359";
            using ScriptedNode node = Node(Info());
            XrplClient client = await ConnectAsync(node);

            Task sent = client.Request(Command("submit", "tx_blob", blob));

            if (readable)
                await Assert.ThrowsExactlyAsync<ForeignNetworkException>(() => Within(sent));
            else
                await Within(sent);
            await client.Disconnect();
        }

        [TestMethod]
        public async Task TestUAutofillOfACompleteTransaction_NeedsNoConnection()
        {
            XrplClient client = new XrplClient("ws://127.0.0.1:1", Options());

            Dictionary<string, object> filled = await Within(client.Autofill(Complete(5000)));

            Assert.AreEqual(5000u, filled["NetworkID"]);
        }

        /// <summary>
        /// A node of Xahau cannot say anything about a transaction of the XRP Ledger. Its "not found" used to count as proof
        /// that the transaction has expired and may be replaced.
        /// </summary>
        [TestMethod]
        public async Task TestUNodeThatChangesWhileSubmitAndWaitWaits_LeavesTheOutcomeUnknown()
        {
            using ScriptedNode node = new ScriptedNode(async (session, request) =>
            {
                if (request.Command == "tx")
                {
                    await session.SendAsync(
                        $"{{\"id\":\"{request.Id}\",\"status\":\"error\",\"type\":\"response\",\"error\":\"txnNotFound\",\"searched_all\":true}}");
                    return;
                }

                await AnswerAsync(session, request, session.Index == 0 ? Info() : Info(21337));
                if (session.Index == 0 && request.Command == "submit")
                {
                    // The answer has to be read before the connection goes.
                    await Task.Delay(100);
                    session.Drop();
                }
            });
            XrplClient client = await ConnectAsync(node);

            TransactionOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(
                () => Within(client.SubmitAndWait(Complete(), Sender, autofill: false)));

            Assert.IsInstanceOfType<ForeignNetworkException>(unknown.InnerException);
            Assert.AreEqual(64, unknown.Hash.Length);
            Assert.AreEqual("server_info", (await node.SessionAsync(1)).Commands);
            await client.Disconnect();
        }

        private static Task Within(Task task) => task.WaitAsync(Observed<string>.Limit);

        private static Task<T> Within<T>(Task<T> task) => task.WaitAsync(Observed<string>.Limit);
    }
}
