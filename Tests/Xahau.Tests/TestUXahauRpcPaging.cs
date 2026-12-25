using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Methods;

using Xrpl.AddressCodec;
using Xrpl.Client.Exceptions;
using Xrpl.Core;
using Xrpl.Tests;

namespace Xahau.Tests
{
    /// <summary>The walk over the pages of an answer, against a scripted node.</summary>
    [TestClass]
    public class TestUXahauRpcPaging
    {
        private const string Account = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string Info = "{\"info\":{\"network_id\":21337},\"native_currency_code\":\"XAH\"}";

        [TestMethod]
        public async Task TestUPages_ComeFromTheLedgerOfTheFirstOne_AlsoWhenEmpty()
        {
            using ScriptedNode node = Node(
                "{\"ledger_hash\":\"AA\",\"ledger_index\":10,\"lines\":[],\"marker\":\"m1\"}",
                "{\"ledger_hash\":\"AA\",\"ledger_index\":10,\"lines\":[],\"marker\":\"m2\"}",
                "{\"ledger_hash\":\"AA\",\"ledger_index\":10,\"lines\":[{\"account\":\"x\"}]}");
            using XahauClient client = new(node.Url, XahauNetwork.Mainnet);
            await client.Connect();
            AccountLinesRequest request = new() { Account = Account };

            List<AccountLinesResponse> pages = new();
            await foreach (XahauResponse<AccountLinesResponse> page in client.RequestPages(request))
                pages.Add(page.Result);

            Assert.AreEqual(3, pages.Count);
            Assert.AreEqual(1, pages.Sum(page => page.Lines!.Count));
            JsonNode[] sent = await SentAsync(node, "account_lines");
            Assert.AreEqual("validated", sent[0]["ledger_index"]!.GetValue<string>());
            Assert.IsNull(sent[0]["marker"]);
            Assert.AreEqual("AA", sent[1]["ledger_hash"]!.GetValue<string>());
            Assert.IsNull(sent[1]["ledger_index"]);
            Assert.AreEqual("m1", sent[1]["marker"]!.GetValue<string>());
            Assert.AreEqual("m2", sent[2]["marker"]!.GetValue<string>());
            // The request of the caller is not touched.
            Assert.IsNull(request.Ledger);
            Assert.IsNull(request.Marker);
        }

        [TestMethod]
        public async Task TestUHistory_IsPinnedToTheRangeOfTheFirstPage()
        {
            using ScriptedNode node = Node(
                "{\"ledger_index_min\":3,\"ledger_index_max\":90,\"transactions\":[],\"marker\":{\"ledger\":50,\"seq\":2}}",
                "{\"ledger_index_min\":3,\"ledger_index_max\":90,\"transactions\":[]}");
            using XahauClient client = new(node.Url, XahauNetwork.Mainnet);
            await client.Connect();

            await foreach (XahauResponse<AccountTransactionsResponse> _ in
                client.RequestPages(new AccountTransactionsRequest { Account = Account }))
            {
            }

            JsonNode[] sent = await SentAsync(node, "account_tx");
            Assert.IsNull(sent[0]["ledger_index"]);
            Assert.IsNull(sent[0]["ledger_index_min"]);
            Assert.AreEqual(3, sent[1]["ledger_index_min"]!.GetValue<int>());
            Assert.AreEqual(90, sent[1]["ledger_index_max"]!.GetValue<int>());
            Assert.AreEqual("{\"ledger\":50,\"seq\":2}", sent[1]["marker"]!.ToJsonString());
        }

        [TestMethod]
        [DataRow(1u, "{\"ledger_index_min\":40,\"ledger_index_max\":90,\"transactions\":[]}")]
        [DataRow(1u, "{\"ledger_index_min\":3,\"ledger_index_max\":60,\"transactions\":[]}")]
        [DataRow(2u, "{\"ledger_index_min\":40,\"ledger_index_max\":90,\"transactions\":[]}")]
        [DataRow(1u, "{\"transactions\":[]}")]
        public async Task TestUHistoryThatANodeHasLost_FailsTheWalk(uint version, string second)
        {
            // Version 1 moves the bounds to what the node still has and says nothing else (AccountTx.cpp getLedgerRange).
            using ScriptedNode node = Node(
                "{\"ledger_index_min\":3,\"ledger_index_max\":90,\"transactions\":[],\"marker\":{\"ledger\":50,\"seq\":2}}",
                second);
            using XahauClient client = new(node.Url, XahauNetwork.Mainnet);
            await client.Connect();
            int pages = 0;

            XrplException error = await Assert.ThrowsExactlyAsync<XrplException>(async () =>
            {
                await foreach (XahauResponse<AccountTransactionsResponse> _ in client.RequestPages(
                    new AccountTransactionsRequest { Account = Account, ApiVersion = version }))
                {
                    pages++;
                }
            });

            StringAssert.Contains(error.Message, "history");
            Assert.AreEqual(1, pages, "the short page must not be handed out");
        }

        [TestMethod]
        public async Task TestURepeatedMarker_EndsTheWalkWithAnError()
        {
            using ScriptedNode node = Node(
                "{\"ledger_hash\":\"AA\",\"state\":[],\"marker\":\"same\"}",
                "{\"ledger_hash\":\"AA\",\"state\":[],\"marker\":\"same\"}");
            using XahauClient client = new(node.Url, XahauNetwork.Mainnet);
            await client.Connect();
            int pages = 0;

            await Assert.ThrowsExactlyAsync<XrplException>(async () =>
            {
                await foreach (XahauResponse<LedgerDataResponse> _ in client.RequestPages(new LedgerDataRequest()))
                {
                    // A walk that did not notice would never end.
                    if (++pages > 5)
                        break;
                }
            });

            Assert.AreEqual(2, pages);
        }

        [TestMethod]
        public async Task TestUADroppedLedger_FailsTheWalk()
        {
            using ScriptedNode node = new((session, request) => request.Command == "server_info"
                ? session.AnswerAsync(request, Info)
                : session.Requests.Items.Count(sent => sent.Command == "account_objects") == 1
                    ? session.AnswerAsync(request, "{\"ledger_index\":10,\"account_objects\":[],\"marker\":\"m\"}")
                    : session.FailAsync(request, "lgrNotFound"));
            using XahauClient client = new(node.Url, XahauNetwork.Mainnet);
            await client.Connect();

            XahauNodeException error = await Assert.ThrowsExactlyAsync<XahauNodeException>(async () =>
            {
                await foreach (XahauResponse<AccountObjectsResponse> _ in
                    client.RequestPages(new AccountObjectsRequest { Account = Account }))
                {
                }
            });

            Assert.AreEqual("lgrNotFound", error.Error);
            Assert.AreEqual(10, (await SentAsync(node, "account_objects"))[1]["ledger_index"]!.GetValue<int>());
        }

        [TestMethod]
        public async Task TestUCancellationAndTheOpenLedger()
        {
            using ScriptedNode node = Node("{\"ledger_hash\":\"AA\",\"state\":[],\"marker\":\"m\"}");
            using XahauClient client = new(node.Url, XahauNetwork.Mainnet);
            await client.Connect();
            using CancellationTokenSource source = new();

            await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            {
                await foreach (XahauResponse<LedgerDataResponse> _ in
                    client.RequestPages(new LedgerDataRequest()).WithCancellation(source.Token))
                {
                    source.Cancel();
                }
            });
            await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
            {
                await foreach (XahauResponse<LedgerDataResponse> _ in
                    client.RequestPages(new LedgerDataRequest { Ledger = XahauLedgerSpecifier.Current }))
                {
                }
            });

            Assert.AreEqual(1, (await SentAsync(node, "ledger_data")).Length);
        }

        [TestMethod]
        public async Task TestUClient_SendsTheClassicAddressAndRefusesTheOtherNetwork()
        {
            using ScriptedNode node = Node("{}");
            using XahauClient client = new(node.Url, XahauNetwork.Mainnet);
            await client.Connect();

            await client.Request<AccountCurrenciesResponse>(new AccountCurrenciesRequest
            {
                Account = XrplAddressCodec.ClassicAddressToXAddress(Account, null, isTest: false),
            });
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.Request<AccountCurrenciesResponse>(
                new AccountCurrenciesRequest
                {
                    Account = XrplAddressCodec.ClassicAddressToXAddress(Account, null, isTest: true),
                }));

            Assert.AreEqual(Account, (await SentAsync(node, "account_currencies")).Single()["account"]!.GetValue<string>());
        }

        /// <summary>A node that answers server_info, and every other request with the next of these results.</summary>
        private static ScriptedNode Node(params string[] results)
        {
            int next = -1;
            return new ScriptedNode((session, request) => session.AnswerAsync(
                request,
                request.Command == "server_info"
                    ? Info
                    : results[Math.Min(Interlocked.Increment(ref next), results.Length - 1)]));
        }

        private static async Task<JsonNode[]> SentAsync(ScriptedNode node, string command)
        {
            NodeSession session = await node.SessionAsync(0);
            return session.Requests.Items.Where(request => request.Command == command)
                .Select(request => JsonNode.Parse(request.Text)!).ToArray();
        }
    }
}
