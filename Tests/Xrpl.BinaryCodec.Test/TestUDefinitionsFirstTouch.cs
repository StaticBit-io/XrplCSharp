using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XrplTests.BinaryCodecLib
{
    /// <summary>
    /// Whatever a process touches first, the protocol tables are complete and the bytes are the same. Each case runs
    /// in a process of its own, <c>Tests/CodecFirstTouch</c>.
    /// </summary>
    [TestClass]
    public class TestUDefinitionsFirstTouch
    {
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

        private static async Task AssertOutput(string mode, params string[] expected)
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "CodecFirstTouch.dll"));
            start.ArgumentList.Add(mode);
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Fixtures", "XahauDefinitions.json"));

            using Process process = Process.Start(start)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            Assert.AreEqual(0, process.ExitCode, await error);
            string[] lines = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // Threads print in any order.
            CollectionAssert.AreEquivalent(expected, lines, string.Join(Environment.NewLine, lines));
        }
    }
}
