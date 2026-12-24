using System;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Json;
using Xahau.Models.Common;

using Xrpl.AddressCodec;
using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Core;
using Xrpl.Tests;

namespace Xahau.Tests
{
    /// <summary>A client talks to nodes of its own network only, and shows no secret.</summary>
    /// <remarks>
    /// The node is a script that records all it receives. That something was not sent is shown with a later message on the
    /// same connection, which would have arrived after it.
    /// </remarks>
    [TestClass]
    public class TestUXahauClient
    {
        private const string Account = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string User = "the-admin";
        private const string Password = "a-password-nobody-may-see";
        private const string MainnetInfo = "{\"info\":{\"network_id\":21337},\"native_currency_code\":\"XAH\"}";
        private const string TestnetInfo = "{\"info\":{\"network_id\":21338},\"native_currency_code\":\"XAH\"}";

        [TestMethod]
        [DataRow(MainnetInfo, 21337u, "XAH")]
        [DataRow("{\"info\":{\"network_id\":21338},\"native_currency_code\":\"XRP\"}", 21338u, "XRP")]
        [DataRow("{\"info\":{\"network_id\":21338},\"native_currency_code\":\"xah\"}", 21338u, "xah")]
        [DataRow("{\"info\":{\"network_id\":21338}}", 21338u, null)]
        [DataRow("{\"info\":{},\"native_currency_code\":\"XAH\"}", null, "XAH")]
        [DataRow("{\"info\":{\"network_id\":\"21338\"},\"native_currency_code\":\"XAH\"}", null, "XAH")]
        [DataRow("{\"info\":{\"network_id\":4294988634},\"native_currency_code\":\"XAH\"}", null, "XAH")]
        [DataRow("{\"network_id\":21338,\"native_currency_code\":\"XAH\"}", null, "XAH")]
        [DataRow("{\"info\":[21338],\"native_currency_code\":21338}", null, null)]
        [DataRow("{}", null, null)]
        public async Task TestUAnotherNetwork_IsRefusedForGoodAndGetsNothing(string info, uint? id, string? currency)
        {
            using ScriptedNode node = Node(info);
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Admin());
            Observed<ConnectionStatusInfo> statuses = new();
            client.OnConnectionStatus += statuses.Add;
            bool connected = false;
            client.OnConnected += () =>
            {
                connected = true;
                return Task.CompletedTask;
            };

            NetworkMismatchException refused =
                await Assert.ThrowsExactlyAsync<NetworkMismatchException>(() => Within(client.Connect()));

            Assert.AreEqual(21338u, refused.Expected);
            Assert.AreEqual(id, refused.Actual);
            Assert.AreEqual(currency, refused.ActualNativeCurrency);
            Assert.AreSame(refused, await Assert.ThrowsExactlyAsync<NetworkMismatchException>(
                () => Within(client.Request<JsonElement>("fee"))));
            Assert.AreEqual(ConnectionWaitOutcome.Rejected, await Within(client.WaitForConnectionOutcomeAsync()));
            Assert.IsFalse(client.IsConnected());
            Assert.IsFalse(connected);
            await statuses.WaitAsync(status => status.StopReason == ConnectionStopReason.Rejected);

            NodeSession session = await node.SessionAsync(0);
            await Within(session.Left.Task);
            AssertIsOnlyServerInfo(session);
            Assert.AreEqual(1, node.Sessions.Items.Count, "the client came again");
        }

        [TestMethod]
        public async Task TestURightNetwork_GetsTheCredentialsOnlyAfterItsAnswer()
        {
            using ScriptedNode node = new((session, request) =>
                request.Command == "server_info" ? Task.CompletedTask : session.AnswerAsync(request));
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Admin());

            Task connecting = client.Connect();
            Task waiting = client.Request<JsonElement>("fee");
            NodeSession session = await node.SessionAsync(0);
            NodeRequest question = await session.ReceivedAsync("server_info");
            Assert.IsFalse(client.IsConnected(), "the socket is open, but the node has not answered");
            Assert.IsFalse(connecting.IsCompleted);
            AssertIsOnlyServerInfo(session);

            await session.AnswerAsync(question, TestnetInfo);
            await Within(connecting);
            await Within(waiting);

            Assert.IsTrue(client.IsConnected());
            Assert.AreEqual("server_info,fee", session.Commands);
            JsonNode sent = JsonNode.Parse(session.Requests.Items[1].Text)!;
            Assert.AreEqual(User, sent["admin_user"]!.GetValue<string>());
            Assert.AreEqual(Password, sent["admin_password"]!.GetValue<string>());
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestUNoVerdict_IsTriedAgain(bool withError)
        {
            using ScriptedNode node = new((session, request) => (request.Command, session.Index) switch
            {
                ("server_info", 0) => withError ? session.FailAsync(request, "slowDown") : Task.CompletedTask,
                ("server_info", _) => session.AnswerAsync(request, TestnetInfo),
                _ => session.AnswerAsync(request),
            });
            // The time limit is for the silent node only: a slow machine must not fail the other sessions by it.
            using XahauClient client = new(
                node.Url, XahauNetwork.Testnet, Quick(), TimeSpan.FromSeconds(withError ? 10 : 2));

            await Within(client.Connect());
            await Within(client.Request<JsonElement>("fee"));

            AssertIsOnlyServerInfo(await node.SessionAsync(0));
            Assert.AreEqual("server_info,fee", node.Sessions.Items[^1].Commands);
        }

        [TestMethod]
        public async Task TestUReconnect_AsksTheNodeAgain()
        {
            using ScriptedNode node = new((session, request) => session.AnswerAsync(
                request, request.Command != "server_info" ? "{}" : session.Index < 2 ? TestnetInfo : MainnetInfo));
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            Observed<int> connections = new();
            client.OnConnected += () =>
            {
                connections.Add(connections.Items.Count);
                return Task.CompletedTask;
            };
            Observed<string> requests = new();
            client.OnSessionEnded += (_, _) =>
            {
                _ = client.Request<JsonElement>("submit").ContinueWith(
                    sent => requests.Add(sent.Exception?.InnerException?.GetType().Name ?? "sent"), TaskScheduler.Default);
                return Task.CompletedTask;
            };

            await Within(client.Connect());
            (await node.SessionAsync(0)).Drop();
            await requests.WaitAsync(outcome => outcome == "sent");
            Assert.AreEqual("server_info,submit", (await node.SessionAsync(1)).Commands);

            (await node.SessionAsync(1)).Drop();
            await requests.WaitAsync(outcome => outcome == nameof(NetworkMismatchException));
            AssertIsOnlyServerInfo(await node.SessionAsync(2));
            Assert.AreEqual(2, connections.Items.Count);
            Assert.IsFalse(client.IsConnected());
        }

        [TestMethod]
        public async Task TestUChangeServer_StaysOnTheNetwork()
        {
            using ScriptedNode first = Node(TestnetInfo);
            using ScriptedNode second = Node(TestnetInfo);
            using ScriptedNode wrong = Node(MainnetInfo);
            using XahauClient client = new(first.Url, XahauNetwork.Testnet, Admin());
            await Within(client.Connect());

            await Within(client.ChangeServer(second.Url, Quick()));
            await Within(client.Request<JsonElement>("fee"));
            NodeSession session = await second.SessionAsync(0);
            Assert.AreEqual("server_info,fee", session.Commands);
            Assert.IsNull(JsonNode.Parse(session.Requests.Items[1].Text)!["admin_user"], "credentials of the first server");
            Assert.AreEqual(second.Url, client.Url());

            await Assert.ThrowsExactlyAsync<NetworkMismatchException>(() => Within(client.ChangeServer(wrong.Url)));
            await Assert.ThrowsExactlyAsync<NetworkMismatchException>(() => Within(client.Request<JsonElement>("fee")));
            AssertIsOnlyServerInfo(await wrong.SessionAsync(0));

            // The refusal is about that server and not about the client.
            await Within(client.ChangeServer(first.Url));
            await Within(client.Request<JsonElement>("fee"));
        }

        [TestMethod]
        public async Task TestUXAddress_OfTheOtherKindOfNetworkIsNotSent()
        {
            using ScriptedNode node = Node(TestnetInfo);
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            await Within(client.Connect());
            string main = XrplAddressCodec.ClassicAddressToXAddress(Account, 7, isTest: false);
            string test = XrplAddressCodec.ClassicAddressToXAddress(Account, 7, isTest: true);

            ArgumentException typed = await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => Within(client.Request<JsonElement>(new AccountRequest { Account = main })));
            StringAssert.Contains(typed.Message, main);
            StringAssert.Contains(typed.Message, "$.account");
            ArgumentException nested = await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => Within(client.Request<JsonElement>("submit", JsonNode.Parse(
                    $"{{\"tx_json\":{{\"Signers\":[{{\"Signer\":{{\"Account\":\"{main}\"}}}}]}}}}")!.AsObject())));
            StringAssert.Contains(nested.Message, "$.tx_json.Signers[0].Signer.Account");
            await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => Within(client.Request<JsonElement>("subscribe", new JsonObject { ["accounts"] = new JsonArray(Account, main) })));

            await Within(client.Request<JsonElement>(new AccountRequest { Account = test }));
            await Within(client.Request<JsonElement>(new AccountRequest { Account = Account }));
            Assert.AreEqual("server_info,account_info,account_info", (await node.SessionAsync(0)).Commands);

            // For mainnet it is the other way round, and nobody has to be connected to be told.
            using XahauClient mainnet = new("ws://localhost:1", XahauNetwork.Mainnet);
            await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => Within(mainnet.Request<JsonElement>(new AccountRequest { Account = test })));
            await Assert.ThrowsExactlyAsync<NotConnectingException>(
                () => Within(mainnet.Request<JsonElement>(new AccountRequest { Account = main })));
        }

        [TestMethod]
        [DataRow("id")]
        [DataRow("method")]
        [DataRow("admin_user")]
        [DataRow("admin_password")]
        [DataRow("command")]
        public async Task TestUMembersOfTheClient_AreRefusedInARequest(string member)
        {
            using XahauClient client = new("ws://localhost:1", XahauNetwork.Testnet);

            ArgumentException refused = await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => Within(client.Request<JsonElement>("fee", new JsonObject { [member] = Password })));

            Assert.IsFalse(refused.ToString().Contains(Password, StringComparison.Ordinal));
        }

        [TestMethod]
        public async Task TestUParameters_AreCopied()
        {
            using ScriptedNode node = Node(TestnetInfo);
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Admin());
            await Within(client.Connect());
            JsonObject parameters = new() { ["ledger_index"] = "validated" };

            await Within(client.Request<JsonElement>("ledger", parameters));
            await Within(client.Request<JsonElement>("ledger", parameters));

            Assert.AreEqual("{\"ledger_index\":\"validated\"}", parameters.ToJsonString());
        }

        [TestMethod]
        public async Task TestUCancelledRequest_IsNotSent()
        {
            using ScriptedNode node = Node(TestnetInfo);
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            await Within(client.Connect());

            await Assert.ThrowsAsync<OperationCanceledException>(
                () => Within(client.Request<JsonElement>("submit", cancellationToken: new CancellationToken(canceled: true))));

            await Within(client.Request<JsonElement>("fee"));
            Assert.AreEqual("server_info,fee", (await node.SessionAsync(0)).Commands);
        }

        [TestMethod]
        public async Task TestUResponse_HasWhatTheAnswerHas()
        {
            const string result = "{\"ledger_index\":5, \"validated\":true,\"nobody_knows\":[{\"a\":1}],\"account\":\"x\"}";
            using ScriptedNode node = Node(TestnetInfo, (session, request) => session.SendAsync(
                $"{{\"new\":{{}},\"id\":\"{request.Id}\",\"status\":\"success\",\"type\":\"response\",\"warning\":\"load\","
                + "\"warnings\":[{\"id\":1002,\"message\":\"blocked\",\"details\":{\"a\":\"b\"}},7,{\"id\":\"x\"}],"
                + $"\"result\":{result}}}"));
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            await Within(client.Connect());

            XahauResponse<AccountAnswer> response = await Within(client.Request<AccountAnswer>("account_info"));

            Assert.AreEqual("x", response.Result.Account);
            Assert.AreEqual(result, response.Raw.ToString());
            Assert.AreEqual(true, response.Validated);
            Assert.AreEqual(5u, response.LedgerIndex);
            Assert.AreEqual("load", response.Warning);
            Assert.AreEqual(2, response.Warnings.Count);
            Assert.AreEqual(1002L, response.Warnings[0].Id);
            Assert.AreEqual("blocked", response.Warnings[0].Message);
            Assert.AreEqual("{\"a\":\"b\"}", response.Warnings[0].Details.ToString());
            Assert.IsNull(response.Warnings[1].Id);
            (AccountAnswer typed, XahauRawJson raw) = response;
            Assert.AreSame(response.Result, typed);
            Assert.AreEqual(response.Raw, raw);
            Assert.AreEqual(result, (await Within(client.Request<XahauRawJson>("account_info"))).Result.ToString());
        }

        [TestMethod]
        public async Task TestUResponse_DoesNotInventWhatTheAnswerDoesNotSay()
        {
            using ScriptedNode node = Node(TestnetInfo, (session, request) => session.AnswerAsync(
                request, "{\"ledger_current_index\":6,\"nested\":{\"validated\":true,\"ledger_index\":5}}"));
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            await Within(client.Connect());

            XahauResponse<JsonElement> response = await Within(client.Request<JsonElement>("account_info"));

            Assert.IsNull(response.Validated);
            Assert.IsNull(response.LedgerIndex);
            Assert.IsNull(response.Warning);
            Assert.AreEqual(0, response.Warnings.Count);
        }

        [TestMethod]
        [DataRow("{\"account\":[\"master_seed\"]}", "AccountAnswer")]
        [DataRow("null", "no result")]
        public async Task TestUUnreadableResult_ReachesTheCallerOnly(string result, string expected)
        {
            using ScriptedNode node = Node(TestnetInfo, (session, request) =>
                session.AnswerAsync(request, request.Command == "fee" ? "{}" : result));
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            Observed<string> errors = new();
            client.OnError += (_, code, _, _) =>
            {
                errors.Add(code);
                return Task.CompletedTask;
            };
            await Within(client.Connect());

            XrplException error = await Assert.ThrowsExactlyAsync<XrplException>(
                () => Within(client.Request<AccountAnswer>("account_info")));

            StringAssert.Contains(error.Message, expected);
            StringAssert.Contains(error.Message, "account_info");
            await Within(client.Request<JsonElement>("fee"));
            Assert.AreEqual(0, errors.Items.Count);
        }

        [TestMethod]
        public async Task TestUNodeError_SaysWhatWasRefusedWithoutSecrets()
        {
            using ScriptedNode node = Node(TestnetInfo, (session, request) => session.SendAsync(
                $"{{\"id\":\"{request.Id}\",\"status\":\"error\",\"type\":\"response\",\"error\":\"actNotFound\",\"error_code\":19,"
                + $"\"error_message\":\"Account not found.\",\"new\":1,\"request\":{request.Text}}}"));
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Admin());
            await Within(client.Connect());
            JsonObject parameters = JsonNode.Parse(
                "{\"secret\":\"hidden\",\"deep\":[{\"seed\":\"hidden\",\"Seed_Hex\":{\"a\":\"hidden\"},\"passphrase\":\"hidden\"}],\"account\":\"x\"}")!
                .AsObject();

            XahauNodeException error = await Assert.ThrowsExactlyAsync<XahauNodeException>(
                () => Within(client.Request<JsonElement>("account_info", parameters)));

            Assert.AreEqual("actNotFound", error.Error);
            Assert.AreEqual(19, error.ErrorCode);
            Assert.AreEqual("Account not found.", error.ErrorMessage);
            Assert.AreEqual("account_info", error.Command);
            Assert.AreEqual("The node refused 'account_info': actNotFound - Account not found.", error.Message);
            Assert.AreEqual("x", error.Request.ToJsonElement().GetProperty("account").GetString());
            Assert.AreEqual(1, error.Answer.ToJsonElement().GetProperty("new").GetInt32());
            foreach (string text in new[] { error.ToString(), error.Request.ToString(), error.Answer.ToString() })
            {
                foreach (string secret in new[] { "hidden", User, Password })
                    Assert.IsFalse(text.Contains(secret, StringComparison.Ordinal), text);
            }
            StringAssert.Contains(error.Request.ToString(), "\"secret\":\"<masked>\"");
        }

        [TestMethod]
        [DataRow("{\"error\":{\"a\":1},\"error_code\":\"x\",\"request\":[1]}", "The node reported an error: {\"a\":1}")]
        [DataRow("{\"error\":\"invalidTransaction\",\"error_exception\":\"bad field\"}", "The node reported an error: invalidTransaction - bad field")]
        [DataRow("[]", "The node reported an error: no code")]
        [DataRow("{\"error\":\"\\ud800\"}", "The node reported an error: \"\\ud800\"")]
        public void TestUNodeError_TakesAnyAnswer(string answer, string message) =>
            Assert.AreEqual(message, new XahauNodeException(new XahauRawJson(Encoding.UTF8.GetBytes(answer))).Message);

        /// <summary>The node repeats a message it cannot read as text, and the transport gives such texts to OnError.</summary>
        [TestMethod]
        public async Task TestUEvents_ShowNoSecret()
        {
            using ScriptedNode node = Node(TestnetInfo, async (session, request) =>
            {
                string text = JsonSerializer.Serialize(request.Text);
                await session.SendAsync($"{{\"type\":\"error\",\"error\":\"jsonInvalid\",\"value\":{text}}}");
                await session.SendAsync($"{{\"type\":\"new\",\"warning\":\"load\",\"request\":{request.Text}}}");
                await session.SendAsync($"{{\"type\":7,\"request\":{request.Text}}}");
                await session.SendAsync($"{{\"type\":\"cut\",\"request\":{request.Text}");
                // An answer whose envelope cannot be read.
                await session.SendAsync($"{{\"id\":\"{request.Id}\",\"status\":7,\"request\":{request.Text}}}");
                await session.SendAsync("{\"type\":\"error\",\"error\":\"last\"}");
                await session.AnswerAsync(request);
            });
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Admin());
            Observed<string> seen = new();
            client.OnError += (error, code, message, data) =>
            {
                seen.Add($"{error}|{code}|{message}|{data}");
                return Task.CompletedTask;
            };
            client.OnWarning += (warning, message) =>
            {
                seen.Add($"{warning}|{message}");
                return Task.CompletedTask;
            };
            await Within(client.Connect());

            await Within(client.Request<JsonElement>("wallet_propose", new JsonObject { ["passphrase"] = "hidden" }));

            await seen.WaitAsync(entry => entry.StartsWith("last|", StringComparison.Ordinal));
            await seen.WaitAsync(entry => entry.StartsWith("error|badMessage|", StringComparison.Ordinal), occurrence: 3);
            await seen.WaitAsync(entry => entry.StartsWith("jsonInvalid|", StringComparison.Ordinal));
            await seen.WaitAsync(entry => entry.StartsWith("load|", StringComparison.Ordinal));
            foreach (string entry in seen.Items)
            {
                foreach (string secret in new[] { "hidden", User, Password })
                    Assert.IsFalse(entry.Contains(secret, StringComparison.Ordinal), entry);
            }
        }

        [TestMethod]
        [DataRow("not json at all", "not json at all")]
        [DataRow("{\"secret\":\"hidden\"", Secrets.Withheld)]
        [DataRow("{\"\\u0073ecret\" : 1 , \"b\":[true]}", "{\"\\u0073ecret\" : \"<masked>\" , \"b\":[true]}")]
        [DataRow("{\"value\":\"{}\",\"a\":{\"value\":\"5\"}}", "{\"value\":\"<masked>\",\"a\":{\"value\":\"5\"}}")]
        [DataRow("{\"seed\":{\"b\":[1,{}]},\"c\":\"\\ud800\"} ", "{\"seed\":\"<masked>\",\"c\":\"\\ud800\"} ")]
        public void TestUMask_ChangesSecretsOnly(string text, string expected) =>
            Assert.AreEqual(expected, Secrets.Mask(text));

        [TestMethod]
        public void TestUNetwork_HasToBeNamed()
        {
            Assert.AreEqual(21337u, XahauNetwork.Mainnet.Id);
            Assert.IsFalse(XahauNetwork.Mainnet.IsTest);
            Assert.AreEqual(21338u, XahauNetwork.Testnet.Id);
            Assert.IsTrue(XahauNetwork.Testnet.IsTest);
            foreach (uint id in new uint[] { 0, 1, 1024, 21337, 21338 })
            {
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => XahauNetwork.Custom(id, isTest: true));
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => XahauNetwork.Custom(id, isTest: false));
            }
            Assert.AreEqual(1025u, XahauNetwork.Custom(1025, isTest: false).Id);
            Assert.AreEqual(XahauNetwork.Custom(1025, isTest: true), XahauNetwork.Custom(1025, isTest: true));
            Assert.AreNotEqual(XahauNetwork.Custom(1025, isTest: true), XahauNetwork.Custom(1025, isTest: false));
        }

        [TestMethod]
        public void TestUConstructor_ChecksItsArguments()
        {
            Assert.ThrowsExactly<ArgumentNullException>(() => new XahauClient("ws://localhost:1", null!));
            foreach (string? server in new[] { null, "", "localhost:1", "https://user:hidden@xahau.network" })
            {
                ArgumentException error =
                    Assert.ThrowsExactly<ArgumentException>(() => new XahauClient(server!, XahauNetwork.Testnet));
                Assert.IsFalse(error.Message.Contains("hidden", StringComparison.Ordinal));
            }
            Assert.ThrowsExactly<ArgumentException>(() => new XahauClient(
                "ws://localhost:1", XahauNetwork.Testnet, new TransportOptions { InactivityTimeout = TimeSpan.Zero }));
        }

        /// <summary>The transport writes to the socket without a check, so nothing public may lead to it.</summary>
        [TestMethod]
        public void TestUTransport_IsNotPublic()
        {
            Type[] exported = typeof(XahauClient).Assembly.GetExportedTypes();
            Assert.IsFalse(exported.Any(type => typeof(LedgerConnection).IsAssignableFrom(type)
                || typeof(LedgerRequestManager).IsAssignableFrom(type)));

            foreach (Type type in exported.Where(type => type.Namespace == "Xahau.Client"))
            {
                foreach (PropertyInfo property in type.GetProperties())
                    Assert.IsFalse(typeof(LedgerConnection).IsAssignableFrom(property.PropertyType), $"{type.Name}.{property.Name}");
                foreach (MethodInfo method in type.GetMethods())
                    Assert.IsFalse(typeof(LedgerConnection).IsAssignableFrom(method.ReturnType), $"{type.Name}.{method.Name}");
            }
        }

        /// <summary>An application that gets the interface can be tested without a node.</summary>
        [TestMethod]
        public async Task TestUInterface_CanBeImplementedInATest()
        {
            IXahauClient client = new FakeClient();

            Assert.AreEqual(7u, (await client.Request<JsonElement>("ledger")).LedgerIndex);
            Assert.AreEqual("tooBusy", (await Assert.ThrowsExactlyAsync<XahauNodeException>(() => client.Connect())).Error);
            await Assert.ThrowsExactlyAsync<NetworkMismatchException>(() => client.ChangeServer("wss://localhost"));
        }

        private static ScriptedNode Node(string info, Func<NodeSession, NodeRequest, Task>? others = null) =>
            new((session, request) => request.Command == "server_info"
                ? session.AnswerAsync(request, info)
                : others?.Invoke(session, request) ?? session.AnswerAsync(request));

        private static TransportOptions Quick() => new()
        {
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(10),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(50),
            UseCustomPing = false,
        };

        private static TransportOptions Admin()
        {
            TransportOptions options = Quick();
            options.AdminUser = User;
            options.AdminPassword = Password;
            return options;
        }

        private static void AssertIsOnlyServerInfo(NodeSession session)
        {
            Assert.AreEqual("server_info", session.Commands);
            CollectionAssert.AreEquivalent(
                new[] { "command", "id" },
                JsonNode.Parse(session.Requests.Items[0].Text)!.AsObject().Select(member => member.Key).ToArray());
        }

        private static Task Within(Task task) => task.WaitAsync(Observed<int>.Limit);

        private static Task<T> Within<T>(Task<T> task) => task.WaitAsync(Observed<int>.Limit);

        private sealed class AccountRequest : XahauRequest
        {
            public AccountRequest()
                : base("account_info")
            {
            }

            [JsonPropertyName("account")]
            public string? Account { get; set; }
        }

        private sealed class AccountAnswer
        {
            [JsonPropertyName("account")]
            public string? Account { get; set; }
        }

#pragma warning disable CS0067 // Events of an interface that this implementation does not raise.
        private sealed class FakeClient : IXahauClient
        {
            public event OnError? OnError;
            public event OnWarning? OnWarning;
            public event OnConnected? OnConnected;
            public event OnDisconnect? OnDisconnect;
            public event OnSessionEnded? OnSessionEnded;
            public event OnPing? OnPing;
            public event Action<ConnectionStatusInfo>? OnConnectionStatus;

            public XahauNetwork Network => XahauNetwork.Testnet;
            public XrpConnectionState ConnectionState => XrpConnectionState.Connected;
            public long DroppedStreamMessages => 0;
            public long StaleSessionFramesDropped => 0;
            public long FallbackDispatchedStreamMessages => 0;

            public string Url() => "ws://localhost";

            public bool IsConnected() => true;

            public Task Connect(CancellationToken cancellationToken = default) =>
                throw new XahauNodeException(new XahauRawJson("{\"error\":\"tooBusy\"}"u8.ToArray()));

            public Task Disconnect() => Task.CompletedTask;

            public Task DisconnectAndWaitAsync(TimeSpan timeout, CancellationToken cancellationToken = default) => Task.CompletedTask;

            public Task ChangeServer(string server, CancellationToken cancellationToken = default) =>
                throw new NetworkMismatchException(21338, 21337, LedgerText.NativeCode);

            public Task ChangeServer(string server, TransportOptions options, CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            public Task<ConnectionWaitOutcome> WaitForConnectionOutcomeAsync(
                TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
                Task.FromResult(ConnectionWaitOutcome.Connected);

            public Task<XahauResponse<T>> Request<T>(XahauRequest request, CancellationToken cancellationToken = default) =>
                Request<T>(request.Command, null, cancellationToken);

            public Task<XahauResponse<T>> Request<T>(
                string command, JsonObject? parameters = null, CancellationToken cancellationToken = default) =>
                Task.FromResult(new XahauResponse<T>(default!) { Validated = true, LedgerIndex = 7 });

            public void Dispose()
            {
            }
        }
#pragma warning restore CS0067
    }
}
