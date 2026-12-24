using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;

namespace Xrpl.Tests.ClientLib
{
    /// <summary>
    /// <c>Connection.ws</c> is a public field, and a user can put a socket of his own into it.
    /// </summary>
    [TestClass]
    public class TestUReplacedSocket
    {
        [TestMethod]
        public async Task TestURequest_GoesToTheSocketInTheField()
        {
            using RequestCapturingServer own = new RequestCapturingServer();
            using RequestCapturingServer other = new RequestCapturingServer();
            Connection connection = new Connection(own.Url);
            await connection.Connect(CancellationToken.None);
            using WebSocketClient socket = await OpenAsync(other.Url);
            WebSocketClient original = connection.ws;

            connection.ws = socket;
            Task request = connection.Request(new Dictionary<string, object> { ["command"] = "to_the_other" });

            await WaitUntilAsync(() => other.LastRequestFor("to_the_other") is not null);
            Assert.IsNull(own.LastRequestFor("to_the_other"));

            connection.ws = original;
            await connection.Disconnect();
            await Assert.ThrowsAsync<Exception>(() => request);
        }

        internal static async Task<WebSocketClient> OpenAsync(string url)
        {
            WebSocketClient socket = WebSocketClient.Create(url);
            _ = socket.Connect();
            await WaitUntilAsync(() => socket.State == WebSocketState.Open);
            return socket;
        }

        internal static async Task WaitUntilAsync(Func<bool> condition)
        {
            using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!condition())
            {
                await Task.Delay(20, limit.Token);
            }
        }
    }
}
