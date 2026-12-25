using System;
using System.Collections.Generic;
using System.IO;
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
    public class TestUTransactionTable
    {
        /// <summary>What the RPC puts beside the fields of a transaction (section 4.4 of the design).</summary>
        private static readonly string[] AddedByRpc =
        {
            "hash", "date", "ledger_index", "ledger_hash", "close_time_iso", "inLedger", "validated", "ctid", "meta",
            "metaData", "DeliverMax", "delivered_amount",
        };

        private static ProtocolSources _sources = null!;

        [ClassInitialize]
        public static async Task ReadSources(TestContext context)
            => _sources = await ProtocolSources.ReadAsync(AppContext.BaseDirectory, CancellationToken.None);

        private static JsonObject Definitions() => JsonNode.Parse(XahauProtocol.DefinitionsJson)!.AsObject();

        private static XahauTransactionTable Table => XahauTransactionTable.Current;

        [TestMethod]
        public void TestUTable_IsWhatThePinnedSourcesGive()
            => Assert.AreEqual(
                TransactionTable.Generate(_sources, Definitions()).ToJson(),
                XahauProtocol.ReadResource("Xahau.Protocol.transactions.json").Replace("\r\n", "\n"),
                "Run Tools/XahauProtocol table.");

        [TestMethod]
        public void TestUTable_HasEveryTypeOfTheDefinitions()
        {
            Dictionary<string, int> expected = Definitions()["TRANSACTION_TYPES"]!.AsObject()
                .Where(type => type.Key != "Invalid")
                .ToDictionary(type => type.Key, type => type.Value!.GetValue<int>());

            CollectionAssert.AreEquivalent(expected.ToList(), Table.Types.ToDictionary(t => t.Name, t => t.Code).ToList());
        }

        [TestMethod]
        public void TestUTable_CategoriesAreThoseOfTheDesign()
        {
            Dictionary<XahauCategory, string[]> names = Table.Types
                .GroupBy(type => type.Category)
                .ToDictionary(group => group.Key, group => group.Select(type => type.Name).ToArray());

            Assert.AreEqual(12 + 21, names[XahauCategory.Signable].Length);
            CollectionAssert.AreEqual(new[] { "SetManifest" }, names[XahauCategory.Relayed]);
            CollectionAssert.AreEquivalent(
                new[]
                {
                    "Cron", "EmitFailure", "Entropy", "GenesisMint", "UNLReport", "EnableAmendment", "SetFee",
                    "UNLModify", "AccountDelete",
                },
                names[XahauCategory.Readable]);
        }

        /// <summary>A type is unknown exactly when the amendment its declaration names is not enabled.</summary>
        [TestMethod]
        public void TestUTable_UnknownTypesAreThoseOfAmendmentsThatAreNotEnabled()
        {
            HashSet<string> enabled = XahauSource.Current.Amendments
                .Where(amendment => amendment.Enabled || amendment.Retired)
                .Select(amendment => amendment.Name)
                .ToHashSet();

            foreach (XahauTransactionFormat type in Table.Types)
            {
                Assert.AreEqual(
                    type.Amendment != null && !enabled.Contains(type.Amendment),
                    type.Category == XahauCategory.Unknown,
                    $"{type.Name}, amendment {type.Amendment}");
            }
        }

        [TestMethod]
        public void TestUTable_KeepsWhatTheSourcesMark()
        {
            XahauTransactionFormat payment = Table.ByName["Payment"];

            Assert.IsNull(payment.Amendment);
            Assert.AreEqual(new XahauField("Amount", XahauPresence.Required, Mpt: true), payment.Fields[1]);
            Assert.AreEqual(XahauPresence.Default, payment.Fields.Single(f => f.Name == "Paths").Presence);
            Assert.AreEqual(131072u, payment.Flags["tfPartialPayment"]);
            Assert.AreEqual("Hooks", Table.ByName["SetHook"].Amendment);
            Assert.AreEqual("fixNFTokenPageLinks", Table.ByName["LedgerStateFix"].Amendment);
            Assert.AreEqual(9u, Table.ByName["AccountSet"].SetFlagValues["asfDepositAuth"]);
            Assert.AreEqual(0, Table.ByName["DIDDelete"].Fields.Count);
            Assert.AreEqual(65536u, Table.ByName["XChainModifyBridge"].Flags["tfClearAccountCreateAmount"]);
            Assert.AreEqual(XahauPresence.Required, Table.CommonFields.Single(f => f.Name == "Account").Presence);
        }

        [TestMethod]
        public void TestUTable_FitsTheTransactionsOfTheNetwork()
        {
            JsonArray vectors = JsonNode.Parse(
                File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Vectors", "tx.json")))!.AsArray();
            HashSet<string> seen = new HashSet<string>();

            foreach (JsonNode? vector in vectors)
            {
                JsonObject transaction = vector!["json"]!.AsObject();
                XahauTransactionFormat type = Table.ByName[transaction["TransactionType"]!.GetValue<string>()];
                XahauField[] fields = Table.CommonFields.Concat(type.Fields).ToArray();
                string hash = vector["hash"]!.GetValue<string>();
                seen.Add(type.Name);

                HashSet<string> known = fields.Select(f => f.Name).Concat(AddedByRpc).ToHashSet();
                foreach ((string member, _) in transaction)
                    Assert.IsTrue(known.Contains(member), $"{type.Name} {hash} has {member}.");
                foreach (XahauField field in fields.Where(f => f.Presence == XahauPresence.Required))
                {
                    // API 2 gives the Amount of a Payment as DeliverMax only.
                    bool present = transaction.ContainsKey(field.Name)
                        || (type.Name == "Payment" && field.Name == "Amount" && transaction.ContainsKey("DeliverMax"));
                    Assert.IsTrue(present, $"{type.Name} {hash} has no {field.Name}.");
                }
            }

            Assert.IsTrue(seen.Count > 20, $"Only {seen.Count} types in the vectors.");
        }

        [TestMethod]
        [DataRow("TRANSACTION(ttPAYMENT, 0, Payment,", "TRANSACTION_V2(ttPAYMENT, 0, Payment,", "TRANSACTION_V2")]
        [DataRow("{sfPaths, soeDEFAULT},", "{sfPaths, soeSOMETIMES},", "soeSOMETIMES")]
        [DataRow("{sfPaths, soeDEFAULT},", "{sfPaths, soeDEFAULT, soeNew},", "soeNew")]
        [DataRow("{sfPaths, soeDEFAULT},", "{sfNoSuchField, soeOPTIONAL},", "NoSuchField")]
        [DataRow("{sfPaths, soeDEFAULT},", "{sfAmount, soeOPTIONAL},", "twice")]
        [DataRow("{sfPaths, soeDEFAULT},", "#ifdef SOMETHING\n{sfPaths, soeDEFAULT},\n#endif", "#ifdef SOMETHING")]
        [DataRow("ttPAYMENT, 0, Payment,", "ttPAYMENT, 0, Paymint,", "Paymint")]
        [DataRow("    featureTicketBatch,", "    TicketBatch,", "amendment")]
        public void TestUGenerator_RefusesAMacroItDoesNotUnderstand(string part, string replacement, string message)
            => Refuses(_sources with { TransactionsMacro = Change(_sources.TransactionsMacro, part, replacement) }, message);

        [TestMethod]
        [DataRow("{sfSourceTag, soeOPTIONAL},", "SOURCE_TAG,", "SOURCE_TAG")]
        [DataRow("#include <xrpl/protocol/detail/transactions.macro>", "add(jss::Other, ttOTHER, {}, commonFields);", "another way")]
        public void TestUGenerator_RefusesFormatsItDoesNotUnderstand(string part, string replacement, string message)
            => Refuses(_sources with { TxFormats = Change(_sources.TxFormats, part, replacement) }, message);

        [TestMethod]
        [DataRow("    tfSell = 0x00080000,", "    tfSell = 0x00080000 + 1,", "+")]
        [DataRow("    tfSell = 0x00080000,", "    tfSell = 0x00100000,", "tfSell=1048576")]
        [DataRow("    asfDepositAuth = 9,", "    asfDepositAuth = 90,", "TRANSACTION_FLAGS_INDICES")]
        [DataRow("constexpr std::uint32_t const tfImmutable = 1;", "constexpr std::uint32_t const tfImmutable = 1;\nconstexpr std::uint32_t tfNew = 2;", "tfNew")]
        [DataRow("constexpr std::uint32_t const tfImmutable = 1;", "constexpr std::uint32_t const tfImmutable = 1;\nconstexpr std::uint32_t tfNewMask = ~tfUniversal;", "tfNewMask")]
        [DataRow("    tfMPTCanLock = lsfMPTCanLock,", "    tfMPTCanLock = lsfUnheard,", "lsfUnheard")]
        [DataRow("// AccountSet flags:", "#ifdef SOMETHING", "include guard")]
        public void TestUGenerator_RefusesFlagsItDoesNotUnderstand(string part, string replacement, string message)
            => Refuses(_sources with { TxFlags = Change(_sources.TxFlags, part, replacement) }, message);

        /// <summary>The value before the operator is the right one, so reading only that far would go unnoticed.</summary>
        [TestMethod]
        [DataRow("lsfMPTCanLock = 0x00000002,", "lsfMPTCanLock = 0x00000002 | 0x00000100,")]
        [DataRow("lsfMPTCanLock = 0x00000002,", "lsfMPTCanLock = 0x00000002 << 1,")]
        public void TestUGenerator_RefusesALedgerFlagItDoesNotUnderstand(string part, string replacement)
            => Refuses(
                _sources with { LedgerFormats = Change(_sources.LedgerFormats, part, replacement) }, "LedgerFormats.h");

        /// <summary>The rules before signing are read from the shared tables.</summary>
        [TestMethod]
        public void TestUTables_CannotBeChangedByACast()
        {
            XahauTransactionFormat payment = Table.ByName["Payment"];
            XahauLedgerEntryFormat root = XahauLedgerEntryTable.Current.ByName["AccountRoot"];
            object[] collections =
            {
                Table.CommonFields, Table.Types, Table.UniversalFlags, Table.ByName, payment.Fields, payment.Flags,
                payment.SetFlagValues, XahauInnerObjectTable.Current.Objects, XahauInnerObjectTable.Current.ByName,
                XahauInnerObjectTable.Current.ByName["Signer"].Fields, XahauLedgerEntryTable.Current.CommonFields,
                XahauLedgerEntryTable.Current.RemarkFlags, XahauLedgerEntryTable.Current.Types,
                XahauLedgerEntryTable.Current.ByName, root.Fields, root.Flags, XahauSource.Current.Amendments,
            };

            foreach (object collection in collections)
            {
                bool isReadOnly = collection is System.Collections.IDictionary dictionary
                    ? dictionary.IsReadOnly
                    : ((System.Collections.IList)collection).IsReadOnly;
                Assert.IsTrue(isReadOnly, collection.GetType().ToString());
            }
        }

        [TestMethod]
        public void TestUGenerator_RefusesATypeWithoutACategory()
        {
            JsonObject definitions = Definitions();
            definitions["TRANSACTION_TYPES"]!["Brand"] = 200;
            string macro = _sources.TransactionsMacro + "\nTRANSACTION(ttBRAND, 200, Brand, uint256{}, ({}))\n";

            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(
                () => TransactionTable.Generate(_sources with { TransactionsMacro = macro }, definitions));

            StringAssert.Contains(error.Message, "no category to Brand");
        }

        private static string Change(string source, string part, string replacement)
        {
            Assert.IsTrue(source.Contains(part), $"The source no longer has: {part}");
            return source.Replace(part, replacement);
        }

        private static void Refuses(ProtocolSources sources, string message)
        {
            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(
                () => TransactionTable.Generate(sources, Definitions()));
            StringAssert.Contains(error.Message, message);
        }
    }
}
