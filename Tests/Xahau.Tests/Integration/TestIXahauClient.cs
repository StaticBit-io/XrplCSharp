using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Methods;

using Xrpl.Client;
using Xrpl.Core;
using Xrpl.Tests;

namespace Xahau.Tests.Integration
{
    /// <summary>The client against the stand, whose id is that of mainnet.</summary>
    [TestClass]
    public class TestIXahauClient
    {
        private const string GenesisAddress = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

        [TestMethod]
        public async Task TestIRightNetwork_AnswersRequests()
        {
            using XahauClient client = new XahauClient(XahauStand.WebSocketUrl.ToString(), XahauNetwork.Mainnet);
            await client.Connect().WaitAsync(Limit);

            XahauResponse<JsonElement> response = await client.Request<JsonElement>(
                "account_info",
                new JsonObject { ["account"] = GenesisAddress, ["ledger_index"] = "validated" });

            Assert.AreEqual(GenesisAddress, response.Result.GetProperty("account_data").GetProperty("Account").GetString());
            Assert.AreEqual(true, response.Validated);
            Assert.IsTrue(response.LedgerIndex > 0);
            Assert.IsTrue(client.IsConnected());
            await client.DisconnectAndWaitAsync(Limit);
            Assert.IsFalse(client.IsConnected());
        }

        [TestMethod]
        public async Task TestIWrongNetwork_IsRefused()
        {
            using XahauClient client = new XahauClient(XahauStand.WebSocketUrl.ToString(), XahauNetwork.Testnet);

            NetworkMismatchException refused =
                await Assert.ThrowsExactlyAsync<NetworkMismatchException>(() => client.Connect().WaitAsync(Limit));

            Assert.AreEqual(21338u, refused.Expected);
            Assert.AreEqual(21337u, refused.Actual);
            Assert.AreEqual("XAH", refused.ActualNativeCurrency);
        }

        [TestMethod]
        public async Task TestIDroppedConnection_ComesBackAdmitted()
        {
            using TcpRelay relay = new TcpRelay(XahauStand.WebSocketUrl.Host, XahauStand.WebSocketUrl.Port);
            using XahauClient client = new XahauClient(
                $"ws://127.0.0.1:{relay.Port}",
                XahauNetwork.Mainnet,
                new TransportOptions { ReconnectBaseDelay = TimeSpan.FromMilliseconds(100) });
            Observed<string> events = new Observed<string>();
            client.OnConnected += () =>
            {
                events.Add("connected");
                return Task.CompletedTask;
            };
            client.OnSessionEnded += (reason, _) =>
            {
                events.Add(reason.ToString());
                return Task.CompletedTask;
            };
            await client.Connect().WaitAsync(Limit);
            await events.WaitAsync(name => name == "connected");

            relay.DropAll();
            await events.WaitAsync(name => name == nameof(SessionEndReason.ConnectionLost));
            XahauResponse<JsonElement> response = await client.Request<JsonElement>("server_info").WaitAsync(Limit);

            Assert.AreEqual("XAH", response.Result.GetProperty("native_currency_code").GetString());
            await events.WaitAsync(name => name == "connected", occurrence: 2);
            Assert.AreEqual(2, relay.Accepted);
        }

        /// <summary>The node forgets the subscriptions with the connection, so the application makes them again.</summary>
        [TestMethod]
        public async Task TestIDroppedConnection_StreamsAgainAfterTheAdmission()
        {
            using TcpRelay relay = new TcpRelay(XahauStand.WebSocketUrl.Host, XahauStand.WebSocketUrl.Port);
            using XahauClient client = new XahauClient(
                $"ws://127.0.0.1:{relay.Port}",
                XahauNetwork.Mainnet,
                new TransportOptions { ReconnectBaseDelay = TimeSpan.FromMilliseconds(100) });
            Observed<string> events = new Observed<string>();
            client.OnConnected += async () =>
            {
                events.Add(client.IsConnected() ? "connected" : "connected without admission");
                await client.Request<SubscribeResponse>(new SubscribeRequest { Streams = new[] { XahauStreams.Ledger } });
                events.Add("subscribed");
            };
            client.OnSessionEnded += (_, _) =>
            {
                events.Add("ended");
                return Task.CompletedTask;
            };
            client.OnLedgerClosed += _ =>
            {
                events.Add("ledger");
                return Task.CompletedTask;
            };
            await client.Connect().WaitAsync(Limit);
            await events.WaitAsync(name => name == "ledger");

            relay.DropAll();
            await events.WaitAsync(name => name == "ended");
            int ended = events.Items.ToList().IndexOf("ended");
            await events.WaitAsync(name => name == "ledger", occurrence: 2, from: ended);

            string[] after = events.Items.Skip(ended + 1).ToArray();
            Assert.AreEqual("connected", after[0], string.Join(",", events.Items));
            Assert.AreEqual(1, after.Count(name => name == "subscribed"));
            Assert.AreEqual(2, relay.Accepted);
        }

        /// <summary>A real node repeats the credentials in its answer; that is what has to be masked.</summary>
        [TestMethod]
        public async Task TestINodeError_ShowsNoCredentials()
        {
            using XahauClient client = new XahauClient(
                XahauStand.WebSocketUrl.ToString(),
                XahauNetwork.Mainnet,
                new TransportOptions { AdminUser = "some-user", AdminPassword = "some-password" });
            await client.Connect().WaitAsync(Limit);

            XahauNodeException error = await Assert.ThrowsExactlyAsync<XahauNodeException>(
                () => client.Request<JsonElement>("no_such_command").WaitAsync(Limit));

            Assert.AreEqual("unknownCmd", error.Error);
            Assert.AreEqual("no_such_command", error.Command);
            StringAssert.Contains(error.Request.ToString(), "\"admin_password\":\"<masked>\"");
            Assert.IsFalse(error.Answer.ToString().Contains("some-", StringComparison.Ordinal), error.Answer.ToString());
        }

        private static TimeSpan Limit => TimeSpan.FromSeconds(60);

        /// <summary>Passes connections on to the node and can cut them, which the node itself has no command for.</summary>
        private sealed class TcpRelay : IDisposable
        {
            private readonly string _host;
            private readonly int _port;
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly ConcurrentBag<TcpClient> _open = new ConcurrentBag<TcpClient>();
            private int _accepted;

            public TcpRelay(string host, int port)
            {
                _host = host;
                _port = port;
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _ = AcceptAsync();
            }

            public int Port { get; }

            public int Accepted => Volatile.Read(ref _accepted);

            public void DropAll()
            {
                while (_open.TryTake(out TcpClient? client))
                    client.Close();
            }

            public void Dispose()
            {
                _listener.Stop();
                DropAll();
            }

            private async Task AcceptAsync()
            {
                try
                {
                    while (true)
                    {
                        TcpClient near = await _listener.AcceptTcpClientAsync();
                        Interlocked.Increment(ref _accepted);
                        _open.Add(near);
                        TcpClient far = new TcpClient();
                        _open.Add(far);
                        await far.ConnectAsync(_host, _port);
                        _ = PassAsync(near, far);
                        _ = PassAsync(far, near);
                    }
                }
                catch (Exception error) when (error is SocketException or ObjectDisposedException)
                {
                    // The test is over.
                }
            }

            private static async Task PassAsync(TcpClient from, TcpClient to)
            {
                try
                {
                    await from.GetStream().CopyToAsync(to.GetStream());
                }
                catch (Exception error) when (error is System.IO.IOException or ObjectDisposedException or InvalidOperationException)
                {
                    // One side has gone, or the test has cut the connection.
                }
                finally
                {
                    from.Close();
                    to.Close();
                }
            }
        }
    }
}
