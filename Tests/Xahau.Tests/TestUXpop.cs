using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using XahauXpopTool;

namespace Xahau.Tests
{
    /// <summary>What can be said of the made proofs without a node. The rest is in <c>TestIXpopFixtures</c>.</summary>
    [TestClass]
    public class TestUXpop
    {
        [TestMethod]
        public void TestUPublisherKey_IsTheOneTheStandTrusts()
        {
            string trusted = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "xahaud-validators.txt"))
                .SkipWhile(line => line != "[import_vl_keys]")
                .Skip(1)
                .Single(line => line.Length > 0);

            // The node compares the text, so the case counts too.
            Assert.AreEqual(TestKeys.Publisher.Master.Id(), trusted);
        }

        [TestMethod]
        public void TestUBuild_RefusesATransactionWithoutASignature()
        {
            JsonObject unsigned = new JsonObject { ["TransactionType"] = "AccountSet" };

            Assert.ThrowsExactly<ArgumentException>(
                () => XpopBuilder.Build(unsigned, "tesSUCCESS", DateTimeOffset.UtcNow.AddYears(1)));
        }
    }
}
