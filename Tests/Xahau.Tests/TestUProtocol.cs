using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Enums;

namespace Xahau.Tests
{
    [TestClass]
    public class TestUProtocol
    {
        [TestMethod]
        public void TestUDefinitionsHash_IsTheOneSourceJsonRecords()
            => Assert.AreEqual(XahauSource.Current.DefinitionsSha256, XahauSource.HashDefinitions(XahauProtocol.DefinitionsJson));

        [TestMethod]
        public void TestUDefinitionsHash_IgnoresTheOrderOfKeysAndTheLayout()
        {
            Assert.AreEqual(
                XahauSource.HashDefinitions("{\"b\":{\"d\":1,\"c\":[2,1]},\"a\":\"x\"}"),
                XahauSource.HashDefinitions("{\n  \"a\": \"x\",\n  \"b\": { \"c\": [2, 1], \"d\": 1 }\n}"));
            Assert.AreNotEqual(
                XahauSource.HashDefinitions("{\"c\":[1,2]}"),
                XahauSource.HashDefinitions("{\"c\":[2,1]}"));
        }

        [TestMethod]
        public void TestUDefinitions_HoldNothingThatDependsOnTheNodeThatAnswers()
        {
            JsonObject file = JsonNode.Parse(XahauProtocol.DefinitionsJson)!.AsObject();

            Assert.IsFalse(file.ContainsKey("features"));
            Assert.IsFalse(file.ContainsKey("hash"));
        }

        [TestMethod]
        public void TestUDefinitions_AreOfXahau()
        {
            ProtocolDefinitions definitions = XahauProtocol.Definitions;

            Assert.AreEqual("XAH", definitions.NativeCurrencyCode);
            Assert.IsTrue(definitions.TryGetTransactionType("URITokenMint", out int code));
            Assert.AreEqual(45, code);
            Assert.AreSame(definitions, XahauProtocol.Codec.Definitions);
        }

        [TestMethod]
        public void TestUCodec_WritesAmountsOfTokensInBaseTen()
        {
            foreach (string name in new[] { "MaximumAmount", "OutstandingAmount", "MPTAmount" })
            {
                string hex = XahauProtocol.Codec.Encode(new JsonObject { [name] = "16" });

                Assert.IsTrue(hex.EndsWith("0000000000000010", StringComparison.Ordinal), name);
                Assert.AreEqual("16", XahauProtocol.Codec.Decode(hex)[name]!.GetValue<string>(), name);
            }
        }

        [TestMethod]
        public void TestUXahauAndXrpl_DoNotReferenceEachOther()
        {
            Assembly xahau = typeof(XahauProtocol).Assembly;
            Assembly xrpl = typeof(global::Xrpl.Client.XrplClient).Assembly;
            Assert.AreEqual("Xahau", xahau.GetName().Name);
            Assert.AreEqual("Xrpl", xrpl.GetName().Name);

            CollectionAssert.DoesNotContain(ReferencedByNameAndThroughOthers(xahau).ToList(), "Xrpl");
            CollectionAssert.DoesNotContain(ReferencedByNameAndThroughOthers(xrpl).ToList(), "Xahau");
        }

        [TestMethod]
        public void TestUSource_NamesEveryAmendmentOnce()
        {
            IReadOnlyList<XahauAmendment> amendments = XahauSource.Current.Amendments;

            Assert.AreEqual(amendments.Count, amendments.Select(a => a.Id).Distinct().Count());
            Assert.AreEqual(amendments.Count, amendments.Select(a => a.Name).Distinct().Count());
            Assert.IsTrue(amendments.Any(a => a.Enabled));
        }

        /// <summary>A retired amendment is always on in the code, whatever a node says about it.</summary>
        [TestMethod]
        public void TestUCoverage_HasOneEntryForEachEnabledOrRetiredAmendment()
        {
            JsonArray coverage = JsonNode.Parse(
                File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "coverage.json")))!.AsArray();

            CollectionAssert.AreEquivalent(
                XahauSource.Current.Amendments.Where(a => a.Enabled || a.Retired).Select(a => a.Name).ToList(),
                coverage.Select(entry => entry!["amendment"]!.GetValue<string>()).ToList());
        }

        /// <summary>A name that is misspelt would claim a proof that nobody runs. An empty one is still to be written.</summary>
        [TestMethod]
        public void TestUCoverage_NamesTestsThatExist()
        {
            JsonArray coverage = JsonNode.Parse(
                File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "coverage.json")))!.AsArray();
            HashSet<string> tests = typeof(TestUProtocol).Assembly.GetTypes()
                .SelectMany(type => type.GetMethods())
                .Where(method => method.GetCustomAttribute<TestMethodAttribute>() is not null)
                .Select(method => $"{method.DeclaringType!.FullName}.{method.Name}")
                .ToHashSet(StringComparer.Ordinal);

            List<string> named = coverage
                .SelectMany(entry => entry!["operations"]!.AsArray())
                .SelectMany(operation => new[] { "succeeds", "refused" }.Select(cell => operation![cell]!.GetValue<string>()))
                .Where(name => name.Length > 0)
                .ToList();

            // "partial" says what is still to be proven of an amendment that has operations.
            foreach (JsonNode? entry in coverage.Where(entry => entry!["partial"] is not null))
            {
                Assert.AreNotEqual("", entry!["partial"]!.GetValue<string>());
                Assert.AreNotEqual(0, entry["operations"]!.AsArray().Count);
            }
            Assert.AreNotEqual(0, named.Count);
            Assert.AreEqual("", string.Join('\n', named.Where(name => !tests.Contains(name)).Distinct()));
        }

        private static HashSet<string> ReferencedByNameAndThroughOthers(Assembly assembly)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            Queue<Assembly> queue = new Queue<Assembly>();
            queue.Enqueue(assembly);
            while (queue.Count > 0)
            {
                foreach (AssemblyName reference in queue.Dequeue().GetReferencedAssemblies())
                {
                    // Only this repository's assemblies can lead back to one of the two.
                    bool ours = reference.Name!.StartsWith("Xrpl", StringComparison.Ordinal)
                        || reference.Name.StartsWith("Xahau", StringComparison.Ordinal);
                    if (names.Add(reference.Name) && ours)
                        queue.Enqueue(Assembly.Load(reference));
                }
            }
            return names;
        }
    }
}
