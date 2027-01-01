using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;

namespace Xrpl.Tests
{
    /// <summary>
    /// An exception from a consumer <c>OnDisconnect</c> handler used to escape between the clearing of
    /// the socket and the start of the reconnect loop: no <c>OnSessionEnded</c>, no reconnect, and a
    /// client that stayed without a socket for good.
    /// </summary>
    [TestClass]
    public class TestUOnDisconnectHandlerFailure
    {
        private const string HandlerMessage = "consumer OnDisconnect handler is broken";

        private XrplClient _client;

        private static XrplClient CreateClient(string url) =>
            new XrplClient(url, new XrplClient.ClientOptions
            {
                RequestPolicy = RequestFailurePolicy.WaitForConnection,
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(100),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(500),
                ConnectionAcquisitionTimeout = TimeSpan.FromSeconds(15),
                ConnectionAttemptTimeout = TimeSpan.FromSeconds(10),
                UseCustomPing = false,
            });

        private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (!condition())
            {
                if (DateTime.UtcNow >= deadline)
                {
                    return false;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(25));
            }

            return true;
        }

        [TestCleanup]
        public async Task Cleanup()
        {
            if (_client != null)
            {
                await _client.Disconnect();
                _client = null;
            }
        }

        [TestMethod]
        [DataRow(false, "completes", DisplayName = "handler throws synchronously")]
        [DataRow(true, "completes", DisplayName = "handler returns a faulted task")]
        [DataRow(true, "throws", DisplayName = "OnError handler throws as well")]
        [DataRow(true, "hangs", DisplayName = "OnError handler never completes")]
        public async Task ServerClose_ThrowingHandler_SessionEndsAndClientReconnects(bool asynchronous, string errorHandler)
        {
            using ClosesWithCodeServer server = new ClosesWithCodeServer(closeCode: 1001);
            _client = CreateClient(server.Url);

            List<string> events = new List<string>();
            void Record(string entry)
            {
                lock (events)
                {
                    events.Add(entry);
                }
            }

            string Recorded()
            {
                lock (events)
                {
                    return string.Join(", ", events);
                }
            }

            int connected = 0;
            _client.OnConnected += () =>
            {
                Interlocked.Increment(ref connected);
                return Task.CompletedTask;
            };
            _client.OnSessionEnded += (reason, _) =>
            {
                Record($"ended:{reason}");
                return Task.CompletedTask;
            };
            _client.OnError += (_, errorMessage, message, data) =>
            {
                Record($"error:{errorMessage}:{message}:{data?.GetType().Name}");
                return errorHandler switch
                {
                    "throws" => throw new InvalidOperationException("consumer OnError handler is broken"),
                    "hangs" => new TaskCompletionSource<bool>().Task,
                    _ => Task.CompletedTask,
                };
            };
            _client.OnDisconnect += (code, _) =>
            {
                Record($"disconnect:{code}");
                InvalidOperationException failure = new InvalidOperationException(HandlerMessage);
                return asynchronous ? Task.FromException(failure) : throw failure;
            };

            await _client.Connect();
            Assert.AreEqual(1, Volatile.Read(ref connected), "Test setup: the client must have connected once.");

            server.CloseNow();

            Assert.IsTrue(
                await WaitUntilAsync(
                    () => Volatile.Read(ref connected) >= 2 && _client.connection.IsConnected(),
                    TimeSpan.FromSeconds(15)),
                $"The client never reconnected. Events: {Recorded()} Server fault: {server.Fault}");
            Assert.AreEqual(
                $"disconnect:1001, error:disconnectHandlerError:{HandlerMessage}:{nameof(InvalidOperationException)}, ended:{SessionEndReason.ConnectionLost}",
                Recorded());

            object response = await _client.Request(new Dictionary<string, object> { { "command", "server_info" } }).Typed();
            Assert.IsNotNull(response, "The client must be usable after the reconnect.");
        }

        /// <summary>
        /// A connection that is not the client's must not hold up its reconnect: the server once served clients one after
        /// another, and a client of a parallel test on the same port made the test above fail about once in hundreds of runs.
        /// </summary>
        [TestMethod]
        [DataRow(false, DisplayName = "another client stays connected")]
        [DataRow(true, DisplayName = "another connection is given up before its handshake")]
        public async Task ServerClose_ForeignConnection_ClientReconnects(bool givenUp)
        {
            using ClosesWithCodeServer server = new ClosesWithCodeServer(closeCode: 1001);
            _client = CreateClient(server.Url);
            int connected = 0;
            _client.OnConnected += () =>
            {
                Interlocked.Increment(ref connected);
                return Task.CompletedTask;
            };

            await _client.Connect();

            using TcpClient foreign = new TcpClient();
            await foreign.ConnectAsync(IPAddress.Loopback, server.Port);
            if (givenUp)
            {
                foreign.Close();
            }

            server.CloseNow();

            Assert.IsTrue(
                await WaitUntilAsync(
                    () => Volatile.Read(ref connected) >= 2 && _client.connection.IsConnected(),
                    TimeSpan.FromSeconds(15)),
                $"The client never reconnected. Server fault: {server.Fault}");
        }

        [TestMethod]
        public async Task FirstAttemptFails_ThrowingHandler_IsRetried()
        {
            int port = TestUtils.GetFreePort();
            _client = CreateClient($"ws://127.0.0.1:{port}");

            int disconnects = 0;
            int reported = 0;
            _client.OnError += (_, errorMessage, _, _) =>
            {
                if (errorMessage == "disconnectHandlerError")
                {
                    Interlocked.Increment(ref reported);
                }

                return Task.CompletedTask;
            };
            _client.OnDisconnect += (_, _) =>
            {
                Interlocked.Increment(ref disconnects);
                throw new InvalidOperationException(HandlerMessage);
            };

            Task connect = _client.Connect();
            _ = connect.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);

            // The handler runs once per failed attempt, so a second run is a second attempt.
            Assert.IsTrue(
                await WaitUntilAsync(() => Volatile.Read(ref disconnects) >= 2, TimeSpan.FromSeconds(20)),
                $"The failed first attempt was not retried: OnDisconnect ran {Volatile.Read(ref disconnects)} time(s).");
            Assert.IsTrue(Volatile.Read(ref reported) >= 1, "The handler failure must be reported through OnError.");
        }
    }
}
