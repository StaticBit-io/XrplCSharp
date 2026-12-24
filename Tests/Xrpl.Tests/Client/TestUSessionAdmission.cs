#nullable enable
using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;
using Xrpl.Client.Exceptions;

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

        // The delays are short because the tests wait for events; the limits are long for the same reason.
        private static Connection.ConnectionOptions Options() => new Connection.ConnectionOptions
        {
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(5),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(20),
            ConnectionAttemptTimeout = Observed<string>.Limit,
            ConnectionAcquisitionTimeout = Observed<string>.Limit,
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
        private static Observed<string> Record(Connection connection)
        {
            Observed<string> log = new Observed<string>();
            connection.OnConnectionStatus += info => log.Add(
                info.StopReason == ConnectionStopReason.None ? $"{info.ConnectionState}" : $"{info.ConnectionState}/{info.StopReason}");
            connection.OnConnected += () =>
            {
                log.Add("connected");
                return Task.CompletedTask;
            };
            connection.OnDisconnect += (_, _) =>
            {
                log.Add("disconnect");
                return Task.CompletedTask;
            };
            connection.OnSessionEnded += (reason, _) =>
            {
                log.Add($"ended:{reason}");
                return Task.CompletedTask;
            };
            return log;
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
    }
}
