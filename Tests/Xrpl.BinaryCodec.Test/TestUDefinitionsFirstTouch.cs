using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Enums;
using Xrpl.BinaryCodec.Types;

namespace XrplTests.BinaryCodecLib
{
    /// <summary>
    /// Whatever a process touches first, the protocol tables are complete and the bytes are the same. Each case runs
    /// in a process of its own, <c>Tests/CodecFirstTouch</c>.
    /// </summary>
    [TestClass]
    public class TestUDefinitionsFirstTouch
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

        private const string Account = "14B5F762798A53D543A014CAF8B297CFF8F2F937E8";
        private const string XrplBytes = "xrpl:1200082200000001240000000520190000000381" + Account;
        private const string XahauBytes = "xahau:12002D220000000124000000057503AABBCC81" + Account;

        [TestMethod]
        public Task TestUFirstTouch_XrplDefinitions() => AssertOutput("xrpl", XrplBytes);

        [TestMethod]
        public Task TestUFirstTouch_XahauDefinitions() => AssertOutput("xahau", XahauBytes, XrplBytes);

        [TestMethod]
        public Task TestUFirstTouch_StaticField() => AssertOutput("flags", XrplBytes);

        [TestMethod]
        public Task TestUFirstTouch_Decode() => AssertOutput("decode", XrplBytes);

        [TestMethod]
        public Task TestUFirstTouch_ParallelThreads()
            => AssertOutput("parallel", Enumerable.Repeat(XrplBytes, 8).Concat(Enumerable.Repeat(XahauBytes, 8)).ToArray());

        [TestMethod]
        public Task TestUCallerFields_KeepWorking() => AssertLines(
            "caller",
            "type: 10C80007 {\"CallerType\":\"OfferCreate\"} OfferCreate",
            "entry: 10C90061 {\"CallerEntry\":\"AccountRoot\"} AccountRoot",
            "result: 0010C864 {\"CallerResult\":\"tecCLAIM\"} tecCLAIM",
            "both delegates: 20C800000005 {\"CallerBoth\":6}",
            "only FromJson: 20C900000005 {\"CallerJson\":5}",
            "only FromParser: 20CA00000005 {\"CallerParser\":6}",
            "SetFlag: 2200000005",
            $"hash: 2200000001 {Id} True",
            $"index: 2200000001 {Id} True",
            "one code: 0007 Uint16 TransactionType");

        private const string Id = "00000000000000000000000000000000000000000000000000000000000000AB";

        private static string TableSizes()
        {
            // Looking a set up first completes the tables, as in the started process.
            Assert.IsNotNull(ProtocolDefinitions.Xrpl);
            return $"sizes:{Field.Values.Count()},{TransactionType.Values.Count()},"
                + $"{LedgerEntryType.Values.Count()},{EngineResult.Values.Count()}";
        }

        private static Task AssertOutput(string mode, params string[] expected)
            => AssertLines(mode, expected.Append(TableSizes()).ToArray());

        private static async Task AssertLines(string mode, params string[] expected)
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add(System.IO.Path.Combine(AppContext.BaseDirectory, "CodecFirstTouch.dll"));
            start.ArgumentList.Add(mode);
            start.ArgumentList.Add(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "XahauDefinitions.json"));

            using Process process = Process.Start(start)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(Timeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                // Type initializers that wait for each other never return. Killing the tree closes the pipes, so the
                // reads below complete.
                process.Kill(entireProcessTree: true);
                Assert.Fail($"Case '{mode}' did not finish in {Timeout.TotalSeconds} s. Output: {await output} Errors: {await error}");
            }

            Assert.AreEqual(0, process.ExitCode, await error);
            string[] lines = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // Threads print in any order.
            CollectionAssert.AreEquivalent(expected, lines, string.Join(Environment.NewLine, lines));
        }
    }
}
