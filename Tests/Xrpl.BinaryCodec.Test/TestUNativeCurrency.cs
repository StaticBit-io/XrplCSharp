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

        /// <summary>
        /// rippled refuses both inputs (STAmount.cpp, "invalid native currency" and "invalid issuer"). This codec never
        /// did, and changing that is a decision of its own.
        /// </summary>
        [TestMethod]
        public void TestUAmount_XrplStillAcceptsTheZeroCurrencyWithAnIssuer()
        {
            Assert.AreEqual("4000000000000001", Amount.FromJson(IssuedAmount(Zero)).ToHex());

            JsonNode decoded = Amount.FromParser(new BufferParser(One + Zero + AccountHex)).ToJson();
            Assert.AreEqual(IssuedAmount("XRP").ToJsonString(), decoded.ToJsonString());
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

        /// <summary>Puts the currency into an object of <paramref name="target"/>, one place at a time.</summary>
        private static void ForEachPlace(Currency currency, ProtocolDefinitions target, Action<StObject> check)
        {
            AccountId account = Account;
            var issue = new Issue(currency, account);
            var usd = new Issue("USD", account);
            var steps = new PaymentPath { new PathHop(null, account, "USD"), new PathHop(null, account, currency) };
            (string Field, ISerializedType Value)[] places =
            {
                ("BaseAsset", currency),
                ("Amount", new Amount("1", currency, account)),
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
