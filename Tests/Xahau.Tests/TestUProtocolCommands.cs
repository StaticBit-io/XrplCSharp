using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;

using XahauProtocolTool;

namespace Xahau.Tests
{
    /// <summary>The commands of the tool against a GitHub and a node that exist only here.</summary>
    [TestClass]
    public class TestUProtocolCommands
    {
        private const string Release = "2030.1.1-release+1";
        private const string Old = "old";

        private static readonly string Cron = new string('1', 64);
        private static readonly string Escrow = new string('4', 64);

        private string _folder = string.Empty;

        [TestInitialize]
        public void CreateFiles()
        {
            _folder = Directory.CreateTempSubdirectory("xahau-protocol-").FullName;
            File.WriteAllText(DefinitionsFile, Old);
            File.WriteAllText(SourceFile, Old);
        }

        [TestCleanup]
        public void RemoveFiles() => Directory.Delete(_folder, recursive: true);

        private string DefinitionsFile => Path.Combine(_folder, "definitions.json");

        private string SourceFile => Path.Combine(_folder, "source.json");

        [TestMethod]
        public async Task TestUUpdate_WritesAllFiles()
        {
            (int code, string errors) = await UpdateAsync(new FakeServers());

            Assert.AreEqual(0, code, errors);
            XahauSource source = XahauSource.FromJson(await File.ReadAllTextAsync(SourceFile));
            Assert.AreEqual(Release, source.Release);
            Assert.AreEqual(
                source.DefinitionsSha256, XahauSource.HashDefinitions(await File.ReadAllTextAsync(DefinitionsFile)));
            Assert.AreEqual(
                XahauProtocol.ReadResource("Xahau.Protocol.transactions.json"),
                await File.ReadAllTextAsync(Path.Combine(_folder, "transactions.json")));
            foreach (string table in new[] { "ledger-entries.json", "inner-objects.json" })
            {
                Assert.AreEqual(
                    XahauProtocol.ReadResource("Xahau.Protocol." + table),
                    await File.ReadAllTextAsync(Path.Combine(_folder, table)));
            }
            Assert.IsTrue(File.Exists(Path.Combine(_folder, "xahaud", "transactions.macro")));
            Assert.IsTrue(File.Exists(Path.Combine(_folder, "xahaud", "LICENSE.md")));
            Assert.IsTrue(File.Exists(Path.Combine(_folder, "xahaud", "features.macro")));
            JsonNode cron = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_folder, "amendments.json")))!
                ["amendments"]!.AsArray().Single(a => a!["name"]!.GetValue<string>() == "Cron")!;
            CollectionAssert.AreEqual(
                new[]
                {
                    "src/libxrpl/protocol/RippleCalc.cpp", "src/xrpld/app/paths/RippleCalc.cpp", "src/xrpld/ledger/RippleCalc.cpp",
                },
                cron["askedIn"]!.AsArray().Select(path => path!.GetValue<string>()).ToArray());
        }

        [TestMethod]
        public async Task TestUUpdate_WritesNothingForASourceItDoesNotUnderstand()
        {
            (int code, string errors) = await UpdateAsync(new FakeServers { BrokenSource = "transactions.macro" });

            AssertRefused(code, errors, "transactions.macro:");
            Assert.IsFalse(Directory.Exists(Path.Combine(_folder, "xahaud")));
        }

        [TestMethod]
        public async Task TestUTable_IsRewrittenFromTheCopiesAndCheckedAgainstThePinnedSources()
        {
            Assert.AreEqual(0, (await UpdateAsync(new FakeServers())).Code);
            string table = Path.Combine(_folder, "transactions.json");
            string written = await File.ReadAllTextAsync(table);
            await File.WriteAllTextAsync(table, Old);

            Assert.AreEqual(1, await Program.RunAsync(new[] { "table", "--check" }, new FakeServers(), _folder));
            Assert.AreEqual(0, await Program.RunAsync(new[] { "table" }, new FakeServers(), _folder));
            Assert.AreEqual(written, await File.ReadAllTextAsync(table));
            Assert.AreEqual(0, await Program.RunAsync(new[] { "table", "--check" }, new FakeServers(), _folder));

            await File.AppendAllTextAsync(Path.Combine(_folder, "xahaud", "TxFlags.h"), "// edited\n");
            Assert.AreEqual(1, await Program.RunAsync(new[] { "table", "--check" }, new FakeServers(), _folder));
        }

        [TestMethod]
        public async Task TestUTable_RefusesACommitWithoutAFileItSearches()
        {
            Assert.AreEqual(0, (await UpdateAsync(new FakeServers())).Code);

            FakeServers servers = new FakeServers { Missing = "src/xrpld/app/tx/detail/CreateOffer.cpp" };
            Assert.AreEqual(2, await Program.RunAsync(new[] { "table" }, servers, _folder));
        }

        [TestMethod]
        public async Task TestUUpdate_RefusesANodeThatRunsAnotherRelease()
        {
            (int code, string errors) = await UpdateAsync(new FakeServers { Build = "2030.2.2-release+2" });

            AssertRefused(code, errors, "2030.2.2-release+2");
        }

        [TestMethod]
        public async Task TestUUpdate_SaysThatTheNodeGivesNoBuildVersion()
        {
            (int code, string errors) = await UpdateAsync(new FakeServers { Build = null });

            AssertRefused(code, errors, "build_version");
        }

        [TestMethod]
        public async Task TestUUpdate_RefusesAnErrorOfTheNode()
        {
            (int code, string errors) = await UpdateAsync(new FakeServers { DefinitionsError = "noPermission" });

            AssertRefused(code, errors, "noPermission");
        }

        [TestMethod]
        public async Task TestUUpdate_RefusesABinaryThatDoesNotMatchItsDigest()
        {
            (int code, string errors) = await UpdateAsync(new FakeServers { Downloaded = "another binary" });

            AssertRefused(code, errors, "hashes to");
        }

        [TestMethod]
        public async Task TestUUpdate_RefusesANodeThatListsNoAmendments()
        {
            (int code, string errors) = await UpdateAsync(new FakeServers { Features = new JsonObject() });

            AssertRefused(code, errors, "amendment");
        }

        [TestMethod]
        public async Task TestUUpdate_LeavesBothFilesWhenOneCannotBeWritten()
        {
            // A folder where the second file is to be written first.
            Directory.CreateDirectory(SourceFile + ".tmp");

            (int code, string errors) = await UpdateAsync(new FakeServers());

            AssertRefused(code, errors, "source.json.tmp");
            Assert.IsFalse(File.Exists(DefinitionsFile + ".tmp"));
            // The warnings are those of the answer, not of the writing, and are not lost with it.
            StringAssert.Contains(errors, "warning: retired");
        }

        [TestMethod]
        public async Task TestUUpdate_ChangesNothingWhenTheLastFilesCannotTakeTheirPlace()
        {
            // A folder with the name of a file: writing beside it works, and only the rename fails, after others were done.
            Directory.CreateDirectory(Path.Combine(_folder, "inner-objects.json"));

            (int code, string errors) = await UpdateAsync(new FakeServers());

            AssertRefused(code, errors, "failed");
            Assert.IsFalse(File.Exists(Path.Combine(_folder, "transactions.json")));
            CollectionAssert.AreEquivalent(
                new[] { DefinitionsFile, SourceFile },
                Directory.GetFiles(_folder, "*", SearchOption.AllDirectories));
        }

        [TestMethod]
        [Timeout(60_000)]
        public async Task TestUDownload_EndsWhenTheBinaryStopsArriving()
        {
            using HttpClient http = new HttpClient(new FakeServers { Stalls = true });
            ReleaseClient github = new ReleaseClient(http, TimeSpan.FromMilliseconds(200));

            await Assert.ThrowsExactlyAsync<TimeoutException>(
                () => github.BinarySha256Async(Release, CancellationToken.None));
        }

        private void AssertRefused(int code, string errors, string reason)
        {
            Assert.AreEqual(2, code, errors);
            StringAssert.Contains(errors, reason);
            Assert.AreEqual(Old, File.ReadAllText(DefinitionsFile));
            Assert.AreEqual(Old, File.ReadAllText(SourceFile));
        }

        // The tool writes to the console of the process; the tests of one class run one after another.
        private async Task<(int Code, string Errors)> UpdateAsync(FakeServers servers)
        {
            TextWriter console = Console.Error;
            using StringWriter errors = new StringWriter();
            Console.SetError(errors);
            try
            {
                int code = await Program.RunAsync(new[] { "update", "https://node.test", Release }, servers, _folder);
                return (code, errors.ToString());
            }
            finally
            {
                Console.SetError(console);
            }
        }

        private sealed class EndlessContent : HttpContent
        {
            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
                => SerializeToStreamAsync(stream, context, CancellationToken.None);

            protected override Task SerializeToStreamAsync(
                Stream stream, TransportContext? context, CancellationToken cancellationToken)
                => Task.Delay(Timeout.Infinite, cancellationToken);

            protected override bool TryComputeLength(out long length)
            {
                length = 0;
                return false;
            }
        }

        private sealed class FakeServers : HttpMessageHandler
        {
            private const string Binary = "the binary";

            private const string Macro = """
                XRPL_FEATURE(Cron, Supported::yes, VoteBehavior::DefaultNo)
                XRPL_RETIRE(Escrow)
                """;

            internal string? Build { get; init; } = Release;

            internal string Downloaded { get; init; } = Binary;

            /// <summary>A file that the commit does not have.</summary>
            internal string? Missing { get; init; }

            internal string? DefinitionsError { get; init; }

            /// <summary>A source file that has a line more than the generator understands.</summary>
            internal string? BrokenSource { get; init; }

            /// <summary>The binary starts to arrive and never ends.</summary>
            internal bool Stalls { get; init; }

            internal JsonObject Features { get; init; } = new JsonObject
            {
                [Cron] = Feature("Cron", enabled: true),
                [Escrow] = Feature("Escrow", enabled: false),
            };

            private static JsonObject Feature(string name, bool enabled)
                => new JsonObject { ["name"] = name, ["enabled"] = enabled, ["ledger_enabled"] = enabled };

            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Uri url = request.RequestUri!;
                string body = url.Host switch
                {
                    "api.github.com" => url.AbsolutePath.Contains("/releases/") ? ReleaseAnswer()
                        : url.AbsolutePath.Contains("/git/trees/") ? TreeAnswer()
                        : TagAnswer(),
                    "raw.githubusercontent.com" => url.AbsolutePath.EndsWith("/RippleCalc.cpp", StringComparison.Ordinal)
                        ? "// view.rules().enabled(featureEscrow)\nif (view.rules().enabled(featureCron)) {}"
                        : AmendmentTable.SearchedFiles.Any(path => url.AbsolutePath.EndsWith(path, StringComparison.Ordinal))
                            ? "nothing is asked here"
                            : Source(url.Segments[^1]),
                    "download.test" => Downloaded,
                    "node.test" => NodeAnswer(await request.Content!.ReadAsStringAsync(cancellationToken)),
                    _ => throw new InvalidOperationException($"Nothing answers at {url}."),
                };
                HttpContent content = Stalls && url.Host == "download.test" ? new EndlessContent() : new StringContent(body);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }

            private string Source(string file)
            {
                if (file == "features.macro")
                    return Macro;
                string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "xahaud", file));
                return file == BrokenSource ? text + "\nsomething new;\n" : text;
            }

            private string TreeAnswer()
            {
                IEnumerable<string> paths = AmendmentTable.SearchedFiles
                    .Append("src/xrpld/app/paths/RippleCalc.cpp")
                    .Append("src/xrpld/ledger/RippleCalc.cpp")
                    .Append("src/libxrpl/protocol/RippleCalc.cpp")
                    .Where(path => path != Missing);
                JsonArray tree = new JsonArray(paths
                    .Select(path => (JsonNode?)new JsonObject { ["path"] = path, ["type"] = "blob" })
                    .ToArray());
                return new JsonObject { ["tree"] = tree, ["truncated"] = false }.ToJsonString();
            }

            private static string TagAnswer()
                => new JsonObject
                {
                    ["object"] = new JsonObject { ["type"] = "commit", ["sha"] = new string('a', 40) },
                }.ToJsonString();

            private static string ReleaseAnswer()
                => new JsonObject
                {
                    ["assets"] = new JsonArray(new JsonObject
                    {
                        ["name"] = Release,
                        ["digest"] = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Binary))),
                        ["browser_download_url"] = "https://download.test/binary",
                    }),
                }.ToJsonString();

            private string NodeAnswer(string request)
            {
                JsonObject result = JsonNode.Parse(request)!["method"]!.GetValue<string>() switch
                {
                    "server_info" => new JsonObject { ["info"] = new JsonObject { ["build_version"] = Build } },
                    "server_definitions" => Definitions(),
                    "ledger_entry" => new JsonObject
                    {
                        ["node"] = new JsonObject { ["Amendments"] = new JsonArray(Cron) },
                        ["ledger_index"] = 5,
                    },
                    string method => throw new InvalidOperationException($"The node has no {method}."),
                };
                result["status"] ??= "success";
                return new JsonObject { ["result"] = result }.ToJsonString();
            }

            private JsonObject Definitions()
            {
                if (DefinitionsError is not null)
                    return new JsonObject { ["status"] = "error", ["error"] = DefinitionsError };

                JsonObject answer = JsonNode.Parse(XahauProtocol.DefinitionsJson)!.AsObject();
                answer["features"] = Features.DeepClone();
                answer["hash"] = new string('B', 64);
                return answer;
            }
        }
    }
}
