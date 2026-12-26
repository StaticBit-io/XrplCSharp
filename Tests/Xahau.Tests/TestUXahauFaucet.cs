using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;

using Xrpl.Client;
using Xrpl.Core;
using Xrpl.Tests;

namespace Xahau.Tests
{
    /// <summary>
    /// The faucet of the test network, against answers that are written down here. The shape of the answer is that of
    /// <c>FaucetWallet</c> in <c>xahau.js</c> (<c>packages/xahau/src/Wallet/defaultFaucets.ts</c>); no request was made to
    /// the faucet to record it.
    /// </summary>
    [TestClass]
    public class TestUXahauFaucet
    {
        private const string Account = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string Secret = "not-to-be-repeated";

        private static string Answer(string address)
            => $$$"""
                {"account":{"xAddress":"T000","classicAddress":"{{{address}}}","secret":"{{{Secret}}}"},"amount":1000,"balance":1000}
                """;

        [TestMethod]
        public async Task TestUXahauFaucet_AsksForTheAddressAndWaitsForTheBalance()
        {
            await using Stand stand = await Stand.ConnectAsync(21338, "1000000000", afterAsking: 2);
            Faucet faucet = new(HttpStatusCode.OK, Answer(Account), stand.Funded);

            XahauFaucetResult result = await FundAsync(stand, faucet);

            Assert.IsTrue(result.Balance.TryGetDrops(out long drops));
            Assert.AreEqual(1_000_000_000, drops);
            Assert.AreEqual("POST https://xahau-test.net/accounts", faucet.Request);
            Assert.AreEqual(Account, JsonNode.Parse(faucet.Body!)!["destination"]!.GetValue<string>());
        }

        /// <summary>An error that does not say which account is missing is no balance of zero.</summary>
        [TestMethod]
        public async Task TestUXahauFaucet_AMissingAccountWithoutANameIsNoBalance()
        {
            await using Stand stand = await Stand.ConnectAsync(21338, "1000000000", afterAsking: 0, namesTheMissing: false);
            Faucet faucet = new(HttpStatusCode.OK, Answer(Account), stand.Funded);

            XahauNodeException error = await Assert.ThrowsExactlyAsync<XahauNodeException>(() => FundAsync(stand, faucet));

            Assert.AreEqual("actNotFound", error.Error);
            Assert.IsNull(faucet.Request, "The faucet was asked.");
        }

        [TestMethod]
        [DataRow(HttpStatusCode.TooManyRequests, "slow down", "HTTP 429")]
        [DataRow(HttpStatusCode.OK, "<html></html>", "not the expected JSON")]
        [DataRow(HttpStatusCode.OK, null, "another account")]
        public async Task TestUXahauFaucet_ARefusalIsAnError(HttpStatusCode status, string? body, string expected)
        {
            await using Stand stand = await Stand.ConnectAsync(21338, "1000000000", afterAsking: 0);
            Faucet faucet = new(status, body ?? Answer("rrrrrrrrrrrrrrrrrrrrBZbvji"), () => { });

            XahauFaucetException error = await Assert.ThrowsExactlyAsync<XahauFaucetException>(() => FundAsync(stand, faucet));

            StringAssert.Contains(error.Message, expected);
            Assert.IsFalse(error.ToString().Contains(Secret, StringComparison.Ordinal), error.ToString());
        }

        [TestMethod]
        public async Task TestUXahauFaucet_TheBalanceOfAnotherAccountIsNoAnswer()
        {
            await using Stand stand =
                await Stand.ConnectAsync(21338, "1000000000", afterAsking: 0, named: WalletTransactions.One);
            Faucet faucet = new(HttpStatusCode.OK, Answer(Account), stand.Funded);

            XahauFaucetException error = await Assert.ThrowsExactlyAsync<XahauFaucetException>(() => FundAsync(stand, faucet));

            StringAssert.Contains(error.Message, "account_data.Account");
        }

        [TestMethod]
        public async Task TestUXahauFaucet_ABalanceThatDoesNotGrowIsAnError()
        {
            await using Stand stand = await Stand.ConnectAsync(21338, "1000000000", afterAsking: int.MaxValue);
            Faucet faucet = new(HttpStatusCode.OK, Answer(Account), stand.Funded);

            XahauFaucetException error = await Assert.ThrowsExactlyAsync<XahauFaucetException>(
                () => FundAsync(stand, faucet, TimeSpan.FromMilliseconds(50)));

            StringAssert.Contains(error.Message, "can still arrive");
        }

        [TestMethod]
        public async Task TestUXahauFaucet_AnotherNetworkAsksNobody()
        {
            await using Stand stand = await Stand.ConnectAsync(21337, "1", afterAsking: 0);
            Faucet faucet = new(HttpStatusCode.OK, Answer(Account), () => { });

            await Assert.ThrowsExactlyAsync<ArgumentException>(() => FundAsync(stand, faucet));

            Assert.IsNull(faucet.Request);
        }

        [TestMethod]
        public async Task TestUXahauFaucet_AnAnswerWithoutEndIsNotRead()
        {
            await using Stand stand = await Stand.ConnectAsync(21338, "1000000000", afterAsking: 0);
            Faucet faucet = new(HttpStatusCode.OK, Answer(Account) + new string(' ', 100_000), stand.Funded);

            XahauFaucetException error = await Assert.ThrowsExactlyAsync<XahauFaucetException>(() => FundAsync(stand, faucet));

            StringAssert.Contains(error.Message, "too long");
        }

        [TestMethod]
        public async Task TestUXahauFaucet_AnErrorAfterTheRequestSaysThatTheFaucetWasAsked()
        {
            await using Stand stand = await Stand.ConnectAsync(21338, "1000000000", afterAsking: 0);
            // The balance cannot be read once the faucet has been asked.
            Faucet faucet = new(HttpStatusCode.OK, Answer(Account), () => stand.Client.Dispose());

            XahauFaucetException error = await Assert.ThrowsExactlyAsync<XahauFaucetException>(() => FundAsync(stand, faucet));

            StringAssert.Contains(error.Message, "has been asked");
        }

        private static Task<XahauFaucetResult> FundAsync(Stand stand, Faucet faucet, TimeSpan? limit = null)
            => XahauFaucet.FundAsync(
                stand.Client, Account, new HttpClient(faucet), TimeSpan.FromMilliseconds(1),
                limit ?? TimeSpan.FromSeconds(30), CancellationToken.None);

        /// <summary>A node on which the account appears some questions after the faucet was asked.</summary>
        private sealed class Stand : IAsyncDisposable
        {
            private ScriptedNode _node = null!;
            private int _questionsLeft;
            private volatile bool _asked;

            internal XahauClient Client { get; private set; } = null!;

            internal void Funded() => _asked = true;

            internal static async Task<Stand> ConnectAsync(uint network, string balance, int afterAsking, string? named = null, bool namesTheMissing = true)
            {
                Stand stand = new() { _questionsLeft = afterAsking };
                stand._node = new ScriptedNode((session, request) =>
                {
                    if (request.Command == "server_info")
                        return session.AnswerAsync(request, $$$"""{"info":{"network_id":{{{network}}}}}""");
                    return stand._asked && stand._questionsLeft-- <= 0
                        ? session.AnswerAsync(request, $$$"""
                            {"account_data":{"LedgerEntryType":"AccountRoot","Account":"{{{named ?? Account}}}","Balance":"{{{balance}}}"},
                             "ledger_index":5,"validated":true}
                            """)
                        : namesTheMissing ? LedgerNode.FailAsync(session, request, "actNotFound", $"\"account\":\"{Account}\"")
                        : session.FailAsync(request, "actNotFound");
                });
                stand.Client = new XahauClient(
                    stand._node.Url,
                    network == 21338 ? XahauNetwork.Testnet : XahauNetwork.Mainnet,
                    new TransportOptions { UseCustomPing = false });
                await stand.Client.Connect();
                return stand;
            }

            public async ValueTask DisposeAsync()
            {
                await Client.DisposeAsync();
                _node.Dispose();
            }
        }

        private sealed class Faucet(HttpStatusCode status, string body, Action asked) : HttpMessageHandler
        {
            internal string? Request { get; private set; }

            internal string? Body { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Request = $"{request.Method} {request.RequestUri}";
                Body = await request.Content!.ReadAsStringAsync(cancellationToken);
                asked();
                return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            }
        }
    }
}
