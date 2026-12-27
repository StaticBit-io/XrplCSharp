#nullable enable
using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Core;

using Timer = System.Timers.Timer;

namespace Xrpl.Tests.ClientLib
{
    /// <summary>
    /// Races of the published transport: something that belongs to a connection which is over acts on the
    /// one that has taken its place.
    /// </summary>
    /// <remarks>The order is forced: a hook of the connection holds one side until the other has passed.</remarks>
    [TestClass]
    public class TestUTransportRaces
    {
        /// <summary>
        /// The <c>OnConnected</c> handler has failed for the last time, and while the client is about to give up the
        /// application moves it to another server. That connection used to be closed, and the client stayed down.
        /// </summary>
        [TestMethod]
        public async Task TestUGivingUpOnAHandler_LeavesTheNextServerAlone()
        {
            using ScriptedNode first = new ScriptedNode((session, request) => session.AnswerAsync(request));
            using ScriptedNode second = new ScriptedNode((session, request) => session.AnswerAsync(request));
            Connection.ConnectionOptions options = Options();
            options.MaxReconnectAttempts = 1;
            HookedConnection connection = new HookedConnection(first.Url, options);
            TaskCompletionSource handler = NewGate();
            int handled = 0;
            connection.OnConnected += () => Interlocked.Increment(ref handled) == 1 ? handler.Task : Task.CompletedTask;
            Observed<string> statuses = Statuses(connection);
            await Within(connection.Connect(CancellationToken.None));

            Task? switching = null;
            connection.OnNextUseOfRequestsIn("OnConnectHandlerFailedAsync", () =>
            {
                switching = Task.Run(() => connection.ChangeServer(second.Url));
                Assert.IsTrue(switching.Wait(Observed<string>.Limit), "the switch has to come through");
            });
            NodeSession left = await first.SessionAsync(0);
            handler.SetException(new InvalidOperationException("handler"));

            // The socket of the failed handler goes last of all, or with the switch.
            await Within(left.Left.Task);
            await statuses.WaitAsync(entry => entry == "Connected");
            await Within(connection.NewestSession.Opening);
            Assert.IsNotNull(switching, "the hook did not run");
            await Within(switching);
            // What the first one still does is done by the time a request has gone there and back.
            await Within(connection.Request(Command("a")));
            await Task.Delay(100);
            await Within(connection.Request(Command("b")));

            Assert.AreEqual(second.Url, connection.GetUrl());
            Assert.AreEqual("a,b", (await second.SessionAsync(0)).Commands);
            Assert.AreEqual(XrpConnectionState.Connected, connection.CurrentConnectionState);
            await connection.Disconnect();
        }

        /// <summary>
        /// The same from the status handler that is told so: the application answers "gave up" with another server.
        /// </summary>
        [TestMethod]
        public async Task TestUGivingUpOnAHandler_LeavesTheServerOfTheStatusHandlerAlone()
        {
            using ScriptedNode first = new ScriptedNode((session, request) => session.AnswerAsync(request));
            using ScriptedNode second = new ScriptedNode((session, request) => session.AnswerAsync(request));
            Connection.ConnectionOptions options = Options();
            options.MaxReconnectAttempts = 1;
            Connection connection = new Connection(first.Url, options);
            TaskCompletionSource handler = NewGate();
            int handled = 0;
            connection.OnConnected += () => Interlocked.Increment(ref handled) == 1 ? handler.Task : Task.CompletedTask;
            Task? switching = null;
            connection.OnConnectionStatus += info =>
            {
                if (info.StopReason != ConnectionStopReason.ConnectHandlerFailed || switching is not null)
                    return;
                // Through before the client goes on with giving up.
                switching = Task.Run(() => connection.ChangeServer(second.Url));
                switching.Wait(Observed<string>.Limit);
            };
            await Within(connection.Connect(CancellationToken.None));
            ConnectionSession failed = connection.NewestSession!;

            handler.SetException(new InvalidOperationException("handler"));
            // All that the client does about the failed handler.
            await Within(failed.Opening);

            Assert.IsNotNull(switching, "the client did not give up");
            await Within(switching);
            Assert.AreEqual(second.Url, connection.GetUrl());
            await Within(connection.Request(Command("a")));
            Assert.AreEqual("a", (await second.SessionAsync(0)).Commands);
            await Within(connection.NewestSession!.Opening);
            Assert.AreEqual(XrpConnectionState.Connected, connection.CurrentConnectionState);
            await connection.Disconnect();
        }

        /// <summary>
        /// The node closes the connection while the client announces that it gives up because of the handler. The client has said
        /// that it stops, so it stops; it used to dial again, after a dropped connection at once.
        /// </summary>
        [TestMethod]
        [DataRow("closed")]
        [DataRow("dropped")]
        public async Task TestUGivingUpOnAHandler_HoldsWhenTheNodeClosesMeanwhile(string way)
        {
            using ScriptedNode node = new ScriptedNode((session, request) => session.AnswerAsync(request));
            using ScriptedNode other = new ScriptedNode((session, request) => session.AnswerAsync(request));
            Connection.ConnectionOptions options = Options();
            options.MaxReconnectAttempts = 1;
            Connection connection = new Connection(node.Url, options);
            TaskCompletionSource handler = NewGate();
            int handled = 0;
            connection.OnConnected += () => Interlocked.Increment(ref handled) == 1 ? handler.Task : Task.CompletedTask;
            await Within(connection.Connect(CancellationToken.None));
            NodeSession session = await node.SessionAsync(0);
            ConnectionSession failed = connection.NewestSession!;
            bool? closed = null;
            connection.OnConnectionStatus += info =>
            {
                if (info.StopReason != ConnectionStopReason.ConnectHandlerFailed || closed is not null)
                    return;
                if (way == "closed")
                    session.CloseAsync(1001).GetAwaiter().GetResult();
                else
                    session.Drop();
                closed = failed.Ended.Wait(Observed<string>.Limit);
                // Time for a reconnect to get through before the client goes on with giving up.
                Task.WhenAny(node.SessionAsync(1), Task.Delay(TimeSpan.FromSeconds(1))).GetAwaiter().GetResult();
            };
            Observed<string> statuses = Statuses(connection);

            handler.SetException(new InvalidOperationException("handler"));
            await Within(failed.Opening);
            Assert.AreEqual(true, closed, "the close has to come before the client goes on");
            await Task.Delay(200);

            Assert.AreEqual(1, node.Sessions.Items.Count, string.Join(" ", statuses.Items));
            Assert.AreEqual("Disconnected/ConnectHandlerFailed", string.Join(" ", statuses.Items), "nothing after the end");
            Assert.AreEqual(XrpConnectionState.Disconnected, connection.CurrentConnectionState);
            Assert.AreEqual(ConnectionWaitOutcome.ConnectHandlerFailed, await connection.WaitForConnectionOutcomeAsync());
            await Assert.ThrowsExactlyAsync<ConnectHandlerFailedException>(() => Within(connection.Request(Command("a"))));

            await Within(connection.Connect(CancellationToken.None));
            await Within(connection.Request(Command("b")));
            await Within(connection.ChangeServer(other.Url));
            await Within(connection.Request(Command("c")));
            Assert.AreEqual("c", (await other.SessionAsync(0)).Commands);

            // An automatic reconnect works again too.
            (await other.SessionAsync(0)).Drop();
            await other.SessionAsync(1);
            await Within(connection.WaitForConnectionAsync());
            await connection.Disconnect();
        }

        /// <summary>
        /// The first attempt times out, and the caller who waits for it looks while the application is still being told so. The
        /// client dials again right after that, but the caller was told that no attempt was in progress.
        /// </summary>
        [TestMethod]
        [DataRow("Connect")]
        [DataRow("ChangeServer")]
        public async Task TestUFirstAttemptThatTimesOut_IsNotTheEndOfTheCall(string way)
        {
            TaskCompletionSource never = NewGate();
            using ScriptedNode node = new ScriptedNode((session, request) => session.AnswerAsync(request))
            {
                Handshake = number => number == 0 ? never.Task : Task.CompletedTask,
            };
            Connection.ConnectionOptions options = Options();
            options.ConnectionAttemptTimeout = TimeSpan.FromSeconds(1);
            Connection connection = new Connection(way == "Connect" ? node.Url : "ws://127.0.0.1:1/", options);
            TaskCompletionSource<Task> begun = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
            // Until the caller has looked: he is told at once, or he waits.
            connection.OnDisconnect += async (_, _) => await Task.WhenAny(await begun.Task, Task.Delay(500));

            Task call = way == "Connect" ? connection.Connect(CancellationToken.None) : connection.ChangeServer(node.Url);
            begun.SetResult(call);

            await Within(call);
            await Within(connection.Request(Command("a")));
            await Within(connection.Disconnect());
        }

        /// <summary>
        /// Nobody listens at the address, and the handler that is told so moves the client to another server and
        /// waits for it. The failed attempt used to hold the lock of the connection attempts until the handler
        /// returned, which waited for that lock: for ever, and no later attempt got through either.
        /// </summary>
        [TestMethod]
        [DataRow(false, DisplayName = "the first attempt")]
        [DataRow(true, DisplayName = "an attempt of the reconnect loop")]
        public async Task TestUFailedHandshake_LetsTheHandlerChangeTheServer(bool afterALoss)
        {
            using ScriptedNode good = new ScriptedNode((session, request) => session.AnswerAsync(request));
            ScriptedNode bad = new ScriptedNode((session, request) => session.AnswerAsync(request));
            Connection connection = new Connection(bad.Url, Options());
            if (!afterALoss)
                bad.Dispose();

            Observed<string> changed = new Observed<string>();
            int failures = 0;
            connection.OnDisconnect += async (code, _) =>
            {
                // The loss of the connection has a code; a handshake that failed has the one for "none".
                if (code != 1011 || Interlocked.Increment(ref failures) != 1)
                    return;
                await connection.ChangeServer(good.Url);
                changed.Add("changed");
            };

            Task connect = connection.Connect(CancellationToken.None);
            if (afterALoss)
            {
                await Within(connect);
                NodeSession session = await bad.SessionAsync(0);
                bad.Dispose();
                session.Drop();
            }

            await changed.WaitAsync(_ => true);
            await Within(connect);
            await Within(connection.Request(Command("a")));
            Assert.AreEqual("a", (await good.SessionAsync(0)).Commands);
            await Within(connection.Disconnect());
        }

        /// <summary>
        /// A call whose attempt was refused waits for the handler of the failure, and no longer than its
        /// <c>ConnectionAcquisitionTimeout</c> or its token. A handler that did not return used to hold it for ever.
        /// </summary>
        [TestMethod]
        [DataRow("Connect", false, DisplayName = "Connect, the timeout")]
        [DataRow("ChangeServer", false, DisplayName = "ChangeServer, the timeout")]
        [DataRow("Connect", true, DisplayName = "Connect, the token")]
        [DataRow("ChangeServer", true, DisplayName = "ChangeServer, the token")]
        public async Task TestUFailedHandshake_TheCallDoesNotWaitForTheHandlerForEver(string way, bool cancelled)
        {
            string url = RefusingUrl();
            Connection.ConnectionOptions options = Options();
            options.ConnectionAttemptTimeout = TimeSpan.FromSeconds(3);
            options.ConnectionAcquisitionTimeout = cancelled ? Observed<string>.Limit * 4 : TimeSpan.FromSeconds(3);
            Connection connection = new Connection(url, options);
            TaskCompletionSource release = NewGate();
            Observed<int> entered = new Observed<int>();
            connection.OnDisconnect += async (_, _) =>
            {
                entered.Add(1);
                await release.Task;
            };
            using CancellationTokenSource cancel = new CancellationTokenSource();

            Task call = way == "Connect" ? connection.Connect(cancel.Token) : connection.ChangeServer(url, cancellationToken: cancel.Token);
            await entered.WaitAsync(_ => true);
            if (cancelled)
            {
                cancel.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => Within(call));
            }
            else
            {
                System.TimeoutException error = await Assert.ThrowsExactlyAsync<System.TimeoutException>(() => Within(call));
                // Of the call, not of this test giving up on it.
                Assert.Contains("Connection was not established", error.Message);
            }

            // The handler is still at work, and the client does not dial again beside it.
            Assert.HasCount(1, entered.Items);
            release.SetResult();
            await entered.WaitAsync(_ => true, occurrence: 2);
            await Within(connection.Disconnect());
        }

        /// <summary>
        /// Any positive <c>ConnectionAcquisitionTimeout</c> is allowed, also one that is longer than a single wait of .NET
        /// can be. The wait for the handler of a refused handshake threw <see cref="ArgumentOutOfRangeException"/> for it, a
        /// handshake that was not refused included.
        /// </summary>
        [TestMethod]
        public async Task TestUConnectAndChangeServer_TakeTheLongestTimeout()
        {
            using ScriptedNode node = new ScriptedNode((session, request) => session.AnswerAsync(request));
            Connection.ConnectionOptions options = Options();
            options.ConnectionAcquisitionTimeout = TimeSpan.MaxValue;
            Connection connection = new Connection(node.Url, options);

            await Within(connection.Connect(CancellationToken.None));
            await Within(connection.ChangeServer(node.Url));

            await Within(connection.Disconnect());
        }

        /// <summary>The same when there is a handler to wait for: the token still ends the call.</summary>
        [TestMethod]
        public async Task TestUFailedHandshake_WaitsForTheHandlerUnderTheLongestTimeout()
        {
            Connection.ConnectionOptions options = Options();
            options.ConnectionAcquisitionTimeout = TimeSpan.MaxValue;
            Connection connection = new Connection(RefusingUrl(), options);
            TaskCompletionSource release = NewGate();
            Observed<int> entered = new Observed<int>();
            connection.OnDisconnect += async (_, _) =>
            {
                entered.Add(1);
                await release.Task;
            };
            using CancellationTokenSource cancel = new CancellationTokenSource();

            Task call = connection.Connect(cancel.Token);
            await entered.WaitAsync(_ => true);
            Assert.IsFalse(call.IsCompleted, "The call waits for the handler.");
            cancel.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => Within(call));

            release.SetResult();
            await Within(connection.Disconnect());
        }

        private static string RefusingUrl()
        {
            using TcpListener refusing = new TcpListener(IPAddress.Loopback, 0);
            refusing.Start();
            string url = $"ws://127.0.0.1:{((IPEndPoint)refusing.LocalEndpoint).Port}/";
            refusing.Stop();
            return url;
        }

        /// <summary>
        /// A handler of a failed attempt that takes its time is still waited for before the client dials again: the
        /// announcements of two attempts do not mix.
        /// </summary>
        [TestMethod]
        public async Task TestUFailedHandshake_NextAttemptWaitsForTheHandler()
        {
            using TcpListener refusing = new TcpListener(IPAddress.Loopback, 0);
            refusing.Start();
            string url = $"ws://127.0.0.1:{((IPEndPoint)refusing.LocalEndpoint).Port}/";
            refusing.Stop();
            Connection.ConnectionOptions options = Options();
            options.ConnectionAttemptTimeout = TimeSpan.FromSeconds(10);
            Connection connection = new Connection(url, options);
            int inside = 0;
            Observed<int> overlaps = new Observed<int>();
            connection.OnDisconnect += async (_, _) =>
            {
                int now = Interlocked.Increment(ref inside);
                await Task.Delay(50);
                Interlocked.Decrement(ref inside);
                overlaps.Add(now);
            };

            _ = connection.Connect(CancellationToken.None).ContinueWith(task => task.Exception, TaskScheduler.Default);
            await overlaps.WaitAsync(_ => true, occurrence: 5);

            Assert.IsTrue(overlaps.Items.All(count => count == 1), string.Join(",", overlaps.Items));
            await Within(connection.Disconnect());
        }

        /// <summary>
        /// The timer of an attempt expires at the moment the client moves to another server. It used to switch
        /// off the timer of the new attempt, and a server that never answers the handshake then held the client
        /// for ever.
        /// </summary>
        [TestMethod]
        public async Task TestUExpiredAttempt_LeavesTheTimerOfTheNextOne()
        {
            TaskCompletionSource never = NewGate();
            TaskCompletionSource slow = NewGate();
            using ScriptedNode first = new ScriptedNode { Handshake = _ => slow.Task };
            Observed<int> dialled = new Observed<int>();
            using ScriptedNode second = new ScriptedNode((session, request) => session.AnswerAsync(request))
            {
                Handshake = number =>
                {
                    dialled.Add(number);
                    return number == 0 ? never.Task : Task.CompletedTask;
                },
            };
            Connection.ConnectionOptions options = Options();
            options.ConnectionAttemptTimeout = TimeSpan.FromSeconds(1);
            HookedConnection connection = new HookedConnection(first.Url, options);
            using ManualResetEventSlim release = new ManualResetEventSlim();
            TaskCompletionSource expired = NewGate();
            connection.OnNextUseOfTheTimerIn("OnConnectionFailed", () =>
            {
                expired.SetResult();
                release.Wait(Observed<string>.Limit);
            });

            _ = connection.Connect(CancellationToken.None).ContinueWith(task => task.Exception, TaskScheduler.Default);
            await Within(expired.Task);
            Task change = connection.ChangeServer(second.Url);
            // Too late for the client, and the end of that attempt: the next one begins.
            slow.SetResult();
            await dialled.WaitAsync(number => number == 0);
            release.Set();

            await dialled.WaitAsync(number => number == 1);
            await Within(change);
            await Within(connection.Request(Command("a")));
            await Within(connection.Disconnect());
        }

        /// <summary>
        /// The last attempt that is allowed succeeds, and the node closes the connection at once. That is a new loss
        /// with a budget of its own, as it is when the close comes a moment later. The client used to announce
        /// <c>ReconnectExhausted</c> when the close was faster than the end of the loop.
        /// </summary>
        [TestMethod]
        public async Task TestULastAttemptThatIsClosedAtOnce_StartsANewSequence()
        {
            const int Closed = 12;
            using ScriptedNode node = new ScriptedNode((session, request) => session.AnswerAsync(request));
            Connection.ConnectionOptions options = Options();
            options.MaxReconnectAttempts = 1;
            options.StopAfterMaxAttempts = true;
            Connection connection = new Connection(node.Url, options);
            Observed<string> statuses = Statuses(connection);
            int connected = 0;
            connection.OnConnected += () =>
            {
                int number = Interlocked.Increment(ref connected) - 1;
                if (number is > 0 and <= Closed)
                {
                    // Nothing reads the socket before this returns, so the close is there when the reading begins, ahead
                    // of everything the loop does after its attempt.
                    NodeSession session = node.SessionAsync(number).GetAwaiter().GetResult();
                    session.CloseAsync(1001).GetAwaiter().GetResult();
                    Thread.Sleep(20);
                }

                return Task.CompletedTask;
            };
            await Within(connection.Connect(CancellationToken.None));

            (await node.SessionAsync(0)).Drop();
            await Task.WhenAny(
                node.SessionAsync(Closed + 1),
                statuses.WaitAsync(entry => entry == "Disconnected/ReconnectExhausted"));

            Assert.IsFalse(statuses.Items.Any(entry => entry.StartsWith("Disconnected", StringComparison.Ordinal)), string.Join(" ", statuses.Items));
            await Within(connection.WaitForConnectionAsync());
            await Within(connection.Request(Command("a")));
            await Within(connection.Disconnect());
        }

        /// <summary>A node that does not come back still ends the sequence after the attempts that are allowed.</summary>
        [TestMethod]
        [DataRow(1)]
        [DataRow(3)]
        public async Task TestUNodeThatStaysAway_ExhaustsTheBudget(int attempts)
        {
            ScriptedNode node = new ScriptedNode();
            Connection.ConnectionOptions options = Options();
            options.MaxReconnectAttempts = attempts;
            options.StopAfterMaxAttempts = true;
            Connection connection = new Connection(node.Url, options);
            Observed<string> statuses = Statuses(connection);
            int failed = 0;
            connection.OnDisconnect += (code, _) =>
            {
                if (code == 1011)
                    Interlocked.Increment(ref failed);
                return Task.CompletedTask;
            };
            await Within(connection.Connect(CancellationToken.None));
            NodeSession session = await node.SessionAsync(0);
            node.Dispose();
            session.Drop();

            await statuses.WaitAsync(entry => entry == "Disconnected/ReconnectExhausted");
            Assert.AreEqual(attempts, Volatile.Read(ref failed));
            await Within(connection.Disconnect());
        }

        /// <summary>
        /// The caller has cancelled a request that waits behind a long write. It used to be written all the same: a
        /// payment that was called off in time could still go out.
        /// </summary>
        [TestMethod]
        [DataRow("cancelled")]
        [DataRow("timed out")]
        public async Task TestURequestThatIsOver_IsNotWritten(string way)
        {
            TaskCompletionSource reading = NewGate();
            using ScriptedNode node = new ScriptedNode((session, request) =>
                request.Command == "fence" ? session.AnswerAsync(request) : Task.CompletedTask)
            {
                Reading = reading.Task,
            };
            Connection connection = new Connection(node.Url, Options());
            await Within(connection.Connect(CancellationToken.None));

            // More than the two ends of a connection buffer.
            Dictionary<string, object> large = Command("large");
            large["padding"] = new string('x', 990_000);
            for (int i = 0; i < 60; i++)
            {
                large.Remove("id");
                _ = connection.Request(large).ContinueWith(task => task.Exception, TaskScheduler.Default);
            }

            using CancellationTokenSource cancellation = new CancellationTokenSource();
            Task queued = way == "cancelled"
                ? connection.Request(Command("queued"), cancellationToken: cancellation.Token)
                : connection.Request(Command("queued"), timeout: TimeSpan.FromMilliseconds(50));
            Task fence = connection.Request(Command("fence"));
            cancellation.Cancel();
            Exception? failure = null;
            try
            {
                await Within(queued);
            }
            catch (Exception error)
            {
                failure = error;
            }

            Assert.IsNotNull(failure);
            reading.SetResult();
            await Within(fence);
            NodeSession session = await node.SessionAsync(0);
            Assert.IsFalse(session.Requests.Items.Any(request => request.Command == "queued"), "written after its caller was told that it is over");
            Assert.AreEqual(61, session.Requests.Items.Count, "the sixty long ones and the fence");
            await Within(connection.Disconnect());
        }

        private static Connection.ConnectionOptions Options() => new Connection.ConnectionOptions
        {
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(5),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(20),
            ConnectionAttemptTimeout = Observed<string>.Limit,
            ConnectionAcquisitionTimeout = Observed<string>.Limit,
            RequestTimeout = Observed<string>.Limit,
            RequestPolicy = RequestFailurePolicy.WaitForConnection,
            StopAfterMaxAttempts = true,
            MaxReconnectAttempts = 100,
            UseCustomPing = false,
        };

        private static Dictionary<string, object> Command(string name) => new Dictionary<string, object> { ["command"] = name };

        private static TaskCompletionSource NewGate() =>
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        private static Task Within(Task task) => task.WaitAsync(Observed<string>.Limit);

        private static Observed<string> Statuses(Connection connection)
        {
            Observed<string> statuses = new Observed<string>();
            connection.OnConnectionStatus += info => statuses.Add(
                info.StopReason == ConnectionStopReason.None ? $"{info.ConnectionState}" : $"{info.ConnectionState}/{info.StopReason}");
            return statuses;
        }

        /// <summary>A connection in which a test can step in where the base class asks for one of its fields.</summary>
        private sealed class HookedConnection : Connection
        {
            private readonly object _transitionLock;
            private (string Method, Action Action)? _onRequests;
            private (string Method, Action Action)? _onTimer;

            public HookedConnection(string server, ConnectionOptions options)
                : base(server, options)
            {
                _transitionLock = typeof(LedgerConnection)
                    .GetField("_transitionLock", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(this)!;
            }

            /// <summary>Runs <paramref name="action"/> when <paramref name="method"/> asks for the table next, outside the lock.</summary>
            public void OnNextUseOfRequestsIn(string method, Action action) => _onRequests = (method, action);

            /// <summary>The same for the timer of the attempt.</summary>
            public void OnNextUseOfTheTimerIn(string method, Action action) => _onTimer = (method, action);

            protected override LedgerRequestManager CoreRequests
            {
                get
                {
                    RunOnce(ref _onRequests);
                    return base.CoreRequests;
                }
            }

            protected override ref Timer CoreAttemptTimer
            {
                get
                {
                    RunOnce(ref _onTimer);
                    return ref base.CoreAttemptTimer;
                }
            }

            private void RunOnce(ref (string Method, Action Action)? armed)
            {
                // The base constructor asks as well, before there is a lock here.
                if (armed is { } hook && !Monitor.IsEntered(_transitionLock) &&
                    Environment.StackTrace.Contains(hook.Method, StringComparison.Ordinal))
                {
                    armed = null;
                    hook.Action();
                }
            }
        }
    }
}
