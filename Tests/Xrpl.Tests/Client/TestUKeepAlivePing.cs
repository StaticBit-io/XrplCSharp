using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Client.Json;
using Xrpl.Models.Subscriptions;

namespace Xrpl.Tests.ClientLib
{
    /// <summary>
    /// The ping that waits for its answer, which the health check sends when nothing arrived for
    /// 30 seconds: what goes out, which answers count, and what becomes of an exception of a handler.
    /// </summary>
    [TestClass]
    public class TestUKeepAlivePing
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

        private Connection _connection;

        [TestCleanup]
        public async Task Cleanup()
        {
            if (_connection is not null)
            {
                await _connection.Disconnect();
            }
        }

        [TestMethod]
        [DataRow(",\"result\":[]")]
        [DataRow(",\"result\":5")]
        [DataRow(",\"result\":\"pong\"")]
        public async Task TestUResultThatIsNoObject_Reconnects(string result)
        {
            using PingServer server = new PingServer(result);
            _connection = Create(server);
            await _connection.Connect(CancellationToken.None);

            await WaitWhileSilentAsync(() => server.Connections >= 2, "a second connection");
        }

        [TestMethod]
        [DataRow(",\"result\":{}")]
        [DataRow(",\"result\":{\"role\":\"admin\",\"list\":[1,{\"a\":null}]}")]
        [DataRow(",\"result\":null")]
        [DataRow("")]
        public async Task TestUResultThatIsAnObjectOrMissing_IsAPong(string result)
        {
            using PingServer server = new PingServer(result);
            _connection = Create(server);
            int pongs = 0;
            _connection.OnPing += text =>
            {
                if (text == "Pong")
                {
                    Interlocked.Increment(ref pongs);
                }

                return Task.CompletedTask;
            };
            await _connection.Connect(CancellationToken.None);

            await WaitWhileSilentAsync(() => Volatile.Read(ref pongs) >= 2, "two answered pings");

            Assert.AreEqual(1, server.Connections);
            Assert.IsTrue(_connection.IsConnected());
        }

        [TestMethod]
        [DataRow(typeof(OperationCanceledException), "Ping")]
        [DataRow(typeof(ObjectDisposedException), "Ping")]
        [DataRow(typeof(NotConnectedException), "Ping")]
        [DataRow(typeof(OperationCanceledException), "Pong")]
        [DataRow(typeof(ObjectDisposedException), "Pong")]
        [DataRow(typeof(NotConnectedException), "Pong")]
        public async Task TestUHandlerThatThrowsADroppedException_DoesNotReconnect(Type type, string at)
        {
            using PingServer server = new PingServer(",\"result\":{}");
            _connection = Create(server);
            int thrown = 0;
            _connection.OnPing += text =>
            {
                if (text != at)
                {
                    return Task.CompletedTask;
                }

                Interlocked.Increment(ref thrown);
                throw NewException(type);
            };
            await _connection.Connect(CancellationToken.None);

            // The third one shows that the health check went on after the first two on this very socket.
            await WaitWhileSilentAsync(() => Volatile.Read(ref thrown) >= 3, "three throws of the handler");

            Assert.AreEqual(1, server.Connections);
            Assert.IsTrue(_connection.IsConnected());
        }

        /// <summary>
        /// A mistake in a handler says nothing about the connection. It used to count as a failed ping, and a
        /// client whose node had answered dropped the connection with all its subscriptions, again at every ping.
        /// </summary>
        [TestMethod]
        [DataRow("Ping", false)]
        [DataRow("Pong", false)]
        [DataRow("Ping", true)]
        [DataRow("Pong", true)]
        public async Task TestUHandlerThatThrowsAnythingElse_IsReported(string at, bool asynchronous)
        {
            using PingServer server = new PingServer(",\"result\":{}");
            _connection = Create(server);
            _connection.OnPing += text =>
            {
                if (text != at)
                {
                    return Task.CompletedTask;
                }

                InvalidOperationException failure = new InvalidOperationException("handler");
                return asynchronous ? Task.FromException(failure) : throw failure;
            };
            int reported = 0;
            string other = null;
            _connection.OnError += (_, errorMessage, message, data) =>
            {
                if (errorMessage == "pingHandlerError" && message == "handler" && data is InvalidOperationException)
                {
                    Interlocked.Increment(ref reported);
                }
                else
                {
                    other = $"{errorMessage}: {message}";
                }

                return Task.CompletedTask;
            };
            await _connection.Connect(CancellationToken.None);

            await WaitWhileSilentAsync(() => Volatile.Read(ref reported) >= 3 || server.Connections >= 2, "three reports");

            Assert.AreEqual(1, server.Connections);
            Assert.IsNull(other);
            Assert.IsNotNull(server.WaitingPing, "the node is asked whatever the handler does");
        }

        [TestMethod]
        [DataRow(null, null, "{\"command\":\"ping\",\"id\":\"ID\"}")]
        [DataRow("user", "p\"w", "{\"command\":\"ping\",\"id\":\"ID\",\"admin_user\":\"user\",\"admin_password\":\"p\\u0022w\"}")]
        public async Task TestUMessageOfThePing(string user, string password, string expected)
        {
            using PingServer server = new PingServer(",\"result\":{}");
            _connection = Create(server, user, password);
            await _connection.Connect(CancellationToken.None);

            await WaitWhileSilentAsync(() => server.WaitingPing is not null, "a ping that waits for its answer");

            string ping = server.WaitingPing;
            using JsonDocument document = JsonDocument.Parse(ping);
            string id = document.RootElement.GetProperty("id").GetString();
            Assert.IsTrue(Guid.TryParseExact(id, "D", out _), ping);
            Assert.AreEqual(expected, ping.Replace(id, "ID", StringComparison.Ordinal));
        }

        /// <summary>
        /// Public <c>Resolve</c> can complete the ping as any other request.
        /// </summary>
        [TestMethod]
        [DataRow("{}", true)]
        [DataRow("{\"role\":\"admin\"}", true)]
        [DataRow("null", true)]
        [DataRow("[]", false)]
        public async Task TestUResolveOfAWaitingPing_WithTheFrameOfTheEnvelope(string result, bool isPong)
        {
            BaseResponse envelope = new RequestManager().HandleResponse(
                $"{{\"id\":\"{Guid.NewGuid()}\",\"status\":\"success\",\"result\":{result}}}").Response;

            await ResolveWaitingPingAsync(envelope, isPong);
        }

        /// <summary>
        /// An envelope that was read by the caller has no frame, so its result counts as missing,
        /// whatever it was.
        /// </summary>
        [TestMethod]
        [DataRow("{\"status\":\"success\",\"result\":{\"role\":\"admin\"}}")]
        [DataRow("{\"status\":\"success\",\"result\":[]}")]
        [DataRow("{\"status\":\"success\"}")]
        public async Task TestUResolveOfAWaitingPing_WithoutAFrame(string json)
        {
            await ResolveWaitingPingAsync(JsonSerializer.Deserialize<BaseResponse>(json, XrplJsonOptions.Default), isPong: true);
        }

        private async Task ResolveWaitingPingAsync(BaseResponse envelope, bool isPong)
        {
            using PingServer server = new PingServer(result: null);
            _connection = Create(server);
            int pongs = 0;
            _connection.OnPing += text =>
            {
                if (text == "Pong")
                {
                    Interlocked.Increment(ref pongs);
                }

                return Task.CompletedTask;
            };
            await _connection.Connect(CancellationToken.None);
            await WaitWhileSilentAsync(() => server.WaitingPing is not null, "a ping that waits for its answer");
            using JsonDocument ping = JsonDocument.Parse(server.WaitingPing);
            Guid id = ping.RootElement.GetProperty("id").GetGuid();

            if (isPong)
            {
                _connection.requestManager.Resolve(id, envelope);
                await WaitWhileSilentAsync(() => Volatile.Read(ref pongs) >= 1, "the pong");
                Assert.AreEqual(1, server.Connections);
            }
            else
            {
                Assert.ThrowsExactly<JsonException>(() => _connection.requestManager.Resolve(id, envelope));
                await WaitWhileSilentAsync(() => server.Connections >= 2, "a second connection");
            }
        }

        private static Connection Create(PingServer server, string user = null, string password = null) =>
            new Connection(server.Url, new Connection.ConnectionOptions
            {
                UseCustomPing = true,
                HealthCheckInterval = TimeSpan.FromMilliseconds(100),
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(50),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(100),
                AdminUser = user,
                AdminPassword = password,
            });

        private static Exception NewException(Type type)
        {
            if (type == typeof(OperationCanceledException))
            {
                return new OperationCanceledException("handler");
            }

            return type == typeof(ObjectDisposedException)
                ? new ObjectDisposedException("handler")
                : new NotConnectedException("handler");
        }

        /// <summary>
        /// Waits for the condition and keeps the connection looking silent for 35 seconds meanwhile:
        /// long enough for the ping that waits, short of the 60 seconds after which it is dead.
        /// </summary>
        private async Task WaitWhileSilentAsync(Func<bool> condition, string what)
        {
            // Without it each test would take half a minute. Looked for in the base classes as well,
            // since a private field belongs to the class that declares it.
            FieldInfo field = null;
            for (Type type = _connection.GetType(); field is null && type is not null; type = type.BaseType)
            {
                field = type.GetField("lastActivityTime", BindingFlags.Instance | BindingFlags.NonPublic);
            }

            Assert.IsNotNull(field, "lastActivityTime is gone - update this test");

            Stopwatch clock = Stopwatch.StartNew();
            while (!condition())
            {
                Assert.IsTrue(clock.Elapsed < Limit, $"Timed out waiting for {what}");
                field.SetValue(_connection, DateTime.UtcNow.AddSeconds(-35));
                await Task.Delay(20);
            }
        }

        /// <summary>
        /// Answers every request with the same result, over any number of connections. Without a result
        /// it leaves the ping that waits for its answer unanswered.
        /// </summary>
        private sealed class PingServer : WebSocketTestServerBase
        {
            // The ping of a connection that is not silent: written past the table of requests.
            private const string KeepAliveId = "00000000-0000-0000-0000-000000000000";

            private readonly string _result;
            private int _connections;
            private volatile string _waitingPing;

            /// <param name="result">
            /// The member <c>result</c> with a comma before it, an empty text to leave it out, or null
            /// to leave out the answer.
            /// </param>
            public PingServer(string result)
            {
                _result = result;
                StartAccepting();
            }

            public int Connections => Volatile.Read(ref _connections);

            /// <summary>The last ping that waits for its answer.</summary>
            public string WaitingPing => _waitingPing;

            protected override bool ServesManyClients => true;

            protected override async Task ServeAsync(NetworkStream stream)
            {
                Interlocked.Increment(ref _connections);
                try
                {
                    await AnswerAsync(stream).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // The client dropped this connection; the next one is what the test waits for.
                }
            }

            private async Task AnswerAsync(NetworkStream stream)
            {
                while (!Token.IsCancellationRequested)
                {
                    string request = await ReadTextFrameAsync(stream).ConfigureAwait(false);
                    if (request == null)
                    {
                        return;
                    }

                    using JsonDocument document = JsonDocument.Parse(request);
                    string id = document.RootElement.GetProperty("id").GetString();
                    if (id != KeepAliveId)
                    {
                        _waitingPing = request;
                        if (_result is null)
                        {
                            continue;
                        }
                    }

                    byte[] response = Encoding.UTF8.GetBytes(
                        $"{{\"id\":\"{id}\",\"status\":\"success\",\"type\":\"response\"{_result}}}");
                    await WriteFragmentedMessageAsync(stream, response, fragments: 1).ConfigureAwait(false);
                }
            }
        }
    }
}
