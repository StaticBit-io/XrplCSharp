using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;

using XahauProtocolTool;

namespace Xahau.Tests
{
    [TestClass]
    public class TestULedgerEntryTable
    {
        private static ProtocolSources _sources = null!;

        [ClassInitialize]
        public static async Task ReadSources(TestContext context)
            => _sources = await ProtocolSources.ReadAsync(AppContext.BaseDirectory, CancellationToken.None);

        private static JsonObject Definitions() => JsonNode.Parse(XahauProtocol.DefinitionsJson)!.AsObject();

        private static XahauLedgerEntryTable Table => XahauLedgerEntryTable.Current;

        [TestMethod]
        public void TestUEntryTable_IsWhatThePinnedSourcesGive()
            => Assert.AreEqual(
                LedgerEntryTable.Generate(_sources, Definitions()).ToJson(),
                XahauProtocol.ReadResource("Xahau.Protocol.ledger-entries.json").Replace("\r\n", "\n"),
                "Run Tools/XahauProtocol table.");

        [TestMethod]
        public void TestUEntryTable_HasEveryTypeOfTheDefinitions()
        {
            Dictionary<string, int> expected = Definitions()["LEDGER_ENTRY_TYPES"]!.AsObject()
                .Where(type => type.Key != "Invalid")
                .ToDictionary(type => type.Key, type => type.Value!.GetValue<int>());

            CollectionAssert.AreEquivalent(expected.ToList(), Table.Types.ToDictionary(t => t.Name, t => t.Code).ToList());
        }

        [TestMethod]
        public void TestUEntryTable_NamesOnlyAmendmentsThatAreNotEnabled()
        {
            HashSet<string> enabled = XahauSource.Current.Amendments
                .Where(amendment => amendment.Enabled || amendment.Retired)
                .Select(amendment => amendment.Name)
                .ToHashSet();

            foreach (XahauLedgerEntryFormat type in Table.Types.Where(type => type.Amendment != null))
                Assert.IsFalse(enabled.Contains(type.Amendment!), $"{type.Name}, amendment {type.Amendment}");
        }

        [TestMethod]
        public void TestUEntryTable_KeepsWhatTheSourcesMark()
        {
            XahauLedgerEntryFormat hook = Table.ByName["Hook"];

            Assert.AreEqual(72, hook.Code);
            Assert.AreEqual("hook", hook.RpcName);
            Assert.IsNull(hook.Amendment);
            Assert.AreEqual(XahauPresence.Optional, hook.Fields.Single(f => f.Name == "Account").Presence);
            Assert.AreEqual(21102, Table.ByName["Random"].Code);
            Assert.AreEqual(XahauPresence.Default, Table.ByName["AccountRoot"].Fields.Single(f => f.Name == "MintedNFTokens").Presence);
            Assert.AreEqual(0x80000000u, Table.ByName["AccountRoot"].Flags["lsfDisallowIncomingRemit"]);
            Assert.AreEqual(1u, Table.RemarkFlags["lsfImmutable"]);
            Assert.AreEqual(XahauPresence.Required, Table.CommonFields.Single(f => f.Name == "Flags").Presence);
        }

        [TestMethod]
        [DataRow("LEDGER_ENTRY(ltCHECK,", "LEDGER_ENTRY_V2(ltCHECK,", "LEDGER_ENTRY_V2")]
        [DataRow("{sfInvoiceID,            soeOPTIONAL},", "{sfInvoiceID,            soeSOMETIMES},", "soeSOMETIMES")]
        [DataRow("{sfInvoiceID,            soeOPTIONAL},", "{sfNoSuchField, soeOPTIONAL},", "NoSuchField")]
        [DataRow("{sfInvoiceID,            soeOPTIONAL},", "#ifdef SOMETHING\n{sfInvoiceID, soeOPTIONAL},\n#endif", "#ifdef SOMETHING")]
        [DataRow("'H', Hook,", "'HH', Hook,", "one character")]
        [DataRow("0x0043, Check,", "0x0044, Check,", "Check")]
        public void TestUEntryGenerator_RefusesAMacroItDoesNotUnderstand(string part, string replacement, string message)
            => Refuses(_sources with { LedgerEntriesMacro = Change(_sources.LedgerEntriesMacro, part, replacement) }, message);

        [TestMethod]
        [DataRow("    lsfSell = 0x00020000,", "    lsfSell = 0x00020000,\n    lsfBrandNew = 4,", "lsfBrandNew")]
        [DataRow("    lsfSell = 0x00020000,", "    lsfSell = 0x00010000 | 4,", "expected")]
        [DataRow("    lsfSell = 0x00020000,", "    lsfSold = 0x00020000,", "lsfSold")]
        public void TestUEntryGenerator_RefusesFlagsItDoesNotUnderstand(string part, string replacement, string message)
            => Refuses(_sources with { LedgerFormats = Change(_sources.LedgerFormats, part, replacement) }, message);

        [TestMethod]
        public void TestUEntryGenerator_RefusesFormatsItDoesNotUnderstand()
            => Refuses(
                _sources with { LedgerCommonFields = Change(_sources.LedgerCommonFields, "{sfRemarks, soeOPTIONAL},", "REMARKS,") },
                "REMARKS");

        private static string Change(string source, string part, string replacement)
        {
            Assert.IsTrue(source.Contains(part), $"The source no longer has: {part}");
            return source.Replace(part, replacement);
        }

        private static void Refuses(ProtocolSources sources, string message)
        {
            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(
                () => LedgerEntryTable.Generate(sources, Definitions()));
            StringAssert.Contains(error.Message, message);
        }
    }
}
