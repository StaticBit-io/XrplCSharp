using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Metadata;
using Xahau.Models.Transactions;
using Xahau.Protocol;

namespace Xahau.Tests
{
    [TestClass]
    public class TestUHookMetadata
    {
        /// <summary>A whole execution with one member changed.</summary>
        private static HookExecution Execution(string member)
        {
            JsonObject execution = JsonNode.Parse(WholeExecution)!.AsObject();
            KeyValuePair<string, JsonNode?> changed = JsonNode.Parse("{" + member + "}")!.AsObject().Single();
            execution[changed.Key] = changed.Value?.DeepClone();
            return NetworkVectors.Read<HookExecution>(execution.ToJsonString());
        }

        [TestMethod]
        [DataRow("8000000000000005", -5L)]
        [DataRow("5", 5L)]
        [DataRow("0", 0L)]
        [DataRow("0000000000000028", 40L)]
        [DataRow("1f5", 501L)]
        [DataRow("8000000000000001", -1L)]
        [DataRow("7fffffffffffffff", long.MaxValue)]
        [DataRow("FFFFFFFFFFFFFFFF", -long.MaxValue)]
        public void TestUReturnCode_IsASignAndAMagnitude(string json, long expected)
        {
            HookExecution execution = Execution($"\"HookReturnCode\":\"{json}\"");

            Assert.AreEqual(expected, execution.ReturnCode);
            string written = JsonSerializer.SerializeToElement(execution, XahauJsonOptions.Default)
                .GetProperty("HookReturnCode").GetString()!;
            Assert.AreEqual(json.TrimStart('0').PadLeft(1, '0').ToLowerInvariant(), written);
        }

        [TestMethod]
        [DataRow("\"\"")]
        [DataRow("\"xyz\"")]
        [DataRow("\"10000000000000000\"")]
        [DataRow("\"-5\"")]
        [DataRow("5")]
        public void TestUReturnCode_RefusesWhatIsNoHexNumber(string json)
            => Assert.ThrowsExactly<JsonException>(() => Execution("\"HookReturnCode\":" + json));

        [TestMethod]
        [DataRow("FFFE", null)]
        [DataRow("", "")]
        [DataRow("7462206362616B00", "tb cbak")]
        [DataRow("D0B4D0B0", "да")]
        [DataRow("610062", "a\0b")]
        public void TestUReturnData_IsTextOnlyWhenItIsValid(string hex, string? text)
        {
            HookExecution execution = Execution($"\"HookReturnString\":\"{hex}\"");

            CollectionAssert.AreEqual(Convert.FromHexString(hex), execution.ReturnData.ToArray());
            Assert.AreEqual(text, execution.ReturnText);
        }

        [TestMethod]
        [DataRow(0, "UNSET", false)]
        [DataRow(1, "WASM_ERROR", false)]
        [DataRow(2, "ROLLBACK", false)]
        [DataRow(3, "ACCEPT", true)]
        [DataRow(9, "9", false)]
        public void TestUResult_HasTheNameOfTheNode(int code, string name, bool accepted)
        {
            HookExecution execution = Execution($"\"HookResult\":{code}");

            Assert.AreEqual(name, execution.Result);
            Assert.AreEqual(accepted, execution.IsAccepted);
        }

        [TestMethod]
        public void TestUVectors_MetadataReadsInStrictModeAndWritesBack()
        {
            int executions = 0;
            int emissions = 0;
            foreach (NetworkVector vector in NetworkVectors.Metadata)
            {
                List<string> unknown = new();
                string json = $$"""{"TransactionType":"{{vector.Type}}","meta":{{vector.Json}}}""";
                XahauTransactionMetadata meta = JsonSerializer
                    .Deserialize<XahauTransactionResponse>(json, XahauJsonOptions.CreateStrict(unknown))!.Meta!;

                Assert.IsFalse(unknown.Any(place => place.StartsWith("meta", StringComparison.Ordinal)),
                    vector + ": " + string.Join(", ", unknown));
                Assert.IsNull(meta.DecodeError, vector.ToString());
                Assert.IsNull(meta.Raw);
                Assert.IsTrue(meta.AffectedNodes!.All(node => node.Kind != AffectedNodeKind.Unknown
                    && node.LedgerIndex!.Length == 64 && node.LedgerEntryTypeName is not null), vector.ToString());
                NetworkVectors.AssertSameFields(
                    vector.Json, JsonSerializer.Serialize(meta, XahauJsonOptions.Default), vector.ToString());
                executions += meta.HookExecutions?.Count ?? 0;
                emissions += meta.HookEmissions?.Count ?? 0;
            }
            Assert.AreEqual(55, executions);
            Assert.AreEqual(19, emissions);
        }

        [TestMethod]
        public void TestUVectors_BinaryMetadataSaysTheSame()
        {
            foreach (NetworkVector vector in NetworkVectors.Metadata)
            {
                XahauTransactionMetadata json = Meta(vector.Json);
                XahauTransactionMetadata bytes = Meta($"\"{vector.Blob}\"");

                Assert.IsNull(bytes.DecodeError, vector.ToString());
                Assert.IsNull(bytes.Blob);
                Assert.AreEqual(json.TransactionResult, bytes.TransactionResult, vector.ToString());
                Assert.AreEqual(json.TransactionIndex, bytes.TransactionIndex, vector.ToString());
                Assert.AreEqual(json.AffectedNodes!.Count, bytes.AffectedNodes!.Count, vector.ToString());
                CollectionAssert.AreEqual(Summary(json), Summary(bytes), vector.ToString());
            }

            static XahauTransactionMetadata Meta(string meta)
                => NetworkVectors.Transaction($$"""{"TransactionType":"Invoke","meta":{{meta}}}""").Meta!;

            static List<string> Summary(XahauTransactionMetadata meta)
                => (meta.HookExecutions ?? []).Select(run =>
                        $"{run.Result} {run.ReturnCode} {run.ReturnText} {run.Instructions} {run.Flags} {run.HookAccount}")
                    .Concat((meta.HookEmissions ?? []).Select(emission => emission.EmittedTxnId))
                    .ToList();
        }

        [TestMethod]
        public void TestUEmission_IsLinkedToItsTransaction()
        {
            // The parent's metadata is a vector; the emitted transaction is the answer of a mainnet node.
            const string ParentHash = "A830FE9FC9F1ABC77909268E314A61101132FF7FBD80C39A01951927C57D846A";
            NetworkVector vector = NetworkVectors.Metadata.Single(v => v.Hash == ParentHash);
            XahauTransactionResponse parent = NetworkVectors.Transaction(
                $$"""{"TransactionType":"Payment","hash":"{{ParentHash}}","meta":{{vector.Json}}}""");
            XahauTransactionResponse emitted =
                NetworkVectors.Read<List<XahauTransactionResponse>>(NetworkVectors.Response("tx-remit.json"))[0];
            XahauTransactionResponse other = NetworkVectors.Transaction(NetworkVectors.Transactions[0].Json);

            // From either transaction alone, the id of the other one.
            HookEmission emission = parent.Meta!.HookEmissions!.Single(e => e.EmittedTxnId == emitted.Hash);
            Assert.AreEqual(ParentHash, emitted.EmitDetails!.EmitParentTxnId);
            Assert.AreEqual(emission.EmitNonce, emitted.EmitDetails.EmitNonce);
            Assert.AreEqual(emission.HookHash, emitted.EmitDetails.EmitHookHash);
            Assert.IsTrue(emitted.IsEmitted);
            Assert.IsFalse(parent.IsEmitted);

            Assert.IsTrue(emitted.IsEmittedBy(parent));
            Assert.IsFalse(parent.IsEmittedBy(emitted));
            Assert.IsFalse(other.IsEmittedBy(parent));
            Assert.AreSame(emitted, parent.FindEmitted(new[] { other, parent, emitted }).Single());
        }

        [TestMethod]
        public void TestUEmission_OneSideIsEnough()
        {
            XahauTransactionResponse parentWithoutMetadata = NetworkVectors.Transaction("""{"TransactionType":"Payment","hash":"AA"}""");
            XahauTransactionResponse namesTheParent = NetworkVectors.Transaction(
                """
                {"TransactionType":"Remit","hash":"BB","EmitDetails":{"EmitGeneration":1,"EmitBurden":"1",
                 "EmitParentTxnID":"aa","EmitNonce":"BB","EmitHookHash":"CC"}}
                """);
            XahauTransactionResponse parentWithEmission = NetworkVectors.Transaction(
                """
                {"TransactionType":"Payment","meta":{"HookEmissions":[
                 {"HookEmission":{"HookHash":"AA","HookAccount":"r","EmittedTxnID":"CC"}}]}}
                """);
            XahauTransactionResponse onlyAHash = NetworkVectors.Transaction("""{"TransactionType":"Remit","hash":"CC"}""");
            XahauTransactionResponse nothing = NetworkVectors.Transaction("""{"TransactionType":"Remit"}""");

            Assert.IsTrue(namesTheParent.IsEmittedBy(parentWithoutMetadata));
            Assert.IsTrue(onlyAHash.IsEmittedBy(parentWithEmission));
            Assert.IsFalse(onlyAHash.IsEmittedBy(parentWithoutMetadata));
            // Two missing ids are not the same id.
            Assert.IsFalse(nothing.IsEmittedBy(nothing));
        }

        [TestMethod]
        public void TestUNodes_GiveTheirFields()
        {
            XahauTransactionResponse remit =
                NetworkVectors.Read<List<XahauTransactionResponse>>(NetworkVectors.Response("tx-remit.json"))[0];

            AffectedNode node = remit.Meta!.AffectedNodes![0];
            Assert.AreEqual(AffectedNodeKind.Modified, node.Kind);
            Assert.AreEqual("AccountRoot", node.LedgerEntryTypeName);
            Assert.AreEqual(28029397u, node.PreviousTxnLgrSeq);
            Assert.IsNull(node.NewFields);
            Assert.AreEqual(XahauAmount.Native(2389950939686), node.FinalFields!.Get<XahauAmount>("Balance"));
            Assert.AreEqual(XahauAmount.Native(2389951539833), node.PreviousFields!.Get<XahauAmount>("Balance"));
            Assert.IsFalse(node.PreviousFields.Contains("OwnerCount"));
            Assert.IsNull(node.PreviousFields.Get<uint?>("OwnerCount"));
        }

        [TestMethod]
        public void TestUNodes_AnUnknownKindIsReadAndReported()
        {
            List<string> unknown = new();
            XahauTransactionMetadata meta = JsonSerializer.Deserialize<XahauTransactionMetadata>(
                """{"AffectedNodes":[{"MovedNode":{}}],"TransactionResult":999}""", XahauJsonOptions.CreateStrict(unknown))!;

            Assert.AreEqual(AffectedNodeKind.Unknown, meta.AffectedNodes![0].Kind);
            Assert.AreEqual("999", meta.TransactionResult);
            Assert.AreEqual("AffectedNodes[0].MovedNode", unknown.Single());
        }

        /// <summary>A node that was only touched has no fields, and its type is all there is to know it by.</summary>
        [TestMethod]
        public void TestUNodes_AnUnknownTypeWithoutFieldsIsReported()
        {
            List<string> unknown = new();
            JsonSerializer.Deserialize<XahauTransactionMetadata>(
                """
                {"AffectedNodes":[{"ModifiedNode":{"LedgerEntryType":"DID","LedgerIndex":"AA"}},
                                  {"ModifiedNode":{"LedgerEntryType":"AccountRoot","LedgerIndex":"BB"}},
                                  {"DeletedNode":{"LedgerEntryType":4660,"LedgerIndex":"CC"}},
                                  {"CreatedNode":{"LedgerIndex":"DD"}}],
                 "TransactionIndex":0,"TransactionResult":"tesSUCCESS"}
                """,
                XahauJsonOptions.CreateStrict(unknown));

            CollectionAssert.AreEqual(
                new[]
                {
                    "AffectedNodes[0].ModifiedNode.LedgerEntryType=DID",
                    "AffectedNodes[2].DeletedNode.LedgerEntryType=4660",
                    "AffectedNodes[3].CreatedNode: There is no ledger entry type.",
                },
                unknown);
        }

        private const string WholeExecution =
            """
            {"HookResult":3,"HookHash":"AA","HookAccount":"r","HookReturnCode":"0","HookReturnString":"",
             "HookInstructionCount":"1","HookExecutionIndex":0,"HookStateChangeCount":0,"HookEmitCount":0}
            """;

        private const string WholeEmission = """{"HookHash":"AA","HookAccount":"r","EmittedTxnID":"BB"}""";

        private const string WholeEmitDetails =
            """{"EmitGeneration":1,"EmitBurden":"1","EmitParentTxnID":"AA","EmitNonce":"BB","EmitHookHash":"CC"}""";

        private static XahauTransactionMetadata WholeMetadataWith(string member)
            => NetworkVectors.Transaction(
                "{\"meta\":{\"TransactionIndex\":1,\"TransactionResult\":\"tesSUCCESS\",\"AffectedNodes\":[]" + member + "}}").Meta!;

        [TestMethod]
        public void TestUWhole_MetadataCutBetweenTwoFieldsIsAnError()
        {
            // A real execution, and a delivered amount, so that most fields that metadata can have are there.
            foreach (string kind in new[] { "HookEmissions", "DeliveredAmount" })
            {
                NetworkVector vector = NetworkVectors.Metadata.First(v => v.Json.Contains($"\"{kind}\"", StringComparison.Ordinal));
                JsonObject fields = XahauProtocol.Codec.Decode(vector.Blob).AsObject();
                JsonObject kept = new();
                int boundaries = 0;
                foreach (KeyValuePair<string, JsonNode?> field in fields)
                {
                    string cut = kept.Count == 0 ? "" : XahauProtocol.Codec.Encode(kept);
                    StringAssert.StartsWith(vector.Blob, cut);

                    XahauTransactionMetadata meta = NetworkVectors.Transaction($$"""{"meta":"{{cut}}"}""").Meta!;

                    Assert.IsNotNull(meta.DecodeError, $"{vector}, before {field.Key}");
                    Assert.AreEqual(cut, meta.Blob);
                    Assert.AreEqual(kept.ContainsKey("TransactionIndex"), meta.TransactionIndex is not null);
                    Assert.AreEqual(kept.ContainsKey("AffectedNodes"), meta.AffectedNodes is not null);
                    kept[field.Key] = field.Value!.DeepClone();
                    boundaries++;
                }
                Assert.IsTrue(boundaries >= 4, vector.ToString());
                Assert.AreEqual(vector.Blob, XahauProtocol.Codec.Encode(kept));
            }
        }

        [TestMethod]
        [DataRow("TransactionIndex")]
        [DataRow("TransactionResult")]
        [DataRow("AffectedNodes")]
        public void TestUWhole_MetadataNeedsItsThreeFields(string name)
        {
            foreach (bool isNull in new[] { false, true })
            {
                JsonObject whole = JsonNode.Parse(
                    """{"TransactionIndex":1,"TransactionResult":"tesSUCCESS","AffectedNodes":[]}""")!.AsObject();
                Assert.IsNull(NetworkVectors.Transaction($$"""{"meta":{{whole.ToJsonString()}}}""").Meta!.DecodeError);
                whole.Remove(name);
                if (isNull)
                    whole[name] = null;

                XahauTransactionMetadata meta = NetworkVectors.Transaction($$"""{"meta":{{whole.ToJsonString()}}}""").Meta!;

                StringAssert.Contains(meta.DecodeError ?? "", name);
                Assert.AreEqual(name == "TransactionIndex" ? null : 1u, meta.TransactionIndex);
                Assert.AreEqual(name == "TransactionResult" ? null : "tesSUCCESS", meta.TransactionResult);
                Assert.AreEqual(name == "AffectedNodes", meta.AffectedNodes is null);
            }
        }

        [TestMethod]
        public void TestUWhole_EveryRequiredMemberOfAnExecutionIsNeeded()
            => AssertNeedsItsMembers(WholeExecution, execution =>
                WholeMetadataWith($$""","HookExecutions":[{"HookExecution":{{execution}}}]""").DecodeError);

        [TestMethod]
        public void TestUWhole_EveryRequiredMemberOfAnEmissionIsNeeded()
            => AssertNeedsItsMembers(WholeEmission, emission =>
                WholeMetadataWith($$""","HookEmissions":[{"HookEmission":{{emission}}}]""").DecodeError);

        [TestMethod]
        public void TestUWhole_EveryRequiredMemberOfEmitDetailsIsNeeded()
            => AssertNeedsItsMembers(WholeEmitDetails, details =>
                (NetworkVectors.Transaction(
                    $$"""{"TransactionType":"Invoke","EmitDetails":{{details}}}""") as XahauTransactionUnknown)?.DecodeError);

        /// <summary>The whole object is read without an error, and none of it can be missing or <c>null</c>.</summary>
        private static void AssertNeedsItsMembers(string json, Func<string, string?> errorOf)
        {
            Assert.IsNull(errorOf(json));
            foreach (string name in JsonNode.Parse(json)!.AsObject().Select(member => member.Key).ToList())
            {
                JsonObject changed = JsonNode.Parse(json)!.AsObject();
                changed[name] = null;
                Assert.IsNotNull(errorOf(changed.ToJsonString()), name + " is null");
                changed.Remove(name);
                Assert.IsNotNull(errorOf(changed.ToJsonString()), name + " is missing");
            }
        }

        [TestMethod]
        public void TestUWhole_ANullAmongTheNodesIsAnError()
        {
            XahauTransactionMetadata meta = NetworkVectors.Transaction(
                """{"meta":{"TransactionIndex":1,"TransactionResult":"tesSUCCESS","AffectedNodes":[null]}}""").Meta!;

            Assert.IsNotNull(meta.DecodeError);
            Assert.IsNull(meta.AffectedNodes);
            Assert.AreEqual("tesSUCCESS", meta.TransactionResult);
        }
    }
}
