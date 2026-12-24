using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using XahauVectorsTool;

namespace Xahau.Tests
{
    /// <summary>The vector tool against a node that exists only here.</summary>
    [TestClass]
    public class TestUVectorTool
    {
        private const uint Ledger = 7;
        private static readonly string Index = new string('2', 64);

        [TestMethod]
        public async Task TestUAChosenObjectThatIsMissing_IsAnErrorAndNoFileChanges()
        {
            string folder = Directory.CreateTempSubdirectory("xahau-vectors-").FullName;
            try
            {
                string[] names = { "tx.json", "meta.json", "entry.json" };
                foreach (string name in names)
                    File.WriteAllText(Path.Combine(folder, name), "old");

                using HttpClient http = new HttpClient(new NodeWithoutObjects());
                NodeClient node = new NodeClient(http, new Uri("http://node.test"), TimeSpan.Zero);
                Collector collector = new Collector(new System.Collections.Generic.Dictionary<string, NodeClient>
                {
                    ["mainnet"] = node,
                });
                await collector.ReadLedgerAsync("mainnet", Ledger, CancellationToken.None);

                InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => VectorFiles.WriteAsync(collector, folder, CancellationToken.None));

                StringAssert.Contains(error.Message, Index);
                StringAssert.Contains(error.Message, "ledger 7");
                Assert.AreEqual(names.Length, Directory.GetFiles(folder).Length);
                foreach (string name in names)
                    Assert.AreEqual("old", File.ReadAllText(Path.Combine(folder, name)), name);
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        /// <summary>Has one ledger with one transaction, and none of the objects its metadata names.</summary>
        private sealed class NodeWithoutObjects : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                JsonNode call = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
                string result = call["method"]!.GetValue<string>() == "ledger_entry"
                    ? """{"status":"error","error":"entryNotFound"}"""
                    : Transactions(call["params"]![0]!["binary"]!.GetValue<bool>());
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"result":{{result}}}""", Encoding.UTF8, "application/json"),
                };
            }

            private static string Transactions(bool binary)
            {
                string transaction = binary
                    ? """{"hash":"AA","tx_blob":"00","meta_blob":"00"}"""
                    : $$$"""
                        {"hash":"AA","tx_json":{"TransactionType":"Payment"},"meta":{"AffectedNodes":[
                        {"ModifiedNode":{"LedgerEntryType":"AccountRoot","LedgerIndex":"{{{Index}}}"}}]}}
                        """;
                return $$$"""{"status":"success","ledger":{"transactions":[{{{transaction}}}]}}""";
            }
        }
    }
}
