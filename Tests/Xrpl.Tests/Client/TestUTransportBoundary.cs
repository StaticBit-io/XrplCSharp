using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Core;

namespace Xrpl.Tests.ClientLib
{
    /// <summary>
    /// What the base classes promise to the library above them. These members did not exist before
    /// the transport was separated.
    /// </summary>
    [TestClass]
    public class TestUTransportBoundary
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUIdReusedWhileTheErrorIsRead_LeavesTheNewRequestAlone(bool readerThrows)
        {
            HookedManager manager = new HookedManager();
            using CancellationTokenSource cts = new CancellationTokenSource();
            Dictionary<string, object> request = new Dictionary<string, object> { ["command"] = "x" };
            RequestManager.XrplRequest first = manager.CreateRequest(request, Timeout.InfiniteTimeSpan, cts.Token);
            RequestManager.XrplRequest second = null;
            byte[] frame = Encoding.UTF8.GetBytes($"{{\"id\":\"{first.Id}\",\"status\":\"error\",\"error\":\"e\"}}");
            manager.Hook = () =>
            {
                manager.Hook = null;
                cts.Cancel();
                second = manager.CreateRequest(request, Timeout.InfiniteTimeSpan);
                if (readerThrows)
                {
                    throw new InvalidOperationException("reader");
                }
            };

            if (readerThrows)
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => manager.HandleResponse(frame));
            }
            else
            {
                Assert.IsTrue(manager.HandleResponse(frame).Handled);
            }

            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => first.Promise);
            Assert.AreEqual(first.Id, second.Id);
            Assert.IsFalse(second.Promise.IsCompleted, "the new request was ended by the answer to the old one");
            Assert.AreEqual(1, manager.PendingCount);
        }

        [TestMethod]
        public async Task TestUErrorThatCannotBeRead_RejectsItsRequest()
        {
            HookedManager manager = new HookedManager { Hook = () => throw new InvalidOperationException("reader") };
            RequestManager.XrplRequest request = manager.CreateRequest(
                new Dictionary<string, object> { ["command"] = "x" }, Timeout.InfiniteTimeSpan);

            Assert.ThrowsExactly<InvalidOperationException>(
                () => manager.HandleResponse($"{{\"id\":\"{request.Id}\",\"status\":\"error\",\"error\":\"e\"}}"));

            XrplException rejected = await Assert.ThrowsExactlyAsync<XrplException>(() => request.Promise);
            Assert.IsInstanceOfType<InvalidOperationException>(rejected.InnerException);
        }

        /// <summary>Until the separation such a request never timed out.</summary>
        [TestMethod]
        public async Task TestUCommandThatCannotBeRead_StillTimesOut()
        {
            RequestManager manager = new RequestManager();

            RequestManager.XrplGRequest request = manager.CreateGRequest<Dictionary<string, object>, UnreadableRequest>(
                new UnreadableRequest(), TimeSpan.FromMilliseconds(50));

            Xrpl.Client.Exceptions.TimeoutException timeout =
                await Assert.ThrowsExactlyAsync<Xrpl.Client.Exceptions.TimeoutException>(
                    () => request.Promise.WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.AreEqual($"Timeout for request 'unknown' with id {request.Id}", timeout.Message);
        }

        [TestMethod]
        public async Task TestURequest_IsBoundToTheSessionOfItsSocket()
        {
            using RequestCapturingServer server = new RequestCapturingServer();
            using RequestCapturingServer other = new RequestCapturingServer();
            ExposedConnection connection = new ExposedConnection(server.Url);
            await connection.Connect(CancellationToken.None);
            using WebSocketClient socket = await TestUReplacedSocket.OpenAsync(other.Url);

            (PendingRequest own, TransportOptions options) = await connection.SendAsync();
            Assert.IsNotNull(own.Entry.SessionId);
            Assert.AreEqual(connection.ActiveSessionId, own.Entry.SessionId);
            Assert.AreSame(connection.config, options);

            WebSocketClient original = connection.ws;
            connection.ws = socket;
            (PendingRequest foreign, _) = await connection.SendAsync();
            Assert.IsNull(foreign.Entry.SessionId, "the socket is not that of the active session");

            connection.ws = original;
            await connection.Disconnect();
        }

        private sealed class HookedManager : RequestManager
        {
            public Action Hook { get; set; }

            protected override Exception CoreCreateNodeError(ResponseEnvelope envelope, byte[] frame)
            {
                Hook?.Invoke();
                return base.CoreCreateNodeError(envelope, frame);
            }
        }

        private sealed class ExposedConnection : Connection
        {
            public ExposedConnection(string server) : base(server)
            {
            }

            /// <summary>Sends a request and gives back what was registered, without waiting for an answer.</summary>
            public async Task<(PendingRequest Request, TransportOptions Options)> SendAsync()
            {
                PendingRequest registered = null;
                TransportOptions given = null;
                Task<object> answer = CoreSendAsync(
                    options =>
                    {
                        given = options;
                        registered = requestManager.Prepare(
                            new Dictionary<string, object> { ["command"] = "x" }, options.RequestTimeout, CancellationToken.None, null);
                        return registered;
                    },
                    policyOverride: null,
                    CancellationToken.None);

                // The client is connected, so all up to the write has run when the call returns. The
                // answer itself may never come; its failure is looked at so that nothing reports it.
                _ = answer.ContinueWith(task => task.Exception, TaskScheduler.Default);
                await Task.Yield();
                return (registered, given);
            }
        }

        internal sealed class UnreadableRequest
        {
            [JsonPropertyName("id")]
            public Guid? Id { get; set; }

            [JsonIgnore]
            public string Command => throw new InvalidOperationException("command");
        }
    }
}
