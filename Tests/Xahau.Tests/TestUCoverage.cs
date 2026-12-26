using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;

namespace Xahau.Tests
{
    /// <summary>
    /// <c>coverage.json</c> says for each amendment of the network what it means for the library and which test proves it.
    /// That the named tests ran and passed is checked by <c>.ci-config/check-xahau-coverage.py</c>.
    /// </summary>
    [TestClass]
    public class TestUCoverage
    {
        // What stands in "refused" where there is nothing that could be refused, such as a stream that is only listened to.
        private const string NothingRefused = "none: ";

        private static readonly Lazy<JsonArray> Coverage = new(() => JsonNode.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "coverage.json")))!.AsArray());

        /// <summary>A retired amendment is always on in the code, whatever a node says about it.</summary>
        [TestMethod]
        public void TestUCoverage_HasOneEntryForEachEnabledOrRetiredAmendment()
            => CollectionAssert.AreEquivalent(
                XahauSource.Current.Amendments.Where(a => a.Enabled || a.Retired).Select(a => a.Name).ToList(),
                Coverage.Value.Select(entry => entry!["amendment"]!.GetValue<string>()).ToList());

        [TestMethod]
        public void TestUCoverage_HasNoEmptyCell()
        {
            List<string> problems = new();
            foreach (JsonNode? node in Coverage.Value)
            {
                JsonObject entry = node!.AsObject();
                string name = entry["amendment"]!.GetValue<string>();
                JsonArray operations = entry["operations"]!.AsArray();
                string reason = entry["reason"]!.GetValue<string>();
                switch (entry["applies"]?.GetValue<bool>())
                {
                    case null:
                        problems.Add($"{name}: \"applies\" is not answered");
                        break;
                    case false:
                        if (string.IsNullOrWhiteSpace(reason))
                            problems.Add($"{name}: does not apply without a reason");
                        if (operations.Count > 0 || entry.ContainsKey("partial"))
                            problems.Add($"{name}: does not apply and has operations or \"partial\"");
                        break;
                    default:
                        if (operations.Count == 0)
                            problems.Add($"{name}: applies and has no operation");
                        foreach (JsonNode? operation in operations)
                        {
                            foreach (string cell in new[] { "name", "succeeds", "refused", "effect" })
                            {
                                if (string.IsNullOrWhiteSpace(operation![cell]?.GetValue<string>()))
                                    problems.Add($"{name}: an operation without \"{cell}\"");
                            }
                            // "change": a named test fails on a node without the amendment. "operation": the tests run what
                            // the amendment is part of and pass either way, so "partial" has to say what is not shown.
                            string? shows = operation!["shows"]?.GetValue<string>();
                            if (shows is not ("change" or "operation"))
                                problems.Add($"{name}: \"shows\" is neither \"change\" nor \"operation\"");
                            else if (shows == "operation" && !entry.ContainsKey("partial"))
                                problems.Add($"{name}: shows the operation only and has no \"partial\"");
                        }
                        break;
                }
                // "partial" says what is still to be proven of an amendment that has operations.
                if (entry.ContainsKey("partial") && string.IsNullOrWhiteSpace(entry["partial"]?.GetValue<string>()))
                    problems.Add($"{name}: an empty \"partial\"");
            }

            Assert.AreEqual("", string.Join('\n', problems));
        }

        /// <summary>A name that is misspelt would claim a proof that nobody runs.</summary>
        [TestMethod]
        public void TestUCoverage_NamesTestsThatExist()
        {
            HashSet<string> tests = typeof(TestUCoverage).Assembly.GetTypes()
                .SelectMany(type => type.GetMethods())
                .Where(method => method.GetCustomAttribute<TestMethodAttribute>() is not null)
                .Select(method => $"{method.DeclaringType!.FullName}.{method.Name}")
                .ToHashSet(StringComparer.Ordinal);
            List<string> named = new();
            foreach (JsonNode? operation in Coverage.Value.SelectMany(entry => entry!["operations"]!.AsArray()))
            {
                named.Add(operation!["succeeds"]!.GetValue<string>());
                string refused = operation["refused"]!.GetValue<string>();
                if (refused.StartsWith(NothingRefused, StringComparison.Ordinal))
                    Assert.IsTrue(refused.Length > NothingRefused.Length, "\"none:\" needs a reason.");
                else
                    named.Add(refused);
            }

            Assert.AreNotEqual(0, named.Count);
            Assert.AreEqual("", string.Join('\n', named.Where(name => !tests.Contains(name)).Distinct()));
        }
    }
}
