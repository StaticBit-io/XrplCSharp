using System;
using System.IO;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Enums;
using Xrpl.BinaryCodec.Types;

using PaymentPath = Xrpl.BinaryCodec.Types.Path;

namespace XrplTests.BinaryCodecLib
{
    /// <summary>
    /// What each network calls its native currency, in every place a currency can stand. An amount, an issue and a path
    /// step have different forms, so each has its own table.
    /// </summary>
    [TestClass]
    public class TestUNativeCurrency
    {
        private const string Account = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string AccountHex = "B5F762798A53D543A014CAF8B297CFF8F2F937E8";
        private const string Zero = "0000000000000000000000000000000000000000";
        private const string Neutral = "0000000000000000000000000000000000000001";
        private const string XrpIso = "0000000000000000000000005852500000000000";
        private const string XahIso = "0000000000000000000000005841480000000000";
        private const string UsdIso = "0000000000000000000000005553440000000000";
        private const string Nonstandard = "524C555344000000000000000000000000000000";
        private const string MptId = "0000000000000000000000000000000000000000000000AB";

        // The value 1 of an issued currency.
        private const string One = "D4838D7EA4C68000";

        private static readonly ProtocolDefinitions Xahau = ParseXahau();

        private static readonly ProtocolDefinitions[] BothSets = { Xahau, ProtocolDefinitions.Xrpl };

        private static ProtocolDefinitions ParseXahau() => ProtocolDefinitions.Parse(
            File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "XahauDefinitions.json")),
            new ProtocolRules("XAH", new[] { "MaximumAmount" }, namedPermissions: false));

        private static ProtocolDefinitions Set(string native) => native == "XAH" ? Xahau : ProtocolDefinitions.Xrpl;

        private static JsonObject IssuedAmount(string currency)
            => new JsonObject { ["value"] = "1", ["currency"] = currency, ["issuer"] = Account };

        [TestMethod]
        public void TestUAmount_NativeIsAStringOfDrops()
        {
            foreach (ProtocolDefinitions definitions in BothSets)
            {
                Amount amount = Amount.FromJson(JsonValue.Create("1000000"), definitions);
                Assert.IsTrue(amount.IsNative());
                Assert.AreEqual("40000000000F4240", amount.ToHex());
                Assert.AreEqual(definitions.NativeCurrencyCode, amount.Currency.ToString());
                Assert.AreEqual("\"1000000\"", Amount.FromParser(new BufferParser(amount.ToHex(), definitions)).ToJson().ToJsonString());
            }
        }

        [TestMethod]
        [DataRow("XRP", "XAH", XahIso)]
        [DataRow("XAH", "XRP", XrpIso)]
        [DataRow("XRP", "USD", UsdIso)]
        [DataRow("XAH", "USD", UsdIso)]
        public void TestUAmount_IssuedCodeOfTheOtherNetworkKeepsItsIssuer(string native, string currency, string bytes)
        {
            JsonObject json = IssuedAmount(currency);
            Amount amount = Amount.FromJson(json, Set(native));

            Assert.IsFalse(amount.IsNative());
            Assert.AreEqual(One + bytes + AccountHex, amount.ToHex());
            Assert.AreEqual(json.ToJsonString(), Amount.FromParser(new BufferParser(amount.ToHex(), Set(native))).ToJson().ToJsonString());
        }

        [TestMethod]
        [DataRow("XAH")]
        [DataRow("")]
        [DataRow(Zero)]
        public void TestUAmount_XahauRefusesTheNativeCurrencyWithAnIssuer(string currency)
        {
            Assert.ThrowsExactly<InvalidJsonException>(() => Amount.FromJson(IssuedAmount(currency), Xahau));

            JsonObject transaction = new JsonObject { ["Amount"] = IssuedAmount(currency) };
            Assert.ThrowsExactly<InvalidJsonException>(() => StObject.FromJson(transaction, Xahau, strict: true));
        }

        [TestMethod]
        public void TestUAmount_XahauRefusesBytesOfTheNativeCurrencyWithAnIssuer()
        {
            BinaryCodecException error = Assert.ThrowsExactly<BinaryCodecException>(
                () => Amount.FromParser(new BufferParser(One + Zero + AccountHex, Xahau)));
            StringAssert.Contains(error.Message, "XAH");
            Assert.ThrowsExactly<BinaryCodecException>(() => StObject.FromHex("61" + One + Zero + AccountHex, Xahau));
        }

        [TestMethod]
        public void TestUAmount_NativeGivenAsAnObject()
        {
            foreach (string currency in new[] { "XAH", "", Zero })
            {
                JsonObject json = new JsonObject { ["currency"] = currency, ["value"] = "1" };
                Assert.ThrowsExactly<InvalidJsonException>(() => Amount.FromJson(json, Xahau));
            }

            // The XRP Ledger's side has always read this form.
            Assert.AreEqual("4000000000000001", Amount.FromJson(JsonNode.Parse("{\"currency\":\"XRP\",\"value\":\"1\"}")).ToHex());
        }

        [TestMethod]
        public void TestUAmount_ZeroIssuer()
        {
            const string Bytes = "61" + One + UsdIso + Zero;
            Assert.ThrowsExactly<BinaryCodecException>(() => StObject.FromHex(Bytes, Xahau));
            Assert.ThrowsExactly<BinaryCodecException>(() => XrplBinaryCodec.Decode(Bytes));
            JsonObject json = new JsonObject
            {
                ["Amount"] = new JsonObject { ["value"] = "1", ["currency"] = "USD", ["issuer"] = "rrrrrrrrrrrrrrrrrrrrrhoLvTp" },
            };
            Assert.ThrowsExactly<InvalidJsonException>(() => StObject.FromJson(json, Xahau, strict: true));
            Assert.ThrowsExactly<InvalidJsonException>(() => XrplBinaryCodec.Encode(json));

            // The limit of a TrustSet is an amount like any other.
            const string LimitBytes = "63" + One + UsdIso + Zero;
            Assert.ThrowsExactly<BinaryCodecException>(() => StObject.FromHex(LimitBytes, Xahau));
            Assert.ThrowsExactly<BinaryCodecException>(() => XrplBinaryCodec.Decode(LimitBytes));
            JsonObject limit = new JsonObject { ["LimitAmount"] = json["Amount"]!.DeepClone() };
            Assert.ThrowsExactly<InvalidJsonException>(() => StObject.FromJson(limit, Xahau, strict: true));
            Assert.ThrowsExactly<InvalidJsonException>(() => XrplBinaryCodec.Encode(limit));

            // The account one is the issuer in the balance of every trust line.
            const string Balance = "62" + One + UsdIso + Neutral;
            Assert.AreEqual(Balance, StObject.FromJson(StObject.FromHex(Balance, Xahau).ToJson(), Xahau, strict: true).ToHex());
        }

        /// <summary>As rippled does (STAmount.cpp, "invalid native currency" and "invalid issuer").</summary>
        [TestMethod]
        public void TestUAmount_XrplRefusesTheZeroCurrencyWithAnIssuer()
        {
            InvalidJsonException json = Assert.ThrowsExactly<InvalidJsonException>(() => Amount.FromJson(IssuedAmount(Zero)));
            StringAssert.Contains(json.Message, "XRP");

            BinaryCodecException bytes = Assert.ThrowsExactly<BinaryCodecException>(
                () => Amount.FromParser(new BufferParser(One + Zero + AccountHex)));
            StringAssert.Contains(bytes.Message, "XRP");
        }

        [TestMethod]
        public void TestUIssue_NativeHasNoIssuer()
        {
            foreach (ProtocolDefinitions definitions in BothSets)
            {
                JsonObject native = new JsonObject { ["currency"] = definitions.NativeCurrencyCode };
                Assert.AreEqual(Zero, Issue.FromJson(native, definitions).ToHex());
                Assert.AreEqual(native.ToJsonString(), Issue.FromParser(new BufferParser(Zero, definitions)).ToJson().ToJsonString());

                native["issuer"] = Account;
                Assert.ThrowsExactly<InvalidJsonException>(() => Issue.FromJson(native, definitions));
                native["currency"] = Zero;
                Assert.ThrowsExactly<InvalidJsonException>(() => Issue.FromJson(native, definitions));
            }
        }

        [TestMethod]
        [DataRow("XRP", "XAH", XahIso)]
        [DataRow("XAH", "XRP", XrpIso)]
        public void TestUIssue_CodeOfTheOtherNetworkNeedsAnIssuer(string native, string currency, string bytes)
        {
            JsonObject issued = new JsonObject { ["currency"] = currency, ["issuer"] = Account };
            Assert.AreEqual(bytes + AccountHex, Issue.FromJson(issued, Set(native)).ToHex());
            Assert.AreEqual(
                issued.ToJsonString(),
                Issue.FromParser(new BufferParser(bytes + AccountHex, Set(native))).ToJson().ToJsonString());

            Assert.ThrowsExactly<InvalidJsonException>(() => Issue.FromJson(new JsonObject { ["currency"] = currency }, Set(native)));
        }

        [TestMethod]
        [DataRow("{\"currency\":\"XAH\"}", "10" + Zero)]
        [DataRow("{\"currency\":\"XRP\",\"issuer\":\"" + Account + "\"}", "30" + XrpIso + AccountHex)]
        [DataRow("{\"issuer\":\"" + Account + "\"}", "20" + AccountHex)]
        public void TestUPathStep_OfXahau(string step, string bytes)
        {
            PathSet paths = PathSet.FromJson(JsonNode.Parse("[[" + step + "]]"), Xahau);
            Assert.AreEqual(bytes + "00", paths.ToHex());

            JsonNode read = PathSet.FromParser(new BufferParser(bytes + "00", Xahau)).ToJson()[0]![0]!;
            Assert.AreEqual(Convert.ToInt32(bytes.Substring(0, 2), 16), read["type"]!.GetValue<int>());
            read.AsObject().Remove("type");
            Assert.AreEqual(step, read.ToJsonString());
        }

        [TestMethod]
        public void TestUCurrency_EmptyStringIsNativeOnXahau()
        {
            Currency empty = Currency.FromString("", Xahau);
            Assert.IsTrue(empty.IsNative);
            Assert.AreEqual(Zero, empty.ToHex());
            Assert.AreEqual("XAH", empty.ToString());
            Assert.AreEqual(Zero, Currency.FromJson(JsonValue.Create(""), Xahau).ToHex());

            // Never accepted for the XRP Ledger here, although rippled reads it the same way.
            Assert.ThrowsExactly<InvalidOperationException>(() => Currency.FromString(""));
        }

        [TestMethod]
        [DataRow("XRP", XrpIso)]
        [DataRow("XAH", XahIso)]
        public void TestUCurrency_NativeCodeInTheIsoPositionIsHex(string native, string iso)
        {
            ProtocolDefinitions definitions = Set(native);
            Currency read = Currency.FromParser(new BufferParser(iso, definitions));
            Assert.IsFalse(read.IsNative);
            Assert.IsNull(read.IsoCode);
            Assert.AreEqual(iso, read.ToString());
            Assert.AreEqual(iso, Currency.FromString(read.ToString(), definitions).ToHex());

            // The same in each place the text of a currency is written, and back.
            string members = $"\"currency\":\"{iso}\",\"issuer\":\"{Account}\"";
            AssertBothWays(One + iso + AccountHex, "{\"value\":\"1\"," + members + "}", Amount.FromParser, Amount.FromJson);
            AssertBothWays(iso + AccountHex, "{" + members + "}", Issue.FromParser, Issue.FromJson);
            AssertBothWays("30" + iso + AccountHex + "00", "[[{\"type\":48," + members + "}]]", PathSet.FromParser, PathSet.FromJson);
            AssertBothWays(
                "14" + AccountHex + iso + AccountHex + "14" + AccountHex + Zero,
                "{\"LockingChainDoor\":\"" + Account + "\",\"LockingChainIssue\":{" + members + "},"
                    + "\"IssuingChainDoor\":\"" + Account + "\",\"IssuingChainIssue\":{\"currency\":\"" + native + "\"}}",
                XChainBridgeType.FromParser,
                XChainBridgeType.FromJson);

            void AssertBothWays(
                string hex,
                string json,
                Func<BinaryParser, int?, ISerializedType> fromParser,
                Func<JsonNode, ProtocolDefinitions, ISerializedType> fromJson)
            {
                Assert.AreEqual(json, fromParser(new BufferParser(hex, definitions), null).ToJson().ToJsonString());
                Assert.AreEqual(hex, fromJson(JsonNode.Parse(json), definitions).ToHex());
            }
        }

        [TestMethod]
        public void TestUCurrency_PublicReaderFollowsTheSameRule()
        {
            Assert.IsNull(Currency.GetCurrencyCodeFromTlcBytes(Convert.FromHexString(XrpIso), out bool isNative));
            Assert.IsFalse(isNative);
            Assert.AreEqual("XAH", Currency.GetCurrencyCodeFromTlcBytes(Convert.FromHexString(XahIso), out isNative));
            Assert.IsFalse(isNative);
            Assert.AreEqual("XRP", Currency.GetCurrencyCodeFromTlcBytes(new byte[20], out isNative));
            Assert.IsTrue(isNative);
        }

        [TestMethod]
        [DataRow("XRP", "xrp")]
        [DataRow("XRP", "XAH")]
        [DataRow("XAH", "xah")]
        [DataRow("XAH", "XRP")]
        public void TestUCurrency_OtherCodesStayText(string native, string code)
        {
            Currency currency = Currency.FromString(code, Set(native));
            Assert.IsFalse(currency.IsNative);
            Assert.AreEqual(code, currency.ToString());
            Assert.AreEqual(code, Currency.FromParser(new BufferParser(currency.ToHex(), Set(native))).ToString());
        }

        /// <summary>A currency that the two networks read differently is not written into the object of the other one.</summary>
        [TestMethod]
        [DataRow(Zero)]
        [DataRow(XrpIso)]
        [DataRow(XahIso)]
        public void TestUMixedNetworks_CurrencyWithAnotherMeaningIsRefused(string bytes)
        {
            foreach (ProtocolDefinitions source in BothSets)
            {
                ProtocolDefinitions target = source == Xahau ? ProtocolDefinitions.Xrpl : Xahau;
                Currency currency = new Currency(Convert.FromHexString(bytes), source.NativeCurrencyCode);
                ForEachPlace(currency, target, obj =>
                {
                    ProtocolMismatchException error = Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.ToBytes());
                    StringAssert.Contains(error.Message, "XRP");
                    StringAssert.Contains(error.Message, "XAH");
                    Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.ToJson());
                });
                ForEachPlace(currency, source, obj => Assert.AreNotEqual("", obj.ToHex()));
            }
        }

        [TestMethod]
        [DataRow(UsdIso)]
        [DataRow(Nonstandard)]
        public void TestUMixedNetworks_CurrencyWithOneMeaningIsTaken(string bytes)
        {
            foreach (ProtocolDefinitions source in BothSets)
            {
                ProtocolDefinitions target = source == Xahau ? ProtocolDefinitions.Xrpl : Xahau;
                Currency currency = new Currency(Convert.FromHexString(bytes), source.NativeCurrencyCode);
                ForEachPlace(currency, target, obj =>
                {
                    StringAssert.Contains(obj.ToHex(), bytes);
                    StringAssert.Contains(obj.ToJson().ToJsonString(), currency.ToString());
                });
            }
        }

        [TestMethod]
        public void TestUMixedNetworks_DropsAreRefused()
        {
            // The conversion from a string means the XRP Ledger.
            var obj = new StObject(Xahau);
            obj[Field.Fee] = "10";
            Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.ToBytes());

            obj[Field.Fee] = Amount.FromJson(JsonValue.Create("10"), Xahau);
            Assert.AreEqual("68400000000000000A", obj.ToHex());

            // Two sets of one network are one network.
            obj[Field.Fee] = Amount.FromJson(JsonValue.Create("10"), ParseXahau());
            Assert.AreEqual("68400000000000000A", obj.ToHex());

            // An MPT amount says nothing about the native currency.
            obj = new StObject(Xahau);
            obj[Field.Amount] = new MptAmount("1", MptId);
            Assert.AreEqual("61600000000000000001" + MptId, obj.ToHex());
        }

        /// <summary>Each network has this result under one code, and only a parsed set refuses to cut it to one byte.</summary>
        [TestMethod]
        public void TestUMixedNetworks_TheEntryOfTheSetIsWritten()
        {
            var obj = new StObject(Xahau);
            obj.Fields[Field.TransactionResult] = EngineResult.temMALFORMED;
            BinaryCodecException error = Assert.ThrowsExactly<BinaryCodecException>(() => obj.ToBytes());
            StringAssert.Contains(error.Message, "'temMALFORMED'");

            obj.Fields[Field.TransactionResult] = EngineResult.tesSUCCESS;
            Assert.AreEqual("031000", obj.ToHex());
        }

        [TestMethod]
        public void TestUDefaultIssuer_OfXahauIsNotShared()
        {
            AssertOwnIssuer(() => Amount.FromJson(JsonValue.Create("1"), Xahau), Zero);
            AssertOwnIssuer(() => Amount.FromParser(new BufferParser("4000000000000001", Xahau)), Zero);
            AssertOwnIssuer(() => new MptAmount("1", MptId, Xahau), Zero);
            AssertOwnIssuer(
                () => new Amount(Xahau, AmountValue.FromString("1", native: false), Currency.FromString("USD", Xahau)), Neutral);

            // The XRP Ledger's amounts keep the public objects.
            Assert.AreSame(AccountId.Zero, new Amount("1").Issuer);

            static void AssertOwnIssuer(Func<Amount> create, string expected)
            {
                byte[] buffer = create().Issuer.Buffer;
                byte[] before = (byte[])buffer.Clone();
                Assert.AreEqual(expected, Convert.ToHexString(before));
                try
                {
                    Array.Fill(buffer, (byte)0xAA);
                    Assert.AreEqual(expected, Convert.ToHexString(create().Issuer.Buffer));
                    Assert.AreEqual(Zero, Convert.ToHexString(AccountId.Zero.Buffer));
                    Assert.AreEqual(Neutral, Convert.ToHexString(AccountId.Neutral.Buffer));
                }
                finally
                {
                    // Whatever was shared after all is put right for the other tests of this process.
                    before.CopyTo(buffer, 0);
                }
            }
        }

        /// <summary>
        /// The kind of the value, the currency and the issuer of an amount have to agree: the bytes of a native amount
        /// have no place for an issuer, so it would be lost. Most contradictions cannot be made at all; the others are
        /// refused when an object of Xahau is written.
        /// </summary>
        [TestMethod]
        public void TestUContradictoryValues_AreNotWrittenOnXahau()
        {
            AccountId account = Account;
            Currency xah = Currency.FromString("XAH", Xahau);
            Currency usd = Currency.FromString("USD", Xahau);
            AmountValue drops = AmountValue.FromString("1", native: true);
            AmountValue issued = AmountValue.FromString("1", native: false);
            Issue token = new Issue(usd, account);
            Func<ISerializedType>[] impossible =
            {
                () => new Amount("1", xah, account),
                () => new Amount(issued, xah, account),
                () => new Amount(issued, xah),
                () => new Amount(drops, usd, account),
                () => new Amount(drops, usd),
                () => new Amount("1", usd, AccountId.FromJson("")),
                () => new Amount("1", usd, AccountId.FromValue(Zero)),
                () => new Issue(xah, account),
                () => new Issue(usd, AccountId.FromJson("")),
                // The same through the constructors that the codec of Xahau uses.
                () => new Amount(Xahau, drops, xah, account),
                () => new Amount(Xahau, issued, xah),
                () => new Amount(Xahau, drops, usd, account),
                () => new Amount(Xahau, issued, usd, AccountId.FromJson("")),
                () => new Amount(Xahau, issued, usd, AccountId.FromValue(Zero)),
                () => new Issue(Xahau, xah, account),
                () => new Issue(Xahau, usd, AccountId.FromJson("")),
            };
            for (int i = 0; i < impossible.Length; i++)
                Assert.ThrowsExactly<BinaryCodecException>(() => impossible[i](), $"construction of case {i}");

            // These can be made, because the XRP Ledger's side takes them.
            Amount replacedValue = new Amount("1", usd, account);
            replacedValue.Value = drops;
            Amount clearedIssuer = new Amount("1", usd, new AccountId(Convert.FromHexString(AccountHex)));
            Array.Clear(clearedIssuer.Issuer.Buffer);
            ISerializedType[] refused =
            {
                new Amount(drops, xah, AccountId.FromValue(Zero)),
                new Amount("1", usd),
                new Amount(AmountValue.FromMpt("1"), xah),
                replacedValue,
                clearedIssuer,
                new Issue(xah, AccountId.FromValue(Zero)),
                new Issue(usd, null),
                new XChainBridgeType(account, new Issue(usd, null), account, token),
                new XChainBridgeType(account, token, account, new Issue(usd, null)),
            };

            for (int i = 0; i < refused.Length; i++)
            {
                var obj = new StObject(Xahau);
                Assert.IsTrue(Xahau.TryGetField(refused[i] is Amount ? "Amount" : refused[i] is Issue ? "Asset" : "XChainBridge", out Field field));
                obj.Fields[field] = refused[i];
                Assert.ThrowsExactly<BinaryCodecException>(() => obj.ToBytes(), $"bytes of case {i}");
                Assert.ThrowsExactly<BinaryCodecException>(() => obj.ToJson(), $"JSON of case {i}");
            }

            // An amount made from another one stays what it was.
            Amount native = Amount.FromJson(JsonValue.Create("5"), Xahau);
            Amount issuedXrp = Amount.FromJson(IssuedAmount("XRP"), Xahau);
            foreach ((Amount amount, string bytes) in new[]
            {
                (native * 2m, "61400000000000000A"),
                (native.NewValue(1m), "614000000000000001"),
                (issuedXrp.NewValue(1m), "61" + One + XrpIso + AccountHex),
            })
            {
                var obj = new StObject(Xahau);
                obj[Field.Amount] = amount;
                Assert.AreEqual(bytes, obj.ToHex());
            }
        }

        /// <summary>The bytes of a currency can be changed by whoever holds it, and its text was read before that.</summary>
        [TestMethod]
        public void TestUChangedCurrencyBytes_AreRefusedOnXahau()
        {
            (Func<Currency> Create, string Bytes)[] changes =
            {
                (() => Currency.FromString("XAH"), Zero),
                (() => Currency.FromString("USD"), Zero),
                (() => Currency.FromString("USD"), XahIso),
                (() => new Currency(new byte[20]), UsdIso),
                (() => Currency.FromString("USD", Xahau), Zero),
                (() => Currency.FromString("XRP", Xahau), XahIso),
                (() => Currency.FromString("XAH", Xahau), XrpIso),
                (() => Currency.FromString(Nonstandard, Xahau), UsdIso),
            };
            for (int i = 0; i < changes.Length; i++)
            {
                Currency currency = changes[i].Create();
                Convert.FromHexString(changes[i].Bytes).CopyTo(currency.Buffer, 0);
                ForEachPlace(currency, Xahau, obj =>
                {
                    Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.ToBytes(), $"bytes of case {i}");
                    Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.ToJson(), $"JSON of case {i}");
                });
            }

            // The other direction: a currency of Xahau in an object of the XRP Ledger.
            Currency foreign = Currency.FromString("XRP", Xahau);
            Array.Clear(foreign.Buffer);
            ForEachPlace(foreign, ProtocolDefinitions.Xrpl,
                obj => Assert.ThrowsExactly<ProtocolMismatchException>(() => obj.ToBytes()));
        }

        [TestMethod]
        public void TestUMptAmount_OfXahauStaysOne()
        {
            foreach (Amount amount in new Amount[]
            {
                new MptAmount("5", MptId, Xahau),
                Amount.FromJson(new JsonObject { ["mpt_issuance_id"] = MptId, ["value"] = "5" }, Xahau),
                Amount.FromParser(new BufferParser("600000000000000005" + MptId, Xahau)),
            })
            {
                Assert.IsFalse(amount.IsNative());
                Assert.AreEqual("60000000000000000A" + MptId, (amount * 2m).ToHex());
                Assert.AreEqual("60000000000000000A" + MptId, amount.NewValue(10.0m).ToHex());
                Assert.IsFalse((amount * 2m).IsNative());
                Assert.ThrowsExactly<BinaryCodecException>(() => amount * 1.5m * 1m);
            }

            Amount negative = Amount.FromParser(new BufferParser("200000000000000005" + MptId, Xahau));
            Assert.AreEqual("20000000000000000A" + MptId, (negative * 2m).ToHex());
        }

        [TestMethod]
        public void TestUMptAmount_OfXrplStaysOneToo()
        {
            Amount amount = new MptAmount("5", MptId);
            Assert.IsFalse(amount.IsNative());
            Assert.AreEqual("60000000000000000A" + MptId, (amount * 2m).ToHex());
            Assert.AreEqual("60000000000000000A" + MptId, amount.NewValue(10m).ToHex());
            BinaryCodecException error = Assert.ThrowsExactly<BinaryCodecException>(() => amount.NewValue(1.5m));
            Assert.AreEqual("MPT amounts must be integers, got: 1.5", error.Message);
        }

        [TestMethod]
        [DataRow("[[{\"issuer\":\"\"}]]")]
        [DataRow("[[{\"account\":\"\"}]]")]
        [DataRow("[[{\"currency\":\"USD\",\"issuer\":\"\"}]]")]
        public void TestUEmptyAccount_InAPath(string paths)
        {
            JsonNode json = JsonNode.Parse("{\"Paths\":" + paths + "}");
            Assert.ThrowsExactly<BinaryCodecException>(() => StObject.FromJson(json, Xahau, strict: true));
            Assert.ThrowsExactly<BinaryCodecException>(() => XrplBinaryCodec.Encode(json));
        }

        [TestMethod]
        public void TestUEmptyAccount_AsTheDoorOfABridge()
        {
            foreach (string empty in new[] { "LockingChainDoor", "IssuingChainDoor" })
            {
                JsonObject Bridge(string native)
                {
                    var bridge = new JsonObject
                    {
                        ["LockingChainDoor"] = Account,
                        ["LockingChainIssue"] = new JsonObject { ["currency"] = native },
                        ["IssuingChainDoor"] = Account,
                        ["IssuingChainIssue"] = new JsonObject { ["currency"] = native },
                    };
                    bridge[empty] = "";
                    return new JsonObject { ["XChainBridge"] = bridge };
                }

                Assert.ThrowsExactly<BinaryCodecException>(() => StObject.FromJson(Bridge("XAH"), Xahau, strict: true));
                Assert.ThrowsExactly<BinaryCodecException>(() => XrplBinaryCodec.Encode(Bridge("XRP")));
            }
        }

        /// <summary>
        /// xahaud leaves an empty currency out of a path step (STParsedJSON.cpp), while a Currency field reads it as the
        /// native one. Writing the native currency would sign another path than the node reads.
        /// </summary>
        [TestMethod]
        public void TestUPathStep_EmptyCurrencyIsRefusedOnXahau()
        {
            Assert.ThrowsExactly<InvalidJsonException>(
                () => PathSet.FromJson(JsonNode.Parse("[[{\"currency\":\"\",\"issuer\":\"" + Account + "\"}]]"), Xahau));
        }

        [TestMethod]
        public void TestUNativeAmount_ErrorsNameTheCurrencyOfTheNetwork()
        {
            foreach (ProtocolDefinitions definitions in BothSets)
            {
                string code = definitions.NativeCurrencyCode;
                BinaryCodecException error = Assert.ThrowsExactly<BinaryCodecException>(
                    () => Amount.FromJson(JsonValue.Create("1.5"), definitions));
                Assert.AreEqual($"Native ({code}) amounts must be integer drops, got: 1.5", error.Message);
                error = Assert.ThrowsExactly<BinaryCodecException>(
                    () => Amount.FromJson(JsonValue.Create("100000000000000001"), definitions));
                Assert.AreEqual($"Native ({code}) amount 100000000000000001 exceeds maximum (100000000000000000 drops).", error.Message);

                Amount one = Amount.FromJson(JsonValue.Create("1"), definitions);
                error = Assert.ThrowsExactly<BinaryCodecException>(() => one.NewValue(1.5m));
                Assert.AreEqual($"Native ({code}) amounts must be integer drops, got: 1.5", error.Message);
            }
        }

        /// <summary>Puts the currency into an object of <paramref name="target"/>, one place at a time.</summary>
        private static void ForEachPlace(Currency currency, ProtocolDefinitions target, Action<StObject> check)
        {
            AccountId account = Account;
            var issue = new Issue(currency, currency.IsNative ? null : account);
            var usd = new Issue("USD", account);
            var steps = new PaymentPath { new PathHop(null, account, "USD"), new PathHop(null, account, currency) };
            (string Field, ISerializedType Value)[] places =
            {
                ("BaseAsset", currency),
                ("Amount", new Amount("1", currency, currency.IsNative ? null : account)),
                ("Asset", issue),
                ("Paths", new PathSet(new[] { steps })),
                ("XChainBridge", new XChainBridgeType(account, usd, account, issue)),
                ("XChainBridge", new XChainBridgeType(account, issue, account, usd)),
            };

            foreach ((string name, ISerializedType value) in places)
            {
                Assert.IsTrue(target.TryGetField(name, out Field field), name);
                var obj = new StObject(target);
                obj.Fields[field] = value;
                check(obj);

                var outer = new StObject(target);
                outer[Field.Memos] = new StArray { obj };
                check(outer);
            }
        }
    }
}
