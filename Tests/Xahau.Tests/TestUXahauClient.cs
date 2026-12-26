using System;
using System.Collections.Generic;
using System.IO;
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
using Xahau.Models.Methods;
using Xahau.Models.Subscriptions;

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

        // The publicly known one of "masterpassphrase".
        private const string Seed = "snoPBrXtMeMyMHUVTgbuqAfg1SUTb";
        private const string MainnetInfo = "{\"info\":{\"network_id\":21337},\"native_currency_code\":\"XAH\"}";
        private const string RecordedMainnetInfo =
            "{\"info\":{\"build_version\":\"2026.12.7-release+4453\",\"complete_ledgers\":\"1-28050287\",\"server_state\":\"full\","
            + "\"load_factor\":1,\"io_latency_ms\":1,\"jq_trans_overflow\":\"0\",\"uptime\":558992,\"network_id\":21337,"
            + "\"validation_quorum\":0,\"published_ledger\":28050287,\"time\":\"2026-Dec-24 23:22:13.207000 UTC\","
            + "\"load_factor_server\":1,\"last_close\":{\"converge_time_s\":4.004,\"proposers\":19},"
            + "\"complete_ledgers_pinned\":\"empty\",\"peers\":123,\"ports\":[{\"port\":\"4000\",\"protocol\":[\"ws\",\"http\"]}],"
            + "\"validated_ledger\":{\"seq\":28050287,"
            + "\"hash\":\"E4050D6F84AD8E3DF15801F1613544C0590D49887CF352E026DD1FDD3EB5BC5D\",\"age\":3,"
            + "\"base_fee_xrp\":0.00001,\"reserve_base_xrp\":1,\"reserve_inc_xrp\":0.2,\"base_fee_native\":0.00001,"
            + "\"reserve_base_native\":1,\"reserve_inc_native\":0.2}}}";
        private const string TestnetInfo = "{\"info\":{\"network_id\":21338},\"native_currency_code\":\"XAH\"}";

        /// <summary>One type to catch, whether the node did not answer or there was no connection to ask it on.</summary>
        [TestMethod]
        public async Task TestUAWaitForTheConnectionThatRunsOut_IsTheTimeoutOfTheLibrary()
        {
            TransportOptions options = new()
            {
                StopAfterMaxAttempts = false,
                ConnectionAttemptTimeout = TimeSpan.FromSeconds(2), ConnectionAcquisitionTimeout = TimeSpan.FromSeconds(2),
            };
            await using LedgerNode node = new(XahauNetwork.Testnet, options);
            node.Away = true;

            await Assert.ThrowsExactlyAsync<Xrpl.Client.Exceptions.TimeoutException>(
                () => node.Client.Connect().WaitAsync(Observed<int>.Limit));
            Xrpl.Client.Exceptions.TimeoutException request =
                await Assert.ThrowsExactlyAsync<Xrpl.Client.Exceptions.TimeoutException>(
                    () => node.Client.Request<JsonElement>("ping").WaitAsync(Observed<int>.Limit));
            Assert.IsInstanceOfType<System.TimeoutException>(request.InnerException);
            await Assert.ThrowsExactlyAsync<Xrpl.Client.Exceptions.TimeoutException>(
                () => node.Client.ChangeServer(node.Url).WaitAsync(Observed<int>.Limit));
            Assert.AreEqual(
                ConnectionWaitOutcome.TimedOut,
                await node.Client.WaitForConnectionOutcomeAsync(TimeSpan.FromMilliseconds(50)));
        }

        /// <summary>A derived client would be one that the rules of this one do not hold for.</summary>
        [TestMethod]
        public void TestUClient_CannotBeDerivedFrom() => Assert.IsTrue(typeof(XahauClient).IsSealed);

        [TestMethod]
        [DataRow(MainnetInfo, 21337u, "XAH")]
        [DataRow("{\"info\":{\"network_id\":21338},\"native_currency_code\":\"XRP\"}", 21338u, "XRP")]
        [DataRow("{\"info\":{\"network_id\":21338},\"native_currency_code\":\"xah\"}", 21338u, "xah")]
        [DataRow("{\"info\":{\"network_id\":21338},\"native_currency_code\":null}", 21338u, null)]
        [DataRow("{\"info\":{\"network_id\":21338},\"native_currency_code\":21338}", 21338u, null)]
        [DataRow("{\"info\":{},\"native_currency_code\":\"XAH\"}", null, "XAH")]
        [DataRow("{\"info\":{\"network_id\":\"21338\"},\"native_currency_code\":\"XAH\"}", null, "XAH")]
        [DataRow("{\"info\":{\"network_id\":4294988634},\"native_currency_code\":\"XAH\"}", null, "XAH")]
        [DataRow("{\"info\":{}}", null, null)]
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

        /// <summary>
        /// The public address of the main network leaves <c>native_currency_code</c> out, over WebSocket and HTTP. The
        /// answer is the one recorded there on 2026-12-24, without what names the host.
        /// </summary>
        [TestMethod]
        [DataRow(RecordedMainnetInfo, false)]
        [DataRow("{\"info\":{\"network_id\":21338}}", true)]
        public async Task TestUMissingCurrency_IsNoReasonToRefuseARegisteredId(string info, bool isTest)
        {
            using ScriptedNode node = Node(info);
            using XahauClient client = new(node.Url, isTest ? XahauNetwork.Testnet : XahauNetwork.Mainnet, Quick());

            await Within(client.Connect());
            await Within(client.Request<JsonElement>("fee"));

            Assert.AreEqual("server_info,fee", (await node.SessionAsync(0)).Commands);
        }

        [TestMethod]
        [DataRow("{\"info\":{\"network_id\":5000}}", "does not name its native currency")]
        [DataRow("{\"info\":{\"network_id\":5000},\"native_currency_code\":7}", "not a text")]
        [DataRow("{\"info\":{\"network_id\":5000},\"native_currency_code\":\"XRP\"}", "is XRP")]
        [DataRow("{\"info\":{\"network_id\":5000},\"native_currency_code\":\"XAH\"}", null)]
        public async Task TestUCustomNetwork_HasToNameTheCurrency(string info, string? expected)
        {
            using ScriptedNode node = Node(info);
            using XahauClient client = new(node.Url, XahauNetwork.Custom(5000, isTest: true), Quick());

            if (expected is null)
            {
                await Within(client.Connect());
                return;
            }
            NetworkMismatchException refused =
                await Assert.ThrowsExactlyAsync<NetworkMismatchException>(() => Within(client.Connect()));
            StringAssert.Contains(refused.Message, expected);
            AssertIsOnlyServerInfo(await node.SessionAsync(0));
        }

        [TestMethod]
        [DataRow("slowDown")]
        [DataRow("silent")]
        [DataRow("closes")]
        [DataRow("{}")]
        [DataRow("{\"info\":[21338],\"native_currency_code\":\"XRP\"}")]
        [DataRow("{\"info\":null}")]
        [DataRow("{\"network_id\":21338,\"native_currency_code\":\"XAH\"}")]
        public async Task TestUNoVerdict_IsTriedAgain(string first)
        {
            using ScriptedNode node = new((session, request) => (request.Command, session.Index) switch
            {
                ("server_info", 0) => first switch
                {
                    "slowDown" => session.FailAsync(request, first),
                    "silent" => Task.CompletedTask,
                    "closes" => session.CloseAsync(1001),
                    _ => session.AnswerAsync(request, first),
                },
                ("server_info", _) => session.AnswerAsync(request, TestnetInfo),
                _ => session.AnswerAsync(request),
            });
            // The time limit is for the silent node only: a slow machine must not fail the other sessions by it.
            using XahauClient client = new(
                node.Url, XahauNetwork.Testnet, Quick(), TimeSpan.FromSeconds(first == "silent" ? 2 : 10));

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
                _ = client.Request<JsonElement>("random").ContinueWith(
                    sent => requests.Add(sent.Exception?.InnerException?.GetType().Name ?? "sent"), TaskScheduler.Default);
                return Task.CompletedTask;
            };

            await Within(client.Connect());
            (await node.SessionAsync(0)).Drop();
            await requests.WaitAsync(outcome => outcome == "sent");
            Assert.AreEqual("server_info,random", (await node.SessionAsync(1)).Commands);

            (await node.SessionAsync(1)).Drop();
            await requests.WaitAsync(outcome => outcome == nameof(NetworkMismatchException));
            AssertIsOnlyServerInfo(await node.SessionAsync(2));
            Assert.AreEqual(2, connections.Items.Count);
            Assert.IsFalse(client.IsConnected());
        }

        /// <summary>
        /// A normal close (1000) by the server is a lost connection like any other. The client comes back with a delay
        /// that grows, and gives up after the attempts it is allowed.
        /// </summary>
        [TestMethod]
        [DataRow(1000)]
        [DataRow(1001)]
        public async Task TestUServerThatAlwaysCloses_IsLeftAfterTheAttempts(int code)
        {
            using ScriptedNode node = new((session, _) => session.CloseAsync(code));
            TransportOptions options = Quick();
            options.ReconnectBaseDelay = TimeSpan.FromMilliseconds(20);
            options.ReconnectMaxDelay = TimeSpan.FromSeconds(10);
            options.MaxReconnectAttempts = 3;
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, options);
            Observed<(int Attempt, double Delay)> waits = new();
            Observed<ConnectionStopReason> stops = new();
            client.OnConnectionStatus += info =>
            {
                if (info.Reconnect is { RemainingDelay.Ticks: > 0 } next)
                    waits.Add((next.CurrentAttempt, next.RemainingDelay.TotalMilliseconds));
                if (info.StopReason != ConnectionStopReason.None)
                    stops.Add(info.StopReason);
            };

            await Assert.ThrowsExactlyAsync<ReconnectExhaustedException>(() => Within(client.Connect()));

            Assert.AreEqual(ConnectionStopReason.ReconnectExhausted, await stops.WaitAsync(_ => true));
            await Task.Delay(100);
            Assert.AreEqual(4, node.Sessions.Items.Count);
            foreach (NodeSession session in node.Sessions.Items)
                AssertIsOnlyServerInfo(session);

            // Twice the base, doubled each time, with a quarter up or down.
            foreach ((int attempt, double least) in new[] { (1, 30d), (2, 60d), (3, 120d) })
                Assert.IsTrue(waits.Items.Any(wait => wait.Attempt == attempt && wait.Delay >= least), string.Join(" ", waits.Items));
        }

        [TestMethod]
        [DataRow(1000)]
        [DataRow(1001)]
        public async Task TestUCloseByTheServer_IsFollowedByAReconnect(int code)
        {
            using ScriptedNode node = Node(TestnetInfo);
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            Observed<int> connections = new();
            client.OnConnected += () =>
            {
                connections.Add(connections.Items.Count);
                return Task.CompletedTask;
            };
            await Within(client.Connect());

            await (await node.SessionAsync(0)).CloseAsync(code);
            await connections.WaitAsync(_ => true, occurrence: 2);
            await Within(client.Request<JsonElement>("fee"));

            Assert.AreEqual("server_info,fee", (await node.SessionAsync(1)).Commands);
        }

        /// <summary>The server answers the client's own close with 1000. That is no reason to come back.</summary>
        [TestMethod]
        [DataRow("disconnect")]
        [DataRow("dispose")]
        [DataRow("change server")]
        public async Task TestUOwnClose_IsNeverFollowedByAReconnect(string way)
        {
            TaskCompletionSource lettingGo = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using ScriptedNode node = Node(TestnetInfo);
            node.LettingGo = lettingGo.Task;
            using ScriptedNode other = Node(TestnetInfo);
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            await Within(client.Connect());
            NodeSession session = await node.SessionAsync(0);

            Task ending = way switch
            {
                "disconnect" => client.DisconnectAndWaitAsync(Observed<int>.Limit),
                "dispose" => client.DisposeAsync().AsTask(),
                _ => client.ChangeServer(other.Url),
            };
            await Within(session.Left.Task);
            try
            {
                await session.CloseAsync(1000);
            }
            catch (IOException)
            {
                // The client has cut the connection already and never sees this close.
            }

            lettingGo.SetResult();
            await Within(ending);

            // Longer than the longest delay before an attempt.
            await Task.Delay(200);
            Assert.AreEqual(1, node.Sessions.Items.Count);
            Assert.AreEqual(way == "change server" ? 1 : 0, other.Sessions.Items.Count);
            Assert.AreEqual(way == "change server", client.IsConnected());
        }

        /// <summary>What a node says before it has proved its network raises no event, and is not kept for later.</summary>
        [TestMethod]
        public async Task TestUMessagesBeforeTheAnswer_AreDropped()
        {
            const string notice = "{\"type\":\"error\",\"error\":\"early\",\"warning\":\"early\"}";
            using ScriptedNode node = new((session, request) =>
                request.Command == "server_info" ? Task.CompletedTask : session.AnswerAsync(request));
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            Observed<string> seen = new();
            client.OnError += (error, code, _, _) => Add($"{error}|{code}");
            client.OnWarning += (warning, _) => Add(warning);
            Task connecting = client.Connect();
            NodeSession session = await node.SessionAsync(0);
            NodeRequest question = await session.ReceivedAsync("server_info");

            await session.SendAsync(notice);
            await session.SendAsync("{\"type\":\"cut");
            await session.SendAsync("{\"id\":\"cut\",\"status\":");
            await session.SendAsync($"{{\"id\":\"{question.Id}\",\"status\":\"success\",\"warning\":\"early\",\"result\":{TestnetInfo}}}");
            await Within(connecting);
            await session.SendAsync("{\"type\":\"error\",\"error\":\"late\"}");

            await seen.WaitAsync(entry => entry.StartsWith("late", StringComparison.Ordinal));
            // A warning and an answer that cannot be read are reported on tasks of their own.
            await Task.Delay(100);
            Assert.AreEqual(1, seen.Items.Count, string.Join(" ", seen.Items));

            Task Add(string entry)
            {
                seen.Add(entry);
                return Task.CompletedTask;
            }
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

        /// <summary>
        /// A bot whose own node is gone moves to a public one. The password of the first is nothing for the second, and neither is a
        /// header, which reaches a server before anything is known about it.
        /// </summary>
        [TestMethod]
        [DataRow("admin")]
        [DataRow("authorization")]
        [DataRow("headers")]
        [DataRow("nothing")]
        public async Task TestUChangeServer_DoesNotTakeCredentialsToAnotherServer(string kind)
        {
            using ScriptedNode first = Node(TestnetInfo);
            using ScriptedNode second = Node(TestnetInfo);
            TransportOptions options = kind == "admin" ? Admin() : Quick();
            if (kind == "authorization")
                options.authorization = $"{User}:{Password}";
            if (kind == "headers")
                options.headers = new Dictionary<string, string> { ["X-Api-Key"] = Password };
            using XahauClient client = new(first.Url, XahauNetwork.Testnet, options);
            await Within(client.Connect());

            if (kind == "nothing")
            {
                await Within(client.ChangeServer(second.Url));
                Assert.AreEqual(second.Url, client.Url());
                return;
            }
            InvalidOperationException refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => Within(client.ChangeServer(second.Url)));

            Assert.IsFalse(refused.Message.Contains(Password, StringComparison.Ordinal));
            Assert.AreEqual(first.Url, client.Url());
            await Within(client.Request<JsonElement>("fee"));
            Assert.AreEqual(0, second.Sessions.Items.Count);
            // The same server is no other one, and who gives options says what goes there.
            await Within(client.ChangeServer(first.Url));
            await Within(client.ChangeServer(second.Url, Quick()));
        }

        /// <summary>
        /// Two calls at once, and one brings credentials for its own server. The other must not take those along, in whatever order
        /// the two are carried out. Many rounds, because nothing can hold a call between the look and the change.
        /// </summary>
        [TestMethod]
        public async Task TestUChangeServer_DoesNotTakeTheCredentialsOfACallBesideIt()
        {
            using ScriptedNode first = Node(TestnetInfo);
            using ScriptedNode open = Node(TestnetInfo);
            using ScriptedNode trusted = Node(TestnetInfo);
            for (int round = 0; round < 40; round++)
            {
                using XahauClient client = new(first.Url, XahauNetwork.Testnet, Quick());
                await Within(client.Connect());
                using Barrier start = new(2);

                Task<Exception?> Move(Func<Task> change) => Task.Run(async () =>
                {
                    start.SignalAndWait();
                    try
                    {
                        await change();
                        return null;
                    }
                    catch (Exception error)
                    {
                        // One is overtaken by the other, or refused.
                        return error;
                    }
                });
                await Within(Task.WhenAll(
                    Move(() => client.ChangeServer(open.Url)), Move(() => client.ChangeServer(trusted.Url, Admin()))));
                await Within(client.Request<JsonElement>("fee"));
            }

            Assert.IsFalse(open.Sessions.Items.SelectMany(session => session.Texts.Items)
                .Any(text => text.Contains(Password, StringComparison.Ordinal)));
        }

        /// <summary>Whether the call would be refused for the credentials does not matter any more.</summary>
        [TestMethod]
        public async Task TestUChangeServer_OfADisposedClient_SaysThatItIsDisposed()
        {
            XahauClient client = new("ws://localhost:1", XahauNetwork.Testnet, Admin());
            client.Dispose();

            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => Within(client.ChangeServer("ws://localhost:2")));
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => Within(client.ChangeServer("no address")));
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => Within(client.ChangeServer("no address", Admin())));
        }

        [TestMethod]
        public async Task TestUChangeServer_KeepsTheCredentialsUntilTheNextNodeIsAdmitted()
        {
            using ScriptedNode first = Node(TestnetInfo);
            using ScriptedNode second = new((session, request) =>
                request.Command == "server_info" ? Task.CompletedTask : session.AnswerAsync(request));
            using XahauClient client = new(first.Url, XahauNetwork.Testnet, Admin());
            await Within(client.Connect());

            Task changing = client.ChangeServer(second.Url, Admin());
            Task waiting = client.Request<JsonElement>("fee");
            NodeSession session = await second.SessionAsync(0);
            NodeRequest question = await session.ReceivedAsync("server_info");
            AssertIsOnlyServerInfo(session);
            await session.AnswerAsync(question, TestnetInfo);
            await Within(changing);
            await Within(waiting);

            Assert.AreEqual("server_info,fee", session.Commands);
            StringAssert.Contains(session.Texts.Items[1], Password);
        }

        [TestMethod]
        public async Task TestUPing_WaitsForTheAdmission()
        {
            using ScriptedNode node = new((session, request) =>
                request.Command == "server_info" ? Task.CompletedTask : session.AnswerAsync(request));
            TransportOptions options = Admin();
            options.UseCustomPing = true;
            options.HealthCheckInterval = TimeSpan.FromMilliseconds(20);
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, options);

            Task connecting = client.Connect();
            NodeSession session = await node.SessionAsync(0);
            NodeRequest question = await session.ReceivedAsync("server_info");
            // Nothing announces a ping that is not sent, so there is only time to wait for: ten intervals.
            await Task.Delay(200);
            AssertIsOnlyServerInfo(session);

            await session.AnswerAsync(question, TestnetInfo);
            await Within(connecting);
            await session.ReceivedAsync("ping");
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestUDispose_IsTheEnd(bool awaited)
        {
            using ScriptedNode node = Node(TestnetInfo);
            XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            await Within(client.Connect());

            if (awaited)
                await Within(client.DisposeAsync().AsTask());
            else
                client.Dispose();
            client.Dispose();
            await Within(client.DisposeAsync().AsTask());

            await Within((await node.SessionAsync(0)).Left.Task);
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => Within(client.Connect()));
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => Within(client.ChangeServer(node.Url)));
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => Within(client.ChangeServer(node.Url, Quick())));
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => Within(client.Request<JsonElement>("fee")));
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => Within(client.Request<JsonElement>(new AccountRequest())));
            Assert.IsFalse(client.IsConnected());
            Assert.AreEqual(1, node.Sessions.Items.Count);
        }

        [TestMethod]
        public async Task TestUDispose_EndsAConnectThatRuns()
        {
            using ScriptedNode node = new();
            XahauClient client = new(node.Url, XahauNetwork.Testnet, Admin());
            Task connecting = client.Connect();
            Task waiting = client.Request<JsonElement>("fee");
            NodeSession session = await node.SessionAsync(0);
            await session.ReceivedAsync("server_info");

            client.Dispose();

            await Assert.ThrowsExactlyAsync<ClientDisconnectedException>(() => Within(connecting));
            await Assert.ThrowsExactlyAsync<ClientDisconnectedException>(() => Within(waiting));
            await Within(session.Left.Task);
            AssertIsOnlyServerInfo(session);
        }

        /// <summary>A request that nobody waits for any more disturbs neither the next one nor the application.</summary>
        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestUAbandonedRequest_IsOver(bool byTimeout)
        {
            using ScriptedNode node = Node(TestnetInfo, (session, request) =>
                request.Command == "slow" ? Task.CompletedTask : session.AnswerAsync(request));
            TransportOptions options = Admin();
            if (byTimeout)
                options.RequestTimeout = TimeSpan.FromSeconds(2);
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, options);
            Observed<string> errors = new();
            client.OnError += (_, _, _, data) =>
            {
                errors.Add($"{data}");
                return Task.CompletedTask;
            };
            await Within(client.Connect());
            using CancellationTokenSource source = new();

            Task slow = client.Request<JsonElement>("slow", new JsonObject { ["note"] = "hidden" }, source.Token);
            NodeSession session = await node.SessionAsync(0);
            NodeRequest written = await session.ReceivedAsync("slow");
            if (byTimeout)
            {
                global::Xrpl.Client.Exceptions.TimeoutException error =
                    await Assert.ThrowsExactlyAsync<global::Xrpl.Client.Exceptions.TimeoutException>(() => Within(slow));
                StringAssert.Contains(error.Message, "slow");
                Assert.IsFalse(error.ToString().Contains("hidden", StringComparison.Ordinal));
            }
            else
            {
                source.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => Within(slow));
            }

            await session.FailAsync(written, "tooLate");
            await session.SendAsync("{\"error\":\"fence\"}");
            await errors.WaitAsync(data => data.Contains("fence", StringComparison.Ordinal));
            Assert.AreEqual(1, errors.Items.Count);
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
                () => Within(client.Request<JsonElement>("random", cancellationToken: new CancellationToken(canceled: true))));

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
        [DataRow("{\"account\":[\"in-the-result\"]}", "AccountAnswer at $.account")]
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

            UnreadableResultException error = await Assert.ThrowsExactlyAsync<UnreadableResultException>(
                () => Within(client.Request<AccountAnswer>("account_info")));

            Assert.AreEqual("account_info", error.Command);
            Assert.AreEqual(typeof(AccountAnswer), error.ResultType);
            Assert.AreEqual(result == "null" ? string.Empty : result, error.Raw.ToString());
            Assert.IsFalse(error.Message.Contains("in-the-result", StringComparison.Ordinal));

            StringAssert.Contains(error.Message, expected);
            StringAssert.Contains(error.Message, "account_info");
            await Within(client.Request<JsonElement>("fee"));
            Assert.AreEqual(0, errors.Items.Count);
        }

        [TestMethod]
        public async Task TestUNodeError_SaysWhatWasRefusedWithoutSecrets()
        {
            // The client sends no secret. What the node says is masked all the same.
            const string secrets =
                "\"secret\":\"hidden\",\"deep\":[{\"seed\":\"hidden\",\"Seed_Hex\":{\"a\":\"hidden\"},\"passphrase\":\"hidden\"}]";
            using ScriptedNode node = Node(TestnetInfo, (session, request) => session.SendAsync(
                $"{{\"id\":\"{request.Id}\",\"status\":\"error\",\"type\":\"response\",\"error\":\"actNotFound\",\"error_code\":19,"
                + "\"error_message\":\"Account not found.\",\"new\":1,\"request\":{" + secrets + "," + request.Text[1..] + "}"));
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Admin());
            await Within(client.Connect());
            JsonObject parameters = new() { ["account"] = "x" };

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

        /// <summary>A sentence of the node or of a gateway can quote the request, and it becomes the message of an exception.</summary>
        [TestMethod]
        public async Task TestUQuotedRequest_IsMaskedInErrorsAndWarnings()
        {
            string quoted = JsonSerializer.Serialize("cannot read {\"admin_password\":\"hidden\"}");
            using ScriptedNode node = Node(TestnetInfo, (session, request) => session.SendAsync(request.Command == "fee"
                ? $"{{\"id\":\"{request.Id}\",\"status\":\"error\",\"error\":\"bad\",\"error_message\":{quoted},\"error_exception\":{quoted}}}"
                : $"{{\"id\":\"{request.Id}\",\"status\":\"success\",\"type\":\"response\",\"result\":{{}},"
                    + $"\"warnings\":[{{\"id\":1,\"message\":{quoted},\"details\":{{\"a\":[{{\"password\":\"hidden\"}}],\"b\":{quoted}}}}}]}}"));
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            Observed<XahauWarning> warnings = new();
            client.OnServerWarning += (list, _) =>
            {
                warnings.Add(list.Single());
                return Task.CompletedTask;
            };
            await Within(client.Connect());

            XahauNodeException error = await Assert.ThrowsExactlyAsync<XahauNodeException>(
                () => Within(client.Request<JsonElement>("fee")));
            XahauResponse<JsonElement> answer = await Within(client.Request<JsonElement>("random"));
            XahauWarning raised = await warnings.WaitAsync(_ => true);

            foreach (string? text in new[]
                {
                    error.ToString(), error.ErrorMessage, error.ErrorException, error.Answer.ToString(),
                    answer.Warnings.Single().ToString(), answer.Warnings.Single().Details.ToString(), raised.ToString(), raised.Details.ToString(),
                })
            {
                Assert.IsFalse(text!.Contains("hidden", StringComparison.Ordinal), text);
            }
            StringAssert.Contains(raised.Details.ToString(), "<masked>");
        }

        [TestMethod]
        [DataRow("{\"error\":{\"a\":1},\"error_code\":\"x\",\"request\":[1]}", "The node reported an error: {\"a\":1}")]
        [DataRow("{\"error\":\"invalidTransaction\",\"error_exception\":\"bad field\"}", "The node reported an error: invalidTransaction - bad field")]
        [DataRow("[]", "The node reported an error: no code")]
        [DataRow("{\"error\":\"\\ud800\"}", "The node reported an error: \"\\ud800\"")]
        public void TestUNodeError_TakesAnyAnswer(string answer, string message) =>
            Assert.AreEqual(message, new XahauNodeException(new XahauRawJson(Encoding.UTF8.GetBytes(answer))).Message);

        /// <summary>The converters of the values repeat what they refuse, and the message must not.</summary>
        [TestMethod]
        public async Task TestUUnreadableAmount_IsNotInTheMessage()
        {
            using ScriptedNode node = Node(TestnetInfo, (session, request) => session.AnswerAsync(request, "\"in-the-result\""));
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            await Within(client.Connect());

            UnreadableResultException error = await Assert.ThrowsExactlyAsync<UnreadableResultException>(
                () => Within(client.Request<XahauAmount>("fee")));

            Assert.IsNotNull(error.InnerException);
            Assert.IsFalse(error.Message.Contains("in-the-result", StringComparison.Ordinal));
        }

        [TestMethod]
        [DataRow("\"error\":429,\"status\":\"error\"")]
        [DataRow("\"error\":{\"code\":429}")]
        [DataRow("\"error\":\"slow\",\"error_message\":429")]
        public async Task TestUErrorOfAnotherKind_FailsItsRequestAtOnce(string members)
        {
            using ScriptedNode node = Node(TestnetInfo, (session, request) =>
                session.SendAsync($"{{\"id\":\"{request.Id}\",{members}}}"));
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            await Within(client.Connect());

            XahauNodeException error = await Assert.ThrowsExactlyAsync<XahauNodeException>(
                () => Within(client.Request<JsonElement>("fee")));

            StringAssert.Contains(error.Message, error.Error == "slow" ? "slow - 429" : "429");
        }

        /// <summary>
        /// The node has carried the request out, whatever else the answer holds. "Refused" would make somebody send a
        /// transaction again; without a readable answer the outcome is unknown, and that is what a timeout says.
        /// </summary>
        [TestMethod]
        [DataRow("\"error\":false")]
        [DataRow("\"error_message\":7")]
        [DataRow("\"error\":\"text\",\"error_exception\":{}")]
        public async Task TestUSuccessWithAnError_IsNoRefusal(string members)
        {
            using ScriptedNode node = Node(TestnetInfo, (session, request) => session.SendAsync(
                $"{{\"id\":\"{request.Id}\",\"status\":\"success\",{members},\"result\":{{\"applied\":true}}}}"));
            TransportOptions options = Quick();
            options.RequestTimeout = TimeSpan.FromSeconds(2);
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, options);
            Observed<string> errors = new();
            client.OnError += (_, code, _, data) =>
            {
                errors.Add($"{code}|{data}");
                return Task.CompletedTask;
            };
            await Within(client.Connect());

            await Assert.ThrowsExactlyAsync<global::Xrpl.Client.Exceptions.TimeoutException>(
                () => Within(client.Request<JsonElement>("random")));

            StringAssert.StartsWith(await errors.WaitAsync(_ => true), "badMessage|");
        }

        /// <summary>A gateway in front of a node reports in its own shape, without an id or a type.</summary>
        [TestMethod]
        [DataRow("\"error\":\"slowDown\"", "slowDown")]
        [DataRow("\"error\":429", "429")]
        [DataRow("\"type\":\"notice\",\"error_message\":\"busy\"", "")]
        public async Task TestUNoticeOfAGateway_ReachesOnErrorMasked(string members, string code)
        {
            using ScriptedNode node = Node(TestnetInfo);
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            Observed<string> errors = new();
            client.OnError += (error, _, _, data) =>
            {
                errors.Add($"{error}|{data}");
                return Task.CompletedTask;
            };
            await Within(client.Connect());

            await (await node.SessionAsync(0)).SendAsync($"{{{members},\"secret\":\"hidden\"}}");

            string seen = await errors.WaitAsync(_ => true);
            StringAssert.StartsWith(seen, code + "|");
            Assert.IsFalse(seen.Contains("hidden", StringComparison.Ordinal), seen);
        }

        /// <summary>The node repeats a message it cannot read as text, and the transport gives such texts to OnError.</summary>
        [TestMethod]
        public async Task TestUEvents_ShowNoSecret()
        {
            using ScriptedNode node = Node(TestnetInfo, async (session, request) =>
            {
                string repeated = "{\"passphrase\":\"hidden\"," + request.Text[1..];
                string text = JsonSerializer.Serialize(repeated);
                await session.SendAsync($"{{\"type\":\"error\",\"error\":\"jsonInvalid\",\"value\":{text}}}");
                await session.SendAsync($"{{\"type\":\"new\",\"warning\":\"load\",\"request\":{repeated}}}");
                await session.SendAsync($"{{\"type\":7,\"request\":{repeated}}}");
                await session.SendAsync($"{{\"type\":\"cut\",\"request\":{repeated}");
                // An answer whose envelope cannot be read.
                await session.SendAsync($"{{\"id\":\"{request.Id}\",\"status\":7,\"request\":{repeated}}}");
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

            await Within(client.Request<JsonElement>("random"));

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

        /// <summary>
        /// Words of a node that are a secret as a whole, or an address with a login: in warnings, errors and the reason of a close.
        /// </summary>
        [TestMethod]
        [DataRow(Seed)]
        [DataRow("http://user:hidden@host")]
        [DataRow("cannot reach http://user:hidden@host")]
        [DataRow("[\\\"" + Seed + "\\\"]")]
        [DataRow("{\\\"url\\\":\\\"{\\\\\\\"password\\\\\\\":\\\\\\\"hidden\\\\\\\"}\\\"}")]
        [DataRow("{\\\"\\\\ud800\\\":\\\"hidden\\\"}")]
        public async Task TestUWordsOfTheNode_ShowNoSecret(string words)
        {
            // As they stand in JSON; the reason of a close is no JSON.
            string reason = JsonSerializer.Deserialize<string>($"\"{words}\"")!;
            using ScriptedNode node = Node(TestnetInfo, (session, request) => request.Command == "fee"
                ? session.CloseAsync(1002, reason)
                : session.SendAsync($"{{\"id\":\"{request.Id}\",\"status\":\"success\",\"type\":\"response\",\"result\":{{}},"
                    + $"\"warning\":\"{words}\",\"warnings\":[{{\"id\":1,\"message\":\"{words}\"}}]}}"));
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            Observed<string> seen = new();
            Task Add(string entry)
            {
                seen.Add(entry);
                return Task.CompletedTask;
            }
            client.OnError += (error, code, message, data) => Add($"error|{error}|{code}|{message}|{data}");
            client.OnWarning += (warning, message) => Add($"warning|{warning}|{message}");
            client.OnServerWarning += (list, _) => Add($"warnings|{list.Single()}");
            client.OnDisconnect += (_, description) => Add($"close|{description}");
            client.OnSessionEnded += (_, description) => Add($"end|{description}");
            client.OnConnectionStatus += status => seen.Add($"status|{status.Message}");
            await Within(client.Connect());

            XahauResponse<JsonElement> answer = await Within(client.Request<JsonElement>("random"));
            seen.Add($"answer|{answer.Warning}|{answer.Warnings.Single()}");
            await (await node.SessionAsync(0)).SendAsync($"{{\"error\":\"{words}\",\"error_message\":\"{words}\"}}");
            await seen.WaitAsync(entry => entry.StartsWith("error|", StringComparison.Ordinal));
            Exception closed = await Assert.ThrowsAsync<Exception>(() => Within(client.Request<JsonElement>("fee")));
            seen.Add($"exception|{closed}");

            foreach (string kind in new[] { "warning|", "warnings|", "close|", "end|" })
                await seen.WaitAsync(entry => entry.StartsWith(kind, StringComparison.Ordinal));
            await seen.WaitAsync(entry => entry.StartsWith("status|", StringComparison.Ordinal)
                && entry.Contains("1002", StringComparison.Ordinal));
            foreach (string entry in seen.Items)
            {
                Assert.IsFalse(
                    entry.Contains(Seed, StringComparison.Ordinal) || entry.Contains("hidden", StringComparison.Ordinal), entry);
            }
        }

        /// <summary>Whatever a node writes there, a close is a close: the client tells it and connects again.</summary>
        [TestMethod]
        [DataRow("{\"\\ud800\":1}")]
        [DataRow("[\"\\ud800\"]")]
        public async Task TestUCloseWithAnyReason_IsReportedAndTheClientReconnects(string reason)
        {
            using ScriptedNode node = Node(TestnetInfo);
            using XahauClient client = new(node.Url, XahauNetwork.Testnet, Quick());
            Observed<string> closes = new();
            client.OnDisconnect += (code, _) =>
            {
                closes.Add($"{code}");
                return Task.CompletedTask;
            };
            await Within(client.Connect());

            await (await node.SessionAsync(0)).CloseAsync(1001, reason);

            Assert.AreEqual("1001", await closes.WaitAsync(_ => true));
            await node.SessionAsync(1);
            await Within(client.Request<JsonElement>("fee"));
        }

        [TestMethod]
        [DataRow("not json at all", "not json at all")]
        [DataRow("{\"secret\":\"hidden\"", Secrets.Withheld)]
        [DataRow("{\"\\u0073ecret\" : 1 , \"b\":[true]}", "{\"\\u0073ecret\" : \"<masked>\" , \"b\":[true]}")]
        [DataRow("{\"url_username\":\"a\",\"username\":\"a\"}", "{\"url_username\":\"<masked>\",\"username\":\"<masked>\"}")]
        [DataRow("{\"url\":\"http://a:b/c@d@host:1/x\"}", "{\"url\":\"http://<masked>@host:1/x\"}")]
        [DataRow("{\"url\":\"http://host/x\",\"b\":{\"url\":7}}", "{\"url\":\"http://host/x\",\"b\":{\"url\":7}}")]
        [DataRow("cut http://a:b@host", Secrets.Withheld)]
        [DataRow(Seed, Secrets.Withheld)]
        [DataRow("[\"" + Seed + "\"]", "[\"<masked>\"]")]
        [DataRow("{\"m\":\"[\\\"" + Seed + "\\\"]\"}", "{\"m\":\"[\\\"<masked>\\\"]\"}")]
        [DataRow("{\"url\":\"{\\\"password\\\":\\\"hidden\\\"}\"}", "{\"url\":\"{\\\"password\\\":\\\"<masked>\\\"}\"}")]
        [DataRow("{\"url\":\" [\\\"" + Seed + "\\\"]\"}", "{\"url\":\" [\\\"<masked>\\\"]\"}")]
        [DataRow("{\"url\":\"http://a:b@[::1]:5/{x}\"}", "{\"url\":\"http://<masked>@[::1]:5/{x}\"}")]
        [DataRow("{\"\\ud800\":\"hidden\",\"b\":1}", "{\"\\ud800\":\"<masked>\",\"b\":1}")]
        [DataRow("{\"privateKey\":\"a\",\"private_key_hex\":\"a\"}", "{\"privateKey\":\"<masked>\",\"private_key_hex\":\"<masked>\"}")]
        [DataRow("{\"value\":\"{}\",\"a\":{\"value\":\"5\"}}", "{\"value\":\"<masked>\",\"a\":{\"value\":\"5\"}}")]
        [DataRow("{\"m\":\"bad: {\\\"secret\\\":\\\"hidden\\\"}\"}", "{\"m\":\"" + Secrets.Withheld + "\"}")]
        [DataRow("{\"m\":[\"{\\\"secret\\\":\\\"hidden\\\",\\\"b\\\":1}\"]}", "{\"m\":[\"{\\\"secret\\\":\\\"<masked>\\\",\\\"b\\\":1}\"]}")]
        [DataRow("{\"m\":[\"snoPBrXtMeMyMHUVTgbuqAfg1SUTb\"]}", "{\"m\":[\"<masked>\"]}")]
        [DataRow("{\"m\":\"cannot reach http://a:b@host\"}", "{\"m\":\"cannot reach http://<masked>@host\"}")]
        [DataRow("{\"m\":\"{x} is no secret\",\"n\":\"{x}\"}", "{\"m\":\"" + Secrets.Withheld + "\",\"n\":\"{x}\"}")]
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
            foreach (uint id in new uint[] { 0, 1, 1024, 21337, 21338, 65535 })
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
            Assert.AreEqual(1, session.Texts.Items.Count);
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
            public event Func<IReadOnlyList<XahauWarning>, string, Task>? OnServerWarning;
            public event Func<LedgerStream, Task>? OnLedgerClosed;
            public event Func<TransactionStream, Task>? OnTransaction;
            public event Func<ProposedTransactionStream, Task>? OnProposedTransaction;
            public event Func<BookChangesResponse, Task>? OnBookChanges;
            public event Func<XahauPathFindUpdate, Task>? OnPathFind;
            public event Func<ServerStatusStream, Task>? OnServerStatus;
            public event Func<ValidationStream, Task>? OnValidationReceived;
            public event Func<ManifestStream, Task>? OnManifestReceived;
            public event Func<ConsensusStream, Task>? OnConsensusPhase;
            public event Func<PeerStatusStream, Task>? OnPeerStatusChange;
            public event Func<UnknownStream, Task>? OnUnknownStream;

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

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
#pragma warning restore CS0067
    }
}
