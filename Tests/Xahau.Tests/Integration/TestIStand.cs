using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;

using XahauProtocolTool;

namespace Xahau.Tests.Integration
{
    /// <summary>The stand is the network our definitions describe, and tests can use it.</summary>
    [TestClass]
    public class TestIStand
    {
        private const string AmendmentsIndex = "7DB0788C020F02780A673DC74757F23823FA3014C1866E72CC4CD8B226CD6EF4";

        [TestMethod]
        public async Task TestINode_IsTheReleaseOfSourceJsonOnTheMainnetId()
        {
            JsonNode info = (await XahauStand.CallAsync("server_info", new JsonObject()))["info"]!;

            Assert.AreEqual(21337u, info["network_id"]!.GetValue<uint>());
            Assert.AreEqual(XahauSource.Current.Release, info["build_version"]!.GetValue<string>());
        }

        [TestMethod]
        public async Task TestIWebSocketUrl_IsTheSameNode()
        {
            using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using ClientWebSocket socket = new ClientWebSocket();
            await socket.ConnectAsync(XahauStand.WebSocketUrl, limit.Token);
            await socket.SendAsync(
                Encoding.UTF8.GetBytes("{\"command\":\"server_info\"}"), WebSocketMessageType.Text, true, limit.Token);

            StringBuilder answer = new StringBuilder();
            byte[] buffer = new byte[16384];
            WebSocketReceiveResult received;
            do
            {
                received = await socket.ReceiveAsync(buffer, limit.Token);
                answer.Append(Encoding.UTF8.GetString(buffer, 0, received.Count));
            }
            while (!received.EndOfMessage);

            JsonNode overHttp = await XahauStand.CallAsync("server_info", new JsonObject());
            JsonNode overWebSocket = JsonNode.Parse(answer.ToString())!["result"]!;
            Assert.AreEqual(
                overHttp["info"]!["pubkey_node"]!.GetValue<string>(), overWebSocket["info"]!["pubkey_node"]!.GetValue<string>());
        }

        [TestMethod]
        public async Task TestIDefinitions_AreOurs()
        {
            JsonObject answer = await XahauStand.CallAsync("server_definitions", new JsonObject());
            Assert.AreEqual("XAH", answer["native_currency_code"]!.GetValue<string>());

            List<string> warnings = new List<string>();
            IReadOnlyList<string> differences = ProtocolDiff.Compare(
                JsonNode.Parse(XahauProtocol.DefinitionsJson)!.AsObject(),
                ProtocolSnapshot.StaticSections(answer, warnings),
                XahauSource.Current.Amendments,
                answer["features"]!.AsObject());

            Assert.AreEqual(0, differences.Count, string.Join('\n', differences));
            Assert.AreEqual(0, warnings.Count, string.Join('\n', warnings));
        }

        [TestMethod]
        public async Task TestIAmendments_OfTheLedgerAreThoseOfSourceJson()
        {
            JsonObject answer = await XahauStand.CallAsync(
                "ledger_entry", new JsonObject { ["index"] = AmendmentsIndex, ["ledger_index"] = "validated" });

            // If this fails after a change of source.json, xahau-genesis.json has to be generated again.
            CollectionAssert.AreEquivalent(
                XahauSource.Current.Amendments.Where(a => a.EnabledInLedger).Select(a => a.Id).ToList(),
                answer["node"]!["Amendments"]!.AsArray().Select(id => id!.GetValue<string>()).ToList());
        }

        [TestMethod]
        public async Task TestIAccount_IsFundedAndPaysAnotherOne()
        {
            TestAccount sender = await XahauStand.FundAsync(50_000_000);
            TestAccount receiver = await XahauStand.FundAsync(20_000_000);

            JsonNode result = await XahauStand.SubmitAsync(Payment(sender, receiver.Address, "10000000"), sender.Secret);

            Assert.AreEqual("tesSUCCESS", result["engine_result"]!.GetValue<string>());
            Assert.IsTrue(result["validated"]!.GetValue<bool>());
            Assert.AreEqual("30000000", await BalanceAsync(receiver));
            ulong fee = ulong.Parse(result["tx_json"]!["Fee"]!.GetValue<string>());
            Assert.AreEqual((40_000_000 - fee).ToString(), await BalanceAsync(sender));
        }

        [TestMethod]
        public async Task TestIAccounts_CanBeFundedAtTheSameTime()
        {
            TestAccount[] accounts = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => XahauStand.FundAsync(5_000_000)));

            Assert.AreEqual(10, accounts.Select(account => account.Address).Distinct().Count());
            foreach (TestAccount account in accounts)
                Assert.AreEqual("5000000", await BalanceAsync(account));
        }

        [TestMethod]
        public async Task TestISubmit_TellsAFailureInALedgerFromARefusal()
        {
            TestAccount sender = await XahauStand.FundAsync(5_000_000);
            TestAccount unfunded = await NewAccountAsync();

            // Less than the reserve does not create an account, but it costs the fee.
            JsonNode failed = await XahauStand.SubmitAsync(Payment(sender, unfunded.Address, "1"), sender.Secret);
            Assert.AreEqual("tecNO_DST_INSUF_NATIVE", failed["engine_result"]!.GetValue<string>());
            Assert.IsTrue(failed["validated"]!.GetValue<bool>());

            JsonNode refused = await XahauStand.SubmitAsync(Payment(sender, sender.Address, "1"), sender.Secret);
            Assert.AreEqual("temREDUNDANT", refused["engine_result"]!.GetValue<string>());
            Assert.IsFalse(refused["validated"]!.GetValue<bool>());
        }

        private static async Task<TestAccount> NewAccountAsync()
        {
            JsonObject wallet = await XahauStand.CallAsync("wallet_propose", new JsonObject());
            return new TestAccount(wallet["account_id"]!.GetValue<string>(), wallet["master_seed"]!.GetValue<string>());
        }

        private static async Task<string> BalanceAsync(TestAccount account)
            => (await XahauStand.AccountAsync(account.Address))["Balance"]!.GetValue<string>();

        private static JsonObject Payment(TestAccount sender, string destination, string drops) => new JsonObject
        {
            ["TransactionType"] = "Payment",
            ["Account"] = sender.Address,
            ["Destination"] = destination,
            ["Amount"] = drops,
        };
    }
}
