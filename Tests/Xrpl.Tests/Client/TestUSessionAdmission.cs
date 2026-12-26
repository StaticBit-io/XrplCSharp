#nullable enable
using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Core;

namespace Xrpl.Tests.ClientLib
{
    /// <summary>
    /// A session is admitted before anything else is sent on it, and for a client that does not ask
    /// everything is what it was.
    /// </summary>
    /// <remarks>
    /// The order of things is forced: the node answers when the test says so, and every wait is for an
    /// event and bounded. That a request was not sent is shown with a fence: a later message on the
    /// same socket, which would have arrived after it.
    /// </remarks>
    [TestClass]
    public class TestUSessionAdmission
    {
        /// <summary>
        /// Recorded on the client before admission existed: what is announced, in which order, and
        /// that the callers who wait are released before <c>OnConnected</c> has finished.
        /// </summary>
        [TestMethod]
        public async Task TestUDefault_IsWhatItWas()
        {
            using ScriptedNode first = new ScriptedNode(AnswerAllBut("hang"));
            using ScriptedNode second = new ScriptedNode(AnswerAllBut("hang"));
            TaskCompletionSource[] handlers = { NewGate(), NewGate(), NewGate() };
            TaskCompletionSource secondHandshake = NewGate();
            first.Handshake = number => number == 0 ? Task.CompletedTask : secondHandshake.Task;
            Connection connection = new Connection(first.Url, Options());
            Observed<string> log = Record(connection);
            int connected = 0;
            connection.OnConnected += () => handlers[connected++].Task;

            // The first connection: all who wait go on while the handler is still busy.
            Task waiter = connection.connectionManager.AwaitConnection();
            await Within(connection.Connect(CancellationToken.None));
            await Within(waiter);
            await Within(connection.WaitForConnectionAsync());
            await Within(connection.Request(Command("a")));
            CollectionAssert.AreEqual(new[] { "Connecting", "connected" }, Order(log));
            handlers[0].SetResult();
            await log.WaitAsync(entry => entry == "Connected");

            // A reconnect of its own: a request waits for it, and goes on before the handler ends.
            NodeSession before = await first.SessionAsync(0);
            await before.CloseAsync(1001);
            // Twice: from the close and from the loop, which run side by side.
            await log.WaitAsync(entry => entry == "RestoringConnection", occurrence: 2);
            Task request = connection.Request(Command("b"));
            Task<ConnectionWaitOutcome> outcome = connection.WaitForConnectionOutcomeAsync();
            Assert.IsFalse(request.IsCompleted);
            Assert.IsFalse(outcome.IsCompleted);
            secondHandshake.SetResult();
            await Within(request);
            Assert.AreEqual(ConnectionWaitOutcome.Connected, await Within(outcome));
            Assert.AreEqual("b", (await first.SessionAsync(1)).Commands);
            CollectionAssert.AreEqual(
                new[] { "Connecting", "connected", "Connected", "disconnect", "ended:ConnectionLost", "RestoringConnection", "connected" },
                Order(log));
            handlers[1].SetResult();
            await log.WaitAsync(entry => entry == "Connected", occurrence: 2);

            // Another server: the request in flight is dropped, and the session is announced as ended.
            int from = log.Items.Count;
            Task inFlight = connection.Request(Command("hang"));
            await (await first.SessionAsync(1)).ReceivedAsync("hang");
            await Within(connection.ChangeServer(second.Url));
            ConnectionSupersededException dropped =
                await Assert.ThrowsExactlyAsync<ConnectionSupersededException>(() => Within(inFlight));
            Assert.AreEqual(ConnectionTransitionKind.ChangeServer, dropped.Kind);
            await Within(connection.Request(Command("c")));
            Assert.AreEqual("c", (await second.SessionAsync(0)).Commands);
            CollectionAssert.AreEqual(new[] { "Connecting", "ended:ServerChanged", "connected" }, Order(log, from));
            handlers[2].SetResult();
            await log.WaitAsync(entry => entry == "Connected", occurrence: 3);

            // OnDisconnect comes from the close of the socket and has no fixed place. The close would
            // announce the end of the session too, so it is held until the call has done it.
            from = log.Items.Count;
            TaskCompletionSource close = NewGate();
            connection.OnDisconnect += (_, _) => close.Task;
            await Within(connection.Disconnect());
            await log.WaitAsync(entry => entry == "ended:UserDisconnected");
            close.SetResult();
            await log.WaitAsync(entry => entry == "disconnect", occurrence: 2);
            CollectionAssert.AreEqual(
                new[] { "Disconnected/UserDisconnected", "ended:UserDisconnected" },
                Order(log, from).Where(entry => entry != "disconnect").ToArray());
            await Assert.ThrowsExactlyAsync<ClientDisconnectedException>(() => Within(connection.Request(Command("d"))));
        }

        /// <summary>The library cannot read the reason of a close. The close is handled all the same, without the reason.</summary>
        [TestMethod]
        public async Task TestUCloseReasonThatCannotBeDescribed_IsLeftOut()
        {
            using ScriptedNode node = new ScriptedNode((session, request) => request.Command == "server_info"
                ? session.AnswerAsync(request, RightNetwork)
                : session.AnswerAsync(request));
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask)
            {
                DescribesCloseReason = _ => throw new InvalidOperationException("cannot read"),
            };
            Observed<string> closes = new Observed<string>();
            connection.OnDisconnect += (code, description) =>
            {
                closes.Add($"{code}|{description}");
                return Task.CompletedTask;
            };
            await Within(connection.Connect(CancellationToken.None));

            await (await node.SessionAsync(0)).CloseAsync(1001, "the words of the server");

            string close = await closes.WaitAsync(_ => true);
            StringAssert.StartsWith(close, "1001|");
            Assert.IsFalse(close.Contains("the words of the server", StringComparison.Ordinal), close);
            await node.SessionAsync(1);
            await Within(connection.Request(Command("a")));
            await Within(connection.Disconnect());
        }

        [TestMethod]
        public async Task TestUWaitingRequest_IsSentAfterAdmission()
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut("server_info", "fence"));
            AdmittingConnection connection = new AdmittingConnection(node.Url, AskWithFence);
            Observed<string> log = Record(connection);
            Task connect = connection.Connect(CancellationToken.None);
            await AdmitAsync(await node.SessionAsync(0));
            await Within(connect);

            await (await node.SessionAsync(0)).CloseAsync(1001);
            await log.WaitAsync(entry => entry == "RestoringConnection");
            Task submit = connection.Request(Command("submit"));

            NodeSession next = await node.SessionAsync(1);
            await next.AnswerAsync(await next.ReceivedAsync("server_info"), RightNetwork);
            NodeRequest fence = await next.ReceivedAsync("fence");
            Assert.AreEqual("server_info,fence", next.Commands, "sent before the node was admitted");
            await next.AnswerAsync(fence);

            await Within(submit);
            Assert.AreEqual("server_info,fence,submit", next.Commands);
            await connection.Disconnect();
        }

        [TestMethod]
        public async Task TestUNewRequest_DuringAdmission()
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut("server_info", "fence"));
            AdmittingConnection connection = new AdmittingConnection(node.Url, AskWithFence);
            Task connect = connection.Connect(CancellationToken.None);
            NodeSession session = await node.SessionAsync(0);
            NodeRequest question = await session.ReceivedAsync("server_info");

            Assert.IsTrue(connection.IsConnected(), "the socket is open, and that is all it says");
            Task submit = connection.Request(Command("submit"));
            await Assert.ThrowsExactlyAsync<RequestRefusedException>(
                () => Within(connection.Request(Command("refused"), policyOverride: RequestFailurePolicy.ImmediateFail)));

            await session.AnswerAsync(question, RightNetwork);
            NodeRequest fence = await session.ReceivedAsync("fence");
            Assert.AreEqual("server_info,fence", session.Commands, "sent before the node was admitted");
            await session.AnswerAsync(fence);

            await Within(connect);
            await Within(submit);
            Assert.AreEqual("server_info,fence,submit", session.Commands);
            await connection.Disconnect();
        }

        /// <summary>The sweep of the switch has rejected the request; it must not go out all the same.</summary>
        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestUSessionChanges_BetweenPreparingAndWriting(bool changeServer)
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut());
            using ScriptedNode other = new ScriptedNode(AnswerAllBut());
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            Observed<string> log = Record(connection);
            await Within(connection.Connect(CancellationToken.None));
            await log.WaitAsync(entry => entry == "Connected");

            Task<object> submit = connection.SendAsync(options =>
            {
                PendingRequest registered = connection.requestManager.Prepare(
                    Command("submit"), options.RequestTimeout, CancellationToken.None, null);
                RunElsewhere(async () =>
                {
                    if (changeServer)
                    {
                        await connection.ChangeServer(other.Url);
                    }
                    else
                    {
                        await (await node.SessionAsync(0)).CloseAsync(1001);
                    }

                    await log.WaitAsync(entry => entry == "Connected", occurrence: 2);
                });
                return registered;
            });

            Exception error = await Assert.ThrowsAsync<Exception>(() => Within(submit));
            Assert.IsInstanceOfType(error, changeServer ? typeof(ConnectionSupersededException) : typeof(DisconnectedException));
            await Within(connection.Request(Command("fence")));
            NodeSession next = changeServer ? await other.SessionAsync(0) : await node.SessionAsync(1);
            Assert.AreEqual("fence", next.Commands, "written on a session it was not prepared for");
            await connection.Disconnect();
        }

        [TestMethod]
        public async Task TestUConnect_ReturnsAfterAdmission()
        {
            using ScriptedNode node = new ScriptedNode();
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask);
            Task connect = connection.Connect(CancellationToken.None);
            NodeSession session = await node.SessionAsync(0);
            NodeRequest question = await session.ReceivedAsync("server_info");
            Task wait = connection.WaitForConnectionAsync();
            Task<ConnectionWaitOutcome> outcome = connection.WaitForConnectionOutcomeAsync();

            // A wait that begins now would end at once if the open socket were enough.
            Assert.AreEqual(
                ConnectionWaitOutcome.TimedOut,
                await Within(connection.WaitForConnectionOutcomeAsync(TimeSpan.FromMilliseconds(200))));
            Assert.IsFalse(connect.IsCompleted);
            Assert.IsFalse(wait.IsCompleted);
            Assert.IsFalse(outcome.IsCompleted);

            await session.AnswerAsync(question, RightNetwork);
            await Within(connect);
            await Within(wait);
            Assert.AreEqual(ConnectionWaitOutcome.Connected, await Within(outcome));
            await connection.Disconnect();
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestURejected_EndsEverything(bool changeServer)
        {
            WrongNetworkException wrong = new WrongNetworkException();
            using ScriptedNode node = new ScriptedNode();
            AdmittingConnection connection = new AdmittingConnection(node.Url, (session, token) => AskAsync(session, token, wrong));
            Observed<string> log = Record(connection);
            Task connect = changeServer ? connection.ChangeServer(node.Url) : connection.Connect(CancellationToken.None);
            NodeSession session = await node.SessionAsync(0);
            NodeRequest question = await session.ReceivedAsync("server_info");
            Task waiting = connection.Request(Command("submit"));
            Task<ConnectionWaitOutcome> outcome = connection.WaitForConnectionOutcomeAsync();
            Task registered = connection.connectionManager.AwaitConnection();

            await session.AnswerAsync(question, WrongNetwork);

            Assert.AreSame(wrong, await FailureOf(connect));
            Assert.AreSame(wrong, await FailureOf(waiting));
            Assert.AreSame(wrong, await FailureOf(registered));
            Assert.AreEqual(ConnectionWaitOutcome.Rejected, await Within(outcome));
            await Within(session.Left.Task);
            await log.WaitAsync(entry => entry == "disconnect");

            Assert.AreSame(wrong, await FailureOf(connection.Request(Command("later"))));
            Assert.AreSame(wrong, await FailureOf(connection.WaitForConnectionAsync()));
            Assert.AreEqual(ConnectionWaitOutcome.Rejected, await Within(connection.WaitForConnectionOutcomeAsync()));

            // Disconnect() does not make the server the right one.
            await Within(connection.Disconnect());
            Assert.AreSame(wrong, await FailureOf(connection.Request(Command("later"))));

            Assert.AreEqual("server_info", session.Commands);
            Assert.AreEqual(1, node.Sessions.Items.Count);
            Assert.AreEqual(1, log.Items.Count(entry => entry == "Disconnected/Rejected"));
            CollectionAssert.DoesNotContain(log.Items.ToArray(), "RestoringConnection");
        }

        /// <summary>The close of a refused session is announced after everything else about it is done.</summary>
        [TestMethod]
        public async Task TestURejected_DisconnectHandlerThrows()
        {
            using ScriptedNode node = new ScriptedNode((session, request) => session.AnswerAsync(request));
            WrongNetworkException wrong = new WrongNetworkException();
            AdmittingConnection connection = new AdmittingConnection(
                node.Url,
                (_, _) => new ValueTask<SessionAdmission>(SessionAdmission.Rejected(wrong)));
            Observed<string> log = Record(connection);
            Observed<string> errors = RecordErrors(connection);
            connection.OnDisconnect += (_, _) => throw new InvalidOperationException("handler");

            Assert.AreSame(wrong, await FailureOf(connection.Connect(CancellationToken.None)));
            Assert.AreEqual("disconnectHandlerError:handler", await errors.WaitAsync(_ => true));
            Assert.AreEqual(1, log.Items.Count(entry => entry == "Disconnected/Rejected"));

            connection.Step = null;
            await Within(connection.ChangeServer(node.Url));
            await Within(connection.Request(Command("submit")));
            await connection.Disconnect();
        }

        /// <summary>
        /// The caller waited when the session was refused. What a status handler does about it is not
        /// an answer to him.
        /// </summary>
        [TestMethod]
        public async Task TestURejected_StatusHandlerChangesServer()
        {
            WrongNetworkException wrong = new WrongNetworkException();
            using ScriptedNode node = new ScriptedNode(Reply(WrongNetwork));
            using ScriptedNode good = new ScriptedNode(Reply(RightNetwork));
            TaskCompletionSource waiting = NewGate();
            AdmittingConnection connection = new AdmittingConnection(node.Url, async (session, token) =>
            {
                await waiting.Task;
                return await AskAsync(session, token, wrong);
            });
            TaskCompletionSource<Task> switched = new TaskCompletionSource<Task>();
            connection.OnConnectionStatus += info =>
            {
                if (info.StopReason == ConnectionStopReason.Rejected)
                {
                    switched.SetResult(connection.ChangeServer(good.Url));
                }
            };

            Task connect = connection.Connect(CancellationToken.None);
            await node.SessionAsync(0);
            Task request = connection.Request(Command("submit"));
            Task<ConnectionWaitOutcome> outcome = connection.WaitForConnectionOutcomeAsync();
            Task registered = connection.connectionManager.AwaitConnection();
            waiting.SetResult();

            await Within(await Within(switched.Task));
            Assert.AreSame(wrong, await FailureOf(connect));
            Assert.AreSame(wrong, await FailureOf(request));
            Assert.AreSame(wrong, await FailureOf(registered));
            Assert.AreEqual(ConnectionWaitOutcome.Rejected, await Within(outcome));

            await Within(connection.Request(Command("later")));
            Assert.AreEqual("server_info,later", (await good.SessionAsync(0)).Commands);
            await connection.Disconnect();
        }

        /// <summary>
        /// The same for a caller who was woken by something else before and runs again only when the
        /// client is connected to the good server: his thread was busy.
        /// </summary>
        [TestMethod]
        public async Task TestURejected_WaiterThatResumesLate()
        {
            WrongNetworkException wrong = new WrongNetworkException();
            using ScriptedNode node = new ScriptedNode(Reply(WrongNetwork));
            using ScriptedNode good = new ScriptedNode(Reply(RightNetwork));
            TaskCompletionSource parked = NewGate();
            int step = 0;
            AdmittingConnection connection = new AdmittingConnection(node.Url, async (session, token) =>
            {
                if (Interlocked.Increment(ref step) == 1)
                {
                    await parked.Task;
                    return SessionAdmission.Retry("wakes everybody");
                }

                return await AskAsync(session, token, wrong);
            });
            Task connect = connection.Connect(CancellationToken.None);
            await node.SessionAsync(0);

            BusyThread thread = new BusyThread();
            Task late = thread.Start(() => connection.WaitForConnectionAsync());
            Task lateRequest = thread.Start(() => connection.Request(Command("submit")));
            parked.SetResult();
            Assert.AreSame(wrong, await FailureOf(connect));
            await Within(connection.ChangeServer(good.Url));

            Assert.IsFalse(late.IsCompleted, "the test has to resume the caller after the switch");
            thread.Release();
            Assert.AreSame(wrong, await FailureOf(late));
            Assert.AreSame(wrong, await FailureOf(lateRequest));
            await connection.Disconnect();
        }

        [TestMethod]
        public async Task TestURejected_OnAutomaticReconnect()
        {
            WrongNetworkException wrong = new WrongNetworkException();
            using ScriptedNode node = new ScriptedNode((session, request) =>
                session.AnswerAsync(request, session.Index == 0 ? RightNetwork : WrongNetwork));
            TaskCompletionSource handshake = NewGate();
            node.Handshake = number => number == 0 ? Task.CompletedTask : handshake.Task;
            AdmittingConnection connection = new AdmittingConnection(node.Url, (session, token) => AskAsync(session, token, wrong));
            Observed<string> log = Record(connection);
            await Within(connection.Connect(CancellationToken.None));
            await log.WaitAsync(entry => entry == "Connected");

            await (await node.SessionAsync(0)).CloseAsync(1001);
            await log.WaitAsync(entry => entry == "RestoringConnection", occurrence: 2);
            Task waiting = connection.Request(Command("submit"));
            Task<ConnectionWaitOutcome> outcome = connection.WaitForConnectionOutcomeAsync();
            handshake.SetResult();

            Assert.AreSame(wrong, await FailureOf(waiting));
            Assert.AreEqual(ConnectionWaitOutcome.Rejected, await Within(outcome));
            await log.WaitAsync(entry => entry == "disconnect", occurrence: 2);
            Assert.AreSame(wrong, await FailureOf(connection.Request(Command("later"))));
            Assert.AreEqual("server_info", (await node.SessionAsync(1)).Commands);
            Assert.AreEqual(2, node.Sessions.Items.Count);
            CollectionAssert.AreEqual(
                new[]
                {
                    "Connecting", "connected", "Connected", "disconnect", "ended:ConnectionLost",
                    "RestoringConnection", "Disconnected/Rejected", "disconnect",
                },
                Order(log));
        }

        /// <summary>
        /// The first attempt and as many more as allowed. An attempt whose socket opened is not a
        /// success, so it must not start the count again.
        /// </summary>
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestURetry_CountsAttempts(bool answersWithAnError)
        {
            using ScriptedNode node = new ScriptedNode((session, request) =>
                answersWithAnError ? session.FailAsync(request, "slowDown") : Task.CompletedTask);
            Connection.ConnectionOptions options = Options();
            options.MaxReconnectAttempts = 2;
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask, options);
            if (!answersWithAnError)
            {
                connection.AdmissionTimeout = TimeSpan.FromMilliseconds(50);
            }

            Observed<string> log = Record(connection);

            Exception error = await FailureOf(connection.Connect(CancellationToken.None));

            Assert.IsInstanceOfType<ReconnectExhaustedException>(error);
            await node.SessionAsync(2);
            Assert.AreEqual(3, node.Sessions.Items.Count);

            // A connection that is given up is cut, and the node may lose what it had not read yet.
            Assert.IsTrue(node.Sessions.Items.All(session => session.Commands is "server_info" or ""));
            await log.WaitAsync(entry => entry == "Disconnected/ReconnectExhausted");
            Assert.IsInstanceOfType<ReconnectExhaustedException>(await FailureOf(connection.Request(Command("later"))));
            Assert.AreEqual(3, node.Sessions.Items.Count);
            CollectionAssert.DoesNotContain(log.Items.ToArray(), "connected");
        }

        /// <summary>
        /// The last attempt allowed has its socket open and waits for the verdict. The client must not
        /// give up over its head.
        /// </summary>
        [TestMethod]
        public async Task TestURetry_LastAttemptIsWaitedFor()
        {
            using ScriptedNode node = new ScriptedNode((session, request) =>
                session.Index == 0 ? session.FailAsync(request, "slowDown") : Task.CompletedTask);
            Connection.ConnectionOptions options = Options();
            options.MaxReconnectAttempts = 1;
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask, options);
            Observed<string> log = Record(connection);
            Task connect = connection.Connect(CancellationToken.None);
            NodeSession last = await node.SessionAsync(1);
            NodeRequest question = await last.ReceivedAsync("server_info");

            // Far longer than the delay before the attempt that would be one too many.
            await Task.Delay(200);
            Assert.IsFalse(connect.IsCompleted);
            CollectionAssert.DoesNotContain(log.Items.ToArray(), "Disconnected/ReconnectExhausted");

            await last.AnswerAsync(question, RightNetwork);
            await Within(connect);
            await connection.Disconnect();
        }

        /// <summary>
        /// A reconnect of the health check waits only so long for the connection, and then starts the
        /// loop. The session it has opened may still get its verdict, and the loop must not cut it.
        /// </summary>
        [TestMethod]
        [DataRow(1, false)]
        [DataRow(3, false)]
        [DataRow(1, true)]
        public async Task TestULoop_LeavesAPendingSessionAlone(int attempts, bool verdictFirst)
        {
            using ScriptedNode node = new ScriptedNode((session, request) =>
                session.Index == 0 && request.Command == "server_info" ? session.AnswerAsync(request, RightNetwork) : Task.CompletedTask);
            Connection.ConnectionOptions options = Options();
            options.MaxReconnectAttempts = attempts;
            options.UseCustomPing = true;
            options.HealthCheckInterval = TimeSpan.FromMilliseconds(10);
            AdmittingConnection connection = new AdmittingConnection(node.Url, step: null, options);
            int steps = 0;
            connection.Step = (session, token) =>
            {
                if (Interlocked.Increment(ref steps) == 2)
                {
                    options.InactivityTimeout = Observed<string>.Limit * 3;
                }

                return Ask(session, token);
            };
            Observed<string> log = Record(connection);
            await Within(connection.Connect(CancellationToken.None));
            await log.WaitAsync(entry => entry == "Connected");

            // Only now: the health check finds the connection dead, and its wait for the next one is short.
            BusyThread loop = new BusyThread();
            if (verdictFirst)
            {
                // The loop yields before it does anything, so what follows on this thread is kept back.
                connection.OnNextLookFrom(
                    "ShouldBeConnected",
                    "RetireCurrentSessionAndReconnect",
                    () => SynchronizationContext.SetSynchronizationContext(loop));
            }

            options.ConnectionAcquisitionTimeout = TimeSpan.FromMilliseconds(50);
            options.InactivityTimeout = TimeSpan.FromMilliseconds(1);
            NodeSession next = await node.SessionAsync(1);
            NodeRequest question = await next.ReceivedAsync("server_info");

            // One from the health check, one from the end of its wait. The loop is started by then, and
            // it would dial again within 20 ms.
            await log.WaitAsync(entry => entry == "RestoringConnection", occurrence: 2);
            if (!verdictFirst)
            {
                await Task.Delay(100);
            }

            Assert.AreEqual(2, node.Sessions.Items.Count, "the loop has cut a session that waited for its verdict");
            CollectionAssert.DoesNotContain(log.Items.ToArray(), "Disconnected/ReconnectExhausted");

            options.ConnectionAcquisitionTimeout = Observed<string>.Limit * 3;
            await next.AnswerAsync(question, RightNetwork);
            await log.WaitAsync(entry => entry == "Connected", occurrence: 2);

            if (verdictFirst)
            {
                Assert.AreEqual(1, loop.Posted, "the loop has not been kept back");
                loop.Release();
                CollectionAssert.DoesNotContain(log.Items.ToArray(), "Disconnected/ReconnectExhausted");
            }

            // The budget is whole again once the loop has let go. A close that comes before that, right after the
            // admission, still counts as a failure of the attempt.
            await TestUReplacedSocket.WaitUntilAsync(() => Field<long>(connection, "_reconnectLoopGeneration") == 0);
            await next.CloseAsync(1001);
            await (await node.SessionAsync(2)).ReceivedAsync("server_info");
            await connection.Disconnect();
        }

        /// <summary>The step decides about a session that somebody has ended meanwhile.</summary>
        [TestMethod]
        public async Task TestUVerdictAboutAnEndedSession()
        {
            using ScriptedNode node = new ScriptedNode();
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            connection.Step = (_, _) =>
            {
                RunElsewhere(() => connection.Disconnect());
                return new ValueTask<SessionAdmission>(SessionAdmission.Rejected(new WrongNetworkException()));
            };
            Observed<string> log = Record(connection);

            Assert.IsInstanceOfType<ClientDisconnectedException>(await FailureOf(connection.Connect(CancellationToken.None)));
            Assert.IsInstanceOfType<ClientDisconnectedException>(await FailureOf(connection.Request(Command("later"))));
            CollectionAssert.DoesNotContain(log.Items.ToArray(), "Disconnected/Rejected");
        }

        [TestMethod]
        public async Task TestULateAnswerOfAnOldSession()
        {
            using ScriptedNode node = new ScriptedNode();
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask);
            Observed<long> ids = new Observed<long>();
            connection.Step = (session, token) =>
            {
                ids.Add(session.SessionId);
                return Ask(session, token);
            };
            Task connect = connection.Connect(CancellationToken.None);
            NodeSession old = await node.SessionAsync(0);
            NodeRequest oldQuestion = await old.ReceivedAsync("server_info");
            await old.CloseAsync(1001);
            NodeSession next = await node.SessionAsync(1);
            NodeRequest question = await next.ReceivedAsync("server_info");
            long oldId = ids.Items[0];

            // Through the entry point of the socket, with the session it names there.
            await connection.IOnMessageFastPath(Answer(oldQuestion.Id, RightNetwork), oldId);
            await connection.IOnMessageFastPath(Answer(question.Id, RightNetwork), oldId);

            Assert.AreEqual(1, connection.requestManager.PendingCount, "the old session has answered for the new one");
            Assert.AreEqual(
                ConnectionWaitOutcome.TimedOut,
                await Within(connection.WaitForConnectionOutcomeAsync(TimeSpan.FromMilliseconds(100))));
            Assert.IsFalse(connect.IsCompleted);

            await next.AnswerAsync(question, RightNetwork);
            await Within(connect);
            await connection.Disconnect();
        }

        [TestMethod]
        public async Task TestUChangeServer_DuringAdmission()
        {
            using ScriptedNode silent = new ScriptedNode();
            using ScriptedNode good = new ScriptedNode(Reply(RightNetwork));
            AdmittingConnection connection = new AdmittingConnection(silent.Url, Ask);
            Task connect = connection.Connect(CancellationToken.None);
            await (await silent.SessionAsync(0)).ReceivedAsync("server_info");

            await Within(connection.ChangeServer(good.Url));
            await Within(connect);
            await Within(connection.Request(Command("submit")));

            Assert.AreEqual("server_info", (await silent.SessionAsync(0)).Commands);
            Assert.AreEqual("server_info,submit", (await good.SessionAsync(0)).Commands);
            await connection.Disconnect();
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestUDisconnect_DuringAdmission(bool andWait)
        {
            using ScriptedNode node = new ScriptedNode();
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask);
            Observed<string> log = Record(connection);
            await Within(connection.Disconnect());
            Task connect = connection.ChangeServer(node.Url);
            NodeSession session = await node.SessionAsync(0);
            await session.ReceivedAsync("server_info");

            await Within(andWait ? connection.DisconnectAndWaitAsync(Observed<string>.Limit) : connection.Disconnect());

            Assert.IsInstanceOfType<ClientDisconnectedException>(await FailureOf(connect));
            Assert.IsInstanceOfType<ClientDisconnectedException>(await FailureOf(connection.Request(Command("later"))));
            await Within(session.Left.Task);
            await log.WaitAsync(entry => entry == "disconnect");
            Assert.AreEqual(1, node.Sessions.Items.Count);
            Assert.AreEqual("Disconnected/UserDisconnected", log.Items.Last(entry => entry != "disconnect"));
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestURejection_IsClearedByTheNextAttempt(bool changeServer)
        {
            WrongNetworkException wrong = new WrongNetworkException();
            string network = WrongNetwork;
            using ScriptedNode node = new ScriptedNode((session, request) => session.AnswerAsync(request, network));
            AdmittingConnection connection = new AdmittingConnection(node.Url, (session, token) => AskAsync(session, token, wrong));
            Assert.AreSame(wrong, await FailureOf(connection.Connect(CancellationToken.None)));

            network = RightNetwork;
            await Within(changeServer ? connection.ChangeServer(node.Url) : connection.Connect(CancellationToken.None));

            await Within(connection.Request(Command("submit")));
            Assert.AreEqual("server_info,submit", (await node.SessionAsync(1)).Commands);
            await connection.Disconnect();
        }

        [TestMethod]
        [DataRow("throws")]
        [DataRow("throws later")]
        [DataRow("cancelled")]
        [DataRow("default")]
        [DataRow("hangs")]
        [DataRow("no timeout")]
        public async Task TestUStepThatThrowsOrHangs(string way)
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut());
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            int steps = 0;
            connection.Step = (_, _) =>
            {
                if (Interlocked.Increment(ref steps) > 1)
                {
                    connection.AdmissionTimeout = Observed<string>.Limit;
                    return new ValueTask<SessionAdmission>(SessionAdmission.Accepted);
                }

                switch (way)
                {
                    case "throws":
                        throw new InvalidOperationException("step");
                    case "throws later":
                        return FailLaterAsync();
                    case "cancelled":
                        return new ValueTask<SessionAdmission>(Task.FromCanceled<SessionAdmission>(new CancellationToken(true)));
                    case "default":
                        return default;
                    case "hangs":
                        connection.AdmissionTimeout = TimeSpan.FromMilliseconds(50);
                        break;
                    default:
                        // Not a time a task can wait for.
                        connection.AdmissionTimeout = TimeSpan.FromMilliseconds(-5);
                        break;
                }

                return new ValueTask<SessionAdmission>(new TaskCompletionSource<SessionAdmission>().Task);
            };
            Observed<string> log = Record(connection);

            await Within(connection.Connect(CancellationToken.None));
            await Within(connection.Request(Command("submit")));
            await log.WaitAsync(entry => entry == "Connected");

            Assert.AreEqual(2, node.Sessions.Items.Count);
            Assert.AreEqual(string.Empty, (await node.SessionAsync(0)).Commands);
            Assert.AreEqual("submit", (await node.SessionAsync(1)).Commands);
            Assert.AreEqual(1, log.Items.Count(entry => entry == "connected"));
            await connection.Disconnect();

            static async ValueTask<SessionAdmission> FailLaterAsync()
            {
                await Task.Yield();
                throw new InvalidOperationException("step");
            }
        }

        [TestMethod]
        public async Task TestUStepCompletesLate()
        {
            using ScriptedNode node = new ScriptedNode();
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            TaskCompletionSource late = NewGate();
            TaskCompletionSource<Exception> refused = new TaskCompletionSource<Exception>();
            Task<SessionAdmission>? given = null;
            connection.AdmissionTimeout = TimeSpan.FromMilliseconds(50);
            connection.Step = (session, token) =>
            {
                if (given is not null)
                {
                    connection.AdmissionTimeout = Observed<string>.Limit;
                    return Ask(session, token);
                }

                given = CompleteLateAsync(session);
                return new ValueTask<SessionAdmission>(given);
            };
            Task connect = connection.Connect(CancellationToken.None);
            NodeSession next = await node.SessionAsync(1);
            NodeRequest question = await next.ReceivedAsync("server_info");

            late.SetResult();
            Assert.IsInstanceOfType<DisconnectedException>(await Within(refused.Task));
            await Within(given!);

            Assert.AreEqual(
                ConnectionWaitOutcome.TimedOut,
                await Within(connection.WaitForConnectionOutcomeAsync(TimeSpan.FromMilliseconds(100))));
            Assert.AreEqual("server_info", next.Commands);
            await next.AnswerAsync(question, RightNetwork);
            await Within(connect);
            await connection.Disconnect();

            async Task<SessionAdmission> CompleteLateAsync(ISessionRequests session)
            {
                await late.Task;
                refused.SetResult(await FailureOf(session.SendAsync("late", null, CancellationToken.None)));
                return SessionAdmission.Accepted;
            }
        }

        /// <summary>
        /// The callback belongs to the library. Here it waits for a change of the server, which needs the
        /// lock of the connection and the semaphore of the attempt.
        /// </summary>
        [TestMethod]
        [DataRow("throws in the step")]
        [DataRow("timeout")]
        [DataRow("close")]
        [DataRow("disconnect")]
        [DataRow("rejected")]
        public async Task TestUAdmissionToken_CallbackBlocks(string end)
        {
            using ScriptedNode node = new ScriptedNode();
            using ScriptedNode good = new ScriptedNode(AnswerAllBut());
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            Observed<bool> switched = new Observed<bool>();
            TaskCompletionSource started = NewGate();
            int steps = 0;
            connection.Step = (_, token) =>
            {
                if (Interlocked.Increment(ref steps) > 1)
                {
                    // Of the good server, or of a reconnect that the change of the server overtakes.
                    connection.AdmissionTimeout = Observed<string>.Limit;
                    return new ValueTask<SessionAdmission>(SessionAdmission.Accepted);
                }

                started.SetResult();
                token.Register(() =>
                {
                    Task change = Task.Run(() => connection.ChangeServer(good.Url));
                    switched.Add(change.Wait(TimeSpan.FromSeconds(15)));
                });
                switch (end)
                {
                    case "throws in the step":
                        throw new InvalidOperationException("step");
                    case "timeout":
                        connection.AdmissionTimeout = TimeSpan.FromMilliseconds(50);
                        break;
                    case "rejected":
                        return new ValueTask<SessionAdmission>(SessionAdmission.Rejected(new WrongNetworkException()));
                }

                return new ValueTask<SessionAdmission>(new TaskCompletionSource<SessionAdmission>().Task);
            };
            Task connect = connection.Connect(CancellationToken.None);
            NodeSession session = await node.SessionAsync(0);
            await Within(started.Task);
            if (end == "close")
            {
                await session.CloseAsync(1001);
            }
            else if (end == "disconnect")
            {
                await Within(connection.Disconnect());
            }

            Assert.IsTrue(await switched.WaitAsync(_ => true), "the callback and the change of the server wait for each other");
            await Within(connection.Request(Command("submit")));
            Assert.AreEqual("submit", (await good.SessionAsync(0)).Commands);
            _ = connect.ContinueWith(task => task.Exception, TaskScheduler.Default);
            await connection.Disconnect();
        }

        [TestMethod]
        public async Task TestUAdmissionToken_CallbackThrows()
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut());
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            Observed<string> called = new Observed<string>();
            connection.Step = (_, token) =>
            {
                token.Register(() => called.Add("first"));
                token.Register(() => throw new InvalidOperationException("callback"));
                return new ValueTask<SessionAdmission>(SessionAdmission.Accepted);
            };
            await Within(connection.Connect(CancellationToken.None));

            await (await node.SessionAsync(0)).CloseAsync(1001);

            // The callback that was registered first runs last.
            await called.WaitAsync(_ => true);
            await node.SessionAsync(1);
            await Within(connection.Request(Command("submit")));
            await Within(connection.Disconnect());
        }

        [TestMethod]
        [DataRow(true, false)]
        [DataRow(false, false)]
        [DataRow(true, true)]
        public async Task TestUAdmissionToken_OutlivesAccepted(bool atOnce, bool changeServer)
        {
            // The node does not let go of the connection, so its close does not end the session.
            TaskCompletionSource letGo = NewGate();
            using ScriptedNode node = new ScriptedNode(AnswerAllBut()) { LettingGo = letGo.Task };
            using ScriptedNode other = new ScriptedNode(AnswerAllBut());
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            CancellationToken token = default;
            ISessionRequests? requests = null;
            connection.Step = (session, stepToken) =>
            {
                token = stepToken;
                requests = session;
                return atOnce ? new ValueTask<SessionAdmission>(SessionAdmission.Accepted) : AcceptLaterAsync();
            };
            await Within(connection.Connect(CancellationToken.None));
            await Within(connection.Request(Command("a")));

            Assert.IsFalse(token.IsCancellationRequested);
            Assert.IsFalse(token.WaitHandle.WaitOne(0), "the source is disposed");
            TaskCompletionSource over = NewGate();
            token.Register(() => over.TrySetResult());
            JsonElement answer = await Within(requests!.SendAsync("b", new JsonObject { ["x"] = 1 }, CancellationToken.None));
            Assert.AreEqual(JsonValueKind.Object, answer.ValueKind);
            Assert.IsFalse(over.Task.IsCompleted);

            ISessionRequests first = requests;
            await Within(changeServer ? connection.ChangeServer(other.Url) : connection.Disconnect());
            await Within(over.Task);
            Assert.IsInstanceOfType<DisconnectedException>(await FailureOf(first.SendAsync("c", null, CancellationToken.None)));
            Assert.AreEqual("a,b", (await node.SessionAsync(0)).Commands);
            letGo.SetResult();
            await connection.Disconnect();

            static async ValueTask<SessionAdmission> AcceptLaterAsync()
            {
                await Task.Yield();
                return SessionAdmission.Accepted;
            }
        }

        [TestMethod]
        public async Task TestURejected_NobodyWaits()
        {
            WrongNetworkException wrong = new WrongNetworkException();
            ConcurrentQueue<Exception> unobserved = new ConcurrentQueue<Exception>();
            EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, args) =>
            {
                foreach (Exception inner in args.Exception.Flatten().InnerExceptions)
                {
                    unobserved.Enqueue(inner);
                }
            };
            TaskScheduler.UnobservedTaskException += handler;
            try
            {
                await RejectWithNobodyWaitingAsync(wrong);
                for (int i = 0; i < 5; i++)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    await Task.Yield();
                }
            }
            finally
            {
                TaskScheduler.UnobservedTaskException -= handler;
            }

            // Other classes run at the same time, so only what this test has made counts.
            Assert.IsFalse(unobserved.Contains(wrong));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static async Task RejectWithNobodyWaitingAsync(WrongNetworkException wrong)
        {
            using ScriptedNode node = new ScriptedNode((session, request) =>
                request.Command == "nobody asks" ? Task.CompletedTask : session.AnswerAsync(request, session.Index == 0 ? RightNetwork : WrongNetwork));
            AdmittingConnection connection = new AdmittingConnection(node.Url, (session, token) =>
            {
                _ = session.SendAsync("nobody asks", null, CancellationToken.None);
                return AskAsync(session, token, wrong);
            });
            Observed<string> log = Record(connection);
            await Within(connection.Connect(CancellationToken.None));
            await (await node.SessionAsync(0)).CloseAsync(1001);
            await log.WaitAsync(entry => entry == "Disconnected/Rejected");
            await log.WaitAsync(entry => entry == "disconnect", occurrence: 2);
        }

        /// <summary>The one change an XRPL application can see: this request used to be written to the new server.</summary>
        [TestMethod]
        public async Task TestURequest_RegisteredAfterServerSwitch()
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut());
            using ScriptedNode other = new ScriptedNode(AnswerAllBut());
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            await Within(connection.Connect(CancellationToken.None));

            Task<object> submit = connection.SendAsync(options =>
            {
                RunElsewhere(() => connection.ChangeServer(other.Url));
                return connection.requestManager.Prepare(Command("submit"), options.RequestTimeout, CancellationToken.None, null);
            });

            Assert.IsInstanceOfType<DisconnectedException>(await FailureOf(submit));
            await Within(connection.Request(Command("fence")));
            Assert.AreEqual("fence", (await other.SessionAsync(0)).Commands);
            Assert.AreEqual(string.Empty, (await node.SessionAsync(0)).Commands);
            await connection.Disconnect();
        }

        [TestMethod]
        [DataRow("inside create")]
        [DataRow("before the write")]
        [DataRow("registered on another thread")]
        public async Task TestULateFrame_BetweenCreateAndWrite(string moment)
        {
            using ScriptedNode node = new ScriptedNode();
            using ScriptedNode other = new ScriptedNode((session, request) => session.AnswerAsync(request, "{\"from\":\"new\"}"));
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            await Within(connection.Connect(CancellationToken.None));
            long oldId = connection.ActiveSessionId!.Value;
            await Within(connection.ChangeServer(other.Url));
            bool injected = false;

            Task<object> request = connection.SendAsync(options =>
            {
                PendingRequest registered = null!;
                if (moment == "registered on another thread")
                {
                    // A thread of its own: a pool task that is waited for can run right here.
                    Thread thread = new Thread(Register);
                    thread.Start();
                    thread.Join();
                }
                else
                {
                    Register();
                }

                if (moment == "inside create")
                {
                    Inject();
                }
                else
                {
                    // The next look at the socket is the one before the write, under the lock.
                    connection.OnNextLookAtTheSocket(Inject);
                }

                return registered;

                void Register() => registered = connection.requestManager.RegisterCore(
                    "submit", null, options.RequestTimeout, null, CancellationToken.None);

                void Inject()
                {
                    injected = true;
                    _ = connection.IOnMessageFastPath(Answer(registered.Id.ToString(), "{\"from\":\"old\"}"), oldId);
                }
            });

            JsonElement answer = (JsonElement)await Within(request);
            Assert.IsTrue(injected);
            Assert.AreEqual("new", answer.GetProperty("from").GetString());
            await connection.Disconnect();
        }

        /// <summary>
        /// An application may register a request of its own while the library prepares one, for example in a
        /// getter. It belongs to no session of this connection.
        /// </summary>
        [TestMethod]
        public async Task TestUPublicRegistrationInsideCreate_StaysUnbound()
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut());
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            RequestManager other = new RequestManager();
            await Within(connection.Connect(CancellationToken.None));
            RequestManager.XrplRequest? own = null;

            await Within(connection.SendAsync(options =>
            {
                own = other.CreateRequest(Command("own"), Timeout.InfiniteTimeSpan);
                return connection.requestManager.Prepare(Command("a"), options.RequestTimeout, CancellationToken.None, null);
            }));

            Assert.IsTrue(other.CoreHandleFrame(Answer(own!.Id.ToString(), "{}"), sessionId: 0).Handled);
            await Within(own.Promise);
            await connection.Disconnect();
        }

        [TestMethod]
        public async Task TestUAdmissionRequests_CarryNoCredentials()
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut("server_info", "fence"));
            Connection.ConnectionOptions options = Options();
            options.AdminUser = "admin";
            options.AdminPassword = "secret";
            AdmittingConnection connection = new AdmittingConnection(node.Url, AskWithFence, options);
            Task connect = connection.Connect(CancellationToken.None);
            NodeSession session = await node.SessionAsync(0);
            NodeRequest question = await session.ReceivedAsync("server_info");
            Task request = connection.Request(Command("later"));

            Assert.AreEqual($"{{\"command\":\"server_info\",\"id\":\"{question.Id}\"}}", question.Text);
            await session.AnswerAsync(question, RightNetwork);
            NodeRequest fence = await session.ReceivedAsync("fence");
            Assert.AreEqual("server_info,fence", session.Commands);
            await session.AnswerAsync(fence);

            await Within(connect);
            await Within(request);
            StringAssert.Contains((await session.ReceivedAsync("later")).Text, "secret", "the credentials were not in effect");
            await connection.Disconnect();
        }

        [TestMethod]
        [DataRow("admin_user")]
        [DataRow("admin_password")]
        [DataRow("id")]
        [DataRow("command")]
        public async Task TestUAdmissionRequests_RefuseReservedFields(string field)
        {
            using ScriptedNode node = new ScriptedNode();
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            ISessionRequests? requests = null;
            connection.Step = (session, _) =>
            {
                requests = session;
                return new ValueTask<SessionAdmission>(SessionAdmission.Accepted);
            };
            await Within(connection.Connect(CancellationToken.None));

            Assert.IsInstanceOfType<ArgumentException>(
                await FailureOf(requests!.SendAsync("x", new JsonObject { [field] = "secret" }, CancellationToken.None)));
            await connection.Disconnect();
        }

        /// <summary>
        /// An automatic reconnect keeps the transition of the connection, so the old handler still
        /// speaks for it - but not for the new session.
        /// </summary>
        [TestMethod]
        public async Task TestUDelayedOnConnected_AcrossReconnect()
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut("server_info", "fence"));
            Connection.ConnectionOptions options = Options();
            options.UseCustomPing = true;
            options.HealthCheckInterval = TimeSpan.FromMilliseconds(10);
            AdmittingConnection connection = new AdmittingConnection(node.Url, AskWithFence, options);
            Observed<string> log = Record(connection);
            TaskCompletionSource slow = NewGate();
            int handled = 0;
            connection.OnConnected += () => Interlocked.Increment(ref handled) == 1 ? slow.Task : Task.CompletedTask;
            Task connect = connection.Connect(CancellationToken.None);
            await AdmitAsync(await node.SessionAsync(0));
            await Within(connect);
            ConnectionSession lost = connection.NewestSession;
            await (await node.SessionAsync(0)).CloseAsync(1001);
            NodeSession next = await node.SessionAsync(1);
            NodeRequest question = await next.ReceivedAsync("server_info");

            slow.SetResult();
            await Within(lost.Opening);

            Assert.IsFalse(connection.IsPingTimerRunning);
            await next.AnswerAsync(question, RightNetwork);
            NodeRequest fence = await next.ReceivedAsync("fence");
            Assert.AreEqual("server_info,fence", next.Commands);
            CollectionAssert.DoesNotContain(log.Items.ToArray(), "Connected");

            await next.AnswerAsync(fence);
            await log.WaitAsync(entry => entry == "Connected");
            await next.ReceivedAsync("ping");
            await connection.Disconnect();
        }

        [TestMethod]
        public async Task TestUReusedId_OverTwoSockets()
        {
            TaskCompletionSource letGo = NewGate();
            using ScriptedNode node = new ScriptedNode { LettingGo = letGo.Task };
            using ScriptedNode other = new ScriptedNode();
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            await Within(connection.Connect(CancellationToken.None));
            Dictionary<string, object> command = Command("submit");
            Task first = connection.Request(command);
            NodeSession old = await node.SessionAsync(0);
            NodeRequest sent = await old.ReceivedAsync("submit");

            await Within(connection.ChangeServer(other.Url));
            Assert.IsInstanceOfType<ConnectionSupersededException>(await FailureOf(first));
            Task<XrplResponse<Dictionary<string, object>>> second = connection.Request(command);
            NodeSession next = await other.SessionAsync(0);
            NodeRequest again = await next.ReceivedAsync("submit");
            Assert.AreEqual(sent.Id, again.Id, "the test is about a request object that is used twice");

            // The old socket is closing, but the node has not let go of it and still sends.
            long dropped = connection.StaleSessionFramesDropped;
            await old.AnswerAsync(sent, "{\"from\":\"old\"}");
            await TestUReplacedSocket.WaitUntilAsync(() => connection.StaleSessionFramesDropped > dropped || second.IsCompleted);
            Assert.IsFalse(second.IsCompleted, "answered by a server the client has left");

            await next.AnswerAsync(again, "{\"from\":\"new\"}");
            Assert.AreEqual("new", (await Within(second)).Result["from"].ToString());
            letGo.SetResult();
            await connection.Disconnect();
        }

        [TestMethod]
        public async Task TestUSendFailure_AfterReuseOfId()
        {
            TaskCompletionSource reading = NewGate();
            using ScriptedNode node = new ScriptedNode { Reading = reading.Task };
            using ScriptedNode other = new ScriptedNode();
            Connection.ConnectionOptions options = Options();
            options.MaxRequestBytes = 0;
            AdmittingConnection connection = new AdmittingConnection(node.Url, step: null, options);
            await Within(connection.Connect(CancellationToken.None));

            // Larger than what the two ends of a connection buffer, and the node does not read.
            Dictionary<string, object> command = Command("submit");
            command["padding"] = new string('x', 64 * 1024 * 1024);
            using CancellationTokenSource givenUp = new CancellationTokenSource();
            PendingRequest? sent = null;
            Task first = connection.SendAsync(options =>
                sent = connection.requestManager.Prepare(command, options.RequestTimeout, givenUp.Token, null));
            givenUp.Cancel();
            Assert.IsInstanceOfType<OperationCanceledException>(await FailureOf(first));

            await Within(connection.ChangeServer(other.Url));
            command.Remove("padding");
            Task second = connection.Request(command);
            NodeSession next = await other.SessionAsync(0);
            NodeRequest again = await next.ReceivedAsync("submit");

            Assert.IsFalse(sent!.Written!.IsCompleted, "the write of the first request has to hang");
            (await node.SessionAsync(0)).Drop();
            await Within(sent.Written);
            Assert.IsFalse(second.IsCompleted, "rejected by the write of another request");
            await next.AnswerAsync(again);
            await Within(second);
            await connection.Disconnect();
        }

        /// <summary>
        /// The handler of <c>OnDisconnect</c> already sees a session that is over, so nothing it does or
        /// throws leaves the session half admitted.
        /// </summary>
        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestUCloseDuringAdmission(bool handlerThrows)
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut("server_info"));
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            TaskCompletionSource<SessionAdmission> verdict = new TaskCompletionSource<SessionAdmission>();
            TaskCompletionSource over = NewGate();
            ISessionRequests? requests = null;
            ConnectionSession? judged = null;
            connection.Step = (session, token) =>
            {
                if (requests is not null)
                {
                    return new ValueTask<SessionAdmission>(SessionAdmission.Accepted);
                }

                requests = session;
                judged = connection.NewestSession;
                token.Register(() => over.TrySetResult());
                return new ValueTask<SessionAdmission>(verdict.Task);
            };
            Observed<string> log = Record(connection);
            Observed<Exception> seen = new Observed<Exception>();
            Observed<string> atEntry = new Observed<string>();
            Observed<string> errors = RecordErrors(connection);
            connection.OnDisconnect += async (_, _) =>
            {
                atEntry.Add($"{judged!.IsEnded} {judged.Settled.IsCompleted} {connection.NewestSession == judged}");

                // The close waits for this handler, so nothing that comes after it can end the session.
                await Within(over.Task);
                verdict.TrySetResult(SessionAdmission.Accepted);
                seen.Add(await FailureOf(requests!.SendAsync("x", null, CancellationToken.None)));
                if (handlerThrows)
                {
                    throw new InvalidOperationException("handler");
                }
            };
            Task connect = connection.Connect(CancellationToken.None);
            NodeSession session = await node.SessionAsync(0);
            await session.CloseAsync(1001);

            Assert.IsInstanceOfType<DisconnectedException>(await seen.WaitAsync(_ => true));
            Assert.AreEqual("True True True", atEntry.Items[0], "ended, settled, and still the newest one");
            await Within(connect);
            await Within(connection.Request(Command("submit")));
            Assert.AreEqual(string.Empty, session.Commands);
            Assert.AreEqual("submit", (await node.SessionAsync(1)).Commands);
            CollectionAssert.DoesNotContain(log.Items.ToArray(), "ended:ConnectionLost");
            CollectionAssert.AreEqual(
                handlerThrows ? new[] { "disconnectHandlerError:handler" } : Array.Empty<string>(),
                errors.Items.ToArray());
            await connection.Disconnect();
        }

        /// <summary>A code after which the client does not reconnect, while the reconnect loop waits for the verdict.</summary>
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUPermanentCloseDuringAdmission_EndsTheLoop(bool handlerThrows)
        {
            using ScriptedNode node = new ScriptedNode((session, request) =>
                session.Index == 0 ? session.AnswerAsync(request, RightNetwork) : Task.CompletedTask);
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask);
            Observed<string> log = Record(connection);
            Observed<string> errors = RecordErrors(connection);
            TaskCompletionSource announced = NewGate();
            int closes = 0;
            connection.OnDisconnect += async (_, _) =>
            {
                if (Interlocked.Increment(ref closes) == 2)
                {
                    await announced.Task;
                    if (handlerThrows)
                    {
                        throw new InvalidOperationException("handler");
                    }
                }
            };
            await Within(connection.Connect(CancellationToken.None));
            await (await node.SessionAsync(0)).CloseAsync(1001);
            NodeSession next = await node.SessionAsync(1);
            await next.ReceivedAsync("server_info");
            Task waiting = connection.Request(Command("submit"));
            await log.WaitAsync(entry => entry == "RestoringConnection", occurrence: 2);

            // The handler keeps the announcement back, for longer than the loop would need to dial again.
            await next.CloseAsync(1002);
            await log.WaitAsync(entry => entry == "disconnect", occurrence: 2);
            await Task.Delay(200);
            Assert.AreEqual(2, node.Sessions.Items.Count, "dialled again after a close for good");
            announced.SetResult();

            Assert.IsInstanceOfType<ConnectionClosedPermanentlyException>(await FailureOf(waiting));
            await log.WaitAsync(entry => entry == "Disconnected/ClosedPermanently");
            Assert.AreEqual("Disconnected/ClosedPermanently", log.Items[^1]);

            // Reported before the announcement above: the close awaits one after the other.
            CollectionAssert.AreEqual(
                handlerThrows ? new[] { "disconnectHandlerError:handler" } : Array.Empty<string>(),
                errors.Items.ToArray());

            // The client is not stuck: the next call begins from the start.
            connection.Step = null;
            await Within(connection.Connect(CancellationToken.None));
            await connection.Disconnect();
        }

        /// <summary>
        /// Everything that is announced from the event on, with the final <c>Disconnect()</c>. The number in
        /// brackets is how many requests were pending when it came. <c>disconnect</c> is counted and has
        /// no place, except after a close, where it is the first.
        /// </summary>
        [TestMethod]
        [DataRow("close", "ended:ConnectionLost[0] RestoringConnection[0] RestoringConnection[0] connected[0] Connected[0] Disconnected/UserDisconnected[0] ended:UserDisconnected[0]", 2)]
        [DataRow("change server", "Connecting[1] ended:ServerChanged[0] connected[0] Connected[0] Disconnected/UserDisconnected[0] ended:UserDisconnected[0]", 1)]
        [DataRow("ping timeout", "RestoringConnection[1] ended:ConnectionLost[0] connected[0] Connected[0] Disconnected/UserDisconnected[0] ended:UserDisconnected[0]", 1)]
        [DataRow("connect over a dead socket", "Connecting[0] ended:ConnectionLost[0] connected[0] Connected[0] Disconnected/UserDisconnected[0] ended:UserDisconnected[0]", 1)]
        [DataRow("disconnect", "Disconnected/UserDisconnected[0] ended:UserDisconnected[0]", 1)]
        [DataRow("handler failed for the last time", "Disconnected/ConnectHandlerFailed[1] ended:UserDisconnected[0] Disconnected/UserDisconnected[0]", 1)]
        [DataRow("rejected", "Disconnected/Rejected[1] Disconnected/UserDisconnected[0]", 1)]
        public async Task TestUSessionEvents_Order(string way, string expected, int disconnects)
        {
            using ScriptedNode node = new ScriptedNode((session, request) =>
                request.Command == "hang" || (session.Index == 0 && request.Command == "ping")
                    ? Task.CompletedTask
                    : session.AnswerAsync(request));
            TaskCompletionSource handshake = NewGate();
            node.Handshake = number => number == 0 || way != "close" ? Task.CompletedTask : handshake.Task;
            Connection.ConnectionOptions options = Options();
            options.MaxReconnectAttempts = 1;
            if (way == "ping timeout")
            {
                options.UseCustomPing = true;
                options.HealthCheckInterval = TimeSpan.FromMilliseconds(10);
            }

            BusyManager manager = new BusyManager();
            AdmittingConnection connection = new AdmittingConnection(node.Url, step: null, options) { requestManager = manager };
            TaskCompletionSource verdict = NewGate();
            TaskCompletionSource handler = NewGate();
            TaskCompletionSource closing = NewGate();
            if (way == "rejected")
            {
                connection.Step = async (session, token) =>
                {
                    _ = session.SendAsync("hang", null, CancellationToken.None);
                    await verdict.Task;
                    return SessionAdmission.Rejected(new WrongNetworkException());
                };
            }

            Observed<string> log = Record(connection, () => $"[{connection.requestManager.PendingCount}]");
            if (way == "handler failed for the last time")
            {
                connection.OnConnected += () => handler.Task;
            }

            // OnDisconnect comes from the close, which would announce the end of the session as well: the
            // last one is held back until the call that ended the session has announced it.
            int closes = 0;
            connection.OnDisconnect += (_, _) => Interlocked.Increment(ref closes) == disconnects ? closing.Task : Task.CompletedTask;

            Task connect = connection.Connect(CancellationToken.None);
            _ = connect.ContinueWith(task => task.Exception, TaskScheduler.Default);
            NodeSession first = await node.SessionAsync(0);
            ConnectionSession opened = connection.NewestSession;
            if (way is not ("rejected" or "handler failed for the last time"))
            {
                await Within(connect);
                await log.WaitAsync(entry => entry.StartsWith("Connected", StringComparison.Ordinal));
            }

            Task? pending = null;
            if (way != "rejected")
            {
                pending = connection.Request(Command("hang"));
                _ = pending.ContinueWith(task => task.Exception, TaskScheduler.Default);
            }

            await first.ReceivedAsync("hang");
            if (way == "handler failed for the last time")
            {
                await log.WaitAsync(entry => entry.StartsWith("connected", StringComparison.Ordinal));
            }

            int from = log.Items.Count;
            switch (way)
            {
                case "close":
                    await first.CloseAsync(1001);

                    // From the close and from the loop, side by side; the next session comes after both.
                    await log.WaitAsync(entry => entry.StartsWith("Restoring", StringComparison.Ordinal), occurrence: 2, from: from);
                    handshake.SetResult();
                    break;
                case "ping timeout":
                    // The next session starts its health checks after its admission.
                    connection.Step = (_, _) =>
                    {
                        options.InactivityTimeout = Observed<string>.Limit * 3;
                        return new ValueTask<SessionAdmission>(SessionAdmission.Accepted);
                    };
                    options.InactivityTimeout = TimeSpan.FromMilliseconds(1);
                    break;
                case "change server":
                    await Within(connection.ChangeServer(node.Url));
                    break;
                case "connect over a dead socket":
                    // The receive loop is kept busy, so the socket is dead and nobody has noticed.
                    manager.Armed = true;
                    await first.SendAsync("{\"id\":\"x\",\"status\":\"success\"}");
                    await Within(manager.Reached.Task);
                    ((ClientWebSocket)typeof(WebSocketClient)
                        .GetField("_ws", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(connection.ws)!).Abort();
                    await Within(connection.Connect(CancellationToken.None));
                    break;
                case "disconnect":
                    await Within(connection.Disconnect());
                    break;
                case "handler failed for the last time":
                    handler.SetException(new InvalidOperationException("handler"));
                    break;
                case "rejected":
                    verdict.SetResult();
                    break;
            }

            string[] events = expected.Split(' ');
            string before = way == "disconnect" ? events[^1] : events[^(events[^1].StartsWith("ended", StringComparison.Ordinal) ? 3 : 2)];
            await log.WaitAsync(entry => entry == before, from: from);
            ConnectionSession last = connection.NewestSession;
            WebSocketClient[] sockets = { opened.Socket, last.Socket };
            await Within(connection.Disconnect());
            await log.WaitAsync(entry => entry == events[^1], from: from);
            await log.WaitAsync(IsDisconnect, occurrence: disconnects, from: from);
            closing.SetResult();
            manager.Release.TrySetResult();

            // Nothing of either connection is left to announce anything: what followed the opening is done,
            // and so are the receive loops, which wait for the callbacks of the close.
            await Within(Task.WhenAll(opened.Opening, last.Opening));
            foreach (WebSocketClient socket in sockets)
            {
                await Within(socket.DisconnectAsync());
            }

            string[] order = log.Items.Skip(from).ToArray();
            CollectionAssert.AreEqual(events, order.Where(entry => !IsDisconnect(entry)).ToArray(), string.Join(" ", order));
            Assert.AreEqual(disconnects, order.Count(IsDisconnect), string.Join(" ", order));
            if (way == "close")
            {
                Assert.IsTrue(IsDisconnect(order[0]), string.Join(" ", order));
            }

            static bool IsDisconnect(string entry) => entry.StartsWith("disconnect", StringComparison.Ordinal);
        }

        [TestMethod]
        [DataRow("retry")]
        [DataRow("close")]
        [DataRow("disconnect")]
        [DataRow("change server")]
        [DataRow("connect")]
        [DataRow("rejected")]
        public async Task TestUSessionNeverAdmitted_IsNotAnnounced(string way)
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut());
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            TaskCompletionSource<SessionAdmission> verdict = new TaskCompletionSource<SessionAdmission>();
            int steps = 0;
            TaskCompletionSource started = NewGate();
            connection.Step = (_, _) =>
            {
                started.TrySetResult();
                return Interlocked.Increment(ref steps) == 1
                    ? new ValueTask<SessionAdmission>(verdict.Task)
                    : new ValueTask<SessionAdmission>(SessionAdmission.Accepted);
            };
            Observed<string> log = Record(connection);
            Task connect = connection.Connect(CancellationToken.None);
            _ = connect.ContinueWith(task => task.Exception, TaskScheduler.Default);
            NodeSession first = await node.SessionAsync(0);

            // The node is done with the handshake before the client is.
            await Within(started.Task);
            switch (way)
            {
                case "retry":
                    verdict.SetResult(SessionAdmission.Retry("test"));
                    break;
                case "close":
                    await first.CloseAsync(1001);
                    break;
                case "disconnect":
                    await Within(connection.Disconnect());
                    break;
                case "change server":
                    await Within(connection.ChangeServer(node.Url));
                    break;
                case "connect":
                    await Within(connection.Connect(CancellationToken.None));
                    break;
                case "rejected":
                    verdict.SetResult(SessionAdmission.Rejected(new WrongNetworkException()));
                    break;
            }

            // The client cuts the first connection, and the next one is in use.
            if (way != "close")
            {
                await Within(first.Left.Task);
            }

            if (way is "disconnect" or "rejected")
            {
                await log.WaitAsync(entry => entry == "disconnect");
                await Within(connection.Connect(CancellationToken.None));
            }

            await log.WaitAsync(entry => entry == "Connected");
            await Within(connection.Request(Command("submit")));
            Assert.AreEqual("submit", (await node.SessionAsync(1)).Commands);
            Assert.AreEqual(1, log.Items.Count(entry => entry == "connected"), string.Join(" ", log.Items));
            Assert.IsFalse(log.Items.Any(entry => entry.StartsWith("ended", StringComparison.Ordinal)), string.Join(" ", log.Items));
            await connection.Disconnect();
        }

        /// <summary>
        /// A request that waits behind a long write has not left the client when its session ends. Its
        /// caller is told that it failed, so it must not go out after all.
        /// </summary>
        [TestMethod]
        public async Task TestUQueuedRequest_IsNotWrittenAfterTheEnd()
        {
            TaskCompletionSource reading = NewGate();
            using ScriptedNode node = new ScriptedNode { Reading = reading.Task };
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            TaskCompletionSource handler = NewGate();
            int handled = 0;
            connection.OnConnected += () => Interlocked.Increment(ref handled) == 1 ? handler.Task : Task.CompletedTask;
            TaskCompletionSource busy = NewGate();
            TaskCompletionSource release = NewGate();
            connection.OnStream = () =>
            {
                busy.TrySetResult();
                return release.Task;
            };
            await Within(connection.Connect(CancellationToken.None));
            NodeSession session = await node.SessionAsync(0);

            // The end of the session waits for this one before it closes the socket.
            await session.SendAsync("{\"type\":\"test\"}");
            await Within(busy.Task);

            // More than the two ends of a connection buffer.
            Dictionary<string, object> large = Command("large");
            large["padding"] = new string('x', 990_000);
            for (int i = 0; i < 60; i++)
            {
                large.Remove("id");
                _ = connection.Request(large).ContinueWith(task => task.Exception, TaskScheduler.Default);
            }

            Task submit = connection.Request(Command("submit"));
            Task probe = connection.ws.SendMessageAsync(Encoding.UTF8.GetBytes("{\"command\":\"probe\",\"id\":\"p\"}"));
            Assert.IsFalse(probe.IsCompleted, "the writes have to queue up");
            handler.SetException(new InvalidOperationException("handler"));
            Assert.IsInstanceOfType<ConnectionSupersededException>(await FailureOf(submit));

            reading.SetResult();
            await Within(Task.WhenAny(probe));
            release.SetResult();
            await Within(session.Left.Task);
            Assert.IsFalse(session.Requests.Items.Any(request => request.Command == "submit"), "written after its caller was told that it failed");
            await connection.Disconnect();
        }

        /// <summary>
        /// The close of a session has decided to reject the requests, and before it does the next session
        /// asks its node.
        /// </summary>
        [TestMethod]
        public async Task TestULateClose_LeavesTheNextSessionAlone()
        {
            using ScriptedNode node = new ScriptedNode((session, request) =>
                session.Index == 0 ? session.AnswerAsync(request, RightNetwork) : Task.CompletedTask);
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask);
            Observed<string> log = Record(connection);
            await Within(connection.Connect(CancellationToken.None));
            await (await node.SessionAsync(0)).CloseAsync(1001);
            NodeSession lost = await node.SessionAsync(1);
            await lost.ReceivedAsync("server_info");
            await AttemptIsOver(connection);
            NodeRequest? question = null;
            connection.OnNextUseOfRequestsIn("RejectRequestsOf", () =>
                RunElsewhere(async () => question = await (await node.SessionAsync(2)).ReceivedAsync("server_info")));

            await lost.CloseAsync(1001);

            NodeSession next = await node.SessionAsync(2);
            await next.ReceivedAsync("server_info");

            // Raised after the close has rejected what it rejects.
            await log.WaitAsync(entry => entry == "disconnect", occurrence: 2);
            await next.AnswerAsync(question!, RightNetwork);
            await Within(connection.WaitForConnectionAsync());
            Assert.AreEqual(3, node.Sessions.Items.Count);
            await connection.Disconnect();
        }

        /// <summary>
        /// The close is still busy when the next session is refused, which moves the connection on. The
        /// request has no timeout, so nobody else would ever complete it.
        /// </summary>
        [TestMethod]
        public async Task TestULateClose_CompletesItsOwnRequests()
        {
            using ScriptedNode node = new ScriptedNode((session, request) => (session.Index, request.Command) switch
            {
                (0, _) => session.AnswerAsync(request, RightNetwork),
                (2, "server_info") => session.AnswerAsync(request, WrongNetwork),
                _ => Task.CompletedTask,
            });
            Connection.ConnectionOptions options = Options();
            options.RequestTimeout = Timeout.InfiniteTimeSpan;
            AdmittingConnection connection = new AdmittingConnection(node.Url, step: null, options);
            List<Task> left = new List<Task>();
            connection.Step = (session, token) =>
            {
                left.Add(session.SendAsync("left behind", null, CancellationToken.None));
                return Ask(session, token);
            };
            Observed<string> log = Record(connection);
            await Within(connection.Connect(CancellationToken.None));
            await (await node.SessionAsync(0)).CloseAsync(1001);
            NodeSession lost = await node.SessionAsync(1);
            await lost.ReceivedAsync("server_info");
            await AttemptIsOver(connection);
            connection.OnNextUseOfRequestsIn("RejectRequestsOf", () =>
                RunElsewhere(() => log.WaitAsync(entry => entry == "Disconnected/Rejected")));

            await lost.CloseAsync(1001);

            Assert.IsInstanceOfType<DisconnectedException>(await FailureOf(left[1]));
            await connection.Disconnect();
        }

        /// <summary>
        /// The close is about to reject its requests, and meanwhile the next session is in use. A request that
        /// an application has registered itself is bound to no session. It belongs to the one that was there
        /// when it was registered.
        /// </summary>
        [TestMethod]
        public async Task TestULateClose_KnowsItsUnboundRequests()
        {
            using ScriptedNode node = new ScriptedNode((session, request) =>
                session.Index != 1 ? session.AnswerAsync(request, RightNetwork) : Task.CompletedTask);
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask);
            TaskCompletionSource release = NewGate();
            Observed<string> log = Record(connection);
            await Within(connection.Connect(CancellationToken.None));
            await (await node.SessionAsync(0)).CloseAsync(1001);
            NodeSession lost = await node.SessionAsync(1);
            await lost.ReceivedAsync("server_info");
            await AttemptIsOver(connection);
            connection.OnNextUseOfRequestsIn("RejectRequestsOf", () => RunElsewhere(() => release.Task));
            RequestManager.XrplRequest older = connection.requestManager.CreateRequest(Command("older"), Timeout.InfiniteTimeSpan);

            await lost.CloseAsync(1001);
            await Within(connection.WaitForConnectionAsync());
            Assert.IsFalse(older.Promise.IsCompleted, "the close was to be held back");
            RequestManager.XrplRequest own = connection.requestManager.CreateRequest(Command("own"), Timeout.InfiniteTimeSpan);
            release.SetResult();

            // Raised after the close has rejected what it rejects.
            await log.WaitAsync(entry => entry == "disconnect", occurrence: 2);
            Assert.IsInstanceOfType<DisconnectedException>(await FailureOf(older.Promise));
            connection.requestManager.HandleResponse(Answer(own.Id.ToString(), "{}"));
            await Within(own.Promise);
            await connection.Disconnect();
        }

        /// <summary>The same for a session that ends because its <c>OnConnected</c> handler failed.</summary>
        [TestMethod]
        public async Task TestUFailedHandler_KnowsItsUnboundRequests()
        {
            using ScriptedNode node = new ScriptedNode();
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            TaskCompletionSource handler = NewGate();
            int handled = 0;
            connection.OnConnected += () => Interlocked.Increment(ref handled) == 1 ? handler.Task : Task.CompletedTask;
            await Within(connection.Connect(CancellationToken.None));
            ConnectionSession failed = connection.NewestSession;
            RequestManager.XrplRequest older = connection.requestManager.CreateRequest(Command("older"), Timeout.InfiniteTimeSpan);
            RequestManager.XrplRequest? later = null;

            // The session is over by then, and its requests are about to be rejected.
            connection.OnNextUseOfRequestsIn(
                "RejectRequestsOf",
                () => later = connection.requestManager.CreateRequest(Command("later"), Timeout.InfiniteTimeSpan));
            handler.SetException(new InvalidOperationException("handler"));

            Assert.IsInstanceOfType<ConnectionSupersededException>(await FailureOf(older.Promise));
            await Within(failed.Opening);
            connection.requestManager.HandleResponse(Answer(later!.Id.ToString(), "{}"));
            await Within(later.Promise);
            await connection.Disconnect();
        }

        /// <summary>The attempts are used up, and no session comes any more.</summary>
        [TestMethod]
        public async Task TestUReconnectExhausted_EndsAwaitConnection()
        {
            using ScriptedNode node = new ScriptedNode((session, request) => session.FailAsync(request, "slowDown"));
            Connection.ConnectionOptions options = Options();
            options.MaxReconnectAttempts = 1;
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask, options);
            Task waiter = connection.connectionManager.AwaitConnection();

            Assert.IsInstanceOfType<ReconnectExhaustedException>(await FailureOf(connection.Connect(CancellationToken.None)));
            Assert.IsInstanceOfType<ReconnectExhaustedException>(await FailureOf(waiter));
        }

        /// <summary>
        /// Registered while the handler of <c>OnConnected</c> runs, so the admission has not released it, and
        /// no session comes after this one.
        /// </summary>
        [TestMethod]
        public async Task TestUCloseForGood_EndsAwaitConnection()
        {
            using ScriptedNode node = new ScriptedNode();
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            TaskCompletionSource handler = NewGate();
            connection.OnConnected += () => handler.Task;
            await Within(connection.Connect(CancellationToken.None));
            Task waiter = connection.connectionManager.AwaitConnection();

            await (await node.SessionAsync(0)).CloseAsync(1002);

            Assert.IsInstanceOfType<ConnectionClosedPermanentlyException>(await FailureOf(waiter));
            handler.SetException(new InvalidOperationException("handler"));
            await connection.Disconnect();
        }

        /// <summary>
        /// A change of the server right after the request has looked at a refused connection. The two
        /// threads really race here, so it is done many times; what the request has seen does not
        /// depend on who wins.
        /// </summary>
        [TestMethod]
        public async Task TestURejected_RequestThatLooksBeforeTheChange()
        {
            WrongNetworkException wrong = new WrongNetworkException();
            using ScriptedNode node = new ScriptedNode(AnswerAllBut());
            bool refuse = true;
            AdmittingConnection connection = new AdmittingConnection(node.Url, (_, _) => new ValueTask<SessionAdmission>(
                Volatile.Read(ref refuse) ? SessionAdmission.Rejected(wrong) : SessionAdmission.Accepted));

            for (int i = 0; i < 200; i++)
            {
                Volatile.Write(ref refuse, true);
                Assert.AreSame(wrong, await FailureOf(connection.ChangeServer(node.Url)));
                Volatile.Write(ref refuse, false);

                bool looking = false;
                Task change = Task.Factory.StartNew(
                    () =>
                    {
                        SpinWait.SpinUntil(() => Volatile.Read(ref looking));
                        return connection.ChangeServer(node.Url);
                    },
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default).Unwrap();
                connection.OnNextLookAtTheSocket(() =>
                {
                    // Under the lock: the other thread is waiting for it when this one goes on.
                    Volatile.Write(ref looking, true);
                    Thread.SpinWait(500 + (i * 50));
                });
                Task request = connection.Request(Command("submit"));

                Assert.AreSame(wrong, await FailureOf(request), $"round {i}");
                await Within(change);
            }

            await connection.Disconnect();
        }

        /// <summary>
        /// The session ends after its admission and before the event. A subscription that a handler
        /// made then would be lost without a word: the end has been announced already.
        /// </summary>
        [TestMethod]
        public async Task TestUEndRightAfterAdmission_RaisesNoOnConnected()
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut());
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            Observed<string> log = Record(connection);
            connection.OnNextUseOfWaitersIn("OnceOpen", () => RunElsewhere(() => connection.Disconnect()));

            await FailureOf(connection.Connect(CancellationToken.None));

            await log.WaitAsync(entry => entry == "disconnect");
            CollectionAssert.DoesNotContain(log.Items.ToArray(), "connected");
            CollectionAssert.Contains(log.Items.ToArray(), "ended:UserDisconnected");
        }

        /// <summary>The handler of a session that was lost fails while the next one waits for its verdict.</summary>
        [TestMethod]
        public async Task TestULateHandlerFailure_LeavesTheNextWaitersAlone()
        {
            using ScriptedNode node = new ScriptedNode((session, request) =>
                session.Index == 0 ? session.AnswerAsync(request, RightNetwork) : Task.CompletedTask);
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask);
            TaskCompletionSource handler = NewGate();
            int handled = 0;
            connection.OnConnected += () => Interlocked.Increment(ref handled) == 1 ? handler.Task : Task.CompletedTask;
            await Within(connection.Connect(CancellationToken.None));
            ConnectionSession lost = connection.NewestSession;
            await (await node.SessionAsync(0)).CloseAsync(1001);
            NodeSession next = await node.SessionAsync(1);
            NodeRequest question = await next.ReceivedAsync("server_info");
            Task waiter = connection.connectionManager.AwaitConnection();

            handler.SetException(new InvalidOperationException("handler"));
            await Within(lost.Opening);

            await next.AnswerAsync(question, RightNetwork);
            await Within(waiter);
            await connection.Disconnect();
        }

        /// <summary>What a library needs that has read something about the node and sends because of it.</summary>
        [TestMethod]
        public async Task TestUSendOnOneSession()
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut());
            AdmittingConnection connection = new AdmittingConnection(node.Url);
            TaskCompletionSource<SessionAdmission> verdict = new TaskCompletionSource<SessionAdmission>();
            connection.Step = (_, _) => new ValueTask<SessionAdmission>(verdict.Task);
            Task connect = connection.Connect(CancellationToken.None);
            await node.SessionAsync(0);
            long first = connection.ActiveSessionId!.Value;
            Assert.IsInstanceOfType<DisconnectedException>(await FailureOf(SendAsync(first, "early")), "not admitted yet");

            verdict.SetResult(SessionAdmission.Accepted);
            await Within(connect);
            await Within(SendAsync(first, "a"));

            await Within(connection.ChangeServer(node.Url));
            bool prepared = false;
            Assert.IsInstanceOfType<DisconnectedException>(await FailureOf(connection.SendOnAsync(first, _ =>
            {
                prepared = true;
                throw new InvalidOperationException("prepared for a session that is over");
            })));
            Assert.IsFalse(prepared);
            await Within(SendAsync(connection.ActiveSessionId!.Value, "b"));
            Assert.AreEqual("a", (await node.SessionAsync(0)).Commands);
            Assert.AreEqual("b", (await node.SessionAsync(1)).Commands);
            await connection.Disconnect();

            Task<object> SendAsync(long session, string command) => connection.SendOnAsync(
                session,
                options => connection.requestManager.Prepare(Command(command), options.RequestTimeout, CancellationToken.None, null));
        }

        /// <summary>
        /// The connection for the XRP Ledger: the first message of the node is passed on at once, before the
        /// client has asked for anything and while the handler of <c>OnConnected</c> is still busy.
        /// </summary>
        [TestMethod]
        public async Task TestUDefault_DispatchesTheFirstFrame()
        {
            using ScriptedNode node = new ScriptedNode();
            Connection connection = new Connection(node.Url, Options());
            TaskCompletionSource handler = NewGate();
            connection.OnConnected += () => handler.Task;
            Observed<string> seen = RecordNodeData(connection);
            Task connect = connection.Connect(CancellationToken.None);
            NodeSession session = await node.SessionAsync(0);

            await session.SendAsync(Ledger(1));
            await session.SendAsync("{\"type\":\"new\",\"warning\":\"load\"}");
            await session.SendAsync("{\"type\":\"error\",\"error\":\"slowDown\"}");
            await session.SendAsync("{\"type\":\"cut");

            await seen.WaitAsync(entry => entry.StartsWith("error:badMessage", StringComparison.Ordinal));
            CollectionAssert.AreEqual(
                new[] { "ledger:1", "warning:load", "slowDown:" }, seen.Items.Take(3).ToArray(), string.Join(" ", seen.Items));
            Assert.AreEqual(0, connection.FallbackDispatchedStreamMessages);
            handler.SetResult();
            await Within(connect);
            await connection.Disconnect();
        }

        /// <summary>
        /// The connection for the XRP Ledger, after each code a server can close with. The client comes back
        /// after 1000 as well, as it did in 11.32.1.
        /// </summary>
        [TestMethod]
        [DataRow(1000, true)]
        [DataRow(1001, true)]
        [DataRow(1002, false)]
        [DataRow(1003, false)]
        [DataRow(1007, false)]
        [DataRow(1008, true)]
        [DataRow(1009, true)]
        [DataRow(1010, false)]
        [DataRow(1011, true)]
        [DataRow(1012, true)]
        [DataRow(1013, true)]
        [DataRow(4000, true)]
        public async Task TestUDefault_ReconnectsAfterClose(int code, bool reconnects)
        {
            using ScriptedNode node = new ScriptedNode(AnswerAllBut());
            Connection connection = new Connection(node.Url, Options());
            Observed<string> log = Record(connection);
            Observed<int?> codes = new Observed<int?>();
            connection.OnDisconnect += (closedWith, _) =>
            {
                codes.Add(closedWith);
                return Task.CompletedTask;
            };
            await Within(connection.Connect(CancellationToken.None));
            await log.WaitAsync(entry => entry == "Connected");

            await (await node.SessionAsync(0)).CloseAsync(code);

            await log.WaitAsync(entry => entry == (reconnects ? "RestoringConnection" : "Disconnected/ClosedPermanently"));
            Console.WriteLine($"{code} arrives as {await codes.WaitAsync(_ => true)}");
            if (reconnects)
            {
                await log.WaitAsync(entry => entry == "Connected", occurrence: 2);
                await Within(connection.Request(Command("a")));
                Assert.AreEqual("a", (await node.SessionAsync(1)).Commands);
            }
            else
            {
                // Longer than any delay before an attempt.
                await Task.Delay(100);
                Assert.AreEqual(1, node.Sessions.Items.Count);
                Assert.IsInstanceOfType<ConnectionClosedPermanentlyException>(await FailureOf(connection.Request(Command("a"))));
            }

            await connection.Disconnect();
        }

        /// <summary>
        /// Before the verdict only the answers to the step's own requests count. What else came is not kept
        /// for later either.
        /// </summary>
        [TestMethod]
        public async Task TestUFramesBeforeAdmission_AreDropped()
        {
            using ScriptedNode node = new ScriptedNode();
            AdmittingConnection connection = new AdmittingConnection(node.Url, AskWithFence);
            Observed<string> seen = RecordNodeData(connection);
            Task connect = connection.Connect(CancellationToken.None);
            NodeSession session = await node.SessionAsync(0);
            NodeRequest question = await session.ReceivedAsync("server_info");
            RequestManager.XrplRequest unbound = connection.requestManager.CreateRequest(Command("own"), Timeout.InfiniteTimeSpan);
            string[] early =
            {
                Ledger(1),
                "{\"type\":\"new\",\"warning\":\"load\",\"warnings\":[{\"id\":1,\"message\":\"m\"}]}",
                "{\"type\":\"error\",\"error\":\"slowDown\"}",
                "{\"type\":\"cut",
                "{\"id\":\"cut\",\"status\":",
                "{\"id\":\"unknown\",\"status\":\"success\",\"warning\":\"load\",\"result\":{}}",
                Encoding.UTF8.GetString(Answer(unbound.Id.ToString(), "{\"early\":true}")),
            };

            foreach (string frame in early)
            {
                await session.SendAsync(frame);
            }

            // An answer the step waits for counts, and the warning in it is one more thing the node says.
            await session.SendAsync(
                $"{{\"id\":\"{question.Id}\",\"status\":\"success\",\"type\":\"response\",\"warning\":\"load\",\"result\":{RightNetwork}}}");
            NodeRequest fence = await session.ReceivedAsync("fence");
            foreach (string frame in early)
            {
                await session.SendAsync(frame);
            }

            await session.AnswerAsync(fence);
            await Within(connect);
            Assert.IsFalse(unbound.Promise.IsCompleted, "answered by a node that was not admitted");

            // From here on everything is passed on, and nothing from before comes with it.
            await session.SendAsync(Ledger(2));
            await session.SendAsync(early[^1]);
            await Within(unbound.Promise);
            await seen.WaitAsync(entry => entry == "ledger:2");

            // The bad frames and the warnings are reported on tasks of their own.
            await Task.Delay(100);
            CollectionAssert.AreEqual(new[] { "ledger:2" }, seen.Items.ToArray(), string.Join(" ", seen.Items));
            CollectionAssert.AreEqual(new[] { $"stream:{Ledger(2)}" }, connection.Dispatched.Items.ToArray());
            Assert.AreEqual(2 * early.Length, connection.IgnoredFrames);
            await connection.Disconnect();
        }

        /// <summary>
        /// A node that talks but does not answer looks silent from outside. The report of the timeout says that
        /// something came, for this session alone, and not what.
        /// </summary>
        [TestMethod]
        public async Task TestUTimeoutOfTheStep_CountsTheIgnoredFrames()
        {
            using ScriptedNode node = new ScriptedNode(async (session, _) =>
            {
                for (int i = 0; i < 2 - session.Index; i++)
                {
                    await session.SendAsync("{\"type\":\"new\",\"text\":\"secret\"}");
                }
            });
            Connection.ConnectionOptions options = Options();
            options.MaxReconnectAttempts = 1;
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask, options) { AdmissionTimeout = TimeSpan.FromSeconds(1) };
            Observed<string> messages = new Observed<string>();
            connection.OnConnectionStatus += info => messages.Add(info.Message);

            Assert.IsInstanceOfType<ReconnectExhaustedException>(await FailureOf(connection.Connect(CancellationToken.None)));

            string[] reports = messages.Items.Where(text => text.Contains("no verdict", StringComparison.Ordinal)).ToArray();
            Assert.AreEqual(2, reports.Length, string.Join(" | ", messages.Items));
            StringAssert.Contains(reports[0], "(ignored messages: 2)");
            StringAssert.Contains(reports[1], "(ignored messages: 1)");
            Assert.IsFalse(messages.Items.Any(text => text.Contains("secret", StringComparison.Ordinal)));
        }

        /// <summary>
        /// A session can end without a verdict, and its socket still delivers while it closes.
        /// </summary>
        [TestMethod]
        public async Task TestUFramesOfASessionThatEndedWithoutVerdict_AreDropped()
        {
            TaskCompletionSource lettingGo = NewGate();
            using ScriptedNode node = new ScriptedNode(AnswerAllBut("server_info")) { LettingGo = lettingGo.Task };
            using ScriptedNode next = new ScriptedNode((session, request) => session.AnswerAsync(request, RightNetwork));
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask);
            Observed<string> seen = RecordNodeData(connection);
            Task connect = connection.Connect(CancellationToken.None);
            _ = connect.ContinueWith(task => task.Exception, TaskScheduler.Default);
            NodeSession session = await node.SessionAsync(0);
            await session.ReceivedAsync("server_info");

            // An attempt that is overtaken cuts its socket.
            await AttemptIsOver(connection);
            await Within(connection.ChangeServer(next.Url));
            await Within(session.Left.Task);
            await session.SendAsync("{\"id\":\"cut\",\"status\":");
            await session.SendAsync(Ledger(1));
            await TestUReplacedSocket.WaitUntilAsync(() => connection.IgnoredFrames == 2);

            await (await next.SessionAsync(0)).SendAsync(Ledger(2));
            await seen.WaitAsync(entry => entry == "ledger:2");
            await Task.Delay(100);
            CollectionAssert.AreEqual(new[] { "ledger:2" }, seen.Items.ToArray(), string.Join(" ", seen.Items));
            lettingGo.SetResult();
            await connection.Disconnect();
        }

        /// <summary>
        /// Somebody puts his own socket into the field during the handshake. The one of the client opens too
        /// late and is asked nothing. The connection for the XRP Ledger passes its messages on; a library that
        /// admits its sessions must not.
        /// </summary>
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUFrameOfASocketThatOpenedTooLate(bool admits)
        {
            using ScriptedNode node = new ScriptedNode();
            using ScriptedNode other = new ScriptedNode();
            TaskCompletionSource reached = NewGate();
            TaskCompletionSource handshake = NewGate();
            node.Handshake = _ =>
            {
                reached.TrySetResult();
                return handshake.Task;
            };
            int asked = 0;
            AdmittingConnection? admitting = admits
                ? new AdmittingConnection(node.Url, (_, _) =>
                {
                    asked++;
                    return new ValueTask<SessionAdmission>(SessionAdmission.Accepted);
                })
                : null;
            Connection connection = admitting ?? new Connection(node.Url, Options());
            Observed<string> seen = RecordNodeData(connection);
            using WebSocketClient own = await TestUReplacedSocket.OpenAsync(other.Url);
            Task connect = connection.Connect(CancellationToken.None);
            _ = connect.ContinueWith(task => task.Exception, TaskScheduler.Default);
            await Within(reached.Task);
            connection.ws = own;
            handshake.SetResult();

            await (await node.SessionAsync(0)).SendAsync(Ledger(1));

            if (admitting is null)
            {
                await seen.WaitAsync(entry => entry == "ledger:1");
            }
            else
            {
                await TestUReplacedSocket.WaitUntilAsync(() => admitting.IgnoredFrames == 1);
                Assert.AreEqual(0, asked);
                Assert.AreEqual(0, seen.Items.Count);
            }

            await connection.Disconnect();
        }

        /// <summary>An open socket is not enough, and neither is a socket that is not the client's.</summary>
        [TestMethod]
        public async Task TestUIsAdmitted_FollowsTheSession()
        {
            using ScriptedNode node = new ScriptedNode();
            using ScriptedNode other = new ScriptedNode();
            AdmittingConnection connection = new AdmittingConnection(node.Url, Ask);
            Observed<string> log = Record(connection);
            Observed<bool> atEvents = new Observed<bool>();
            connection.OnConnected += () => Note();
            connection.OnDisconnect += (_, _) => Note();
            Assert.IsFalse(connection.IsAdmitted);

            Task connect = connection.Connect(CancellationToken.None);
            NodeSession session = await node.SessionAsync(0);
            NodeRequest question = await session.ReceivedAsync("server_info");
            Assert.IsTrue(connection.IsConnected());
            Assert.IsFalse(connection.IsAdmitted, "the node has not answered");
            await session.AnswerAsync(question, RightNetwork);
            await Within(connect);
            Assert.IsTrue(connection.IsAdmitted);
            await log.WaitAsync(entry => entry == "Connected");

            WebSocketClient original = connection.ws;
            using (WebSocketClient own = await TestUReplacedSocket.OpenAsync(other.Url))
            {
                connection.ws = own;
                Assert.IsTrue(connection.IsConnected());
                Assert.IsFalse(connection.IsAdmitted, "nobody has asked that node");
                connection.ws = original;
            }

            Assert.IsTrue(connection.IsAdmitted);

            await session.CloseAsync(1001);
            NodeSession next = await node.SessionAsync(1);
            question = await next.ReceivedAsync("server_info");
            Assert.IsFalse(connection.IsAdmitted, "admitted because of the session before");
            await next.AnswerAsync(question, RightNetwork);
            await log.WaitAsync(entry => entry == "Connected", occurrence: 2);
            Assert.IsTrue(connection.IsAdmitted);

            await Within(connection.Disconnect());
            Assert.IsFalse(connection.IsAdmitted);
            CollectionAssert.AreEqual(new[] { true, false, true }, atEvents.Items.Take(3).ToArray());

            Task Note()
            {
                atEvents.Add(connection.IsAdmitted);
                return Task.CompletedTask;
            }
        }

        /// <summary>
        /// The node gets the question of the step before the client has begun to read. A close that comes
        /// that early is handled inside the attempt, and a test that holds it there holds up the next one.
        /// </summary>
        private static Task AttemptIsOver(LedgerConnection connection) =>
            TestUReplacedSocket.WaitUntilAsync(() => Field<SemaphoreSlim>(connection, "_connectLock").CurrentCount == 1);

        private static T Field<T>(LedgerConnection connection, string name) =>
            (T)typeof(LedgerConnection).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(connection)!;

        private static string Ledger(int index) => $"{{\"type\":\"ledgerClosed\",\"ledger_index\":{index}}}";

        /// <summary>Notes every event that carries what the node has said.</summary>
        private static Observed<string> RecordNodeData(Connection connection)
        {
            Observed<string> seen = new Observed<string>();
            connection.OnLedgerClosed += ledger => Add($"ledger:{ledger.LedgerIndex}");
            connection.OnWarning += (warning, _) => Add($"warning:{warning}");
            connection.OnServerWarning += (_, _) => Add("warnings");
            connection.OnError += (error, errorMessage, _, _) => Add($"{error}:{errorMessage}");
            return seen;

            Task Add(string entry)
            {
                seen.Add(entry);
                return Task.CompletedTask;
            }
        }

        private const string RightNetwork = "{\"info\":{\"network_id\":21338}}";

        private const string WrongNetwork = "{\"info\":{\"network_id\":21337}}";

        private static byte[] Answer(string id, string result) =>
            Encoding.UTF8.GetBytes($"{{\"id\":\"{id}\",\"status\":\"success\",\"type\":\"response\",\"result\":{result}}}");

        private static Func<NodeSession, NodeRequest, Task> Reply(string result) =>
            (session, request) => session.AnswerAsync(request, result);

        /// <summary>Answers both questions of <see cref="AskWithFence"/>.</summary>
        private static async Task AdmitAsync(NodeSession session)
        {
            await session.AnswerAsync(await session.ReceivedAsync("server_info"), RightNetwork);
            await session.AnswerAsync(await session.ReceivedAsync("fence"));
        }

        private static ValueTask<SessionAdmission> Ask(ISessionRequests session, CancellationToken cancellationToken) =>
            AskAsync(session, cancellationToken, new WrongNetworkException());

        private static async ValueTask<SessionAdmission> AskAsync(
            ISessionRequests session,
            CancellationToken cancellationToken,
            SessionRejectedException wrong)
        {
            JsonElement result = await session.SendAsync("server_info", null, cancellationToken);
            return result.GetProperty("info").GetProperty("network_id").GetInt32() == 21338
                ? SessionAdmission.Accepted
                : SessionAdmission.Rejected(wrong);
        }

        /// <summary>
        /// Sends one more message after the answer. Whatever went out on the socket before the verdict
        /// arrives before this one.
        /// </summary>
        private static async ValueTask<SessionAdmission> AskWithFence(ISessionRequests session, CancellationToken cancellationToken)
        {
            SessionAdmission verdict = await Ask(session, cancellationToken);
            await session.SendAsync("fence", null, cancellationToken);
            return verdict;
        }

        private static async Task<Exception> FailureOf(Task task)
        {
            try
            {
                await Within(task);
            }
            catch (Exception error)
            {
                return error;
            }

            throw new AssertFailedException("The task was expected to fail.");
        }

        /// <summary>Blocks the caller until <paramref name="action"/> is done on other threads.</summary>
        private static void RunElsewhere(Func<Task> action) =>
            Assert.IsTrue(Task.Run(action).Wait(Observed<string>.Limit), "blocked");

        // The delays are short because the tests wait for events; the limits are long for the same reason.
        private static Connection.ConnectionOptions Options() => new Connection.ConnectionOptions
        {
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(5),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(20),
            ConnectionAttemptTimeout = Observed<string>.Limit,

            // Longer than the tests wait: when this one expires, the client looks at the connection once
            // more and may report success, which would hide that nobody woke the caller.
            ConnectionAcquisitionTimeout = Observed<string>.Limit * 3,
            RequestTimeout = Observed<string>.Limit,
            UseCustomPing = false,
        };

        private static Dictionary<string, object> Command(string name) => new Dictionary<string, object> { ["command"] = name };

        private static TaskCompletionSource NewGate() =>
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        private static Task Within(Task task) => task.WaitAsync(Observed<string>.Limit);

        private static Task<T> Within<T>(Task<T> task) => task.WaitAsync(Observed<string>.Limit);

        private static Func<NodeSession, NodeRequest, Task> AnswerAllBut(params string[] silent) =>
            (session, request) => silent.Contains(request.Command) ? Task.CompletedTask : session.AnswerAsync(request);

        /// <summary>Notes every event of the connection that says something about its sessions.</summary>
        private static Observed<string> Record(Connection connection, Func<string>? note = null)
        {
            Observed<string> log = new Observed<string>();
            connection.OnConnectionStatus += info => Add(
                info.StopReason == ConnectionStopReason.None ? $"{info.ConnectionState}" : $"{info.ConnectionState}/{info.StopReason}");
            connection.OnConnected += () => Add("connected");
            connection.OnDisconnect += (_, _) => Add("disconnect");
            connection.OnSessionEnded += (reason, _) => Add($"ended:{reason}");
            return log;

            Task Add(string entry)
            {
                log.Add(entry + note?.Invoke());
                return Task.CompletedTask;
            }
        }

        /// <summary>Notes the code and the message of everything that is reported through <c>OnError</c>.</summary>
        private static Observed<string> RecordErrors(Connection connection)
        {
            Observed<string> errors = new Observed<string>();
            connection.OnError += (_, errorMessage, message, _) =>
            {
                errors.Add($"{errorMessage}:{message}");
                return Task.CompletedTask;
            };
            return errors;
        }

        /// <summary>The entries from <paramref name="from"/> on; the same one several times in a row counts once.</summary>
        private static string[] Order(Observed<string> log, int from = 0)
        {
            List<string> order = new List<string>();
            foreach (string entry in log.Items.Skip(from))
            {
                if (order.Count == 0 || order[^1] != entry)
                {
                    order.Add(entry);
                }
            }

            return order.ToArray();
        }

        private sealed class WrongNetworkException : SessionRejectedException
        {
            public WrongNetworkException() : base("wrong network")
            {
            }
        }

        private delegate ValueTask<SessionAdmission> AdmissionStep(ISessionRequests session, CancellationToken cancellationToken);

        /// <summary>A library whose admission step is given by the test.</summary>
        private sealed class AdmittingConnection : Connection
        {
            private Action? _onLook;
            private int _lookingThread;
            private (string Method, string Caller, Action Action)? _onLookFrom;
            private (string Method, Action Action)? _onRequests;
            private (string Method, Action Action)? _onWaiters;

            public AdmittingConnection(string server, AdmissionStep? step = null, ConnectionOptions? options = null)
                : base(server, options ?? Options())
            {
                Step = step;
            }

            /// <summary>Without one every session is admitted, as the transport does by default.</summary>
            public AdmissionStep? Step { get; set; }

            public TimeSpan AdmissionTimeout { get; set; } = Observed<string>.Limit;

            protected override TimeSpan CoreAdmissionTimeout => AdmissionTimeout;

            protected override ValueTask<SessionAdmission> CoreAdmitSessionAsync(
                ISessionRequests session,
                CancellationToken cancellationToken) =>
                Step is AdmissionStep step ? step(session, cancellationToken) : new ValueTask<SessionAdmission>(SessionAdmission.Accepted);

            /// <summary>
            /// The base class asks for the socket under its lock, which makes this a place where a test
            /// can step in between.
            /// </summary>
            protected override ref WebSocketClient CoreSocket
            {
                get
                {
                    if (_onLookFrom is { } from && IsCalledFrom(from.Method, from.Caller))
                    {
                        _onLookFrom = null;
                        from.Action();
                    }

                    if (_onLook is not null && _lookingThread == Environment.CurrentManagedThreadId)
                    {
                        Interlocked.Exchange(ref _onLook, null)?.Invoke();
                    }

                    return ref base.CoreSocket;
                }
            }

            /// <summary>Runs <paramref name="action"/> when this very thread asks for the socket next.</summary>
            public void OnNextLookAtTheSocket(Action action)
            {
                _lookingThread = Environment.CurrentManagedThreadId;
                _onLook = action;
            }

            /// <summary>
            /// Runs <paramref name="action"/> when <paramref name="method"/>, called directly by
            /// <paramref name="caller"/>, asks for the socket next.
            /// </summary>
            public void OnNextLookFrom(string method, string caller, Action action) => _onLookFrom = (method, caller, action);

            // An asynchronous method runs in a type that is named after it.
            private static bool IsCalledFrom(string method, string caller)
            {
                MethodBase?[] calls = new StackTrace().GetFrames().Select(frame => frame.GetMethod()).ToArray();
                int index = Array.FindIndex(calls, call => call?.Name == method);
                return index >= 0 && index + 1 < calls.Length &&
                       calls[index + 1]?.DeclaringType?.Name.Contains(caller, StringComparison.Ordinal) == true;
            }

            /// <summary>Handles the frames of the stream instead of the connection.</summary>
            public Func<Task>? OnStream { get; set; }

            /// <summary>What the base class handed over: <c>stream</c> or <c>warning</c>, and the text.</summary>
            public Observed<string> Dispatched { get; } = new Observed<string>();

            protected override Task CoreDispatchStreamAsync(byte[] frame)
            {
                Dispatched.Add($"stream:{Encoding.UTF8.GetString(frame)}");
                return OnStream is Func<Task> handle ? handle() : base.CoreDispatchStreamAsync(frame);
            }

            protected override Task CoreDispatchWarningsAsync(ResponseEnvelope envelope, byte[] frame)
            {
                Dispatched.Add($"warning:{Encoding.UTF8.GetString(frame)}");
                return base.CoreDispatchWarningsAsync(envelope, frame);
            }

            public Func<string?, string?>? DescribesCloseReason { get; init; }

            protected override string? CoreDescribeCloseReason(string? reason)
                => DescribesCloseReason is { } describe ? describe(reason) : base.CoreDescribeCloseReason(reason);

            // The connection for the XRP Ledger has no step and says no.
            protected override bool CoreIgnoresFramesBeforeAdmission => true;

            public long IgnoredFrames => CoreIgnoredFrames;

            public bool IsAdmitted => CoreIsAdmitted;

            // The base class asks for both every time, and in the methods named by the tests outside its
            // lock and right before it uses them.
            protected override LedgerRequestManager CoreRequests
            {
                get
                {
                    RunOnce(ref _onRequests);
                    return base.CoreRequests;
                }
            }

            protected override ConnectionManager CoreWaiters
            {
                get
                {
                    RunOnce(ref _onWaiters);
                    return base.CoreWaiters;
                }
            }

            /// <summary>Runs <paramref name="action"/> when <paramref name="method"/> asks for the table next.</summary>
            public void OnNextUseOfRequestsIn(string method, Action action) => _onRequests = (method, action);

            /// <summary>The same for the callers that wait.</summary>
            public void OnNextUseOfWaitersIn(string method, Action action) => _onWaiters = (method, action);

            private static void RunOnce(ref (string Method, Action Action)? armed)
            {
                if (armed is { } hook && Environment.StackTrace.Contains(hook.Method, StringComparison.Ordinal))
                {
                    armed = null;
                    hook.Action();
                }
            }

            public Task<object> SendAsync(Func<TransportOptions, PendingRequest> create) =>
                CoreSendAsync(create, policyOverride: null, CancellationToken.None);

            public Task<object> SendOnAsync(long sessionId, Func<TransportOptions, PendingRequest> create) =>
                CoreSendAsync(sessionId, create);
        }

        /// <summary>Stops the receive loop inside the next frame.</summary>
        private sealed class BusyManager : RequestManager
        {
            public volatile bool Armed;

            public TaskCompletionSource Reached { get; } = NewGate();

            public TaskCompletionSource Release { get; } = NewGate();

            protected override ResponseEnvelope CoreReadEnvelope(byte[] frame)
            {
                if (Armed && Reached.TrySetResult())
                {
                    Release.Task.Wait(Observed<string>.Limit);
                }

                return base.CoreReadEnvelope(frame);
            }
        }

        /// <summary>A thread that has other things to do: what is posted to it runs when it is released.</summary>
        private sealed class BusyThread : SynchronizationContext
        {
            private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _posted =
                new ConcurrentQueue<(SendOrPostCallback Callback, object? State)>();

            private int _released;

            public int Posted => _posted.Count;

            public override void Post(SendOrPostCallback d, object? state)
            {
                _posted.Enqueue((d, state));
                RunIfReleased();
            }

            /// <summary>Starts <paramref name="action"/> on this thread; what follows its waits is posted.</summary>
            public Task Start(Func<Task> action)
            {
                SynchronizationContext? before = Current;
                SetSynchronizationContext(this);
                try
                {
                    return action();
                }
                finally
                {
                    SetSynchronizationContext(before);
                }
            }

            public void Release()
            {
                Volatile.Write(ref _released, 1);
                RunIfReleased();
            }

            private void RunIfReleased()
            {
                while (Volatile.Read(ref _released) == 1 && _posted.TryDequeue(out (SendOrPostCallback Callback, object? State) next))
                {
                    next.Callback(next.State);
                }
            }
        }
    }
}
