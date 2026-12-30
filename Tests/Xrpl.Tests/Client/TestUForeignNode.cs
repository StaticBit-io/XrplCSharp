#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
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

        /// <summary>A type of the application: only the names on the wire say what it is.</summary>
        private sealed class OwnRequest
        {
            public object? Id { get; set; }

            [System.Text.Json.Serialization.JsonPropertyName("command")]
            public string? Name { get; set; }

            [System.Text.Json.Serialization.JsonPropertyName("tx_blob")]
            public string? Blob { get; set; }
        }

        private sealed class OwnMethodRequest
        {
            public object? Id { get; set; }

            [System.Text.Json.Serialization.JsonPropertyName("method")]
            public string Name => "submit";

            [System.Text.Json.Serialization.JsonPropertyName("tx_blob")]
            public string? Blob { get; set; }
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
            ["GRequest, no request of the library"] = (client, id) =>
                client.connection.GRequest<object, OwnRequest>(new OwnRequest { Name = "submit", Blob = Blob(id) }),
            ["GRequest, no request of the library, method"] = (client, id) =>
                client.connection.GRequest<object, OwnMethodRequest>(new OwnMethodRequest { Blob = Blob(id) }),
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
            await Within(connection.Request(Command("submit", "tx_blob", Blob())));

            Assert.AreEqual("server_info,submit,submit", (await node.SessionAsync(0)).Commands, "asked once, whatever the answer");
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

            Assert.AreEqual("server_info,submit,submit", (await node.SessionAsync(0)).Commands);
            await connection.Disconnect();
        }

        /// <summary>
        /// The network id has a fixed place near the start of a blob, and there it counts whether or not the XRPL codec can
        /// read the rest. Elsewhere it takes a blob that can be read.
        /// </summary>
        [TestMethod]
        [DataRow("not a blob", false)]
        [DataRow("8114AABB2100005359", false, DisplayName = "bytes that cannot be read, not in the place of the id")]
        [DataRow("2100005359", true, DisplayName = "an id and nothing else")]
        [DataRow("12000021000053598114AABB", true, DisplayName = "an account that is cut off")]
        [DataRow("12006314000121000053" + "5a20FE", true, DisplayName = "an unknown type, a field before the id, lower case")]
        public async Task TestUBlob_IsRefusedByTheIdInItsPlace(string blob, bool readable)
        {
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

        /// <summary>
        /// The node leaves out the rest of the list of transactions when something is thrown while it writes it, and says
        /// nothing about that (rippled <c>fillJsonTx</c> in <c>LedgerToJson.cpp</c>). So a list without the transaction is
        /// no proof that the ledger does not have it. The payment used to be reported expired.
        /// </summary>
        [TestMethod]
        [DataRow("found")]
        [DataRow("not found")]
        [DataRow("not found in a validated ledger")]
        [DataRow("not found in a ledger that is not validated")]
        [DataRow("no such ledger")]
        [DataRow("unknown command")]
        public async Task TestUListOfALedgerThatIsCutOff_IsNoProof(string entry)
        {
            string hash = new string('A', 64);
            string ledgerHash = new string('C', 64);
            int asked = 0;
            using ScriptedNode node = new ScriptedNode(async (session, request) =>
            {
                switch (request.Command)
                {
                    case "tx" when entry == "found" && Volatile.Read(ref asked) > 0:
                        await session.AnswerAsync(request, "{\"validated\":true,\"ledger_index\":100,\"meta\":{\"TransactionResult\":\"tesSUCCESS\"}}");
                        break;
                    case "tx":
                        await session.FailAsync(request, "txnNotFound");
                        break;
                    case "transaction_entry":
                        Interlocked.Increment(ref asked);
                        if (entry == "found")
                            await session.AnswerAsync(request, "{\"tx_json\":{},\"metadata\":{},\"ledger_index\":100,\"validated\":true}");
                        else if (entry.StartsWith("not found in", StringComparison.Ordinal))
                            // As rippled answers: with the ledger it has looked in. Clio sends the error alone.
                            await session.SendAsync(
                                $"{{\"id\":\"{request.Id}\",\"status\":\"error\",\"type\":\"response\",\"error\":\"transactionNotFound\","
                                + $"\"ledger_hash\":\"{ledgerHash}\",\"ledger_index\":100,\"validated\":{(entry.EndsWith("a validated ledger", StringComparison.Ordinal) ? "true" : "false")}}}");
                        else
                            await session.FailAsync(request, entry switch
                            {
                                "not found" => "transactionNotFound",
                                "no such ledger" => "lgrNotFound",
                                _ => "unknownCmd",
                            });
                        break;
                    case "ledger":
                        // The last validated one is far enough for the wait to end when nothing is proven, but not
                        // where it has to go on.
                        string index = !request.Text.Contains("validated", StringComparison.Ordinal) ? "100" : entry == "found" ? "102" : "200";
                        await session.AnswerAsync(
                            request,
                            $"{{\"ledger\":{{\"closed\":true,\"ledger_hash\":\"{ledgerHash}\",\"ledger_index\":\"{index}\",\"transactions\":[\"{new string('B', 64)}\"]}},"
                            + $"\"ledger_hash\":\"{ledgerHash}\",\"ledger_index\":{index},\"validated\":true}}");
                        break;
                    default:
                        await AnswerAsync(session, request, Info());
                        break;
                }
            });
            XrplClient client = await ConnectAsync(node);

            Task<TransactionSummary> outcome = client.WaitForTransactionOutcome(hash, lastLedgerSequence: 100, minLedger: 100);
            switch (entry)
            {
                case "found":
                    Assert.IsTrue((await Within(outcome)).Validated);
                    break;
                case "not found":
                case "not found in a validated ledger":
                    await Assert.ThrowsExactlyAsync<TransactionExpiredException>(() => Within(outcome));
                    break;
                default:
                    await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => Within(outcome));
                    break;
            }

            NodeRequest question = (await node.SessionAsync(0)).Requests.Items.First(request => request.Command == "transaction_entry");
            StringAssert.Contains(question.Text, hash);
            // The ledger that was read, and not whatever has its number at another node behind the same address.
            StringAssert.Contains(question.Text, $"\"ledger_hash\":\"{ledgerHash}\"");
            Assert.IsFalse(question.Text.Contains("ledger_index", StringComparison.Ordinal), question.Text);
            await client.Disconnect();
        }

        /// <summary>
        /// One answer with <c>searched_all</c> before a reconnect and one after it are two first answers: each can have missed the
        /// ledger that was being saved. The payment is in it.
        /// </summary>
        [TestMethod]
        public async Task TestUSearchedAllOfTwoSessions_IsNoProof()
        {
            int lookups = 0;
            using ScriptedNode node = new ScriptedNode(async (session, request) =>
            {
                switch (request.Command)
                {
                    case "tx" when session.Index == 1 && Interlocked.Increment(ref lookups) > 1:
                        await session.AnswerAsync(request, "{\"validated\":true,\"ledger_index\":105,\"meta\":{\"TransactionResult\":\"tesSUCCESS\"}}");
                        break;
                    case "tx":
                        await session.SendAsync(
                            $"{{\"id\":\"{request.Id}\",\"status\":\"error\",\"type\":\"response\",\"error\":\"txnNotFound\",\"searched_all\":true}}");
                        break;
                    case "ledger":
                        await session.AnswerAsync(
                            request,
                            "{\"ledger\":{\"closed\":true,\"ledger_index\":\"105\"},\"ledger_index\":105,\"validated\":true}");
                        if (session.Index == 0)
                        {
                            // The answer has to be read before the connection goes.
                            await Task.Delay(100);
                            session.Drop();
                        }

                        break;
                    default:
                        await AnswerAsync(session, request, Info());
                        break;
                }
            });
            XrplClient client = await ConnectAsync(node);

            TransactionSummary outcome = await Within(
                client.WaitForTransactionOutcome(new string('A', 64), lastLedgerSequence: 110, minLedger: 100));

            Assert.IsTrue(outcome.Validated);
            Assert.AreEqual(2, lookups, "the second session was asked twice");
            await client.Disconnect();
        }

        /// <summary>
        /// Right after a reconnect the client asks the node first. What is signed and sent is what the caller handed over,
        /// not what he has made of the same object by then.
        /// </summary>
        [TestMethod]
        [DataRow("Submit dictionary")]
        [DataRow("Submit typed")]
        [DataRow("SubmitSugar.Submit")]
        [DataRow("SubmitMulti")]
        [DataRow("Request")]
        [DataRow("GRequest")]
        public async Task TestUReusedObjectAfterAReconnect_IsSentAsItWasGiven(string way)
        {
            TaskCompletionSource answer = NewGate();
            using ScriptedNode node = new ScriptedNode((session, request) =>
                session.Index == 1 && request.Command == "server_info" ? AnswerLaterAsync(session, request) : AnswerAsync(session, request, Info()));
            XrplClient client = await ConnectAsync(node);
            (await node.SessionAsync(0)).Drop();
            NodeSession second = await node.SessionAsync(1);
            await Within(client.AccountInfo(new AccountInfoRequest(Sender.ClassicAddress)));

            Dictionary<string, object> dictionary = Complete();
            Payment typed = Typed();
            typed.Sequence = 5;
            typed.Fee = new Currency { CurrencyCode = "XRP", Value = "12" };
            typed.LastLedgerSequence = 120;
            Dictionary<string, object> raw = Command("submit", "tx_blob", BlobOf("1000000"));
            SubmitRequest request = new SubmitRequest { TxBlob = BlobOf("1000000") };

            Task first = Send();
            dictionary["Amount"] = "2000000";
            typed.Amount.Value = "2000000";
            raw["tx_blob"] = BlobOf("2000000");
            raw.Remove("id");
            request.TxBlob = BlobOf("2000000");
            request.Id = null;
            Task last = Send();
            answer.SetResult();
            await Within(Task.WhenAll(first, last));

            CollectionAssert.AreEquivalent(new[] { "1000000", "2000000" }, second.Requests.Items
                .Where(sent => sent.Command == "submit")
                .Select(sent => Written(sent)["Amount"]!.GetValue<string>()).ToArray());
            await client.Disconnect();

            Task Send() => way switch
            {
                "Submit dictionary" => client.Submit(dictionary, Sender, autoFill: false),
                "Submit typed" => client.Submit(typed, Sender, autoFill: false),
                "SubmitSugar.Submit" => SubmitSugar.Submit(client, dictionary, autofill: false, wallet: Sender),
                "SubmitMulti" => client.SubmitMulti(dictionary, new[] { Other }, autofill: false),
                "Request" => client.Request(raw),
                _ => client.GRequest<Submit, SubmitRequest>(request),
            };

            async Task AnswerLaterAsync(NodeSession session, NodeRequest question)
            {
                // Not awaited by the node, which has to go on reading.
                _ = answer.Task.ContinueWith(_ => session.AnswerAsync(question, Info()), TaskScheduler.Default);
                await Task.CompletedTask;
            }
        }

        private static string BlobOf(string amount)
        {
            Dictionary<string, object> tx = Complete();
            tx["Amount"] = amount;
            tx["SigningPubKey"] = Sender.PublicKey;
            tx["TxnSignature"] = "00";
            return XrplBinaryCodec.Encode(tx);
        }

        private static JsonNode Written(NodeRequest submit)
        {
            using JsonDocument sent = JsonDocument.Parse(submit.Text);
            return XrplBinaryCodec.Decode(sent.RootElement.GetProperty("tx_blob").GetString()!);
        }

        private static TaskCompletionSource NewGate() => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>What the published client wrote into the caller's object is still there, right after a reconnect too.</summary>
        [TestMethod]
        public async Task TestUSubmitAfterAReconnect_FillsTheObjectOfTheCaller()
        {
            using ScriptedNode node = Node(Info(5000));
            XrplClient client = await ConnectAsync(node);
            (await node.SessionAsync(0)).Drop();
            NodeSession second = await node.SessionAsync(1);
            await Within(client.AccountInfo(new AccountInfoRequest(Sender.ClassicAddress)));

            Dictionary<string, object> tx = Payment();
            Task submit = client.Submit(tx, Sender);
            Assert.AreEqual(5000u, tx["NetworkID"], "written before the method returns");
            await Within(submit);

            Assert.AreEqual(23u, tx["Sequence"]);
            Assert.AreEqual(120u, tx["LastLedgerSequence"]);
            Assert.IsTrue(tx.ContainsKey("Fee"));
            Assert.AreEqual(1, second.Requests.Items.Count(request => request.Command == "server_info"), "the one for the fee is enough");
            await client.Disconnect();
        }

        [TestMethod]
        public void TestUSubmitOfNothing_ThrowsAtOnce()
        {
            XrplClient client = new XrplClient("ws://127.0.0.1:1", Options()) { networkID = 5000 };

            Assert.ThrowsExactly<NullReferenceException>(() => { _ = client.Submit((ITransactionRequest)null!, Sender); });
            Assert.ThrowsExactly<NullReferenceException>(() => { _ = client.Submit((Dictionary<string, object>)null!, Sender); });
        }

        /// <summary>The whole transaction is looked at before anything is written into it.</summary>
        [TestMethod]
        public async Task TestUTypedBatchForXahau_IsLeftAsItWas()
        {
            using ScriptedNode node = Node(Info(5000));
            XrplClient client = await ConnectAsync(node);
            Batch batch = JsonSerializer.Deserialize<Batch>(BatchWithInner(21337).ToJsonString(), XrplJsonOptions.Default)!;

            await Assert.ThrowsExactlyAsync<ForeignNetworkException>(async () => await client.Submit(batch, Sender));

            Assert.IsNull(batch.NetworkID);
            await client.Disconnect();
        }

        /// <summary>The published request, byte for byte except for its id.</summary>
        [TestMethod]
        public async Task TestUConnect_SendsItsQuestionWithTheCredentials()
        {
            using ScriptedNode node = Node(Info());
            XrplClient.ClientOptions options = Options();
            options.AdminUser = "u";
            options.AdminPassword = "p";
            XrplClient client = new XrplClient(node.Url, options);
            await Within(client.Connect());

            NodeRequest question = (await node.SessionAsync(0)).Requests.Items.Single();
            Assert.AreEqual(
                "{\"id\":\"#\",\"command\":\"server_info\",\"api_version\":2,\"admin_user\":\"u\",\"admin_password\":\"p\"}",
                question.Text.Replace(question.Id, "#"));
            await client.Disconnect();
        }

        /// <summary>A slow answer to the question neither keeps the transaction back nor adds to the time the caller allows.</summary>
        [TestMethod]
        [DataRow(2)]
        [DataRow(null)]
        public async Task TestUSlowAnswerToTheQuestion_DoesNotKeepTheTransaction(int? timeoutSeconds)
        {
            using ScriptedNode node = new ScriptedNode((session, request) =>
                request.Command == "server_info" ? Task.CompletedTask : AnswerAsync(session, request, "{}"));
            Connection connection = new Connection(node.Url, Options());
            await Within(connection.Connect(CancellationToken.None));
            TimeSpan? timeout = timeoutSeconds is int seconds ? TimeSpan.FromSeconds(seconds) : null;

            Task sent = connection.Request(Command("submit", "tx_blob", Blob()), timeout);

            await sent.WaitAsync(timeout ?? TimeSpan.FromSeconds(15));
            Assert.AreEqual("server_info,submit", (await node.SessionAsync(0)).Commands);
            await connection.Disconnect();
        }

        /// <summary>
        /// Each node a transaction meets gets time to answer, also after a slow one has used up the time meant for all, and the
        /// transaction keeps at least half of what is left.
        /// </summary>
        [TestMethod]
        [DataRow(60, 0, 5)]
        [DataRow(60, 4.5, 1)]
        [DataRow(60, 5, 1)]
        [DataRow(4, 0, 2)]
        [DataRow(4, 2, 1)]
        [DataRow(4, 3, 0.5)]
        [DataRow(4, 4, 0)]
        [DataRow(1, 0, 0.5)]
        [DataRow(-0.001, 0, 5, DisplayName = "no timeout")]
        [DataRow(-0.001, 7, 1, DisplayName = "no timeout, time used up")]
        public void TestUTimeForTheQuestion(double call, double spent, double expected)
        {
            Assert.AreEqual(
                TimeSpan.FromSeconds(expected), SessionNode.TimeForQuestion(TimeSpan.FromSeconds(call), TimeSpan.FromSeconds(spent)));
        }

        /// <summary>The time for the question comes off the time for the transaction.</summary>
        [TestMethod]
        public async Task TestUTimeoutOfACall_IncludesTheQuestion()
        {
            using ScriptedNode node = new ScriptedNode();
            Connection connection = new Connection(node.Url, Options());
            await Within(connection.Connect(CancellationToken.None));
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

            await Assert.ThrowsExactlyAsync<Xrpl.Client.Exceptions.TimeoutException>(
                () => Within(connection.Request(Command("submit", "tx_blob", Blob()), TimeSpan.FromSeconds(2))));

            Assert.IsLessThan(2.9, clock.Elapsed.TotalSeconds);
            await connection.Disconnect();
        }

        [TestMethod]
        public async Task TestUParallelTransactions_ShareOneQuestion_AndACallerMayLeave()
        {
            TaskCompletionSource answer = NewGate();
            using ScriptedNode node = new ScriptedNode((session, request) =>
            {
                if (request.Command != "server_info")
                    return AnswerAsync(session, request, "{}");
                _ = answer.Task.ContinueWith(_ => session.AnswerAsync(request, Info()), TaskScheduler.Default);
                return Task.CompletedTask;
            });
            Connection connection = new Connection(node.Url, Options());
            await Within(connection.Connect(CancellationToken.None));
            using CancellationTokenSource leaves = new CancellationTokenSource();

            Task[] submits = Enumerable.Range(0, 5).Select(_ => (Task)connection.Request(Command("submit", "tx_blob", Blob()))).ToArray();
            Task left = connection.Request(Command("submit", "tx_blob", Blob()), cancellationToken: leaves.Token);
            leaves.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => Within(left));
            answer.SetResult();
            await Within(Task.WhenAll(submits));

            Assert.AreEqual("server_info,submit,submit,submit,submit,submit", (await node.SessionAsync(0)).Commands);
            await connection.Disconnect();
        }

        /// <summary>The id the application sets is its own, also when it is the one the node gave.</summary>
        [TestMethod]
        public async Task TestUReconnect_KeepsTheSameNetworkIdSetByTheApplication()
        {
            using ScriptedNode node = Node(Info(5000), Info(6000));
            XrplClient client = await ConnectAsync(node);
            client.networkID = 5000;

            (await node.SessionAsync(0)).Drop();
            await node.SessionAsync(1);
            await Within(client.AccountInfo(new AccountInfoRequest(Sender.ClassicAddress)));
            await Within(client.Submit(Complete(), Sender, autoFill: false));

            Assert.AreEqual(5000u, client.networkID);
            await client.Disconnect();
        }

        /// <summary>The id of a node of Xahau that is gone does not get into a transaction for the next one.</summary>
        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestUReconnectAwayFromXahau_ForgetsItsNetworkId(bool connected)
        {
            TaskCompletionSource second = NewGate();
            using ScriptedNode node = Node(Info(21337), Info());
            node.Handshake = number => number == 0 ? Task.CompletedTask : second.Task;
            XrplClient client = await ConnectAsync(node);
            (await node.SessionAsync(0)).Drop();
            await TestUReplacedSocket.WaitUntilAsync(() => !client.IsConnected());
            if (connected)
            {
                second.SetResult();
                await Within(client.AccountInfo(new AccountInfoRequest(Sender.ClassicAddress)));
            }

            Dictionary<string, object> tx = Complete();
            Task submit = client.Submit(tx, Sender, autoFill: false);
            second.TrySetResult();
            await Within(submit);

            Assert.IsFalse(tx.ContainsKey("NetworkID"));
            Assert.IsNull(Written(await (await node.SessionAsync(1)).ReceivedAsync("submit"))["NetworkID"]);
            await client.Disconnect();
        }

        /// <summary>That a node is one of Xahau counts from whichever answer says it, and nothing takes it back.</summary>
        [TestMethod]
        public async Task TestUEvidenceOfXahau_IsFinalForTheSession()
        {
            Queue<string> infos = new Queue<string>(new[] { "{\"info\":{}}", Info(21337), Info(5000) });
            using ScriptedNode node = new ScriptedNode((session, request) =>
                AnswerAsync(session, request, request.Command == "server_info" ? infos.Dequeue() : ""));
            XrplClient client = await ConnectAsync(node);
            await Within(client.SubmitRequest(Blob(), failHard: false));

            await Within(client.ServerInfo(new ServerInfoRequest()));
            await Assert.ThrowsExactlyAsync<ForeignNetworkException>(() => Within(client.SubmitRequest(Blob(), failHard: false)));
            await Within(client.ServerInfo(new ServerInfoRequest()));
            await Assert.ThrowsExactlyAsync<ForeignNetworkException>(() => Within(client.SubmitRequest(Blob(), failHard: false)));

            Assert.AreEqual("server_info,submit,server_info,server_info", (await node.SessionAsync(0)).Commands);
            await client.Disconnect();
        }

        [TestMethod]
        public async Task TestUQuestionThatFails_DoesNotHideWhatAnotherAnswerSaid()
        {
            using ScriptedNode node = new ScriptedNode((session, request) => request.Command == "server_state"
                ? session.AnswerAsync(request, "{\"state\":{\"network_id\":21338},\"native_currency_code\":\"XAH\"}")
                : Task.CompletedTask);
            Connection connection = new Connection(node.Url, Options());
            await Within(connection.Connect(CancellationToken.None));
            NodeSession session = await node.SessionAsync(0);

            Task submit = connection.Request(Command("submit", "tx_blob", Blob()));
            NodeRequest question = await session.ReceivedAsync("server_info");
            await Within(connection.Request(new Dictionary<string, object> { ["command"] = "server_state" }));
            await session.FailAsync(question, "slowDown");

            await Assert.ThrowsExactlyAsync<ForeignNetworkException>(() => Within(submit));
            Assert.AreEqual("server_info,server_state", session.Commands);
            await connection.Disconnect();
        }

        /// <summary>A request that waited for the reconnect tells about the node that answered it.</summary>
        [TestMethod]
        public async Task TestUServerInfoThatWaitedForTheReconnect_TellsWhatTheNodeIs()
        {
            TaskCompletionSource second = NewGate();
            using ScriptedNode node = Node(Info(), Info(21337));
            node.Handshake = number => number == 0 ? Task.CompletedTask : second.Task;
            XrplClient client = new XrplClient(node.Url, Options());
            Observed<string> warnings = new Observed<string>();
            Observed<string> errors = new Observed<string>();
            client.OnWarning += (warning, _) =>
            {
                warnings.Add(warning);
                throw new InvalidOperationException("the handler failed");
            };
            client.OnError += (_, code, message, _) =>
            {
                errors.Add($"{code}: {message}");
                return Task.CompletedTask;
            };
            await Within(client.Connect());
            (await node.SessionAsync(0)).Drop();
            await TestUReplacedSocket.WaitUntilAsync(() => !client.IsConnected());

            Task info = client.ServerInfo(new ServerInfoRequest());
            second.SetResult();
            await Within(info);

            Assert.AreEqual("foreignNetwork", await warnings.WaitAsync(_ => true));
            await errors.WaitAsync(error => error == "streamHandlerError: the handler failed");
            await client.Disconnect();
        }

        /// <summary>
        /// Three nodes: the transaction goes to the first, the second is one of Xahau, does not know it and is gone at once, the
        /// third has it. The answer of the second proves nothing.
        /// </summary>
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUNotFoundOfANodeThatWasNotAsked_IsThrownAway(bool failHard)
        {
            TaskCompletionSource second = NewGate();
            using ScriptedNode node = new ScriptedNode(async (session, request) =>
            {
                if (request.Command == "tx" && session.Index == 1)
                {
                    await session.SendAsync(
                        $"{{\"id\":\"{request.Id}\",\"status\":\"error\",\"type\":\"response\",\"error\":\"txnNotFound\",\"searched_all\":true}}");
                    await session.CloseAsync(1001);
                    return;
                }

                if (request.Command == "tx")
                {
                    await session.AnswerAsync(request, "{\"validated\":true,\"ledger_index\":105,\"meta\":{\"TransactionResult\":\"tesSUCCESS\"}}");
                    return;
                }

                await AnswerAsync(session, request, session.Index == 1 ? Info(21337) : Info());
                if (session.Index == 0 && request.Command == "submit")
                {
                    await Task.Delay(100);
                    session.Drop();
                }
            });
            node.Handshake = number => number == 1 ? second.Task : Task.CompletedTask;
            XrplClient client = await ConnectAsync(node);

            Task<TransactionSummary> outcome = client.SubmitAndWait(Complete(), Sender, autofill: false, failHard: failHard);
            // The first look for the transaction comes a second after the submission, and has to wait for the second node.
            await Task.Delay(TimeSpan.FromSeconds(2.5));
            second.SetResult();

            Assert.IsTrue((await Within(outcome)).Validated);
            StringAssert.StartsWith((await node.SessionAsync(1)).Commands, "tx");
            await client.Disconnect();
        }

        /// <summary>A connection that loses its session between the question and the write, as often as the test says.</summary>
        private sealed class LosingConnection : Connection
        {
            private WebSocketClient? _none;

            public LosingConnection(string server, ConnectionOptions options)
                : base(server, options)
            {
            }

            public int Losses { get; set; }

            public int Lost { get; private set; }

            protected override ref WebSocketClient CoreSocket
            {
                get
                {
                    // The write to a certain session is the only one that looks at the socket from there.
                    if (Lost < Losses && new System.Diagnostics.StackTrace().ToString().Contains("CoreSendAsync", StringComparison.Ordinal))
                    {
                        Lost++;
                        return ref _none!;
                    }

                    return ref base.CoreSocket;
                }
            }
        }

        [TestMethod]
        public async Task TestUSessionLostBeforeTheWrite_IsAskedForAgainWithinOneBudget()
        {
            using ScriptedNode node = Node(Info());
            XrplClient.ClientOptions options = Options();
            options.MaxReconnectAttempts = 3;
            LosingConnection connection = new LosingConnection(node.Url, options);
            await Within(connection.Connect(CancellationToken.None));

            connection.Losses = 2;
            await Within(connection.Request(Command("submit", "tx_blob", Blob())));
            Assert.AreEqual(2, connection.Lost);
            Assert.AreEqual("server_info,submit", (await node.SessionAsync(0)).Commands, "written once");

            // On a stack of its own: this code runs on that of the answer above, which the connection would take for a write.
            connection.Losses = 100;
            await Assert.ThrowsExactlyAsync<DisconnectedException>(
                () => Within(Task.Run(() => connection.Request(Command("submit", "tx_blob", Blob())))));
            Assert.AreEqual(5, connection.Lost);
            Assert.AreEqual("server_info,submit", (await node.SessionAsync(0)).Commands);
            connection.Losses = 0;
            await connection.Disconnect();
        }

        [TestMethod]
        public async Task TestUSessionLostAfterALongWait_WaitsOnlyForWhatIsLeft()
        {
            TaskCompletionSource reconnecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource letIn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // The question of the second session is never answered: the test ends that session instead.
            using ScriptedNode node = new ScriptedNode();
            node.Handshake = number =>
            {
                if (number == 0)
                    return Task.CompletedTask;
                if (number > 1)
                    return new TaskCompletionSource().Task;
                reconnecting.SetResult();
                return letIn.Task;
            };
            XrplClient.ClientOptions options = Options();
            // The waits of this test take real time: a limit is what is measured.
            options.ConnectionAcquisitionTimeout = options.ConnectionAttemptTimeout = TimeSpan.FromSeconds(8);
            Connection connection = new Connection(node.Url, options);
            await Within(connection.Connect(CancellationToken.None));
            (await node.SessionAsync(0)).Drop();
            await Within(reconnecting.Task);

            Task submit = connection.Request(Command("submit", "tx_blob", Blob()));
            // More than half of the limit goes by before there is a connection.
            await Task.Delay(TimeSpan.FromSeconds(5));
            letIn.SetResult();
            NodeSession second = await node.SessionAsync(1);
            await second.ReceivedAsync("server_info");
            Stopwatch afterTheLoss = Stopwatch.StartNew();
            second.Drop();

            System.TimeoutException error = await Assert.ThrowsExactlyAsync<System.TimeoutException>(() => Within(submit));
            StringAssert.Contains(error.Message, "Connection was not established");
            // About 3 s are left. A limit of its own for the second wait would be 8 s.
            Assert.IsTrue(afterTheLoss.Elapsed < TimeSpan.FromSeconds(6.5), $"waited {afterTheLoss.Elapsed} after the loss");
            Assert.AreEqual("server_info", second.Commands, "nothing was written");
            await connection.Disconnect();
        }

        private static Task Within(Task task) => task.WaitAsync(Observed<string>.Limit);

        private static Task<T> Within<T>(Task<T> task) => task.WaitAsync(Observed<string>.Limit);
    }
}
