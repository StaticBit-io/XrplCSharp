using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Enums;
using Xrpl.BinaryCodec.Hashing;
using Xrpl.BinaryCodec.ShaMapTree;
using Xrpl.BinaryCodec.Types;

namespace XrplTests.BinaryCodecLib
{
    /// <summary>
    /// The definitions given to the codec reach every value it reads and writes. The numbers of two networks overlap, so a
    /// place that falls back to the XRP Ledger's tables gives other bytes and no error.
    /// </summary>
    [TestClass]
    public class TestUDefinitionsContext
    {
        private const string Account = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string OtherAccount = "rrrrrrrrrrrrrrrrrrrrBZbvji";
        private const string Id = "00000000000000000000000000000000000000000000000000000000000000AB";

        private static readonly ProtocolDefinitions Xahau = ProtocolDefinitions.Parse(
            ReadFixture("XahauDefinitions.json"),
            new ProtocolRules("XAH", new[] { "MaximumAmount" }, namedPermissions: false));

        private static readonly ProtocolDefinitions[] BothSets = { Xahau, ProtocolDefinitions.Xrpl };

        /// <summary>A transaction of Xahau mainnet as the node stores it.</summary>
        private sealed record Transaction(string Type, string Hash, string Blob, string Meta);

        private static readonly IReadOnlyList<Transaction> Transactions =
            JsonNode.Parse(ReadFixture("XahauTransactions.json"))!["transactions"]!.AsArray()
                .Select(t => new Transaction(Text(t, "type"), Text(t, "hash"), Text(t, "blob"), Text(t, "meta")))
                .ToList();

        /// <summary>
        /// Hashes of transactions that cannot come back to the same bytes yet, with the reason. None of the samples needs
        /// it: the two OracleSet that quote an issued <c>XRP</c> are ordinary currencies on Xahau.
        /// </summary>
        private static readonly Dictionary<string, string> NotYet = new Dictionary<string, string>();

        private static string ReadFixture(string name)
            => File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

        private static string Text(JsonNode node, string member) => node[member]!.GetValue<string>();

        private static JsonNode Decode(string hex, ProtocolDefinitions definitions)
            => StObject.FromHex(hex, definitions).ToJson();

        // Through text, because a value read from text is another kind of JsonNode than one the codec has just made.
        private static string EncodeText(JsonNode json, ProtocolDefinitions definitions)
            => StObject.FromJson(JsonNode.Parse(json.ToJsonString()), definitions, strict: true).ToHex();

        private static string First(string type) => Transactions.First(t => t.Type == type).Blob;

        [TestMethod]
        public void TestURealTransactions_ComeBackToTheSameBytes()
        {
            var failures = new List<string>();
            foreach (Transaction transaction in Transactions)
            {
                // The sample itself is right: the bytes give the hash the ledger knows the transaction by.
                var hasher = new Sha512((uint)HashPrefix.TransactionId);
                hasher.Put(Convert.FromHexString(transaction.Blob));
                Assert.AreEqual(transaction.Hash, Convert.ToHexString(hasher.Finish256()));

                JsonNode json = Decode(transaction.Blob, Xahau);
                Assert.AreEqual(transaction.Type, Text(json, "TransactionType"), transaction.Hash);

                bool same = EncodeText(json, Xahau) == transaction.Blob
                    && EncodeText(Decode(transaction.Meta, Xahau), Xahau) == transaction.Meta;
                if (same == NotYet.ContainsKey(transaction.Hash))
                    failures.Add($"{transaction.Type} {transaction.Hash}");
            }

            Assert.IsEmpty(failures, string.Join("; ", failures));
        }

        [TestMethod]
        public void TestURealTransactions_CoverEveryTypeOnRecord()
        {
            string[] types =
            {
                "AccountSet", "CronSet", "Entropy", "Invoke", "OfferCancel", "OfferCreate", "OracleSet", "Payment", "SetHook",
                "TrustSet", "URITokenBurn", "URITokenBuy", "URITokenCreateSellOffer", "URITokenMint",
            };

            CollectionAssert.AreEquivalent(types, Transactions.Select(t => t.Type).Distinct().ToList());
            Assert.IsTrue(Transactions.All(t => t.Meta.Length > 0));
        }

        [TestMethod]
        public void TestUBothNetworks_InParallelThreads()
        {
            const string XrplHex = "1200332200000000";
            Parallel.For(0, 200, i =>
            {
                if (i % 2 == 0)
                {
                    Transaction transaction = Transactions[i / 2 % Transactions.Count];
                    Assert.AreEqual(transaction.Blob, EncodeText(Decode(transaction.Blob, Xahau), Xahau));
                }
                else
                {
                    JsonNode json = XrplBinaryCodec.Decode(XrplHex);
                    Assert.AreEqual("OracleSet", Text(json, "TransactionType"));
                    Assert.AreEqual(XrplHex, XrplBinaryCodec.Encode(json));
                }
            });
        }

        [TestMethod]
        public void TestUNestedObjectsAndArrays_EndWhereTheyShould()
        {
            var members = new HashSet<string>();
            foreach (Transaction transaction in Transactions.Where(t => t.Type == "SetHook"))
            {
                JsonNode json = Decode(transaction.Blob, Xahau);
                Assert.AreEqual(transaction.Blob, EncodeText(json, Xahau), transaction.Hash);

                foreach (JsonNode hook in json["Hooks"]!.AsArray())
                    members.UnionWith(hook!["Hook"]!.AsObject().Select(member => member.Key));
            }

            // No transaction on record has both, so two of them share the test.
            CollectionAssert.IsSubsetOf(new[] { "HookParameters", "HookGrants" }, members.ToList());

            // No field of a SetHook is written after the array, and a missed end marker would not show. TickSize is.
            const string Hooks = "\"Hooks\":[{\"Hook\":{\"HookGrants\":[{\"HookGrant\":{\"HookHash\":\"" + Id + "\"}}]}},{\"Hook\":{}}]";
            string after = StObject.FromJson(JsonNode.Parse("{" + Hooks + ",\"TickSize\":5}"), Xahau, strict: true).ToHex();
            StringAssert.EndsWith(after, "EEE1F1" + "00101005");
            Assert.AreEqual("{" + Hooks + ",\"TickSize\":5}", Decode(after, Xahau).ToJsonString());
        }

        [TestMethod]
        public void TestUTypeNames_ComeFromTheSet()
        {
            string blob = First("URITokenMint");

            Assert.AreEqual("URITokenMint", Text(Decode(blob, Xahau), "TransactionType"));
            Assert.AreEqual("XChainAddClaimAttestation", Text(Decode(blob, ProtocolDefinitions.Xrpl), "TransactionType"));
            Assert.AreEqual("XChainAddClaimAttestation", Text(XrplBinaryCodec.Decode(blob), "TransactionType"));
        }

        [TestMethod]
        public void TestUStrict_NamesThePath()
        {
            JsonNode json = JsonNode.Parse(@"{ ""tx"": {
                ""TransactionType"": ""Invoke"",
                ""HookParameters"": [ { ""HookParameter"": { ""HookParameterName"": ""AA"", ""HookParameterValeu"": ""BB"" } } ]
            } }")!["tx"]!;

            InvalidJsonException error = Assert.ThrowsExactly<InvalidJsonException>(() => StObject.FromJson(json, Xahau, strict: true));
            Assert.AreEqual("unknown field HookParameters[0].HookParameter.HookParameterValeu", error.Message);

            // Without it the member is left out, as before.
            JsonNode kept = StObject.FromJson(json, Xahau, strict: false).ToJson();
            Assert.AreEqual("{\"HookParameterName\":\"AA\"}", kept["HookParameters"]![0]!["HookParameter"]!.ToJsonString());

            // The name decides by the set: Xahau has this field, the XRP Ledger does not.
            JsonNode top = JsonNode.Parse("{\"TransactionType\":\"Payment\",\"URITokenID\":\"" + Id + "\"}");
            Assert.IsTrue(StObject.FromJson(top, Xahau, strict: true).ToJson().AsObject().ContainsKey("URITokenID"));
            error = Assert.ThrowsExactly<InvalidJsonException>(() => XrplBinaryCodec.EncodeForSigning(top));
            Assert.AreEqual("unknown field URITokenID", error.Message);
        }

        [TestMethod]
        public void TestULookup_ByForeignField()
        {
            StObject obj = StObject.FromJson(
                JsonNode.Parse("{\"Account\":\"" + Account + "\",\"ObjectID\":\"" + Id + "\"}"), Xahau, strict: true);

            Assert.AreEqual(Account, obj[Field.Account].ToString());
            Assert.IsTrue(obj.Has(Field.Account));
            Assert.IsFalse(obj.Has(Field.Destination));

            Assert.IsTrue(Xahau.TryGetField("ObjectID", out Field objectId));
            Assert.AreEqual(Field.AMMID.Ordinal, objectId.Ordinal);
            ProtocolMismatchException error = Assert.ThrowsExactly<ProtocolMismatchException>(() => _ = obj[Field.AMMID]);
            StringAssert.Contains(error.Message, "'AMMID'");
            StringAssert.Contains(error.Message, "'ObjectID'");
            Assert.ThrowsExactly<ProtocolMismatchException>(() => obj[Field.AMMID] = Hash256.FromHex(Id));
            Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.Has(Field.AMMID));
            // The public dictionary answers by the same rule.
            Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.Fields.ContainsKey(Field.AMMID));

            // Nor is it a matter of the other field being present.
            var empty = new StObject(Xahau);
            Assert.ThrowsExactly<ProtocolMismatchException>(() => _ = empty[Field.AMMID]);
            Assert.ThrowsExactly<ProtocolMismatchException>(() => empty[Field.AMMID] = Hash256.FromHex(Id));
            Assert.ThrowsExactly<ProtocolMismatchException>(() => empty.Has(Field.AMMID));
            Assert.ThrowsExactly<ProtocolMismatchException>(() => new StObject().Has(objectId));
        }

        [TestMethod]
        public void TestUWriting_StoresTheFieldOfTheSet()
        {
            var obj = new StObject(Xahau);
            obj[Field.Account] = Account;
            obj.SetFlag(1).SetFlag(4);

            foreach (Field field in obj.Fields.Keys)
            {
                Assert.IsTrue(Xahau.TryGetField(field.Name, out Field own));
                Assert.AreSame(own, field);
            }

            Assert.AreEqual(5u, obj[Field.Flags].Value);
            Assert.AreEqual("22000000058114B5F762798A53D543A014CAF8B297CFF8F2F937E8", obj.ToHex());
        }

        [TestMethod]
        public void TestUToBytes_RefusesWhatBelongsToAnotherNetwork()
        {
            var obj = new StObject(Xahau);
            obj.Fields[Field.AMMID] = Hash256.FromHex(Id);
            Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.ToBytes());

            obj = new StObject(Xahau);
            obj[Field.Memo] = new StObject();
            Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.ToBytes());

            obj = new StObject(Xahau);
            obj[Field.Memos] = new StArray { new StObject(Xahau), new StObject() };
            Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.ToBytes());

            obj = new StObject(Xahau);
            obj.Fields[Field.TransactionType] = TransactionType.OracleSet;
            Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.ToBytes());
        }

        [TestMethod]
        public void TestUSpecialFields_BothWays()
        {
            foreach (ProtocolDefinitions definitions in BothSets)
            {
                Check(definitions, "TransactionType", "12{0:X4}", 0, "Payment");
                Check(definitions, "LedgerEntryType", "11{0:X4}", 97, "AccountRoot");
                Check(definitions, "TransactionResult", "0310{0:X2}", 0, "tesSUCCESS");
            }

            // The same name has another number, and the same number another name.
            Check(Xahau, "TransactionType", "12{0:X4}", 60, "OracleSet");
            Check(ProtocolDefinitions.Xrpl, "TransactionType", "12{0:X4}", 51, "OracleSet");
            Check(Xahau, "TransactionType", "12{0:X4}", 51, "XChainCommit");
            Check(Xahau, "LedgerEntryType", "11{0:X4}", 73, "ImportVLSequence");
            Check(ProtocolDefinitions.Xrpl, "LedgerEntryType", "11{0:X4}", 73, "DID");
            Check(Xahau, "LedgerEntryType", "11{0:X4}", 141, "DID");
            Check(Xahau, "TransactionResult", "0310{0:X2}", 196, "tecARRAY_EMPTY");
            Check(ProtocolDefinitions.Xrpl, "TransactionResult", "0310{0:X2}", 196, "tecPSEUDO_ACCOUNT");
            Check(ProtocolDefinitions.Xrpl, "TransactionResult", "0310{0:X2}", 190, "tecARRAY_EMPTY");

            foreach (ProtocolDefinitions definitions in BothSets)
            {
                foreach (string field in new[] { "TransactionType", "LedgerEntryType", "TransactionResult" })
                {
                    Assert.ThrowsExactly<KeyNotFoundException>(
                        () => StObject.FromJson(new JsonObject { [field] = "NoSuchName" }, definitions, strict: true));
                    Assert.ThrowsExactly<KeyNotFoundException>(
                        () => StObject.FromJson(new JsonObject { [field] = 254 }, definitions, strict: true));
                }

                Assert.ThrowsExactly<KeyNotFoundException>(() => StObject.FromHex("12FFFE", definitions));
            }

            static void Check(ProtocolDefinitions definitions, string field, string format, int code, string name)
            {
                string hex = string.Format(System.Globalization.CultureInfo.InvariantCulture, format, code);
                Assert.AreEqual(name, Text(Decode(hex, definitions), field));
                Assert.AreEqual(hex, StObject.FromJson(new JsonObject { [field] = name }, definitions, strict: true).ToHex());
                Assert.AreEqual(hex, StObject.FromJson(new JsonObject { [field] = code }, definitions, strict: true).ToHex());
            }
        }

        [TestMethod]
        public void TestUSpecialFields_ThroughTheTypedIndexers()
        {
            StObject obj = StObject.FromHex("12003C", Xahau);
            Assert.AreEqual("OracleSet", obj[Field.TransactionType].Name);

            // The XRP Ledger's OracleSet is 51, which would be an XChainCommit here.
            Assert.ThrowsExactly<ProtocolMismatchException>(() => obj[Field.TransactionType] = TransactionType.OracleSet);
            obj[Field.TransactionType] = TransactionType.Payment;
            obj[Field.LedgerEntryType] = LedgerEntryType.AccountRoot;
            obj[Field.TransactionResult] = EngineResult.tesSUCCESS;
            Assert.AreEqual("110061120000031000", obj.ToHex());
        }

        [TestMethod]
        public void TestUSigning_GoesByTheFieldOfTheSet()
        {
            JsonNode file = JsonNode.Parse(ReadFixture("XahauDefinitions.json"));
            file["FIELDS"]!.AsArray().Single(f => f![0]!.GetValue<string>() == "Flags")![1]!["isSigningField"] = false;
            ProtocolDefinitions unsignedFlags = ProtocolDefinitions.Parse(
                file.ToJsonString(), new ProtocolRules("XAH", Array.Empty<string>(), namedPermissions: false));

            // Field.Flags has the name and the code of this set's field, and says that it is signed.
            StObject Create()
            {
                var obj = new StObject(unsignedFlags);
                obj.Fields[Field.Flags] = new Uint32(1u);
                obj.Fields[Field.Sequence] = new Uint32(2u);
                return obj;
            }

            Assert.AreEqual("22000000012400000002", Create().ToHex());
            Assert.AreEqual("535458002400000002", Convert.ToHexString(Create().SigningData()));
            Assert.AreEqual("2400000002", Create().FilterIsSigning().ToHex());
        }

        [TestMethod]
        public void TestUWrittenBytes_AreNotTheOnesTheCodecKeeps()
        {
            foreach (ProtocolDefinitions definitions in BothSets)
            {
                string native = definitions.NativeCurrencyCode;
                AssertIndependent(() => StObject.FromJson(
                    JsonNode.Parse("{\"TransactionType\":\"OfferCreate\",\"LedgerEntryType\":\"AccountRoot\",\"TransactionResult\":\"tecCLAIM\"}"),
                    definitions,
                    strict: true));
                AssertIndependent(() => Currency.FromString(native, definitions));
                AssertIndependent(() => Issue.FromJson(new JsonObject { ["currency"] = native }, definitions));
                AssertIndependent(() => PathSet.FromJson(JsonNode.Parse("[[{\"currency\":\"" + native + "\"}]]"), definitions));
                AssertIndependent(() => Issue.FromJson(
                    JsonNode.Parse("{\"mpt_issuance_id\":\"" + new string('0', 46) + "AB\"}"), definitions));
            }

            // Nor does a value of a parsed set hand out something another value uses.
            Currency.FromString("XAH", Xahau).Buffer[0] = 0xAA;
            Assert.AreEqual(new string('0', 40), Currency.FromString("XAH", Xahau).ToHex());

            static void AssertIndependent(Func<ISerializedType> create)
            {
                string expected = create().ToHex();
                var written = new BytesList();
                create().ToBytes(written);
                List<byte[]> copies = written.RawList().Select(bytes => (byte[])bytes.Clone()).ToList();
                try
                {
                    foreach (byte[] bytes in written.RawList())
                        Array.Fill(bytes, (byte)0xAA);
                    Assert.AreEqual(expected, create().ToHex());
                }
                finally
                {
                    // Whatever was shared after all is put right for the other tests of this process.
                    for (int i = 0; i < copies.Count; i++)
                        copies[i].CopyTo(written.RawList()[i], 0);
                }
            }
        }

        [TestMethod]
        public void TestUMixedNetworks_AreRefusedInJsonToo()
        {
            var obj = new StObject(Xahau);
            obj[Field.Memo] = new StObject();
            Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.ToJson());

            obj = new StObject(Xahau);
            obj[Field.Memos] = new StArray { new StObject() };
            Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.ToJson());

            Assert.ThrowsExactly<ProtocolMismatchException>(() => new TransactionResult(new StObject(Xahau), new StObject()));
            Assert.IsNotNull(new TransactionResult(new StObject(Xahau), new StObject(Xahau)));
        }

        [TestMethod]
        public void TestUNegativeResult_IsKnownAndCannotBeWritten()
        {
            Assert.IsTrue(Xahau.TryGetTransactionResult("temMALFORMED", out int code));
            Assert.IsLessThan(0, code);
            StObject obj = StObject.FromJson(new JsonObject { ["TransactionResult"] = "temMALFORMED" }, Xahau, strict: true);
            Assert.AreEqual("temMALFORMED", Text(obj.ToJson(), "TransactionResult"));
            BinaryCodecException error = Assert.ThrowsExactly<BinaryCodecException>(() => obj.ToBytes());
            StringAssert.Contains(error.Message, "'temMALFORMED'");

            // The XRP Ledger's side keeps writing the low byte, as it always did.
            string low = EngineResult.temMALFORMED.Ordinal.ToString("X8").Substring(6);
            Assert.AreEqual("0310" + low, XrplBinaryCodec.Encode(new JsonObject { ["TransactionResult"] = "temMALFORMED" }));
        }

        [TestMethod]
        public void TestUNativeCurrency_IsTheOneOfTheSet()
        {
            JsonNode xah = JsonNode.Parse("{\"currency\":\"XAH\"}");
            JsonNode xrp = JsonNode.Parse("{\"currency\":\"XRP\"}");
            JsonNode issuedXrp = JsonNode.Parse("{\"currency\":\"XRP\",\"issuer\":\"" + Account + "\"}");
            JsonNode amount = JsonNode.Parse("{\"value\":\"1\",\"currency\":\"XRP\",\"issuer\":\"" + Account + "\"}");
            JsonNode path = JsonNode.Parse("[[{\"currency\":\"XAH\"},{\"currency\":\"XRP\",\"issuer\":\"" + Account + "\"}]]");
            string zero = new string('0', 40);
            const string XrpIso = "0000000000000000000000005852500000000000";
            const string AccountHex = "B5F762798A53D543A014CAF8B297CFF8F2F937E8";

            // Issue
            Assert.AreEqual(zero, Issue.FromJson(xah, Xahau).ToHex());
            Assert.AreEqual(XrpIso + AccountHex, Issue.FromJson(issuedXrp, Xahau).ToHex());
            Assert.ThrowsExactly<InvalidJsonException>(() => Issue.FromJson(xrp, Xahau));
            Assert.AreEqual(zero, Issue.FromJson(xrp).ToHex());
            Assert.AreEqual(xah.ToJsonString(), Issue.FromParser(new BufferParser(zero, Xahau)).ToJson().ToJsonString());
            Assert.AreEqual(xrp.ToJsonString(), Issue.FromParser(new BufferParser(zero)).ToJson().ToJsonString());
            Assert.AreEqual(issuedXrp.ToJsonString(),
                Issue.FromParser(new BufferParser(XrpIso + AccountHex, Xahau)).ToJson().ToJsonString());

            // Amount
            string amountHex = Amount.FromJson(amount, Xahau).ToHex();
            Assert.AreEqual(96, amountHex.Length);
            Assert.AreEqual(XrpIso + AccountHex, amountHex.Substring(16));
            Assert.AreEqual(amount.ToJsonString(), Amount.FromParser(new BufferParser(amountHex, Xahau)).ToJson().ToJsonString());
            Amount native = Amount.FromJson(JsonValue.Create("7"), Xahau);
            Assert.AreEqual("4000000000000007", native.ToHex());
            Assert.AreEqual("XAH", native.Currency.ToString());
            Assert.AreEqual("XAH", (native * 2m).Currency.ToString());
            Assert.AreEqual("4000000000000003", native.NewValue(3m).ToHex());
            Assert.AreEqual("XAH", Amount.FromParser(new BufferParser("4000000000000007", Xahau)).Currency.ToString());

            // Path steps
            string pathHex = PathSet.FromJson(path, Xahau).ToHex();
            Assert.AreEqual("10" + zero + "30" + XrpIso + AccountHex + "00", pathHex);
            JsonNode decodedPath = PathSet.FromParser(new BufferParser(pathHex, Xahau)).ToJson();
            Assert.AreEqual("XAH", Text(decodedPath[0]![0], "currency"));
            Assert.AreEqual("XRP", Text(decodedPath[0]![1], "currency"));

            // The two issues of a bridge
            JsonNode bridge = new JsonObject
            {
                ["LockingChainDoor"] = Account,
                ["LockingChainIssue"] = xah.DeepClone(),
                ["IssuingChainDoor"] = OtherAccount,
                ["IssuingChainIssue"] = issuedXrp.DeepClone(),
            };
            string bridgeHex = XChainBridgeType.FromJson(bridge, Xahau).ToHex();
            Assert.AreEqual(bridge.ToJsonString(),
                XChainBridgeType.FromParser(new BufferParser(bridgeHex, Xahau)).ToJson().ToJsonString());

            // Currency
            Assert.AreEqual(zero, Currency.FromString("XAH", Xahau).ToHex());
            Assert.AreEqual("XAH", Currency.FromString("XAH", Xahau).ToString());
            Assert.AreEqual(XrpIso, Currency.FromJson(JsonValue.Create("XRP"), Xahau).ToHex());
            Assert.AreSame(Currency.Xrp, Currency.FromString("XRP"));
        }

        [TestMethod]
        public void TestUPermissionValue_HasANameOnlyWhereTheRulesSaySo()
        {
            ProtocolDefinitions Parse(bool namedPermissions) => ProtocolDefinitions.Parse(
                ReadFixture("XrplDefinitions.json"), new ProtocolRules("XRP", Array.Empty<string>(), namedPermissions));
            JsonNode number = JsonNode.Parse("{\"PermissionValue\":1}");
            JsonNode name = JsonNode.Parse("{\"PermissionValue\":\"Payment\"}");

            foreach (ProtocolDefinitions named in new[] { Parse(true), ProtocolDefinitions.Xrpl })
            {
                Assert.AreEqual(name.ToJsonString(), StObject.FromJson(number, named, strict: true).ToJson().ToJsonString());
                Assert.AreEqual(
                    StObject.FromJson(number, named, strict: true).ToHex(), StObject.FromJson(name, named, strict: true).ToHex());
            }

            ProtocolDefinitions plain = Parse(false);
            Assert.AreEqual(number.ToJsonString(), StObject.FromJson(number, plain, strict: true).ToJson().ToJsonString());
            Assert.ThrowsExactly<InvalidJsonException>(() => StObject.FromJson(name, plain, strict: true));
        }

        [TestMethod]
        public void TestUDecimalUInt64_ComesFromTheRules()
        {
            ProtocolDefinitions Parse(params string[] fields) => ProtocolDefinitions.Parse(
                ReadFixture("XahauDefinitions.json"), new ProtocolRules("XAH", fields, namedPermissions: false));
            JsonNode json = JsonNode.Parse("{\"RewardAccumulator\":\"16\"}");

            string asDecimal = StObject.FromJson(json, Parse("RewardAccumulator"), strict: true).ToHex();
            string asHex = StObject.FromJson(json, Parse(), strict: true).ToHex();

            StringAssert.EndsWith(asDecimal, "0000000000000010");
            StringAssert.EndsWith(asHex, "0000000000000016");
            Assert.AreEqual("16", Text(Decode(asDecimal, Parse("RewardAccumulator")), "RewardAccumulator"));
            Assert.AreEqual("0000000000000010", Text(Decode(asDecimal, Parse()), "RewardAccumulator"));
        }

        [TestMethod]
        public void TestULedgerReaders_KeepTheDefinitions()
        {
            Transaction mint = Transactions.First(t => t.Type == "URITokenMint");
            string hex = mint.Hash + WithLength(mint.Blob) + WithLength(mint.Meta);

            TransactionResult read = StReader.FromHex(hex, Xahau).ReadTransactionResult();
            Assert.AreEqual(mint.Hash, read.Hash().ToString());
            Assert.AreEqual("URITokenMint", Text(read.Tx.ToJson(), "TransactionType"));

            JsonNode json = read.Tx.ToJson();
            json["meta"] = read.Meta.ToJson();
            Assert.AreEqual(mint.Blob, TransactionResult.FromJson(json, Xahau).Tx.ToHex());
            Assert.AreEqual(mint.Meta, TransactionResult.FromJson(json, Xahau).Meta.ToHex());

            // An entry whose type only Xahau has, next to the one that normalising leaves out.
            Assert.IsTrue(Xahau.TryGetLedgerEntryType("URIToken", out int uriToken));
            var state = new JsonArray(
                new JsonObject { ["LedgerEntryType"] = "LedgerHashes", ["index"] = Id },
                new JsonObject { ["LedgerEntryType"] = "URIToken", ["index"] = mint.Hash });
            AccountState map = AccountState.FromJson(state, Xahau, normalise: true);
            Assert.IsNull(map.GetLeaf(Hash256.FromHex(Id)));
            var entry = (LedgerEntry)map.GetLeaf(Hash256.FromHex(mint.Hash)).Item;
            Assert.AreEqual($"11{uriToken:X4}", entry.Entry.ToHex());

            static string WithLength(string value)
                => Convert.ToHexString(BinarySerializer.EncodeVl(value.Length / 2)) + value;
        }

        [TestMethod]
        public void TestUFieldDelegates_StayAdaptersOfTheXrpLedger()
        {
            Assert.AreEqual("OracleSet", Field.TransactionType.FromJson(JsonValue.Create(51)).ToJson().GetValue<string>());
            Assert.AreEqual("OracleSet",
                Field.TransactionType.FromParser(new BufferParser("0033")).ToJson().GetValue<string>());
            Assert.AreEqual("XRP", ((Amount)Field.Amount.FromJson(JsonValue.Create("1"))).Currency.ToString());
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = Field.Generic.FromJson);

            Assert.IsTrue(Xahau.TryGetField("Amount", out Field parsed));
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = parsed.FromJson);
            Assert.ThrowsExactly<InvalidOperationException>(() => parsed.FromParser = Amount.FromParser);
        }

        // The places that make the XRP Ledger's tables and therefore have to name them.
        private static readonly Dictionary<string, string> AllowedUses = new Dictionary<string, string>
        {
            ["Field..ctor(String, Int32, FieldType, Boolean, Boolean)"] = "a field made with the public constructor registers itself in Field.Values",
            ["TransactionType.Add(String, Int32)"] = "fills TransactionType.Values",
            ["LedgerEntryType.Add(String, Int32)"] = "fills LedgerEntryType.Values",
            ["EngineResult.Add(String, Int32, String)"] = "fills EngineResult.Values",
            ["ProtocolDefinitions.CreateXrpl()"] = "wraps the static tables into the XRP Ledger set",
            ["Currency..cctor()"] = "makes Currency.Xrp",
            ["ProtocolCodec.EncodeForSigningClaim(String, String, String, String)"] =
                "compares the code of its own definitions with the one of the XRP Ledger, to refuse a claim in a token there",
        };

        [TestMethod]
        public void TestUNoInternalUseOfXrplStatics()
        {
            List<XrplStaticUses.Use> uses = new XrplStaticUses(typeof(StObject).Assembly.GetTypes()).Read().ToList();

            List<string> forbidden = uses
                .Where(use => !use.IsFacade && !AllowedUses.ContainsKey(use.Method))
                .Select(use => $"{use.Method} uses {use.Used}")
                .Distinct()
                .ToList();
            Assert.IsEmpty(forbidden, "Pass the definitions instead: " + string.Join("; ", forbidden));

            List<string> stale = AllowedUses.Keys.Except(uses.Where(use => !use.IsFacade).Select(use => use.Method)).ToList();
            Assert.IsEmpty(stale, "Allowed and not needed: " + string.Join("; ", stale));
        }

        // The test above passes when the reader sees nothing, so the reader is shown uses it has to report.
        [TestMethod]
        public void TestUIlReader_ReportsEachKindOfUse()
        {
            Type samples = typeof(XrplStaticUseSamples);
            string[] found = new XrplStaticUses(samples.GetNestedTypes(System.Reflection.BindingFlags.NonPublic).Append(samples))
                .Read()
                .Select(use => $"{use.Method}: {use.Used}{(use.IsFacade ? " (facade)" : "")}")
                .ToArray();

            CollectionAssert.AreEquivalent(
                new[]
                {
                    "XrplStaticUseSamples.Call(): StObject.FromHex(String)",
                    "XrplStaticUseSamples.MakeDelegate(): StObject.FromHex(String)",
                    "<>c.<Lambda>b__2_0(): StObject..ctor()",
                    "XrplStaticUseSamples.ReadTable(): TransactionType.Values",
                    "XrplStaticUseSamples.ReadEntry(): Field.Flags",
                    "XrplStaticUseSamples.Convert(String): Currency.op_Implicit(String)",
                    "XrplStaticUseSamples.Activate(): Activator.CreateInstance",
                    "XrplStaticUseSamples.ActivateByType(Type): Activator.CreateInstance",
                    "XrplStaticUseSamples.Make(): Activator.CreateInstance",
                    "XrplStaticUseSamples.MakeThroughMethod(): Make<StObject>",
                    "XrplStaticUseSamples.MakeThroughType(): .ctor<Issue>",
                },
                found,
                string.Join(Environment.NewLine, found));
        }

        [TestMethod]
        public void TestUIlReader_KnowsTheFacades()
        {
            ISet<string> facades = new XrplStaticUses(typeof(StObject).Assembly.GetTypes()).Facades();

            foreach (string facade in new[]
            {
                "Field.get_Values()", "Field.op_Implicit(String)", "ProtocolDefinitions.get_Xrpl()", "StObject.op_Implicit(JsonNode)",
                "Currency.op_Implicit(String)", "Currency.op_Implicit(JsonNode)", "Amount.op_Implicit(String)",
                "Amount.op_Implicit(UInt64)", "BinaryParser..ctor()", "BufferParser..ctor(Byte[])", "BufferParser..ctor(String)",
                "StreamParser..ctor(Stream)", "StObject..ctor()", "StObject.FromJson(JsonNode)", "StObject.FromJson(JsonNode, Boolean)",
            })
            {
                Assert.Contains(facade, facades);
            }

            Assert.DoesNotContain("StObject.FromJson(JsonNode, ProtocolDefinitions, Boolean)", facades);
            Assert.DoesNotContain("BufferParser..ctor(Byte[], ProtocolDefinitions)", facades);
        }
    }
}
