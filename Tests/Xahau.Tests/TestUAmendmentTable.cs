using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;

using XahauProtocolTool;

namespace Xahau.Tests
{
    /// <summary><c>Xahau/Protocol/amendments.json</c> and the tool that makes it.</summary>
    [TestClass]
    public class TestUAmendmentTable
    {
        private static string Macro() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "xahaud", "features.macro"));

        [TestMethod]
        public void TestUAmendmentsJson_DeclaresWhatTheCopyOfTheMacroDeclares()
        {
            JsonArray listed = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "amendments.json")))!
                ["amendments"]!.AsArray();

            CollectionAssert.AreEqual(
                AmendmentTable.Declarations(Macro()).Select(a => $"{a.Name} {a.Id} {a.Supported} {a.Retired}").ToArray(),
                listed.Select(a => $"{a!["name"]} {a["id"]} {a["supported"]!.GetValue<bool>()} {a["retired"]!.GetValue<bool>()}")
                    .ToArray(),
                "Run Tools/XahauProtocol table.");
        }

        [TestMethod]
        public void TestUIds_AreThoseOfTheNode()
        {
            Dictionary<string, string> ids = AmendmentTable.Declarations(Macro()).ToDictionary(a => a.Name, a => a.Id);

            foreach (XahauAmendment amendment in XahauSource.Current.Amendments)
                Assert.AreEqual(amendment.Id, ids[amendment.Name], amendment.Name);
        }

        [TestMethod]
        public void TestUDeclarations_RefuseAMacroOfANewKind()
            => Assert.ThrowsExactly<InvalidOperationException>(
                () => AmendmentTable.Declarations("XRPL_RETIRE(fix1)\nXRPL_RETIRE_FIX(Other)\n"));

        [TestMethod]
        public void TestUAsked_LeavesOutComments()
            => CollectionAssert.AreEquivalent(
                new[] { "AMM", "fix1515" },
                AmendmentTable.Asked("""
                    // view.rules().enabled(featureGone);
                    /* rules.enabled(fixGone) */
                    bool a = rules.enabled(featureAMM) && rules->enabled(
                        fix1515);  // enabled(featureAlsoGone)
                    """).ToArray());
    }
}
