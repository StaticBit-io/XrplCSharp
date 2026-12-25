using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;
using Xahau.Utils;

using Xrpl.Tests;

namespace Xahau.Tests
{
    /// <summary>
    /// The positive control of the explorer example: a run that reports nothing proves something only if the program
    /// does report what is wrong. The program runs as a process of its own against a scripted node.
    /// </summary>
    [TestClass]
    public class TestUExplorer
    {
        private const string Sender = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string Issuer = "rrrrrrrrrrrrrrrrrrrrBZbvji";
        private const string Id = "1111111111111111111111111111111111111111111111111111111111111111";

        private const string Unchanged = "found: no unknown member or type";

        [TestMethod]
        public async Task TestUExplorer_ReportsWhatIsUnknownAndWhatDiffers()
        {
            Sample sample = new();
            // What no class knows, in each place the design names.
            sample.Header["InventedInHeader"] = 1;
            sample.Json["InventedInTransaction"] = 1;
            sample.FinalFields["InventedInFields"] = 1;
            sample.Execution["InventedInExecution"] = 1;
            // Differences that are none only to a lenient comparison: the case of a blob, and two numbers that a
            // decimal holds as zero.
            sample.Json["Memos"]![0]!["Memo"]!["MemoData"] = "abcd";
            sample.LineBalance["value"] = "1e-40";

            (int exit, string output) = await RunAsync(Node(sample.Answer), "--from", "5", "--count", "1", "--binary");

            Assert.AreEqual(1, exit, output);
            StringAssert.Contains(output, "unknown member: ledger.InventedInHeader");
            StringAssert.Contains(output, "unknown member: ledger.transactions[].InventedInTransaction");
            StringAssert.Contains(output,
                "unknown member: ledger.transactions[].meta.AffectedNodes[].ModifiedNode.FinalFields.InventedInFields");
            StringAssert.Contains(output,
                "unknown member: ledger.transactions[].meta.HookExecutions[].HookExecution.InventedInExecution");
            StringAssert.Contains(output, "differs: tx.Memos[].Memo.MemoData");
            StringAssert.Contains(output, "differs: meta.AffectedNodes[].ModifiedNode.FinalFields.Balance.value");
            Assert.IsFalse(output.Contains(Unchanged, StringComparison.Ordinal), output);
        }

        /// <summary>The two notations of one number, and of a 64-bit one, are no difference.</summary>
        [TestMethod]
        public async Task TestUExplorer_AcceptsWhatOnlyIsWrittenDifferently()
        {
            Sample sample = new();
            sample.FinalFields["TouchCount"] = "a6";
            sample.LineBalance["value"] = "15e-1";

            (int exit, string output) = await RunAsync(Node(sample.Answer), "--from", "5", "--count", "1", "--binary");

            Assert.AreEqual(0, exit, output);
            StringAssert.Contains(output, Unchanged);
            StringAssert.Contains(output, "transactions compared as JSON and as bytes: 1");
            StringAssert.Contains(output, "ledger entry types in metadata:");
            StringAssert.Contains(output, "AccountRoot: 1");
            StringAssert.Contains(output, "RippleState: 1");
        }

        [TestMethod]
        public async Task TestUExplorer_GoesOnAfterBytesThatTheCodecRefuses()
        {
            Sample refused = new(sequence: 1);
            Sample differing = new(sequence: 2);
            differing.Json["Memos"]![0]!["Memo"]!["MemoData"] = "abcd";

            (int exit, string output) = await RunAsync(
                Node(binary => Ledger(binary, binary ? refused.Binary("FFFF") : refused.JsonEntry(), differing.Entry(binary))),
                "--from", "5", "--count", "1", "--binary");

            Assert.AreEqual(1, exit, output);
            StringAssert.Contains(output, "the codec refuses the bytes: tx_blob");
            StringAssert.Contains(output, "differs: tx.Memos[].Memo.MemoData");
        }

        [TestMethod]
        [DataRow("""{"ledger_index":5,"validated":true}""")]
        [DataRow("""{"ledger":{"ledger_index":5,"closed":true},"ledger_index":5,"validated":true}""")]
        public async Task TestUExplorer_AnAnswerWithoutItsContentsIsAFinding(string answer)
        {
            (int exit, string output) = await RunAsync(Node(_ => answer), "--from", "5", "--count", "1");

            Assert.AreEqual(1, exit, output);
            StringAssert.Contains(output, "incomplete answer");
            Assert.IsFalse(output.Contains(Unchanged, StringComparison.Ordinal), output);
        }

        [TestMethod]
        public async Task TestUExplorer_HavingReadNothingIsNoSuccess()
        {
            (int exit, string output) = await RunAsync(Node(_ => null), "--from", "5", "--count", "2");

            Assert.AreEqual(1, exit, output);
            StringAssert.Contains(output, "ledgers the node does not have: 5-6");
            Assert.IsFalse(output.Contains(Unchanged, StringComparison.Ordinal), output);
        }

        [TestMethod]
        public async Task TestUExplorer_ANodeWithoutHistoryIsNoUsableNode()
        {
            (int exit, string output) = await RunAsync(Node(_ => null, complete: "empty"), "--count", "1");

            Assert.AreEqual(2, exit, output);
            Assert.IsFalse(output.Contains(Unchanged, StringComparison.Ordinal), output);
        }

        /// <param name="ledger">The result of <c>ledger</c> as JSON or as bytes; <c>null</c> for a ledger it does not have.</param>
        private static ScriptedNode Node(Func<bool, string?> ledger, string complete = "1-100")
            => new((session, request) =>
            {
                if (request.Command == "server_info")
                    return session.AnswerAsync(request, $$$"""{"info":{"network_id":21337,"complete_ledgers":"{{{complete}}}"}}""");
                using JsonDocument asked = JsonDocument.Parse(request.Text);
                bool binary = asked.RootElement.TryGetProperty("binary", out JsonElement value) && value.GetBoolean();
                return ledger(binary) is string result ? session.AnswerAsync(request, result) : session.FailAsync(request, "lgrNotFound");
            });

        private static string Ledger(bool binary, params JsonObject[] transactions)
        {
            JsonObject header = binary
                ? new JsonObject { ["closed"] = true }
                : new JsonObject { ["ledger_index"] = 5, ["ledger_hash"] = Id, ["closed"] = true };
            header["transactions"] = new JsonArray(transactions);
            return new JsonObject { ["ledger"] = header, ["ledger_hash"] = Id, ["ledger_index"] = 5, ["validated"] = true }
                .ToJsonString();
        }

        private static async Task<(int Exit, string Output)> RunAsync(ScriptedNode node, params string[] arguments)
        {
            using ScriptedNode served = node;
            ProcessStartInfo start = new("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Xahau.Examples.Explorer.dll"));
            foreach (string argument in new List<string>(arguments) { "--server", served.Url, "--delay", "0" })
                start.ArgumentList.Add(argument);

            using Process process = Process.Start(start)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> errors = process.StandardError.ReadToEndAsync();
            using CancellationTokenSource limit = new(TimeSpan.FromMinutes(2));
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("The explorer did not end.");
            }
            return (process.ExitCode, await output + await errors);
        }

        /// <summary>A transaction with its metadata, as the node writes it in JSON and as the codec writes its bytes.</summary>
        private sealed class Sample
        {
            private readonly string _blob;
            private readonly string _metaBlob;
            private readonly JsonObject _meta;

            internal Sample(int sequence = 1)
            {
                Json = JsonNode.Parse($$$"""
                    {"TransactionType":"Payment","Account":"{{{Sender}}}","Destination":"{{{Issuer}}}","Amount":"5",
                     "Fee":"10","Sequence":{{{sequence}}},"SigningPubKey":"","Memos":[{"Memo":{"MemoData":"ABCD"}}]}
                    """)!.AsObject();
                _meta = JsonNode.Parse($$$"""
                    {"TransactionIndex":0,"TransactionResult":"tesSUCCESS","AffectedNodes":[
                       {"ModifiedNode":{"LedgerEntryType":"AccountRoot","LedgerIndex":"{{{Id}}}",
                                        "FinalFields":{"Account":"{{{Sender}}}","Balance":"100","TouchCount":"a6"} } },
                       {"ModifiedNode":{"LedgerEntryType":"RippleState","LedgerIndex":"{{{Id}}}",
                                        "FinalFields":{"Balance":{"currency":"USD","issuer":"{{{Issuer}}}","value":"1.5"} } } } ],
                     "HookExecutions":[{"HookExecution":{"HookResult":3,"HookHash":"{{{Id}}}","HookAccount":"{{{Sender}}}",
                       "HookReturnCode":"0","HookReturnString":"","HookInstructionCount":"1","HookExecutionIndex":0,
                       "HookStateChangeCount":0,"HookEmitCount":0}}]}
                    """)!.AsObject();
                _blob = XahauProtocol.Codec.Encode(Json.DeepClone());

                // The bytes hold the other of two amounts that differ only where a decimal no longer looks.
                JsonNode encoded = _meta.DeepClone();
                encoded["AffectedNodes"]![1]!["ModifiedNode"]!["FinalFields"]!["Balance"]!["value"] = "1.5";
                _metaBlob = XahauProtocol.Codec.Encode(encoded);
            }

            internal JsonObject Header { get; } = new();

            internal JsonObject Json { get; }

            internal JsonNode FinalFields => _meta["AffectedNodes"]![0]!["ModifiedNode"]!["FinalFields"]!;

            internal JsonNode LineBalance => _meta["AffectedNodes"]![1]!["ModifiedNode"]!["FinalFields"]!["Balance"]!;

            internal JsonNode Execution => _meta["HookExecutions"]![0]!["HookExecution"]!;

            private string Hash => XahauBinary.ReadTransaction(_blob).Hash!;

            internal JsonObject JsonEntry()
                => new() { ["hash"] = Hash, ["tx_json"] = Json.DeepClone(), ["meta"] = _meta.DeepClone() };

            internal JsonObject Binary(string? blob = null)
                => new() { ["hash"] = Hash, ["tx_blob"] = blob ?? _blob, ["meta_blob"] = BytesOfMetadata() };

            internal JsonObject Entry(bool binary) => binary ? Binary() : JsonEntry();

            internal string Answer(bool binary)
            {
                string answer = Ledger(binary, Entry(binary));
                if (binary || Header.Count == 0)
                    return answer;
                JsonNode changed = JsonNode.Parse(answer)!;
                foreach ((string name, JsonNode? value) in Header)
                    changed["ledger"]![name] = value!.DeepClone();
                return changed.ToJsonString();
            }

            /// <summary>The bytes of the metadata; of an amount of 1e-40 in the JSON they hold 2e-40.</summary>
            private string BytesOfMetadata()
            {
                if ((string?)LineBalance["value"] != "1e-40")
                    return _metaBlob;
                JsonNode encoded = _meta.DeepClone();
                encoded["AffectedNodes"]![0]!["ModifiedNode"]!["FinalFields"]!.AsObject().Remove("InventedInFields");
                encoded["HookExecutions"]![0]!["HookExecution"]!.AsObject().Remove("InventedInExecution");
                encoded["AffectedNodes"]![1]!["ModifiedNode"]!["FinalFields"]!["Balance"]!["value"] = "2e-40";
                return XahauProtocol.Codec.Encode(encoded);
            }
        }
    }
}
