using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Json;
using Xahau.Models.Ledger;
using Xahau.Models.Metadata;
using Xahau.Models.Transactions;
using Xahau.Utils;

namespace Xahau.Tests
{
    /// <summary>
    /// The readers against <c>Vectors/stand.json</c>: bytes and JSON of the standalone node of the integration tests, for
    /// types that the ledgers of the public networks did not give. <c>Tools/XahauVectors/record_stand.py</c> recorded them
    /// once. <see cref="TestUVectors"/> checks the codec against the same lines.
    /// </summary>
    [TestClass]
    public class TestUStandVectors
    {
        private static readonly Lazy<IReadOnlyList<NetworkVector>> Vectors = new(() => JsonNode.Parse(
                File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Vectors", "stand.json")))!.AsArray()
            .Select(line => new NetworkVector(
                line!["kind"]!.GetValue<string>(),
                line["type"]!.GetValue<string>(),
                line["ledger"]!.GetValue<uint>(),
                line["hash"]!.GetValue<string>(),
                line["blob"]!.GetValue<string>(),
                line["json"]!.ToJsonString()))
            .ToList());

        private static IEnumerable<NetworkVector> OfKind(string kind)
        {
            List<NetworkVector> vectors = Vectors.Value.Where(vector => vector.Kind == kind).ToList();
            Assert.AreNotEqual(0, vectors.Count, kind);
            return vectors;
        }

        [TestMethod]
        public void TestUStandTransactions_ReadIntoTheirClassAndWriteBack()
        {
            foreach (NetworkVector vector in OfKind("tx"))
            {
                List<string> unknownMembers = new();
                XahauTransactionResponse read = JsonSerializer.Deserialize<XahauTransactionResponse>(
                    vector.Json, XahauJsonOptions.CreateStrict(unknownMembers))!;

                Assert.AreEqual("", string.Join(", ", unknownMembers), vector.ToString());
                Assert.AreEqual($"{vector.Type}Response", read.GetType().Name, vector.ToString());
                NetworkVectors.AssertSameFields(
                    vector.Json, JsonSerializer.Serialize(read, XahauJsonOptions.Default), vector.ToString());
                Assert.AreEqual(vector.Blob, XahauBinary.Encode(read), vector.ToString());
                NetworkVectors.AssertSameFields(
                    vector.Json,
                    JsonSerializer.Serialize(XahauBinary.ReadTransaction(vector.Blob), XahauJsonOptions.Default),
                    vector.ToString());
            }
        }

        [TestMethod]
        public void TestUStandMetadata_HasNoUnknownMemberOrObject()
        {
            foreach (NetworkVector vector in OfKind("meta"))
            {
                List<string> unknownMembers = new();
                XahauTransactionMetadata metadata = JsonSerializer.Deserialize<XahauTransactionMetadata>(
                    vector.Json, XahauJsonOptions.CreateStrict(unknownMembers))!;

                Assert.AreEqual("", string.Join(", ", unknownMembers), vector.ToString());
                foreach (AffectedNode node in metadata.AffectedNodes!)
                {
                    foreach (LedgerEntryFields? fields in new[] { node.NewFields, node.FinalFields, node.PreviousFields })
                    {
                        if (fields is not null)
                            Assert.IsNotInstanceOfType<XahauLedgerEntryUnknown>(fields.Entry, vector.ToString());
                    }
                }
            }
        }

        [TestMethod]
        public void TestUStandEntries_ReadIntoTheirClassFromJsonAndBytes()
        {
            foreach (NetworkVector vector in OfKind("entry"))
            {
                List<string> unknownMembers = new();
                XahauLedgerEntry read = JsonSerializer.Deserialize<XahauLedgerEntry>(
                    vector.Json, XahauJsonOptions.CreateStrict(unknownMembers))!;
                XahauLedgerEntry decoded = XahauBinary.ReadLedgerEntry(vector.Blob, vector.Hash);

                Assert.AreEqual("", string.Join(", ", unknownMembers), vector.ToString());
                Assert.AreEqual($"{vector.Type}Entry", read.GetType().Name, vector.ToString());
                Assert.AreEqual(read.GetType(), decoded.GetType(), vector.ToString());
                NetworkVectors.AssertSameFields(
                    vector.Json, JsonSerializer.Serialize(read, XahauJsonOptions.Default), vector.ToString());
                NetworkVectors.AssertSameFields(
                    vector.Json, JsonSerializer.Serialize(decoded, XahauJsonOptions.Default), vector.ToString());
            }
        }
    }
}
