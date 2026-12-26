using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;

using Xrpl.BinaryCodec;

namespace Xahau.Tests
{
    /// <summary>The codec against what a node itself says about its bytes: of the public networks, and of the stand.</summary>
    [TestClass]
    public class TestUVectors
    {
        private sealed record Vector(string Kind, string Type, string Network, uint Ledger, string Hash, string Blob, JsonObject Json)
        {
            public override string ToString() => $"{Kind} {Type} {Network} {Ledger} {Hash}";
        }

        /// <summary>How many vectors the files hold, so that a test cannot pass over a part of them.</summary>
        private static readonly IReadOnlyDictionary<string, int> VectorsOfKind =
            new Dictionary<string, int> { ["tx"] = 288, ["meta"] = 288, ["entry"] = 194 };

        private static readonly Lazy<IReadOnlyList<Vector>> Vectors = new(() => new[] { "tx", "meta", "entry" }
            .SelectMany(kind => Read(kind + ".json"))
            // What the public networks did not give, recorded from the stand: network "stand".
            .Concat(Read("stand.json"))
            .ToList());

        [TestMethod]
        public void TestUNormalize_RemovesWhatTheNodeAdds()
        {
            JsonNode json = JsonNode.Parse(
                """
                {"Fee":"10","hash":"AA","date":1,"ledger_index":2,"ledger_hash":"BB","close_time_iso":"t","inLedger":3,
                 "validated":true,"ctid":"C","meta":{},"metaData":{},"delivered_amount":"1"}
                """)!;

            AssertNormalizesTo("""{"Fee":"10"}""", json);
        }

        [TestMethod]
        public void TestUNormalize_PutsAmountBackWhereThereIsOnlyDeliverMax()
            => AssertNormalizesTo("""{"Amount":"1"}""", JsonNode.Parse("""{"DeliverMax":"1"}""")!);

        [TestMethod]
        public void TestUNormalize_KeepsTheAmountThatDeliverMaxRepeats()
            => AssertNormalizesTo("""{"Amount":"2"}""", JsonNode.Parse("""{"Amount":"2","DeliverMax":"2"}""")!);

        [TestMethod]
        public void TestUNormalize_RefusesAnAmountThatDiffersFromDeliverMax()
        {
            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => NodeJson.Normalize(
                JsonNode.Parse("""{"Amount":"2","DeliverMax":"1"}""")!, XahauProtocol.Definitions));

            StringAssert.Contains(error.Message, "\"2\"");
            StringAssert.Contains(error.Message, "\"1\"");
        }

        [TestMethod]
        public void TestUNormalize_KnowsTheBaseTenFieldsOfTheLibrary()
        {
            JsonArray fields = JsonNode.Parse(XahauProtocol.DefinitionsJson)!["FIELDS"]!.AsArray();
            List<string> baseTen = new List<string>();
            foreach (JsonNode? field in fields)
            {
                string name = field![0]!.GetValue<string>();
                if (field[1]!["type"]!.GetValue<string>() != "UInt64")
                    continue;
                string read = XahauProtocol.Codec.Decode(XahauProtocol.Codec.Encode(new JsonObject { [name] = 16 }))[name]!
                    .GetValue<string>();
                if (read == "16")
                    baseTen.Add(name);
            }

            CollectionAssert.AreEquivalent(NodeJson.BaseTen, baseTen);
        }

        [TestMethod]
        public void TestUNormalize_ReadsUInt64AsHexAtEveryDepth()
            => AssertNormalizesTo(
                """{"OwnerNode":6332852,"AffectedNodes":[{"ModifiedNode":{"FinalFields":{"IndexNext":31}}}]}""",
                JsonNode.Parse(
                    """{"OwnerNode":"60a1b4","AffectedNodes":[{"ModifiedNode":{"FinalFields":{"IndexNext":"000000000000001F"}}}]}""")!);

        [TestMethod]
        public void TestUNormalize_LeavesBaseTenUInt64AndOtherStrings()
        {
            const string Json = """{"MaximumAmount":"10","MPTAmount":"10","OutstandingAmount":"10","Domain":"10"}""";

            AssertNormalizesTo(Json, JsonNode.Parse(Json)!);
        }

        [TestMethod]
        [DataRow("9999999999999900e-2", "99999999999999")]
        [DataRow("1000000000000000e-3", "1000000000000")]
        [DataRow("-1000000000000000e-96", "-1e-81")]
        [DataRow("1000000000000000e80", "100000000000000000000e75")]
        [DataRow("0.0010", "1e-3")]
        [DataRow("0", "-0")]
        [DataRow("0.000", "0e80")]
        public void TestUDifference_ComparesTheValueOfAnIssuedAmountAsANumber(string node, string codec)
            => Assert.IsNull(Difference(IssuedAmount(node), IssuedAmount(codec), ""));

        [TestMethod]
        [DataRow("9999999999999900e-2", "99999999999998")]
        [DataRow("1000000000000001e80", "1000000000000000e80")]
        [DataRow("1", "-1")]
        [DataRow("1e-81", "0")]
        [DataRow("10", "1")]
        [DataRow("1", "one")]
        public void TestUDifference_TellsDifferentValuesOfAnIssuedAmountApart(string node, string codec)
            => Assert.IsNotNull(Difference(IssuedAmount(node), IssuedAmount(codec), ""));

        [TestMethod]
        public void TestUDifference_LeavesAValueOutsideAnIssuedAmountAsText()
        {
            foreach ((string node, string codec) in new[]
            {
                ("""{"value":"10e-1"}""", """{"value":"1"}"""),
                ("""{"currency":"USD","value":"10e-1"}""", """{"currency":"USD","value":"1"}"""),
                ("""{"currency":"USD","issuer":"r","value":"10e-1","other":1}""", """{"currency":"USD","issuer":"r","value":"1","other":1}"""),
                ("""{"currency":"USD","issuer":"r","value":"1","limit":"10e-1"}""", """{"currency":"USD","issuer":"r","value":"1","limit":"1"}"""),
            })
            {
                Assert.IsNotNull(Difference(JsonNode.Parse(node), JsonNode.Parse(codec), ""), node);
            }
        }

        [TestMethod]
        public void TestUVectors_DecodeGivesTheNodeJson()
            => AssertEveryVector(vector =>
            {
                ProtocolDefinitions definitions = XahauProtocol.Definitions;
                return Difference(
                    NormalizedNodeJson(vector),
                    NodeJson.Normalize(XahauProtocol.Codec.Decode(vector.Blob), definitions),
                    "");
            });

        [TestMethod]
        public void TestUVectors_EncodeGivesTheBytesBack()
            => AssertEveryVector(vector =>
            {
                string blob = XahauProtocol.Codec.Encode(XahauProtocol.Codec.Decode(vector.Blob));
                return blob == vector.Blob ? null : $"blob: {vector.Blob} was written as {blob}";
            });

        [TestMethod]
        public void TestUVectors_EncodeOfTheNodeJsonGivesTheBytes()
            => AssertEveryVector(vector =>
            {
                string blob = XahauProtocol.Codec.Encode(NormalizedNodeJson(vector));
                return blob == vector.Blob ? null : $"blob: {vector.Blob} was written from the node's JSON as {blob}";
            });

        [TestMethod]
        public void TestUVectors_TransactionBytesHashToTheId()
            => AssertEveryVector(new[] { "tx" }, vector =>
            {
                // The prefix "TXN" and a zero byte.
                byte[] digest = SHA512.HashData(Convert.FromHexString("54584E00" + vector.Blob));
                string hash = Convert.ToHexString(digest, 0, 32);
                return hash == vector.Hash ? null : $"hash: the bytes give {hash}";
            });

        [TestMethod]
        public void TestUVectors_AreOfTheTypeAndKindTheySay()
            => AssertEveryVector(vector =>
            {
                if (vector.Network is not ("mainnet" or "testnet" or "stand"))
                    return "network: unknown";
                string? type = vector.Kind switch
                {
                    "tx" => vector.Json["TransactionType"]?.GetValue<string>(),
                    "entry" => vector.Json["LedgerEntryType"]?.GetValue<string>(),
                    _ => vector.Type,
                };
                return type == vector.Type ? null : $"type: the JSON says {type}";
            });

        [TestMethod]
        public void TestUVectors_AndMissingListCoverEveryReadableType()
        {
            JsonObject file = JsonNode.Parse(XahauProtocol.DefinitionsJson)!.AsObject();
            HashSet<string> types = Names(file, "TRANSACTION_TYPES", "tx")
                .Concat(Names(file, "LEDGER_ENTRY_TYPES", "entry"))
                .ToHashSet();

            HashSet<string> transactions = Vectors.Value.Where(v => v.Kind == "tx").Select(v => "tx " + v.Type).ToHashSet();
            HashSet<string> metadata = Vectors.Value.Where(v => v.Kind == "meta").Select(v => "tx " + v.Type).ToHashSet();
            HashSet<string> covered = Vectors.Value.Where(v => v.Kind == "entry").Select(v => "entry " + v.Type).ToHashSet();
            CollectionAssert.AreEquivalent(transactions.ToList(), metadata.ToList(), "Transactions and metadata differ.");
            covered.UnionWith(transactions);

            // A line: kind, type, and why there is no vector.
            List<string[]> missing = File.ReadAllLines(PathOf("missing.txt"))
                .Where(line => line.Length > 0 && line[0] != '#')
                .Select(line => line.Split(' ', 3))
                .ToList();
            foreach (string[] line in missing)
                Assert.IsTrue(line.Length == 3 && line[2].Trim().Length > 0, string.Join(' ', line));

            CollectionAssert.AreEquivalent(
                types.Except(covered).Order(StringComparer.Ordinal).ToList(),
                missing.Select(line => line[0] + " " + line[1]).Order(StringComparer.Ordinal).ToList(),
                "Without a vector and not in missing.txt, or the other way round: "
                    + string.Join(", ", types.Except(covered).Order(StringComparer.Ordinal)));
        }

        private static JsonNode NormalizedNodeJson(Vector vector)
        {
            JsonObject node = (JsonObject)vector.Json.DeepClone();
            if (vector.Kind == "entry")
            {
                // The index is the key of a ledger object, not a part of it: the node adds it to the answer.
                string? index = node["index"]?.GetValue<string>();
                Assert.AreEqual(vector.Hash, index, "index");
                node.Remove("index");
            }
            return NodeJson.Normalize(node, XahauProtocol.Definitions);
        }

        private static JsonNode IssuedAmount(string value)
            => new JsonObject { ["currency"] = "USD", ["issuer"] = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh", ["value"] = value };

        private static IEnumerable<string> Names(JsonObject definitions, string section, string kind)
            => definitions[section]!.AsObject()
                .Select(type => type.Key)
                .Where(name => name != "Invalid")
                .Select(name => kind + " " + name);

        private static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Vectors", name);

        private static IEnumerable<Vector> Read(string name)
            => JsonNode.Parse(File.ReadAllText(PathOf(name)))!.AsArray().Select(line => new Vector(
                line!["kind"]!.GetValue<string>(),
                line["type"]!.GetValue<string>(),
                line["network"]!.GetValue<string>(),
                line["ledger"]!.GetValue<uint>(),
                line["hash"]!.GetValue<string>(),
                line["blob"]!.GetValue<string>(),
                line["json"]!.AsObject()));

        private static void AssertEveryVector(Func<Vector, string?> check)
            => AssertEveryVector(VectorsOfKind.Keys.ToArray(), check);

        /// <summary>Runs a check over all vectors of some kinds and reports every one that fails it, not the first only.</summary>
        private static void AssertEveryVector(IReadOnlyCollection<string> kinds, Func<Vector, string?> check)
        {
            Dictionary<string, int> checkedOfKind = kinds.ToDictionary(kind => kind, _ => 0);
            List<string> failures = new List<string>();
            foreach (Vector vector in Vectors.Value.Where(v => kinds.Contains(v.Kind)))
            {
                checkedOfKind[vector.Kind]++;
                try
                {
                    if (check(vector) is string failure)
                        failures.Add($"{vector}: {failure}");
                }
                catch (Exception e)
                {
                    failures.Add($"{vector}: {e.GetType().Name}: {e.Message}");
                }
            }
            Assert.AreEqual(0, failures.Count, $"{failures.Count} fail:\n{string.Join('\n', failures.Take(50))}");
            foreach (string kind in kinds)
                Assert.AreEqual(VectorsOfKind[kind], checkedOfKind[kind], $"Vectors of kind {kind} checked.");
        }

        /// <returns>The first member that differs, with both values, or <c>null</c>.</returns>
        private static string? Difference(JsonNode? node, JsonNode? codec, string path)
        {
            if (JsonNode.DeepEquals(node, codec))
                return null;
            if (node is JsonObject left && codec is JsonObject right)
            {
                // The node writes some amounts in scientific form and the codec never does (design 4.4).
                bool amounts = IsIssuedAmount(left) && IsIssuedAmount(right);
                return left.Select(m => m.Key).Union(right.Select(m => m.Key))
                    .Where(key => !(amounts && key == "value" && SameNumber(left[key], right[key])))
                    .Select(key => Difference(left[key], right[key], path + "." + key))
                    .FirstOrDefault(difference => difference != null);
            }
            if (node is JsonArray first && codec is JsonArray second && first.Count == second.Count)
            {
                return Enumerable.Range(0, first.Count)
                    .Select(i => Difference(first[i], second[i], $"{path}[{i}]"))
                    .FirstOrDefault(difference => difference != null);
            }
            return $"{path.TrimStart('.')}: node {node?.ToJsonString() ?? "nothing"}, codec {codec?.ToJsonString() ?? "nothing"}";
        }

        private static bool IsIssuedAmount(JsonObject members)
            => members.Count == 3 && members.ContainsKey("currency") && members.ContainsKey("issuer") && members.ContainsKey("value");

        private static bool SameNumber(JsonNode? first, JsonNode? second)
            => first is JsonValue a && a.TryGetValue(out string? left)
                && second is JsonValue b && b.TryGetValue(out string? right)
                && Exact(left) is { } number && number == Exact(right);

        /// <summary>
        /// The sign, the digits without zeros at either end, and the power of ten they are multiplied by; or <c>null</c> if
        /// the text is not a number. Neither double nor decimal holds 16 digits with exponents up to 80.
        /// </summary>
        private static (bool Negative, string Digits, int Exponent)? Exact(string text)
        {
            Match match = Regex.Match(text, @"^(-?)([0-9]+)(?:\.([0-9]+))?(?:[eE]([+-]?[0-9]{1,4}))?\z");
            if (!match.Success)
                return null;

            string digits = (match.Groups[2].Value + match.Groups[3].Value).TrimStart('0');
            string significant = digits.TrimEnd('0');
            if (significant.Length == 0)
                return (false, "0", 0);

            int written = match.Groups[4].Success ? int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) : 0;
            return (match.Groups[1].Length > 0, significant, written - match.Groups[3].Length + digits.Length - significant.Length);
        }

        private static void AssertNormalizesTo(string expected, JsonNode json)
        {
            JsonNode actual = NodeJson.Normalize(json, XahauProtocol.Definitions);

            Assert.IsNull(Difference(JsonNode.Parse(expected), actual, ""));
        }
    }
}
