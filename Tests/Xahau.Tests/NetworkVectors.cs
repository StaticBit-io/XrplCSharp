using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Json;
using Xahau.Models.Transactions;
using Xahau.Protocol;

namespace Xahau.Tests
{
    /// <summary>One line of a vector file: an object of the network as bytes and as the node's JSON.</summary>
    internal sealed record NetworkVector(string Kind, string Type, uint Ledger, string Hash, string Blob, string Json)
    {
        public override string ToString() => $"{Kind} {Type} {Ledger} {Hash}";
    }

    internal static class NetworkVectors
    {
        private static readonly Lazy<IReadOnlyList<NetworkVector>> LazyTransactions = new(() => Read("tx.json"));

        private static readonly Lazy<IReadOnlyList<NetworkVector>> LazyMetadata = new(() => Read("meta.json"));

        internal static IReadOnlyList<NetworkVector> Transactions => LazyTransactions.Value;

        /// <summary>The hash of a line is that of its transaction, which is often not among the transactions.</summary>
        internal static IReadOnlyList<NetworkVector> Metadata => LazyMetadata.Value;

        internal static string Response(string name)
            => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Responses", name));

        internal static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, XahauJsonOptions.Default)!;

        internal static XahauTransactionResponse Transaction(string json) => Read<XahauTransactionResponse>(json);

        /// <summary>Compares two JSON texts as design 4.4 says: without what the node adds, hex numbers as numbers.</summary>
        internal static void AssertSameFields(string expected, string actual, string what)
        {
            JsonNode left = NodeJson.Normalize(JsonNode.Parse(expected)!, XahauProtocol.Definitions);
            JsonNode right = NodeJson.Normalize(JsonNode.Parse(actual)!, XahauProtocol.Definitions);
            Assert.IsTrue(JsonNode.DeepEquals(left, right), $"{what}\nexpected {left.ToJsonString()}\nactual   {right.ToJsonString()}");
        }

        private static IReadOnlyList<NetworkVector> Read(string file)
        {
            string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Vectors", file));
            List<NetworkVector> vectors = JsonNode.Parse(text)!.AsArray().Select(line => new NetworkVector(
                line!["kind"]!.GetValue<string>(),
                line["type"]!.GetValue<string>(),
                line["ledger"]!.GetValue<uint>(),
                line["hash"]!.GetValue<string>(),
                line["blob"]!.GetValue<string>(),
                line["json"]!.ToJsonString())).ToList();
            Assert.AreEqual(284, vectors.Count, file);
            return vectors;
        }
    }
}
