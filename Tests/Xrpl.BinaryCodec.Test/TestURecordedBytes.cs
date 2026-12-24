using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec;

namespace XrplTests.BinaryCodecLib
{
    [TestClass]
    public class TestURecordedBytes
    {
        // Types of definitions.json that no input can carry. Each one stops being accepted as
        // soon as definitions.json gives it a serialized field the codec can read.
        private static readonly Dictionary<string, string> TypesWithoutInputs = new Dictionary<string, string>
        {
            ["Unknown"] = "placeholder of the Generic and Invalid fields, which have no reader",
            ["NotPresent"] = "marker of an absent type, no field has it",
            ["Done"] = "marker of the end of the type list, no field has it",
            ["UInt96"] = "no field has this type and StObject has no reader for it",
            ["Hash384"] = "no field has this type and StObject has no reader for it",
            ["Hash512"] = "no field has this type and StObject has no reader for it",
            ["Int64"] = "StObject has a reader, but no field has this type, so no input can name one",
            ["Transaction"] = "container pseudo-type of a single unserialized field, no reader",
            ["LedgerEntry"] = "container pseudo-type of a single unserialized field, no reader",
            ["Validation"] = "container pseudo-type of a single unserialized field, no reader",
            ["Metadata"] = "container pseudo-type of a single unserialized field, no reader",
        };

        // Serialized fields of definitions.json that no input can carry.
        private static readonly Dictionary<string, string> FieldsWithoutInputs = new Dictionary<string, string>
        {
            ["Generic"] = "placeholder field of the Unknown type, which has no reader",
            ["ObjectEndMarker"] = "terminator the serializer writes itself, never a member of an object",
            ["ArrayEndMarker"] = "terminator the serializer writes itself, never a member of an array",
        };

        [TestMethod]
        public void TestUEveryInput_GivesTheRecordedBytes()
        {
            SortedDictionary<string, string> actual = RecordedBytes.Compute();
            if (Environment.GetEnvironmentVariable(RecordedBytes.RecordVariable) == "1")
            {
                RecordedBytes.Record(actual);
                Assert.Inconclusive("The bytes were recorded, nothing was compared.");
            }

            SortedDictionary<string, string> expected = RecordedBytes.Load();
            CollectionAssert.AreEqual(
                expected.Keys,
                actual.Keys,
                "missing: " + string.Join("; ", expected.Keys.Except(actual.Keys)) +
                " | not recorded: " + string.Join("; ", actual.Keys.Except(expected.Keys)));
            foreach (string key in expected.Keys)
                Assert.AreEqual(expected[key], actual[key], key);
        }

        [TestMethod]
        public void TestUInputs_CoverEveryTypeAndField()
        {
            JsonNode definitions = JsonNode.Parse(File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "Fixtures", "definitions.json")))!;

            // Only what survives a round trip counts: a member the codec skips, or an input it
            // refuses, puts no byte on record.
            HashSet<string> fields = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> transactionTypes = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> ledgerEntryTypes = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> results = new HashSet<string>(StringComparer.Ordinal);
            foreach ((string _, JsonObject input) in RecordedBytes.Inputs())
            {
                JsonNode decoded;
                try
                {
                    decoded = XrplBinaryCodec.Decode(XrplBinaryCodec.Encode(input));
                }
                catch (Exception)
                {
                    continue;
                }

                Collect(decoded, fields, transactionTypes, ledgerEntryTypes, results);
            }

            Dictionary<string, string> typeOfField = definitions["FIELDS"]!.AsArray()
                .Where(field => field![1]!["isSerialized"]!.GetValue<bool>())
                .ToDictionary(field => field![0]!.GetValue<string>(), field => field![1]!["type"]!.GetValue<string>());

            HashSet<string> types = new HashSet<string>(
                fields.Where(typeOfField.ContainsKey).Select(field => typeOfField[field]),
                StringComparer.Ordinal);

            AssertCovered("FieldType", Names(definitions, "TYPES"), types, TypesWithoutInputs);
            AssertCovered("field", typeOfField.Keys, fields, FieldsWithoutInputs);
            AssertCovered("TransactionType", Names(definitions, "TRANSACTION_TYPES"), transactionTypes, Invalid);
            AssertCovered("LedgerEntryType", Names(definitions, "LEDGER_ENTRY_TYPES"), ledgerEntryTypes, Invalid);
            // Only tes and tec codes reach a ledger; the others are negative and have no byte form.
            AssertCovered(
                "TransactionResult",
                definitions["TRANSACTION_RESULTS"]!.AsObject()
                    .Where(pair => pair.Value!.GetValue<int>() >= 0)
                    .Select(pair => pair.Key),
                results,
                NoExceptions);
        }

        private static readonly Dictionary<string, string> Invalid = new Dictionary<string, string>
        {
            ["Invalid"] = "the value -1 of no type, which does not fit the unsigned field",
        };

        private static readonly Dictionary<string, string> NoExceptions = new Dictionary<string, string>();

        private static IEnumerable<string> Names(JsonNode definitions, string table) =>
            definitions[table]!.AsObject().Select(pair => pair.Key);

        private static void AssertCovered(
            string what,
            IEnumerable<string> defined,
            HashSet<string> seen,
            Dictionary<string, string> exceptions)
        {
            List<string> missing = defined
                .Where(name => !seen.Contains(name) && !exceptions.ContainsKey(name))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
            Assert.AreEqual(0, missing.Count, $"No input carries the {what}: {string.Join(", ", missing)}");

            List<string> stale = exceptions.Keys.Where(seen.Contains).ToList();
            Assert.AreEqual(0, stale.Count, $"Inputs carry a {what} listed as an exception: {string.Join(", ", stale)}");
        }

        private static void Collect(
            JsonNode node,
            HashSet<string> fields,
            HashSet<string> transactionTypes,
            HashSet<string> ledgerEntryTypes,
            HashSet<string> results)
        {
            if (node is JsonArray array)
            {
                foreach (JsonNode element in array)
                    Collect(element, fields, transactionTypes, ledgerEntryTypes, results);
                return;
            }

            if (!(node is JsonObject members))
                return;

            foreach (KeyValuePair<string, JsonNode> member in members)
            {
                fields.Add(member.Key);
                switch (member.Key)
                {
                    case "TransactionType":
                        transactionTypes.Add(member.Value!.GetValue<string>());
                        break;
                    case "LedgerEntryType":
                        ledgerEntryTypes.Add(member.Value!.GetValue<string>());
                        break;
                    case "TransactionResult":
                        results.Add(member.Value!.GetValue<string>());
                        break;
                }

                Collect(member.Value, fields, transactionTypes, ledgerEntryTypes, results);
            }
        }
    }
}
