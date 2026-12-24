using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;

using XahauProtocolTool;

namespace Xahau.Tests
{
    [TestClass]
    public class TestUProtocolTool
    {
        private const string Macro = """
            // XRPL_RETIRE(Commented)
            XRPL_FEATURE(Cron,       Supported::yes, VoteBehavior::DefaultNo)
            XRPL_FIX    (PageCap,    Supported::yes, VoteBehavior::DefaultYes)
            XRPL_FEATURE(AMM,        Supported::no,  VoteBehavior::DefaultNo)
            XRPL_RETIRE(fix1201)
            XRPL_RETIRE(Escrow)
            """;

        private static readonly string Cron = new string('1', 64);
        private static readonly string PageCap = new string('2', 64);
        private static readonly string Fix1201 = new string('3', 64);
        private static readonly string Escrow = new string('4', 64);

        private static JsonObject Feature(string name, bool enabled, bool inLedger)
            => new JsonObject { ["name"] = name, ["enabled"] = enabled, ["ledger_enabled"] = inLedger, ["supported"] = true };

        private static JsonObject Features() => new JsonObject
        {
            [PageCap] = Feature("fixPageCap", true, false),
            [Cron] = Feature("Cron", true, true),
            [Fix1201] = Feature("fix1201", false, false),
            [Escrow] = Feature("Escrow", true, true),
        };

        [TestMethod]
        public void TestUAmendments_TakeTheStateFromTheNodeAndRetirementFromTheMacro()
        {
            List<string> warnings = new List<string>();

            IReadOnlyList<XahauAmendment> amendments =
                ProtocolSnapshot.Amendments(Features(), new[] { Cron, Escrow }, Macro, warnings);

            CollectionAssert.AreEqual(
                new[]
                {
                    new XahauAmendment(Cron, "Cron", Enabled: true, EnabledInLedger: true, Retired: false),
                    new XahauAmendment(PageCap, "fixPageCap", Enabled: true, EnabledInLedger: false, Retired: false),
                    new XahauAmendment(Fix1201, "fix1201", Enabled: false, EnabledInLedger: false, Retired: true),
                    new XahauAmendment(Escrow, "Escrow", Enabled: true, EnabledInLedger: true, Retired: true),
                },
                amendments.ToArray());
            Assert.IsTrue(warnings.Any(w => w.Contains("fix1201") && w.Contains("retired")), string.Join('\n', warnings));
        }

        [TestMethod]
        public void TestUAmendments_ReportWhereTheNodeAndTheSourcesDisagree()
        {
            JsonObject features = Features();
            features.Remove(Cron);
            features[new string('5', 64)] = Feature("Unheard", false, false);
            List<string> warnings = new List<string>();

            ProtocolSnapshot.Amendments(features, new[] { Escrow, PageCap }, Macro, warnings);

            string report = string.Join('\n', warnings);
            Assert.IsTrue(warnings.Any(w => w.Contains("Cron")), report);
            Assert.IsTrue(warnings.Any(w => w.Contains("Unheard")), report);
            Assert.IsTrue(warnings.Any(w => w.Contains(PageCap) && w.Contains("Amendments")), report);
        }

        [TestMethod]
        public void TestUAmendments_RefuseAMacroFileThatCannotBeRead()
            => Assert.ThrowsExactly<InvalidOperationException>(
                () => ProtocolSnapshot.Amendments(Features(), Array.Empty<string>(), "moved elsewhere", new List<string>()));

        [TestMethod]
        public void TestUAmendments_RefuseANodeThatListsNone()
            => Assert.ThrowsExactly<InvalidOperationException>(
                () => ProtocolSnapshot.Amendments(new JsonObject(), Array.Empty<string>(), Macro, new List<string>()));

        [TestMethod]
        public void TestUStaticSections_LeaveOutWhatDependsOnTheNode()
        {
            JsonObject answer = StaticAnswer();
            answer["features"] = new JsonObject();
            answer["hash"] = "AB";
            answer["status"] = "success";
            answer["NEW_SECTION"] = new JsonObject();
            List<string> warnings = new List<string>();

            JsonObject sections = ProtocolSnapshot.StaticSections(answer, warnings);

            CollectionAssert.AreEquivalent(StaticAnswer().Select(p => p.Key).ToList(), sections.Select(p => p.Key).ToList());
            Assert.IsTrue(warnings.Single().Contains("NEW_SECTION"));
        }

        [TestMethod]
        public void TestUStaticSections_RefuseAnAnswerWithoutOne()
        {
            JsonObject answer = StaticAnswer();
            answer.Remove("HOOK");

            Assert.ThrowsExactly<InvalidOperationException>(() => ProtocolSnapshot.StaticSections(answer, new List<string>()));
        }

        [TestMethod]
        public void TestUDiff_IsEmptyForTheSameDefinitionsAndAmendments()
        {
            List<string> warnings = new List<string>();
            IReadOnlyList<XahauAmendment> recorded =
                ProtocolSnapshot.Amendments(Features(), new[] { Cron, Escrow }, Macro, warnings);

            IReadOnlyList<string> differences = ProtocolDiff.Compare(StaticAnswer(), StaticAnswer(), recorded, Features());

            Assert.AreEqual(0, differences.Count, string.Join('\n', differences));
        }

        [TestMethod]
        public void TestUDiff_NamesWhatChanged()
        {
            IReadOnlyList<XahauAmendment> recorded =
                ProtocolSnapshot.Amendments(Features(), new[] { Cron, Escrow }, Macro, new List<string>());
            JsonObject node = StaticAnswer();
            node["FIELDS"]!.AsArray()[0]![1]!["nth"] = 9;
            node["TRANSACTION_TYPES"]!["Brand"] = 7;
            node["TRANSACTION_TYPES"]!.AsObject().Remove("Payment");
            JsonObject features = Features();
            features[PageCap]!["enabled"] = false;
            features.Remove(Fix1201);

            IReadOnlyList<string> differences = ProtocolDiff.Compare(StaticAnswer(), node, recorded, features);

            string report = string.Join('\n', differences);
            foreach (string expected in new[] { "Flags", "Brand", "Payment", "fixPageCap", "fix1201" })
                Assert.IsTrue(differences.Any(d => d.Contains(expected)), $"{expected} is missing in:\n{report}");
            Assert.AreEqual(5, differences.Count, report);
        }

        [TestMethod]
        public void TestUDiff_ReportsAChangeOfTheLedgerStateAlone()
        {
            IReadOnlyList<XahauAmendment> recorded =
                ProtocolSnapshot.Amendments(Features(), new[] { Cron, Escrow }, Macro, new List<string>());
            JsonObject features = Features();
            features[Cron]!["ledger_enabled"] = false;
            features[new string('5', 64)] = Feature("Unheard", false, true);

            IReadOnlyList<string> differences =
                ProtocolDiff.Compare(StaticAnswer(), StaticAnswer(), recorded, features);

            string report = string.Join('\n', differences);
            foreach (string expected in new[] { "Cron", "Unheard" })
                Assert.IsTrue(differences.Any(d => d.Contains(expected)), $"{expected} is missing in:\n{report}");
            Assert.AreEqual(2, differences.Count, report);
        }

        private static JsonObject StaticAnswer() => JsonNode.Parse("""
            {
              "TYPES": { "UInt32": 2 },
              "FIELDS": [ [ "Flags", { "nth": 2, "type": "UInt32" } ] ],
              "LEDGER_ENTRY_TYPES": { "AccountRoot": 97 },
              "TRANSACTION_TYPES": { "Payment": 0 },
              "TRANSACTION_RESULTS": { "tesSUCCESS": 0 },
              "TRANSACTION_FLAGS": {},
              "TRANSACTION_FLAGS_INDICES": {},
              "HOOK": {},
              "native_currency_code": "XAH"
            }
            """)!.AsObject();
    }
}
