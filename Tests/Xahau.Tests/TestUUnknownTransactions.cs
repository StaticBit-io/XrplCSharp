using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Json;
using Xahau.Json.Converters;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Utils;

namespace Xahau.Tests
{
    /// <summary>Reading transactions: every form a node uses, and what cannot be read.</summary>
    [TestClass]
    public class TestUUnknownTransactions
    {
        private const string Issuer = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string Sender = "r9AD4Yzwwc5SnTV3FNfabXMJfC9eBqkqLf";
        private const string NoCurrency = "0000000000000000000000000000000000000001";

        /// <summary>UInt8 field 200, which no definitions have, with the value 1.</summary>
        private const string UnknownField = "0010C801";

        /// <summary>Stands for a class of the library until there are some.</summary>
        private sealed class TestTrustSet : XahauTransactionResponse
        {
            public XahauAmount? LimitAmount { get; init; }

            public uint? QualityIn { get; init; }

            public uint? QualityOut { get; init; }
        }

        private sealed class TestPayment : XahauTransactionResponse
        {
            public XahauAmount? Amount { get; init; }

            [JsonInclude]
            internal XahauAmount? DeliverMax { get => null; init => Amount ??= value; }

            internal override XahauAmount? RequestedAmount => Amount;
        }

        private static readonly TransactionReader WithTestClasses = new(new Dictionary<XahauTransactionType, Type>
        {
            [XahauTransactionType.TrustSet] = typeof(TestTrustSet),
            [XahauTransactionType.Payment] = typeof(TestPayment),
        });

        private static NetworkVector Vector(string type) => NetworkVectors.Transactions.First(v => v.Type == type);

        private static XahauTransactionUnknown Unknown(XahauTransactionResponse transaction)
        {
            Assert.IsInstanceOfType<XahauTransactionUnknown>(transaction);
            return (XahauTransactionUnknown)transaction;
        }

        private static XahauTransactionResponse ReadWithTestClasses(string json)
            => WithTestClasses.Read(JsonElement.Parse(json), XahauJsonOptions.Default);

        private static string TrustSet(string currency) =>
            $$$"""
            {"TransactionType":"TrustSet","Account":"{{{Sender}}}","Fee":"10","Sequence":5,"SigningPubKey":"",
             "LimitAmount":{"currency":"{{{currency}}}","issuer":"{{{Issuer}}}","value":"100"}}
            """;

        [TestMethod]
        public void TestUJson_AnInventedTypeKeepsEverything()
        {
            const string Json =
                """
                {"TransactionType":"Teleport","Account":"r9AD4Yzwwc5SnTV3FNfabXMJfC9eBqkqLf","Fee":"12","Sequence":0,
                 "TicketSequence":7,"Flags":1,"Target":{"X":[1,2]},"hash":"AB","ledger_index":9,"date":10,"validated":true,
                 "Memos":[{"Memo":{"MemoData":"6869"}}],
                 "meta":{"TransactionResult":"tesSUCCESS","TransactionIndex":3,"AffectedNodes":[]}}
                """;

            XahauTransactionUnknown unknown = Unknown(NetworkVectors.Transaction(Json));

            Assert.AreEqual(XahauTransactionType.Unknown, unknown.TransactionType);
            Assert.AreEqual("Teleport", unknown.TransactionTypeName);
            Assert.IsNull(unknown.DecodeError);
            Assert.IsNull(unknown.Blob);
            Assert.AreEqual(Sender, unknown.Account);
            Assert.AreEqual(XahauAmount.Native(12), unknown.Fee);
            Assert.AreEqual(7u, unknown.SequenceOrTicket);
            Assert.AreEqual(1u, unknown.Flags);
            Assert.AreEqual("hi", unknown.Memos![0].DataText);
            Assert.AreEqual("AB", unknown.Hash);
            Assert.AreEqual(9u, unknown.LedgerIndex);
            Assert.AreEqual(new DateTimeOffset(2000, 1, 1, 0, 0, 10, TimeSpan.Zero), unknown.CloseTime);
            Assert.AreEqual("tesSUCCESS", unknown.Result);
            Assert.AreEqual(2, unknown.Raw!.Value.GetProperty("Target").GetProperty("X")[1].GetInt32());
            string written = JsonSerializer.Serialize<XahauTransactionResponse>(unknown, XahauJsonOptions.Default);
            Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(Json), JsonNode.Parse(written)), written);
        }

        [TestMethod]
        public void TestUBlob_AnUnknownTypeKeepsTheBytesAndTheFields()
        {
            NetworkVector vector = Vector("Invoke");
            string blob = "1203E7" + vector.Blob[6..];

            XahauTransactionUnknown unknown = Unknown(XahauBinary.ReadTransaction(blob));

            Assert.AreEqual(blob, unknown.Blob);
            StringAssert.Contains(unknown.DecodeError, "999");
            Assert.AreEqual("999", unknown.TransactionTypeName);
            Assert.AreEqual(XahauTransactionType.Unknown, unknown.TransactionType);
            Assert.AreEqual(XahauBinary.TransactionHash(blob), unknown.Hash);
            Assert.AreEqual(NetworkVectors.Transaction(vector.Json).Account, unknown.Account);
            // As the node writes a type that it does not know.
            Assert.AreEqual(999, unknown.Raw!.Value.GetProperty("TransactionType").GetInt32());
        }

        [TestMethod]
        public void TestUBlob_AnUnknownFieldKeepsTheBytes()
        {
            string blob = Vector("Invoke").Blob + UnknownField;

            XahauTransactionUnknown unknown = Unknown(XahauBinary.ReadTransaction(blob));

            Assert.AreEqual(blob, unknown.Blob);
            Assert.IsNotNull(unknown.DecodeError);
            Assert.IsNull(unknown.Raw);
            Assert.AreEqual(XahauTransactionType.Invoke, unknown.TransactionType);
            Assert.AreEqual(XahauBinary.TransactionHash(blob), unknown.Hash);
        }

        [TestMethod]
        public void TestULedger_WhatCannotBeReadLeavesTheNextTransaction()
        {
            NetworkVector good = Vector("Invoke");
            string badType = "1203E7" + good.Blob[6..];
            string ledger =
                $$$"""
                [{"tx_blob":"{{{badType}}}","meta":"zz"},{"tx_blob":"{{{good.Blob}}}{{{UnknownField}}}"},{"tx_blob":""},
                 {"tx_blob":"{{{good.Blob}}}"},
                 {"TransactionType":"Teleport","Fee":{"no":"amount"},"Account":"a","meta":[1]},{"TransactionType":5},
                 {"TransactionType":"Invoke","Account":"\ud800"},{},17,
                 "{{{good.Hash}}}",
                 {{{good.Json}}}]
                """;

            List<XahauTransactionResponse> read = NetworkVectors.Read<List<XahauTransactionResponse>>(ledger);

            Assert.AreEqual(11, read.Count);
            Assert.IsNotNull(read[0].Meta!.DecodeError);
            Assert.AreEqual("zz", read[0].Meta!.Blob);
            foreach (int bad in new[] { 0, 1, 2, 4, 6, 7, 8, 9 })
                Assert.IsNotNull(Unknown(read[bad]).DecodeError, bad.ToString());
            Assert.AreEqual("a", read[4].Account);
            Assert.AreEqual("5", read[5].TransactionTypeName);
            Assert.AreEqual(good.Hash, read[9].Hash);
            foreach (int whole in new[] { 3, 10 })
            {
                Assert.IsNull((read[whole] as XahauTransactionUnknown)?.DecodeError);
                Assert.AreEqual(XahauTransactionType.Invoke, read[whole].TransactionType);
                Assert.IsNotNull(read[whole].Account);
            }
            // The JSON of the vectors has no hash; bytes give theirs.
            Assert.AreEqual(good.Hash, read[3].Hash);
        }

        [TestMethod]
        public void TestUBlob_NullIsAMistakeOfTheCaller()
            => Assert.ThrowsExactly<ArgumentNullException>(() => XahauBinary.ReadTransaction(null!));

        [TestMethod]
        public void TestUBlob_WhatIsNotOneTransactionIsUnknownAndNeverThrows()
        {
            string blob = Vector("Remit").Blob;
            string entry = new string('0', 6);
            foreach (string bad in new[]
            {
                "", "1", "no hex", blob[..^1], blob[..^2], blob[..40], blob + "00", blob + "E1", blob + "E1ABCD", "12", "1203",
                "120000", "E1", entry, blob + blob, "é" + blob, new string('F', 100),
            })
            {
                XahauTransactionUnknown unknown = Unknown(XahauBinary.ReadTransaction(bad));
                Assert.AreEqual(bad, unknown.Blob);
                Assert.IsNotNull(unknown.DecodeError, bad);
            }
        }

        /// <summary>
        /// An escrow of more drops than exist fails with a <c>tec</c> and stands in the ledger (<c>Escrow.cpp</c>). The codec
        /// reads such an amount and does not write it.
        /// </summary>
        [TestMethod]
        public void TestUBlob_MoreDropsThanExistAreRead()
        {
            string blob = XahauProtocol.Codec.Encode(JsonNode.Parse(
                $$"""
                {"TransactionType":"EscrowCreate","Account":"{{Sender}}","Destination":"{{Issuer}}","Amount":"1","Fee":"10",
                 "Sequence":5,"FinishAfter":9,"SigningPubKey":""}
                """)!).Replace("614000000000000001", "6142C68AF0BB140000", StringComparison.Ordinal);

            XahauTransactionResponse read = XahauBinary.ReadTransaction(blob);

            Assert.IsNull((read as XahauTransactionUnknown)?.DecodeError);
            Assert.AreEqual(XahauTransactionType.EscrowCreate, read.TransactionType);
            Assert.AreEqual("200000000000000000", read.Raw!.Value.GetProperty("Amount").GetString());
            foreach (string after in new[] { "E1", "00", "E1ABCD", "2400000005" })
            {
                XahauTransactionUnknown unknown = Unknown(XahauBinary.ReadTransaction(blob + after));
                Assert.IsNotNull(unknown.DecodeError, after);
                Assert.IsNull(unknown.Raw, after);
            }
        }

        [TestMethod]
        public void TestUBlob_AnotherHashThanTheNodeSaysIsAnError()
        {
            NetworkVector vector = Vector("Invoke");
            string other = new('A', 64);

            XahauTransactionUnknown unknown =
                Unknown(NetworkVectors.Transaction($$"""{"tx_blob":"{{vector.Blob}}","hash":"{{other}}"}"""));

            StringAssert.Contains(unknown.DecodeError, vector.Hash);
            Assert.AreEqual(other, unknown.Hash);
        }

        [TestMethod]
        public void TestUForms_GiveTheSameTransaction()
        {
            // The same transaction from mainnet: API version 1 and 2, each as JSON and binary.
            List<XahauTransactionResponse> forms =
                NetworkVectors.Read<List<XahauTransactionResponse>>(NetworkVectors.Response("tx-remit.json"));

            Assert.AreEqual(4, forms.Count);
            foreach (XahauTransactionResponse form in forms)
            {
                Assert.AreEqual(XahauTransactionType.Remit, form.TransactionType);
                Assert.IsNull((form as XahauTransactionUnknown)?.DecodeError);
                Assert.AreEqual("1AD5B4681430DBFD38E4377E07CA1C699E099726CBF52DF40637AA939686A5EA", form.Hash);
                Assert.AreEqual("rLPXFdgvriFHXt7WYybqJSu49Ff5DRzq1u", form.Account);
                Assert.AreEqual(28029398u, form.LedgerIndex);
                Assert.AreEqual(new DateTimeOffset(2026, 12, 23, 20, 48, 31, TimeSpan.Zero), form.CloseTime);
                Assert.AreEqual("C1ABB1D600185359", form.Ctid);
                Assert.AreEqual(true, form.Validated);
                Assert.IsNull(form.Meta!.DecodeError);
                Assert.AreEqual(24u, form.Meta.TransactionIndex);
                Assert.AreEqual("tesSUCCESS", form.Result);
                Assert.AreEqual(forms[0].Meta!.AffectedNodes!.Count, form.Meta.AffectedNodes!.Count);
                Assert.AreEqual("Remit", form.Raw!.Value.GetProperty("TransactionType").GetString());
            }
        }

        [TestMethod]
        [DataRow("tx_json", "meta")]
        [DataRow("tx_json", "metadata")]
        [DataRow("tx", "meta")]
        [DataRow("transaction", "meta")]
        [DataRow(null, "metaData")]
        public void TestUForms_ReadTheMembersAroundTheTransaction(string? holder, string metaName)
        {
            string fields = TrustSet("USD").Trim();
            string meta = $$"""
                "{{metaName}}":{"TransactionResult":"tesSUCCESS"},"inLedger":4
                """;
            string json = holder is null
                ? fields[..^1] + "," + meta + "}"
                : $$"""{"{{holder}}":{{fields}},{{meta}}}""";

            TestTrustSet read = (TestTrustSet)ReadWithTestClasses(json);

            Assert.AreEqual("100", read.LimitAmount!.Value);
            Assert.AreEqual("tesSUCCESS", read.Result);
            Assert.AreEqual(4u, read.LedgerIndex);
        }

        [TestMethod]
        public void TestUClass_ThatCannotTakeAFieldGivesAnUnknownOne()
        {
            string json = TrustSet("USD").Replace("\"100\"", "\"a lot\"", StringComparison.Ordinal);

            XahauTransactionUnknown unknown = Unknown(ReadWithTestClasses(json));

            StringAssert.Contains(unknown.DecodeError, "a lot");
            Assert.AreEqual(XahauTransactionType.TrustSet, unknown.TransactionType);
            Assert.AreEqual(Sender, unknown.Account);
            Assert.AreEqual(5u, unknown.Sequence);
        }

        [TestMethod]
        public void TestUClass_StaysWhenTheMetadataCannotBeRead()
        {
            string json = $$$"""
                {"tx_json":{{{TrustSet("USD")}}},"meta":{"TransactionResult":"tecPATH_DRY","AffectedNodes":5,"HookExecutions":[{}]}}
                """;

            TestTrustSet read = (TestTrustSet)ReadWithTestClasses(json);

            Assert.AreEqual("tecPATH_DRY", read.Result);
            Assert.IsNotNull(read.Meta!.DecodeError);
            Assert.AreEqual(5, read.Meta.Raw!.Value.GetProperty("AffectedNodes").GetInt32());
        }

        [TestMethod]
        public void TestUStrict_ShowsWhatReadingHides()
        {
            JsonSerializerOptions reading = new(XahauJsonOptions.Default);
            reading.Converters.Add(new TransactionConverter(WithTestClasses));
            reading.MakeReadOnly();
            List<string> unknown = new();
            JsonSerializerOptions strict = new(XahauJsonOptions.Default);
            strict.Converters.Add(new StrictConverterFactory(reading, unknown));

            string trustSet = TrustSet("USD").Trim();
            string json =
                $$$"""
                [{"TransactionType":"Teleport","Target":1,"Memos":[{"Memo":{"MemoColor":"00"}}]},
                 {"tx_json":{{{trustSet[..^1]}}},"New":1},"meta":{"TransactionIndex":1,"TransactionResult":"tesSUCCESS",
                  "AffectedNodes":[],"HookExecutions":[{"HookExecution":{
                   "HookResult":3,"HookHash":"AA","HookAccount":"r","HookReturnCode":"0","HookReturnString":"",
                   "HookInstructionCount":"1","HookExecutionIndex":0,"HookStateChangeCount":0,"HookEmitCount":0,
                   "HookMood":1}}]}},
                 {"tx_blob":"12"},
                 {"tx_json":{{{trustSet}}},"meta":"00"},
                 {{{trustSet}}}]
                """;
            JsonSerializer.Deserialize<List<XahauTransactionResponse>>(json, strict);

            Assert.AreEqual(6, unknown.Count, string.Join('\n', unknown));
            Assert.AreEqual("[0].TransactionType=Teleport", unknown[0]);
            Assert.AreEqual("[0].Memos[0].Memo.MemoColor", unknown[1]);
            Assert.AreEqual("[1].New", unknown[2]);
            Assert.AreEqual("[1].meta.HookExecutions[0].HookExecution.HookMood", unknown[3]);
            StringAssert.StartsWith(unknown[4], "[2]: ");
            StringAssert.StartsWith(unknown[5], "[3].meta: ");
        }

        [TestMethod]
        public void TestUVectors_BytesGiveTheFieldsOfTheJson()
        {
            foreach (NetworkVector vector in NetworkVectors.Transactions)
            {
                XahauTransactionResponse json = NetworkVectors.Transaction(vector.Json);
                XahauTransactionResponse bytes = XahauBinary.ReadTransaction(vector.Blob);

                Assert.IsNull((bytes as XahauTransactionUnknown)?.DecodeError, vector.ToString());
                Assert.AreEqual(vector.Hash, bytes.Hash, vector.ToString());
                Assert.AreEqual(json.GetType(), bytes.GetType(), vector.ToString());
                Assert.AreEqual(json.Account, bytes.Account, vector.ToString());
                Assert.AreEqual(json.Fee, bytes.Fee, vector.ToString());
                Assert.AreEqual(json.Sequence, bytes.Sequence, vector.ToString());
                Assert.AreEqual(json.EmitDetails?.EmitBurden, bytes.EmitDetails?.EmitBurden, vector.ToString());
                Assert.AreEqual(json.EmitDetails?.EmitParentTxnId, bytes.EmitDetails?.EmitParentTxnId, vector.ToString());
                Assert.AreEqual(json.Memos?.Count, bytes.Memos?.Count, vector.ToString());
                Assert.AreEqual(json.Signers?.Count, bytes.Signers?.Count, vector.ToString());
                Assert.AreEqual(json.HookParameters?.Count, bytes.HookParameters?.Count, vector.ToString());
            }
        }

        [TestMethod]
        public void TestUFuzz_CutAndChangedBytesNeverThrow()
        {
            Random random = new(20261224);
            for (int round = 0; round < 4000; round++)
            {
                bool metadata = round % 4 == 0;
                IReadOnlyList<NetworkVector> vectors = metadata ? NetworkVectors.Metadata : NetworkVectors.Transactions;
                NetworkVector vector = vectors[random.Next(vectors.Count)];
                // Long metadata would take most of the time and has nothing that short metadata lacks.
                if (vector.Blob.Length > 6000)
                    continue;
                byte[] bytes = Convert.FromHexString(vector.Blob);
                if (random.Next(2) == 0)
                    bytes = bytes[..random.Next(bytes.Length)];
                for (int change = random.Next(4); change > 0 && bytes.Length > 0; change--)
                    bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                string blob = Convert.ToHexString(bytes);

                try
                {
                    if (metadata)
                    {
                        XahauTransactionResponse holder =
                            NetworkVectors.Transaction($$"""{"tx_blob":"{{Vector("Invoke").Blob}}","meta":"{{blob}}"}""");
                        Assert.AreEqual(holder.Meta!.DecodeError is null ? null : blob, holder.Meta.Blob);
                        continue;
                    }
                    XahauTransactionResponse read = XahauBinary.ReadTransaction(blob);
                    XahauTransactionUnknown? unknown = read as XahauTransactionUnknown;
                    Assert.IsTrue(unknown is null || unknown.Blob == blob);
                    if (unknown?.DecodeError is null)
                        Assert.IsNotNull(read.Raw);
                    // What was read can also be passed on.
                    JsonSerializer.Serialize(read, XahauJsonOptions.Default);
                }
                catch (Exception e) when (e is not AssertFailedException)
                {
                    Assert.Fail($"Round {round}, {vector}: {e}\n{blob}");
                }
            }
        }

        [TestMethod]
        [DataRow("1", NoCurrency)]
        [DataRow(NoCurrency, NoCurrency)]
        [DataRow("USD", "USD")]
        public void TestUOutgoing_TheCurrencyThatNodesPrintAsOneIsEncoded(string printed, string readable)
        {
            string blob = XahauProtocol.Codec.Encode(JsonNode.Parse(TrustSet(readable))!);

            XahauTransactionResponse read = ReadWithTestClasses(TrustSet(printed));

            Assert.AreEqual(printed, ((TestTrustSet)read).LimitAmount!.Currency);
            Assert.AreEqual(blob, XahauBinary.Encode(read));
            NetworkVectors.AssertSameFields(
                TrustSet(printed), JsonSerializer.Serialize(read, XahauJsonOptions.Default), "Default keeps the text.");
        }

        [TestMethod]
        public void TestUOutgoing_EveryWayOutWritesTheCurrencyWithAllDigits()
        {
            XahauAmount amount = NetworkVectors.Read<XahauAmount>($$"""{"currency":"1","issuer":"{{Issuer}}","value":"100"}""");
            Dictionary<string, object> transaction = new()
            {
                ["TransactionType"] = "TrustSet",
                ["Account"] = Sender,
                ["Fee"] = "10",
                ["Sequence"] = 5,
                ["SigningPubKey"] = "",
                ["LimitAmount"] = amount,
            };
            JsonNode expected = JsonNode.Parse(TrustSet(NoCurrency))!;

            Assert.AreEqual(XahauProtocol.Codec.Encode(expected), XahauBinary.Encode(transaction));
            Assert.AreEqual(XahauProtocol.Codec.EncodeForSigning(expected), XahauBinary.EncodeForSigning(transaction));
            Assert.AreEqual(
                XahauProtocol.Codec.EncodeForMultiSigning(expected, Issuer),
                XahauBinary.EncodeForMultiSigning(transaction, Issuer));

            XahauIssue issue = NetworkVectors.Read<XahauIssue>($$"""{"currency":"1","issuer":"{{Issuer}}"}""");
            XahauPathStep step = NetworkVectors.Read<XahauPathStep>("""{"currency":"1"}""");
            StringAssert.Contains(JsonSerializer.Serialize(issue, XahauJsonOptions.Outgoing), NoCurrency);
            StringAssert.Contains(JsonSerializer.Serialize(step, XahauJsonOptions.Outgoing), NoCurrency);
            StringAssert.Contains(JsonSerializer.Serialize(step, XahauJsonOptions.Default), "\"1\"");
        }

        [TestMethod]
        public void TestUOutgoing_AnUnknownTransactionIsNotEncoded()
            => Assert.ThrowsExactly<InvalidOperationException>(
                () => XahauBinary.Encode(NetworkVectors.Transaction("""{"TransactionType":"Teleport"}""")));

        [TestMethod]
        public void TestUSources_OnlyXahauBinaryUsesTheCodec()
        {
            string library = Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "Xahau");
            List<string> writers = Directory.EnumerateFiles(library, "*.cs", SearchOption.AllDirectories)
                .Where(file => !Regex.IsMatch(file, @"[\\/](bin|obj)[\\/]"))
                .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bXahauProtocol\s*\.\s*Codec\b|\bProtocolCodec\b"))
                .Select(file => Path.GetFileName(file))
                .Order(StringComparer.Ordinal)
                .ToList();

            // The one that makes the codec and the one that uses it.
            Assert.AreEqual("XahauBinary.cs, XahauProtocol.cs", string.Join(", ", writers));
        }

        [TestMethod]
        [DataRow("Payment", "Amount", "tesSUCCESS", "", "5")]
        [DataRow("Payment", "DeliverMax", "tesSUCCESS", "", "5")]
        [DataRow("Payment", "Amount", "tesSUCCESS", ",\"DeliveredAmount\":\"3\"", "3")]
        [DataRow("Payment", "Amount", "tesSUCCESS", ",\"DeliveredAmount\":\"3\",\"delivered_amount\":\"unavailable\"", "unavailable")]
        [DataRow("Payment", "Amount", "tecPATH_DRY", "", null)]
        [DataRow("EscrowCreate", "Amount", "tesSUCCESS", "", null)]
        public void TestUDelivered_IsFoundAsTheNodeFindsIt(string type, string member, string result, string more, string? expected)
            => Assert.AreEqual(expected, Delivered(ReadWithTestClasses(
                $$$"""
                {"TransactionType":"{{{type}}}","{{{member}}}":"5",
                 "meta":{"TransactionIndex":1,"TransactionResult":"{{{result}}}","AffectedNodes":[]{{{more}}}}}
                """)));

        [TestMethod]
        [DataRow("\"delivered_amount\":{\"value\":\"3\"}", "unavailable")]
        [DataRow("\"delivered_amount\":null", "unavailable")]
        [DataRow("\"DeliveredAmount\":{\"value\":\"3\"}", "unavailable")]
        [DataRow("\"DeliveredAmount\":7", "unavailable")]
        [DataRow("\"DeliveredAmount\":\"3\",\"delivered_amount\":7", "3")]
        [DataRow("\"DeliveredAmount\":7,\"delivered_amount\":\"3\"", "3")]
        [DataRow("\"HookExecutions\":7", null)]
        public void TestUDelivered_IsNeverGuessedWhenSomethingCannotBeRead(string member, string? expected)
            => Assert.AreEqual(expected, Delivered(
                "{\"TransactionIndex\":1,\"TransactionResult\":\"tesSUCCESS\",\"AffectedNodes\":[]," + member + "}"));

        [TestMethod]
        public void TestUDelivered_IsNeverGuessedFromCutMetadata()
        {
            // Both lack the result, which sorts last. Only the first has the delivered amount.
            string withAmount = XahauProtocol.Codec.Encode(
                JsonNode.Parse("""{"TransactionIndex":1,"DeliveredAmount":"3"}""")!);
            string without = XahauProtocol.Codec.Encode(JsonNode.Parse("""{"TransactionIndex":1}""")!);

            Assert.AreEqual("3", Delivered($"\"{withAmount}\""));
            Assert.IsNull(Delivered($"\"{withAmount[..^2]}\""));
            Assert.IsNull(Delivered($"\"{without}\""));
            Assert.IsNull(Delivered("""{"TransactionResult":"tesSUCCESS"}"""));
        }

        /// <summary>What a payment of 5 drops with this metadata delivered.</summary>
        private static string? Delivered(string meta)
            => Delivered(ReadWithTestClasses(
                "{\"TransactionType\":\"Payment\",\"Amount\":\"5\",\"meta\":" + meta + "}"));

        private static string? Delivered(XahauTransactionResponse transaction)
            => transaction.DeliveredAmount is XahauDeliveredAmount delivered
                ? delivered.Amount?.Value ?? "unavailable"
                : null;

        [TestMethod]
        public void TestUClass_EncodesTheVectorsToTheirBytes()
        {
            List<NetworkVector> vectors = NetworkVectors.Transactions.Where(v => v.Type == "TrustSet").ToList();
            Assert.AreNotEqual(0, vectors.Count);
            foreach (NetworkVector vector in vectors)
            {
                XahauTransactionResponse read = ReadWithTestClasses(vector.Json);

                Assert.IsInstanceOfType<TestTrustSet>(read);
                Assert.AreEqual(vector.Blob, XahauBinary.Encode(read), vector.ToString());
            }
        }

        private static string ThisFile([CallerFilePath] string path = "") => path;
    }
}
