using System;
using System.Diagnostics;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Tests.Integration;

namespace Xahau.Tests
{
    /// <summary>Reading the node's log ends with a clear error when it cannot work.</summary>
    [TestClass]
    public class TestUStandLog
    {
        [TestMethod]
        public async Task TestURun_WithoutTheProgramSaysWhatIsNeeded()
        {
            InvalidOperationException exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => XahauStand.RunAsync("no-such-program-7e57", [], TimeSpan.FromSeconds(30)));

            StringAssert.Contains(exception.Message, "no-such-program-7e57");
            StringAssert.Contains(exception.Message, "XAHAU_TEST_NODE_URL");
        }

        [TestMethod]
        public async Task TestURun_StopsAProgramThatHangs()
        {
            (string program, string[] arguments) = OperatingSystem.IsWindows()
                ? ("ping", new[] { "-n", "60", "127.0.0.1" })
                : ("sleep", new[] { "60" });
            Stopwatch elapsed = Stopwatch.StartNew();

            TimeoutException exception = await Assert.ThrowsExactlyAsync<TimeoutException>(
                () => XahauStand.RunAsync(program, arguments, TimeSpan.FromSeconds(1)));

            StringAssert.Contains(exception.Message, "xahaud-service");
            Assert.IsTrue(elapsed.Elapsed < TimeSpan.FromSeconds(30), $"It took {elapsed.Elapsed}.");
        }
    }
}
