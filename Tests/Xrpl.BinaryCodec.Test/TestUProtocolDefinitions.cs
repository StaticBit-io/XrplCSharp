using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Enums;
using Xrpl.BinaryCodec.Types;

namespace XrplTests.BinaryCodecLib
{
    [TestClass]
    public class TestUProtocolDefinitions
    {
        private static readonly string[] ServiceEntries =
        {
            "Generic", "Invalid", "hash", "index", "taker_gets_funded", "taker_pays_funded",
            "Transaction", "LedgerEntry", "Validation", "Metadata",
        };

        private static ProtocolRules XahauRules => new ProtocolRules("XAH", new[] { "MaximumAmount" }, namedPermissions: false);

        private static string ReadFixture(string name)
            => File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

        private static ProtocolDefinitions ParseXahau()
            => ProtocolDefinitions.Parse(ReadFixture("XahauDefinitions.json"), XahauRules);

        private static Field Get(ProtocolDefinitions definitions, string name)
        {
            Assert.IsTrue(definitions.TryGetField(name, out Field field), name);
            return field;
        }

        [TestMethod]
        public void TestUXrpl_WrapsTheStaticFields()
        {
            ProtocolDefinitions xrpl = ProtocolDefinitions.Xrpl;

            Assert.AreSame(Field.Flags, Get(xrpl, "Flags"));
            Assert.IsTrue(xrpl.TryGetField(Field.Flags.Ordinal, out Field byCode));
            Assert.AreSame(Field.Flags, byCode);
            Assert.IsFalse(xrpl.TryGetField("NoSuchField", out _));
            Assert.AreEqual("XRP", xrpl.NativeCurrencyCode);
            Assert.IsTrue(xrpl.TryGetTransactionType("Payment", out int payment));
            Assert.AreEqual(0, payment);
            Assert.IsTrue(xrpl.TryGetLedgerEntryType(97, out string accountRoot));
            Assert.AreEqual("AccountRoot", accountRoot);
            Assert.IsTrue(xrpl.TryGetTransactionResult("tesSUCCESS", out int success));
            Assert.AreEqual(0, success);
            Assert.IsTrue(xrpl.NamedPermissions);
            Assert.IsTrue(xrpl.IsDecimalUInt64(Field.MPTAmount));
            Assert.IsFalse(xrpl.IsDecimalUInt64(Field.IndexNext));
        }

        [TestMethod]
        public void TestUXrpl_HeadersFromTheCodeMatchTheStoredOnes()
        {
            foreach (Field field in Field.Values.Where(f => f.IsSerialised))
            {
                var bytes = new BytesList();
                new BinarySerializer(bytes).AddFieldHeader(field);
                CollectionAssert.AreEqual(field.Header, bytes.ToBytes(), field.Name);
            }
        }

        [TestMethod]
        public void TestUParse_LeavesTheStaticTablesAlone()
        {
            List<(string Name, int Code, object ByName, object ByCode)> before = SnapshotStaticTables();

            ParseXahau();

            CollectionAssert.AreEqual(before, SnapshotStaticTables());
        }

        private static List<(string Name, int Code, object ByName, object ByCode)> SnapshotStaticTables()
        {
            var entries = new List<(string Name, int Code, object ByName, object ByCode)>();
            Add(Field.Values);
            Add(TransactionType.Values);
            Add(LedgerEntryType.Values);
            Add(EngineResult.Values);
            Add(FieldType.Values);
            return entries;

            void Add<T>(Enumeration<T> values) where T : EnumItem
            {
                foreach (T item in values)
                    entries.Add((item.Name, item.Ordinal, values[item.Name], values[item.Ordinal]));
            }
        }

        [TestMethod]
        public void TestUParse_Xahau()
        {
            ProtocolDefinitions xahau = ParseXahau();

            Assert.IsTrue(xahau.TryGetTransactionType("URITokenMint", out int mint));
            Assert.AreEqual(45, mint);
            Assert.IsTrue(xahau.TryGetTransactionType(45, out string name));
            Assert.AreEqual("URITokenMint", name);
            Assert.IsTrue(xahau.TryGetTransactionType("OracleSet", out int oracleSet));
            Assert.AreEqual(60, oracleSet);
            Assert.IsTrue(xahau.TryGetLedgerEntryType("URIToken", out int uriToken));
            Assert.IsTrue(xahau.TryGetLedgerEntryType(uriToken, out string uriTokenName));
            Assert.AreEqual("URIToken", uriTokenName);
            Assert.IsTrue(xahau.TryGetTransactionResult("tesSUCCESS", out int success));
            Assert.IsTrue(xahau.TryGetTransactionResult(success, out string successName));
            Assert.AreEqual("tesSUCCESS", successName);

            Field hookOn = Get(xahau, "HookOn");
            Assert.AreSame(FieldType.Hash256, hookOn.Type);
            Assert.AreEqual(20, hookOn.NthOfType);
            Assert.AreEqual(0x00050014, hookOn.Ordinal);
            Assert.IsTrue(xahau.TryGetField(0x00050014, out Field byCode));
            Assert.AreSame(hookOn, byCode);
            Assert.AreEqual("XAH", xahau.NativeCurrencyCode);
            Assert.IsFalse(xahau.NamedPermissions);

            Field flags = Get(xahau, "Flags");
            Assert.AreNotSame(Field.Flags, flags);
            Assert.IsFalse(Field.Values.Any(f => ReferenceEquals(f, flags)));
        }

        [TestMethod]
        public void TestUParse_EndMarkersAreSerialized()
        {
            ProtocolDefinitions xahau = ParseXahau();

            AssertMarker(Get(xahau, "ObjectEndMarker"), 0xE1);
            AssertMarker(Get(xahau, "ArrayEndMarker"), 0xF1);

            static void AssertMarker(Field marker, byte header)
            {
                Assert.IsTrue(marker.IsSerialised, marker.Name);
                CollectionAssert.AreEqual(new[] { header }, marker.Header, marker.Name);
            }
        }

        [TestMethod]
        public void TestUParse_EndMarkersAreAddedWhenTheFileOmitsThem()
        {
            JsonObject file = XahauFile();
            JsonArray fields = file["FIELDS"]!.AsArray();
            foreach (JsonNode entry in fields.Where(f => f![0]!.GetValue<string>().EndsWith("EndMarker", StringComparison.Ordinal)).ToList())
                fields.Remove(entry);

            ProtocolDefinitions xahau = ProtocolDefinitions.Parse(file.ToJsonString(), XahauRules);

            Assert.IsTrue(Get(xahau, "ObjectEndMarker").IsSerialised);
            Assert.IsTrue(Get(xahau, "ArrayEndMarker").IsSerialised);
        }

        private static JsonObject XahauFile() => JsonNode.Parse(ReadFixture("XahauDefinitions.json"))!.AsObject();

        private static JsonArray FieldEntry(string name, string type, int nth, bool isSerialized = true)
            => new JsonArray(name, new JsonObject
            {
                ["nth"] = nth,
                ["isVLEncoded"] = false,
                ["isSerialized"] = isSerialized,
                ["isSigningField"] = true,
                ["type"] = type,
            });

        private static void AssertRefused(Action<JsonObject> change, string named)
        {
            JsonObject file = XahauFile();
            change(file);

            ProtocolDefinitionsException error = Assert.ThrowsExactly<ProtocolDefinitionsException>(
                () => ProtocolDefinitions.Parse(file.ToJsonString(), XahauRules));

            StringAssert.Contains(error.Message, named);
        }

        private static JsonObject FieldProperties(JsonObject file, string name)
            => file["FIELDS"]!.AsArray().Single(f => f![0]!.GetValue<string>() == name)![1]!.AsObject();

        [TestMethod]
        public void TestUParse_Rejects()
        {
            // A repeated field name, and a repeated field code.
            AssertRefused(f => f["FIELDS"]!.AsArray().Add((JsonNode)FieldEntry("Flags", "UInt32", 200)), "'Flags'");
            AssertRefused(f => f["FIELDS"]!.AsArray().Add((JsonNode)FieldEntry("Twin", "UInt32", 2)), "'Twin'");
            AssertRefused(f => f["TRANSACTION_TYPES"]!["Twin"] = 45, "'Twin'");
            AssertRefused(f => f["LEDGER_ENTRY_TYPES"]!["Twin"] = 97, "'Twin'");
            AssertRefused(f => f["TRANSACTION_RESULTS"]!["Twin"] = 0, "'Twin'");

            AssertRefused(f => f["FIELDS"]!.AsArray().Add((JsonNode)FieldEntry("Odd", "Foo", 200)), "'Odd'");
            // A type that exists but belongs to the service entries only.
            AssertRefused(f => f["FIELDS"]!.AsArray().Add((JsonNode)FieldEntry("Odd", "Transaction", 1)), "'Odd'");
            AssertRefused(f => f["FIELDS"]!.AsArray().Add((JsonNode)FieldEntry("Odd", "UInt32", 256)), "'Odd'");
            // An ordinary field marked as not serialized would be left out of the transaction without an error.
            AssertRefused(f => FieldProperties(f, "DestinationTag")["isSerialized"] = false, "'DestinationTag'");
            AssertRefused(f => f["TYPES"]!["UInt16"] = 2, "'UInt16'");
            AssertRefused(f => f["TRANSACTION_TYPES"]!["Odd"] = 65536, "'Odd'");
            AssertRefused(f => f["TRANSACTION_RESULTS"]!["Odd"] = 256, "'Odd'");
            AssertRefused(f => f["native_currency_code"] = "XRP", "native_currency_code");
            AssertRefused(f => f.Remove("TRANSACTION_TYPES"), "'TRANSACTION_TYPES'");
            AssertRefused(f => f["FIELDS"]!.AsArray().Add((JsonNode)new JsonArray("Odd", new JsonObject())), "'Odd'");
        }

        [TestMethod]
        public void TestUParse_RejectsARepeatedJsonMember()
        {
            string json = ReadFixture("XahauDefinitions.json")
                .Replace("\"URITokenMint\": 45", "\"URITokenMint\": 45, \"URITokenMint\": 200", StringComparison.Ordinal);

            ProtocolDefinitionsException error = Assert.ThrowsExactly<ProtocolDefinitionsException>(
                () => ProtocolDefinitions.Parse(json, XahauRules));

            StringAssert.Contains(error.Message, "'URITokenMint'");
        }

        [TestMethod]
        public void TestUParse_RejectsWhatIsNotJson()
            => Assert.ThrowsExactly<ProtocolDefinitionsException>(() => ProtocolDefinitions.Parse("{", XahauRules));

        [TestMethod]
        public void TestUParse_ServiceEntriesCannotBeWritten()
        {
            ProtocolDefinitions xahau = ParseXahau();

            foreach (string name in ServiceEntries)
            {
                Field field = Get(xahau, name);
                Assert.IsFalse(field.IsSerialised, name);
                Assert.IsFalse(field.IsSigningField, name);
                Assert.ThrowsExactly<InvalidOperationException>(
                    () => new BinarySerializer(new BytesList()).AddFieldHeader(field), name);
            }
        }

        [TestMethod]
        public void TestUParse_WithoutNativeCode()
        {
            string json = ReadFixture("XrplDefinitions.json");
            Assert.IsFalse(JsonNode.Parse(json)!.AsObject().ContainsKey("native_currency_code"));

            ProtocolDefinitions parsed = ProtocolDefinitions.Parse(json, new ProtocolRules("XRP", new[] { "MPTAmount" }, namedPermissions: true));

            Assert.AreEqual("XRP", parsed.NativeCurrencyCode);
            Assert.AreNotSame(Field.Flags, Get(parsed, "Flags"));
            Assert.IsTrue(parsed.IsDecimalUInt64(Get(parsed, "MPTAmount")));
        }

        [TestMethod]
        public void TestUParsedField_IsFrozen()
        {
            ProtocolDefinitions xahau = ParseXahau();
            Field flags = Get(xahau, "Flags");

            Assert.ThrowsExactly<InvalidOperationException>(() => flags.FromJson = Uint32.FromJson);
            Assert.ThrowsExactly<InvalidOperationException>(() => flags.FromParser = Uint32.FromParser);
            // Nor is the XRPL behavior handed out.
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = flags.FromJson);
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = flags.FromParser);

            for (int i = 0; i < flags.Header.Length; i++)
                flags.Header[i] = 0xAA;

            var so = new StObject();
            so.Fields[flags] = new Uint32(1u);
            CollectionAssert.AreEqual(new byte[] { 0x22, 0, 0, 0, 1 }, so.ToBytes());
        }

        [TestMethod]
        public void TestURules_RefuseWhatIsNotACurrencyCode()
        {
            Assert.ThrowsExactly<ArgumentNullException>(() => new ProtocolRules(null!, Array.Empty<string>(), false));
            Assert.ThrowsExactly<ArgumentException>(() => new ProtocolRules("", Array.Empty<string>(), false));
            Assert.ThrowsExactly<ArgumentNullException>(() => new ProtocolRules("XAH", null!, false));
        }
    }
}
