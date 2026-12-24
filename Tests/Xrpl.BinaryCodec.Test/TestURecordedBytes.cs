using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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

        // What a value of one field type can look like, beyond the type being present at all.
        private static readonly string[] RequiredForms =
        {
            "Amount native", "Amount issued", "Amount MPT",
            "Issue native", "Issue issued", "Issue MPT",
            "path step 0x01", "path step 0x10", "path step 0x11", "path step 0x20", "path step 0x21",
            "path step 0x30", "path step 0x31", "path step 0x40", "path step 0x41", "path step 0x60",
            "path step 0x61",
            "PermissionValue given as name", "PermissionValue given as number",
            "PermissionValue given as number string", "PermissionValue without a name",
        };

        [TestMethod]
        public void TestUInputs_CoverEveryTypeAndField()
        {
            JsonNode definitions = JsonNode.Parse(File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "Fixtures", "definitions.json")))!;

            Dictionary<string, string> typeOfField = definitions["FIELDS"]!.AsArray()
                .Where(field => field![1]!["isSerialized"]!.GetValue<bool>())
                .ToDictionary(field => field![0]!.GetValue<string>(), field => field![1]!["type"]!.GetValue<string>());

            // Only what is on record counts: an input the codec refuses, or a member it skips,
            // puts no byte there.
            SortedDictionary<string, string> recorded = RecordedBytes.Load();
            Coverage seen = new Coverage(typeOfField);
            foreach ((string name, JsonObject input) in RecordedBytes.Inputs())
            {
                if (!recorded.TryGetValue(name + " | Encode", out string hex) || !IsHex(hex))
                    continue;

                seen.Collect(XrplBinaryCodec.Decode(hex));
                // Decode names every value it can, so the other spellings only show in the input.
                seen.CollectPermissionSpellings(input);
            }

            HashSet<string> types = new HashSet<string>(
                seen.Fields.Where(typeOfField.ContainsKey).Select(field => typeOfField[field]),
                StringComparer.Ordinal);

            AssertCovered("FieldType", Names(definitions, "TYPES"), types, TypesWithoutInputs);
            AssertCovered("field", typeOfField.Keys, seen.Fields, FieldsWithoutInputs);
            AssertCovered("TransactionType", Names(definitions, "TRANSACTION_TYPES"), seen.TransactionTypes, Invalid);
            AssertCovered("LedgerEntryType", Names(definitions, "LEDGER_ENTRY_TYPES"), seen.LedgerEntryTypes, Invalid);
            // Only tes and tec codes reach a ledger; the others are negative and have no byte form.
            AssertCovered(
                "TransactionResult",
                definitions["TRANSACTION_RESULTS"]!.AsObject()
                    .Where(pair => pair.Value!.GetValue<int>() >= 0)
                    .Select(pair => pair.Key),
                seen.Results,
                NoExceptions);
            AssertCovered("form of a value", RequiredForms, seen.Forms, NoExceptions);
        }

        private static bool IsHex(string value) => value.Length > 0 && value.All(Uri.IsHexDigit);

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

        private sealed class Coverage
        {
            private readonly Dictionary<string, string> _typeOfField;

            public Coverage(Dictionary<string, string> typeOfField) => _typeOfField = typeOfField;

            public HashSet<string> Fields { get; } = new HashSet<string>(StringComparer.Ordinal);
            public HashSet<string> TransactionTypes { get; } = new HashSet<string>(StringComparer.Ordinal);
            public HashSet<string> LedgerEntryTypes { get; } = new HashSet<string>(StringComparer.Ordinal);
            public HashSet<string> Results { get; } = new HashSet<string>(StringComparer.Ordinal);
            public HashSet<string> Forms { get; } = new HashSet<string>(StringComparer.Ordinal);

            public void Collect(JsonNode node)
            {
                if (node is JsonArray array)
                {
                    foreach (JsonNode element in array)
                        Collect(element);
                    return;
                }

                if (!(node is JsonObject members))
                    return;

                foreach (KeyValuePair<string, JsonNode> member in members)
                {
                    Fields.Add(member.Key);
                    switch (member.Key)
                    {
                        case "TransactionType":
                            TransactionTypes.Add(member.Value!.GetValue<string>());
                            break;
                        case "LedgerEntryType":
                            LedgerEntryTypes.Add(member.Value!.GetValue<string>());
                            break;
                        case "TransactionResult":
                            Results.Add(member.Value!.GetValue<string>());
                            break;
                        case "PermissionValue" when member.Value!.GetValueKind() == JsonValueKind.Number:
                            Forms.Add("PermissionValue without a name");
                            break;
                    }

                    CollectForms(member.Key, member.Value);

                    // The members of a bridge are named like fields, but they are parts of one
                    // value: they put no field header on record.
                    if (member.Key != "XChainBridge")
                        Collect(member.Value);
                }
            }

            public void CollectPermissionSpellings(JsonNode node)
            {
                if (node is JsonArray array)
                {
                    foreach (JsonNode element in array)
                        CollectPermissionSpellings(element);
                    return;
                }

                if (!(node is JsonObject members))
                    return;

                foreach (KeyValuePair<string, JsonNode> member in members)
                {
                    if (member.Key != "PermissionValue")
                        CollectPermissionSpellings(member.Value);
                    else if (member.Value!.GetValueKind() == JsonValueKind.Number)
                        Forms.Add("PermissionValue given as number");
                    else if (uint.TryParse(member.Value.GetValue<string>(), out uint _))
                        Forms.Add("PermissionValue given as number string");
                    else
                        Forms.Add("PermissionValue given as name");
                }
            }

            private void CollectForms(string field, JsonNode value)
            {
                if (!_typeOfField.TryGetValue(field, out string type))
                    return;

                switch (type)
                {
                    case "Amount":
                        Forms.Add("Amount " + (value is JsonObject amount
                            ? amount.ContainsKey("mpt_issuance_id") ? "MPT" : "issued"
                            : "native"));
                        break;
                    case "Issue":
                        JsonObject issue = value!.AsObject();
                        Forms.Add("Issue " + (issue.ContainsKey("mpt_issuance_id")
                            ? "MPT"
                            : issue.ContainsKey("issuer") ? "issued" : "native"));
                        break;
                    case "PathSet":
                        foreach (JsonNode path in value!.AsArray())
                        {
                            foreach (JsonNode step in path!.AsArray())
                                Forms.Add("path step 0x" + step!["type"]!.GetValue<int>().ToString("X2"));
                        }

                        break;
                }
            }
        }
    }
}
