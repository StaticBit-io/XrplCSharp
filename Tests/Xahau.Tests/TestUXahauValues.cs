using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Protocol;
using Xahau.Utils;

using Xrpl.BinaryCodec;
using Xrpl.BinaryCodec.Enums;

namespace Xahau.Tests
{
    [TestClass]
    public class TestUXahauValues
    {
        private const string Issuer = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
        private const string IssuerHex = "B5F762798A53D543A014CAF8B297CFF8F2F937E8";
        private const string Other = "r9AD4Yzwwc5SnTV3FNfabXMJfC9eBqkqLf";
        private const string ZeroAccount = "rrrrrrrrrrrrrrrrrrrrrhoLvTp";
        private const string AccountOne = "rrrrrrrrrrrrrrrrrrrrBZbvji";
        private const string NoCurrency = "0000000000000000000000000000000000000001";
        private const string IsoXrp = "0000000000000000000000005852500000000000";
        private const string IsoXah = "0000000000000000000000005841480000000000";
        private static readonly string ZeroCurrency = new('0', 40);

        private sealed class Entry
        {
            public XahauIssue? Asset { get; set; }
        }

        private sealed class Holder
        {
            public XahauAmount? Amount { get; set; }
            public XahauDeliveredAmount? Delivered { get; set; }
            public Entry? Nested { get; set; }
            public List<Entry>? Items { get; set; }
            public Dictionary<string, Entry>? Named { get; set; }
            public List<List<XahauPathStep>>? Paths { get; set; }
            public XahauRawJson? Raw { get; set; }
            public JsonElement? Element { get; set; }
        }

        private static string Json<T>(T value) => JsonSerializer.Serialize(value, XahauJsonOptions.Default);

        private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, XahauJsonOptions.Default)!;

        private static void AssertSameJson(string expected, string actual)
            => Assert.IsTrue(
                JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual)), $"expected {expected}, got {actual}");

        /// <summary>Model, JSON, codec, bytes, codec, JSON and model again.</summary>
        private static string ThroughCodec<T>(string field, T value)
        {
            JsonObject json = new() { [field] = JsonNode.Parse(Json(value)) };
            string blob = XahauProtocol.Codec.Encode(json);
            JsonNode decoded = XahauProtocol.Codec.Decode(blob)[field]!;
            Assert.AreEqual(value, Read<T>(decoded.ToJsonString()), blob);
            return blob;
        }

        [TestMethod]
        public void TestUAmount_NativeIsEightBytesAndAStringOfDrops()
        {
            XahauAmount amount = XahauAmount.Native(1000000);

            Assert.IsTrue(amount.IsNative);
            Assert.AreEqual("XAH", amount.Currency);
            Assert.IsNull(amount.Issuer);
            Assert.AreEqual("\"1000000\"", Json(amount));
            // A header byte and eight bytes of the value.
            Assert.AreEqual("6140000000000F4240", ThroughCodec("Amount", amount));
        }

        [TestMethod]
        public void TestUAmount_TokenThatSpellsXrpKeepsItsIssuerAndItsIsoBytes()
        {
            XahauAmount amount = XahauAmount.Issued("XRP", Issuer, "5");

            Assert.IsFalse(amount.IsNative);
            AssertSameJson($$"""{"currency":"XRP","issuer":"{{Issuer}}","value":"5"}""", Json(amount));
            string blob = ThroughCodec("Amount", amount);
            StringAssert.EndsWith(blob, IsoXrp + IssuerHex);
        }

        [TestMethod]
        [DataRow("XAH")]
        [DataRow("0000000000000000000000000000000000000000")]
        public void TestUAmount_NativeCurrencyTakesNoIssuer(string currency)
        {
            ArgumentException error = Assert.ThrowsExactly<ArgumentException>(
                () => XahauAmount.Issued(currency, Issuer, "1"));
            StringAssert.Contains(error.Message, "drops");

            JsonException read = Assert.ThrowsExactly<JsonException>(
                () => Read<XahauAmount>($$"""{"currency":"{{currency}}","issuer":"{{Issuer}}","value":"1"}"""));
            StringAssert.Contains(read.Message, "drops");
        }

        [TestMethod]
        [DataRow("""{"currency":"USD","value":"1"}""", "issuer")]
        [DataRow("""{"currency":"XAH","value":"1"}""", "drops")]
        [DataRow("""{"issuer":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh","value":"1"}""", "currency")]
        [DataRow("""{"currency":"USD","issuer":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh"}""", "value")]
        [DataRow("""{"currency":"USD","issuer":"rrrrrrrrrrrrrrrrrrrrrhoLvTp","value":"1"}""", "zero account")]
        [DataRow("""{"currency":"USD","issuer":"nobody","value":"1"}""", "address")]
        [DataRow("""{"currency":"US","issuer":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh","value":"1"}""", "currency")]
        [DataRow("""{"currency":"","issuer":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh","value":"1"}""", "currency")]
        [DataRow("""{"currency":"USD","issuer":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh","value":1}""", "string")]
        [DataRow("""{"mpt_issuance_id":"00000001B5F762798A53D543A014CAF8B297CFF8F2F937E8","value":"1"}""", "currency")]
        [DataRow("""{"currency":"USD","currency":"EUR","issuer":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh","value":"1"}""", "currency")]
        [DataRow("1000000", "string")]
        [DataRow("\"1.0\"", "drops")]
        [DataRow("\"1e3\"", "drops")]
        [DataRow("\"+1\"", "drops")]
        [DataRow("\"\"", "drops")]
        [DataRow("\"unavailable\"", "drops")]
        [DataRow("\"9223372036854775808\"", "drops")]
        [DataRow("\"-9223372036854775809\"", "drops")]
        [DataRow("[]", "string")]
        public void TestUAmount_RefusesWhatItCannotMean(string json, string inMessage)
        {
            JsonException error = Assert.ThrowsExactly<JsonException>(() => Read<XahauAmount>(json));

            StringAssert.Contains(error.Message, inMessage);
        }

        [TestMethod]
        [DataRow("one")]
        [DataRow(".")]
        [DataRow("1,5")]
        [DataRow(" 1")]
        [DataRow("1\n")]
        [DataRow("12345678901234567")]
        [DataRow("1e96")]
        [DataRow("1e-82")]
        [DataRow("1e99999999999")]
        public void TestUAmount_RefusesAValueThatTheLedgerCannotHold(string value)
            => Assert.ThrowsExactly<ArgumentException>(() => XahauAmount.Issued("USD", Issuer, value));

        [TestMethod]
        [DataRow(100_000_000_000_000_001L)]
        [DataRow(-100_000_000_000_000_001L)]
        [DataRow(long.MinValue)]
        public void TestUAmount_RefusesMoreDropsThanThereAre(long drops)
            => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => XahauAmount.Native(drops));

        [TestMethod]
        [DataRow("0", 0L)]
        [DataRow("1", 1_000_000L)]
        [DataRow("12.5", 12_500_000L)]
        [DataRow("0.000001", 1L)]
        [DataRow("0.1000000000000000", 100_000L)]
        [DataRow("99999999999.999999", 99_999_999_999_999_999L)]
        [DataRow("100000000000", 100_000_000_000_000_000L)]
        public void TestUAmount_FromXahAndBack(string xah, long drops)
        {
            decimal value = decimal.Parse(xah, System.Globalization.CultureInfo.InvariantCulture);

            XahauAmount amount = XahauAmount.Xah(value);

            Assert.AreEqual(XahauAmount.Native(drops), amount);
            Assert.AreEqual(XahauAmount.Native(drops).Value, amount.Value);
            Assert.IsTrue(amount.TryGetXah(out decimal back));
            Assert.AreEqual(value, back);
        }

        [TestMethod]
        [DataRow("0.0000001")]
        [DataRow("1.0000005")]
        [DataRow("99999999999.9999999")]
        [DataRow("0.0000000000000000000000000001")]
        [DataRow("-1")]
        [DataRow("-0.000001")]
        [DataRow("100000000000.000001")]
        [DataRow("79228162514264337593543950335")]
        public void TestUAmount_FromXahIsNeverRounded(string xah)
            => Assert.ThrowsExactly<ArgumentOutOfRangeException>(
                () => XahauAmount.Xah(decimal.Parse(xah, System.Globalization.CultureInfo.InvariantCulture)));

        [TestMethod]
        public void TestUAmount_InXah()
        {
            // As in metadata.
            Assert.IsTrue(XahauAmount.Native(-1_500_000).TryGetXah(out decimal owed));
            Assert.AreEqual(-1.5m, owed);
            Assert.IsFalse(XahauAmount.Issued("USD", Issuer, "1").TryGetXah(out decimal token));
            Assert.AreEqual(0m, token);
        }

        [TestMethod]
        public void TestUAmount_NativeMayBeNegative()
        {
            XahauAmount amount = Read<XahauAmount>("\"-12\"");

            Assert.IsTrue(amount.TryGetDrops(out long drops));
            Assert.AreEqual(-12, drops);
            Assert.AreEqual("\"-12\"", Json(amount));
            ThroughCodec("Amount", amount);
        }

        [TestMethod]
        [DataRow("1.50")]
        [DataRow("-0")]
        [DataRow("1000000000000000e-3")]
        [DataRow("9999999999999999e80")]
        [DataRow("-1000000000000000e-96")]
        public void TestUAmount_KeepsTheTextOfItsValue(string value)
        {
            string json = $$"""{"currency":"USD","issuer":"{{Issuer}}","value":"{{value}}"}""";

            XahauAmount amount = Read<XahauAmount>(json);

            Assert.AreEqual(value, amount.Value);
            AssertSameJson(json, Json(amount));
            ThroughCodec("Amount", amount);
        }

        [TestMethod]
        [DataRow("1.50", "1.5")]
        [DataRow("-0.000001", "-0.000001")]
        [DataRow("123e5", "12300000")]
        [DataRow("0e80", "0")]
        [DataRow("1e-28", "0.0000000000000000000000000001")]
        [DataRow("1e28", "10000000000000000000000000000")]
        [DataRow("9999999999999999e12", "9999999999999999000000000000")]
        public void TestUAmount_GivesADecimalWhereNothingIsLost(string value, string expected)
        {
            Assert.IsTrue(XahauAmount.Issued("USD", Issuer, value).TryGetDecimal(out decimal number));

            Assert.AreEqual(decimal.Parse(expected, CultureInfo.InvariantCulture), number);
        }

        [TestMethod]
        [DataRow("1e29")]
        [DataRow("8e28")]
        [DataRow("-1e80")]
        [DataRow("1e-29")]
        [DataRow("1234567890123456e-29")]
        public void TestUAmount_GivesNoDecimalBeyondItsRange(string value)
        {
            XahauAmount amount = XahauAmount.Issued("USD", Issuer, value);

            Assert.IsFalse(amount.TryGetDecimal(out decimal number));
            Assert.AreEqual(0m, number);
            Assert.IsFalse(amount.TryGetDrops(out _), "A token has no drops.");
        }

        [TestMethod]
        public void TestUAmount_EqualityIsOfTheNumberAndTheCurrencyBytes()
        {
            const string UsdHex = "0000000000000000000000005553440000000000";
            XahauAmount one = XahauAmount.Issued("USD", Issuer, "1");

            foreach (XahauAmount same in new[]
            {
                XahauAmount.Issued("USD", Issuer, "1.0"),
                XahauAmount.Issued("USD", Issuer, "10e-1"),
                XahauAmount.Issued(UsdHex, Issuer, "1"),
                XahauAmount.Issued(UsdHex.ToLowerInvariant(), Issuer, "+1"),
            })
            {
                Assert.AreEqual(one, same);
                Assert.AreEqual(one.GetHashCode(), same.GetHashCode());
                Assert.IsTrue(one == same);
            }
            Assert.AreEqual(XahauAmount.Issued("USD", Issuer, "0"), XahauAmount.Issued("USD", Issuer, "-0.0"));
            Assert.AreEqual(Read<XahauAmount>("\"007\""), XahauAmount.Native(7));
            foreach (XahauAmount different in new[]
            {
                XahauAmount.Issued("USD", Issuer, "-1"),
                XahauAmount.Issued("USD", Issuer, "10"),
                XahauAmount.Issued("usd", Issuer, "1"),
                XahauAmount.Issued("USD", Other, "1"),
                XahauAmount.Native(1),
            })
            {
                Assert.AreNotEqual(one, different);
                Assert.IsTrue(one != different);
            }
            Assert.IsFalse(one.Equals(null));
        }

        [TestMethod]
        public void TestUValues_ToStringNamesEveryPart()
        {
            Assert.AreEqual("-5 drops of XAH", XahauAmount.Native(-5).ToString());
            Assert.AreEqual($"1.50 USD/{Issuer}", XahauAmount.Issued("USD", Issuer, "1.50").ToString());
            Assert.AreEqual("XAH", XahauIssue.Native.ToString());
            Assert.AreEqual($"XRP/{Issuer}", XahauIssue.Issued("XRP", Issuer).ToString());
            Assert.AreEqual($"currency=XRP issuer={Issuer}", XahauPathStep.Create(null, "XRP", Issuer).ToString());
            Assert.AreEqual($"account={Other}", XahauPathStep.Create(Other, null, null).ToString());
            Assert.AreEqual("unavailable", XahauDeliveredAmount.Unavailable.ToString());
        }

        [TestMethod]
        public void TestUIssue_NativeIsTwentyZeroBytesAndOnlyACurrency()
        {
            Assert.IsTrue(XahauIssue.Native.IsNative);
            Assert.IsNull(XahauIssue.Native.Issuer);
            Assert.AreEqual("""{"currency":"XAH"}""", Json(XahauIssue.Native));
            string blob = ThroughCodec("Asset", XahauIssue.Native);
            Assert.AreEqual(4 + 40, blob.Length, blob);
            StringAssert.EndsWith(blob, ZeroCurrency);
            Assert.AreEqual(XahauIssue.Native, Read<XahauIssue>($$"""{"currency":"{{ZeroCurrency}}"}"""));
        }

        [TestMethod]
        public void TestUIssue_TokenThatSpellsXrpHasItsIsoBytesAndAnIssuer()
        {
            XahauIssue issue = XahauIssue.Issued("XRP", Issuer);

            AssertSameJson($$"""{"currency":"XRP","issuer":"{{Issuer}}"}""", Json(issue));
            StringAssert.EndsWith(ThroughCodec("Asset", issue), IsoXrp + IssuerHex);
            Assert.AreEqual(issue, XahauIssue.Issued(IsoXrp, Issuer));
            Assert.AreEqual(issue.GetHashCode(), XahauIssue.Issued(IsoXrp, Issuer).GetHashCode());
            Assert.AreNotEqual(issue, XahauIssue.Issued("XRP", Other));
            Assert.AreNotEqual(issue, XahauIssue.Native);
        }

        [TestMethod]
        [DataRow("""{"currency":"XRP"}""", "issuer")]
        [DataRow("""{"currency":"XAH","issuer":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh"}""", "XAH")]
        [DataRow("""{"currency":"USD","issuer":"rrrrrrrrrrrrrrrrrrrrrhoLvTp"}""", "zero account")]
        [DataRow("""{"issuer":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh"}""", "currency")]
        [DataRow("""{"currency":""}""", "currency")]
        [DataRow("""{"mpt_issuance_id":"00000001B5F762798A53D543A014CAF8B297CFF8F2F937E8"}""", "currency")]
        [DataRow("\"XAH\"", "object")]
        public void TestUIssue_RefusesWhatItCannotMean(string json, string inMessage)
        {
            JsonException error = Assert.ThrowsExactly<JsonException>(() => Read<XahauIssue>(json));

            StringAssert.Contains(error.Message, inMessage);
        }

        [TestMethod]
        public void TestUPathStep_TheThreeFormsOfXahau()
        {
            List<List<XahauPathStep>> paths = new()
            {
                new() { XahauPathStep.Create(null, "XAH", null) },
                new() { XahauPathStep.Create(null, "XRP", Issuer) },
                new() { XahauPathStep.Create(null, null, Issuer) },
            };

            AssertSameJson(
                $$"""[[{"currency":"XAH"}],[{"currency":"XRP","issuer":"{{Issuer}}"}],[{"issuer":"{{Issuer}}"}]]""",
                Json(paths));
            CollectionAssert.AreEqual(new[] { 0x10, 0x30, 0x20 }, paths.Select(path => path[0].Type).ToArray());

            JsonObject json = new() { ["Paths"] = JsonNode.Parse(Json(paths)) };
            string blob = XahauProtocol.Codec.Encode(json);
            Assert.AreEqual(
                "0112" + "10" + ZeroCurrency + "FF" + "30" + IsoXrp + IssuerHex + "FF" + "20" + IssuerHex + "00", blob);
            string decoded = XahauProtocol.Codec.Decode(blob)["Paths"]!.ToJsonString();
            List<List<XahauPathStep>> read = Read<List<List<XahauPathStep>>>(decoded);
            CollectionAssert.AreEqual(paths.Select(path => path[0]).ToArray(), read.Select(path => path[0]).ToArray());
            // The codec writes the type of each step, and it stays.
            AssertSameJson(decoded, Json(read));
        }

        [TestMethod]
        public void TestUPathStep_ATokenMayStandWithoutAnIssuerAndAnAccountWithACurrency()
        {
            Assert.AreEqual(0x10, XahauPathStep.Create(null, "USD", null).Type);
            Assert.AreEqual(0x01, XahauPathStep.Create(Other, null, null).Type);
            Assert.AreEqual(0x31, Read<XahauPathStep>($$"""{"account":"{{Other}}","currency":"USD","issuer":"{{Issuer}}"}""").Type);
        }

        [TestMethod]
        public void TestUPathStep_EqualityIgnoresTheTypeThatTheJsonRepeats()
        {
            XahauPathStep built = XahauPathStep.Create(null, "XRP", Issuer);
            XahauPathStep read = Read<XahauPathStep>($$"""{"currency":"{{IsoXrp}}","issuer":"{{Issuer}}","type":48}""");

            Assert.AreEqual(built, read);
            Assert.AreEqual(built.GetHashCode(), read.GetHashCode());
            Assert.IsTrue(built == read);
            Assert.AreNotEqual(built, XahauPathStep.Create(null, "XRP", Other));
            Assert.AreNotEqual(built, Read<XahauPathStep>($$"""{"account":"{{Issuer}}","currency":"XRP"}"""));
        }

        [TestMethod]
        [DataRow("""{}""", "at least one")]
        [DataRow("""{"type":0}""", "at least one")]
        [DataRow("""{"currency":""}""", "currency")]
        [DataRow("""{"account":""}""", "address")]
        [DataRow("""{"currency":"XAH","type":48}""", "type")]
        [DataRow("""{"mpt_issuance_id":"00000001B5F762798A53D543A014CAF8B297CFF8F2F937E8"}""", "at least one")]
        public void TestUPathStep_RefusesWhatItCannotMean(string json, string inMessage)
        {
            JsonException error = Assert.ThrowsExactly<JsonException>(() => Read<XahauPathStep>(json));

            StringAssert.Contains(error.Message, inMessage);
        }

        [TestMethod]
        public void TestUCurrency_NativeCodeAtTheIsoPositionIsAToken()
        {
            XahauAmount amount = Read<XahauAmount>($$"""{"currency":"{{IsoXah}}","issuer":"{{Issuer}}","value":"1"}""");

            Assert.IsFalse(amount.IsNative);
            Assert.AreEqual(IsoXah, amount.Currency);
            StringAssert.EndsWith(ThroughCodec("Amount", amount), IsoXah + IssuerHex);
            Assert.AreNotEqual(XahauIssue.Native, Read<XahauIssue>($$"""{"currency":"{{IsoXah}}","issuer":"{{Issuer}}"}"""));
        }

        [TestMethod]
        [DataRow("account currency", 0x11)]
        [DataRow("account issuer", 0x21)]
        [DataRow("xah issuer", 0x30)]
        [DataRow("zero issuer", 0x20)]
        [DataRow("zero account", 0x01)]
        [DataRow("account one as account", 0x01)]
        [DataRow("account one as issuer", 0x20)]
        public void TestUPathStep_ReadsWhatALedgerCanHold(string shape, int type)
        {
            JsonObject step = shape switch
            {
                "account currency" => new() { ["account"] = Other, ["currency"] = "USD" },
                "account issuer" => new() { ["account"] = Other, ["issuer"] = Issuer },
                "xah issuer" => new() { ["currency"] = "XAH", ["issuer"] = Issuer },
                "zero issuer" => new() { ["issuer"] = ZeroAccount },
                "zero account" => new() { ["account"] = ZeroAccount },
                "account one as account" => new() { ["account"] = AccountOne },
                _ => new() { ["issuer"] = AccountOne },
            };

            XahauPathStep read = Read<XahauPathStep>(step.ToJsonString());

            Assert.AreEqual(type, read.Type);
            AssertSameJson(step.ToJsonString(), Json(read));
            List<List<XahauPathStep>> paths = new() { new() { read } };
            string blob = XahauProtocol.Codec.Encode(new JsonObject { ["Paths"] = JsonNode.Parse(Json(paths)) });
            string decoded = XahauProtocol.Codec.Decode(blob)["Paths"]!.ToJsonString();
            Assert.AreEqual(read, Read<List<List<XahauPathStep>>>(decoded)[0][0], blob);
        }

        [TestMethod]
        [DataRow(Other, "USD", null)]
        [DataRow(Other, null, Issuer)]
        [DataRow(null, "XAH", Issuer)]
        [DataRow(null, null, ZeroAccount)]
        [DataRow(ZeroAccount, null, null)]
        [DataRow(AccountOne, null, null)]
        [DataRow(null, null, AccountOne)]
        [DataRow(null, "xah", Issuer)]
        public void TestUPathStep_CreateRefusesWhatAPaymentCannotRoute(string? account, string? currency, string? issuer)
            => Assert.ThrowsExactly<ArgumentException>(() => XahauPathStep.Create(account, currency, issuer));

        [TestMethod]
        public void TestUCurrency_OneIsReadAndEqualsItsFortyDigits()
        {
            XahauAmount amount = Read<XahauAmount>($$"""{"currency":"1","issuer":"{{Issuer}}","value":"2"}""");
            XahauIssue issue = Read<XahauIssue>($$"""{"currency":"1","issuer":"{{Issuer}}"}""");
            XahauPathStep step = Read<XahauPathStep>("""{"currency":"1","type":16}""");

            Assert.AreEqual("1", amount.Currency);
            Assert.AreEqual("1", issue.Currency);
            Assert.AreEqual("1", step.Currency);
            AssertSameJson($$"""{"currency":"1","issuer":"{{Issuer}}","value":"2"}""", Json(amount));
            AssertSameJson($$"""{"currency":"1","issuer":"{{Issuer}}"}""", Json(issue));
            AssertSameJson("""{"currency":"1","type":16}""", Json(step));

            // The codec, like the node, does not read "1": the 40 digits go in, and what comes back is equal.
            XahauAmount digits = XahauAmount.Issued(NoCurrency, Issuer, "2");
            Assert.AreEqual(amount, digits);
            Assert.AreEqual(amount.GetHashCode(), digits.GetHashCode());
            StringAssert.EndsWith(ThroughCodec("Amount", digits), NoCurrency + IssuerHex);
            Assert.AreEqual(step, XahauPathStep.Create(null, NoCurrency, null));
            Assert.AreEqual(
                issue, Read<XahauIssue>($$"""{"currency":"{{NoCurrency}}","issuer":"{{Issuer}}"}"""));
        }

        [TestMethod]
        [DataRow("1")]
        [DataRow("xah")]
        [DataRow("Xah")]
        [DataRow(IsoXah)]
        [DataRow("0000000000000000000000007861680000000000")]
        [DataRow("U D")]
        [DataRow("U.D")]
        [DataRow("US\u00e9")]
        [DataRow("\0\0\0")]
        public void TestUCurrency_CreatingRefusesWhatTheNodeDoes(string currency)
        {
            Assert.ThrowsExactly<ArgumentException>(() => XahauAmount.Issued(currency, Issuer, "1"));
            Assert.ThrowsExactly<ArgumentException>(() => XahauIssue.Issued(currency, Issuer));
            Assert.ThrowsExactly<ArgumentException>(() => XahauPathStep.Create(null, currency, null));
        }

        [TestMethod]
        public void TestUCurrency_NoCurrencyIsNoIssueToCreate()
            => Assert.ThrowsExactly<ArgumentException>(() => XahauIssue.Issued(NoCurrency, Issuer));

        [TestMethod]
        public void TestUCurrency_EveryCharacterOfTheNodeCanBeCreated()
        {
            const string Characters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789<>(){}[]|?!@#$%^&*";

            foreach (char character in Characters)
                XahauIssue.Issued("A" + character + "B", Issuer);
        }

        [TestMethod]
        [DataRow("xah")]
        [DataRow(IsoXah)]
        [DataRow("U D")]
        [DataRow("US\u00e9")]
        public void TestUCurrency_ReadingTakesWhatTheNodeWouldNotCreate(string currency)
        {
            JsonObject json = new() { ["currency"] = currency, ["issuer"] = Issuer };

            Assert.AreEqual(currency, Read<XahauIssue>(json.ToJsonString()).Currency);
            Assert.AreEqual(currency, Read<XahauPathStep>(json.ToJsonString()).Currency);
            json["value"] = "1";
            Assert.AreEqual(currency, Read<XahauAmount>(json.ToJsonString()).Currency);
        }

        [TestMethod]
        public void TestUCurrency_ThreeZeroCharactersAreNotXah()
        {
            JsonObject json = new() { ["currency"] = "\0\0\0" };

            Assert.ThrowsExactly<JsonException>(() => Read<XahauIssue>(json.ToJsonString()));
            Assert.ThrowsExactly<JsonException>(() => Read<XahauPathStep>(json.ToJsonString()));
        }

        [TestMethod]
        [DataRow("100000000000000001", 100_000_000_000_000_001L)]
        [DataRow("9223372036854775807", long.MaxValue)]
        [DataRow("-9223372036854775808", long.MinValue)]
        public void TestUAmount_ReadsEveryWholeNumberOfDropsThatALongHolds(string text, long expected)
        {
            XahauAmount amount = Read<XahauAmount>("\"" + text + "\"");

            Assert.IsTrue(amount.TryGetDrops(out long drops));
            Assert.AreEqual(expected, drops);
            Assert.IsTrue(amount.TryGetDecimal(out decimal number));
            Assert.AreEqual(expected, number);
            Assert.AreEqual("\"" + text + "\"", Json(amount));
        }

        [TestMethod]
        public void TestUAmount_GivesADecimalWhateverTheCulture()
        {
            CultureInfo before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                XahauAmount token = XahauAmount.Issued("USD", Issuer, "-1.5");

                Assert.IsTrue(token.TryGetDecimal(out decimal number));
                Assert.AreEqual(-1.5m, number);
                Assert.AreEqual($"-1.5 USD/{Issuer}", token.ToString());
                Assert.IsTrue(XahauAmount.Native(-1000).TryGetDecimal(out decimal drops));
                Assert.AreEqual(-1000m, drops);
                Assert.AreEqual("\"-1000\"", Json(XahauAmount.Native(-1000)));
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        [TestMethod]
        public void TestUValues_DefaultIgnoresAMemberThatALaterNodeMayAdd()
        {
            const string Added = "\"later\":{\"a\":[1]},\"type_hex\":\"10\"";

            Assert.AreEqual(
                XahauAmount.Issued("USD", Issuer, "1"),
                Read<XahauAmount>($$"""{"currency":"USD",{{Added}},"issuer":"{{Issuer}}","value":"1"}"""));
            Assert.AreEqual(XahauIssue.Native, Read<XahauIssue>("{" + Added + ",\"currency\":\"XAH\"}"));
            Assert.AreEqual(
                XahauPathStep.Create(null, "XAH", null), Read<XahauPathStep>("{\"currency\":\"XAH\"," + Added + "}"));
            Assert.AreEqual(
                XahauAmount.Issued("USD", Issuer, "1"),
                Read<XahauDeliveredAmount>(
                    "{\"currency\":\"USD\",\"issuer\":\"" + Issuer + "\",\"value\":\"1\"," + Added + "}").Amount);
        }

        [TestMethod]
        public void TestUValues_AnUnknownMemberThatRepeatsIsIgnoredAndReportedEachTime()
        {
            string json = $$$"""{"Amount":{"currency":"USD","issuer":"{{{Issuer}}}","value":"1","x":1,"x":2}}""";
            List<string> unknown = new();

            Assert.AreEqual(XahauAmount.Issued("USD", Issuer, "1"), Read<Holder>(json).Amount);
            JsonSerializer.Deserialize<Holder>(json, XahauJsonOptions.CreateStrict(unknown));

            CollectionAssert.AreEqual(new[] { "Amount.x", "Amount.x" }, unknown);
        }

        private sealed class Fresh
        {
            public XahauAmount? Amount { get; set; }
            public XahauIssue? Asset { get; set; }
            public List<List<XahauPathStep>>? Paths { get; set; }
        }

        [TestMethod]
        public void TestUOptions_DefaultCanBeUsedFirstBySeveralThreadsAtOnce()
        {
            // No other test reads Fresh, so its contract is built while all the threads want it.
            const string Text = """{"Amount":"1","Asset":{"currency":"XAH"},"Paths":[[{"currency":"XAH"}]]}""";
            using Barrier barrier = new(8);
            List<Exception> failures = new();
            Thread[] threads = Enumerable.Range(0, 8).Select(_ => new Thread(() =>
            {
                try
                {
                    barrier.SignalAndWait();
                    AssertSameJson(Text, Json(Read<Fresh>(Text)));
                }
                catch (Exception e)
                {
                    lock (failures)
                        failures.Add(e);
                }
            })).ToArray();

            foreach (Thread thread in threads)
                thread.Start();
            foreach (Thread thread in threads)
                thread.Join();

            Assert.AreEqual(0, failures.Count, string.Join('\n', failures));
        }

        /// <summary>A converter that says nothing about the members of what it reads.</summary>
        private sealed class SilentConverter<T> : JsonConverter<T>
            where T : new()
        {
            public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                reader.Skip();
                return new T();
            }

            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
                => writer.WriteNullValue();
        }

        [JsonConverter(typeof(SilentConverter<OfItsOwn>))]
        private sealed class OfItsOwn
        {
        }

        private sealed class Plain
        {
            public int Number { get; set; }
        }

        private struct Value
        {
            public int Number { get; set; }
        }

        private sealed class WithSilentConverters
        {
            public OfItsOwn? Typed { get; set; }

            [JsonConverter(typeof(SilentConverter<Plain>))]
            public Plain? Property { get; set; }

            [JsonConverter(typeof(SilentConverter<List<int>>))]
            public List<int>? List { get; set; }

            [JsonConverter(typeof(SilentConverter<Value>))]
            public Value? Nullable { get; set; }

            public List<OfItsOwn>? Items { get; set; }
        }

        [TestMethod]
        [DataRow("""{"Typed":{"x":1}}""", "Typed")]
        [DataRow("""{"Property":{"x":1}}""", "Property")]
        [DataRow("""{"List":[1]}""", "List")]
        [DataRow("""{"Nullable":{"x":1}}""", "Nullable")]
        [DataRow("""{"Items":[{}]}""", "Items[0]")]
        public void TestUOptions_StrictModeRefusesAConverterThatItCannotLookInto(string json, string path)
        {
            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(
                () => JsonSerializer.Deserialize<WithSilentConverters>(
                    json, XahauJsonOptions.CreateStrict(new List<string>())));

            StringAssert.Contains(error.Message, "SilentConverter");
            StringAssert.Contains(error.Message, "'" + path + "'");
        }

        [TestMethod]
        public void TestUOptions_StrictModeLeavesAScalarToItsConverter()
            => Assert.IsNotNull(JsonSerializer.Deserialize<WithSilentConverters>(
                """{"Typed":"a","Property":1,"Items":[]}""", XahauJsonOptions.CreateStrict(new List<string>()))!.Items);

        [TestMethod]
        public void TestURawJson_CopiesTheBytesAsTheyAre()
        {
            // 0xFF is not UTF-8; a way through UTF-16 would replace it.
            byte[] value = { (byte)'"', 0xFF, (byte)'"' };

            XahauRawJson raw = JsonSerializer.Deserialize<XahauRawJson>(value, XahauJsonOptions.Default);

            CollectionAssert.AreEqual(value, raw.Utf8.ToArray());
        }

        [TestMethod]
        public void TestURawJson_DoesNotChangeWithTheBufferItWasMadeFrom()
        {
            byte[] buffer = "[1]"u8.ToArray();
            XahauRawJson raw = new(buffer);

            buffer[1] = (byte)'2';

            Assert.AreEqual("[1]", raw.ToString());
        }

        /// <summary>Somebody may have put a seed into the wrong place, and the text of an exception ends up in a log.</summary>
        [TestMethod]
        public void TestURefusedValues_AreNotInTheMessage()
        {
            const string wrong = "hidden";
            Action[] refused =
            {
                () => XahauAmount.Issued(wrong, Issuer, "1"),
                () => XahauAmount.Issued("hi\u0001", Issuer, "1"),
                () => XahauAmount.Issued("USD", wrong, "1"),
                () => XahauAmount.Issued("USD", Issuer, wrong),
                () => XahauAmount.Issued("USD", Issuer, "00.7654321"),
                () => XahauAmount.Issued("USD", Issuer, "76543210987654321"),
                () => XahauAmount.Issued("USD", Issuer, "7654321e99"),
                () => XahauAmount.Issued("USD", AccountOne, "1"),
                () => XahauIssue.Issued(wrong, Issuer),
                () => XahauIssue.Issued("USD", wrong),
                () => XahauPathStep.Create(wrong, null, null),
                () => XahauPathStep.Create(AccountOne, null, null),
                () => XahauPathStep.Create(null, wrong, null),
                () => XahauPathStep.Create(null, null, wrong),
                () => LedgerIds.Escrow(wrong, 1),
                () => LedgerIds.RippleState(Issuer, Other, wrong),
                () => XahauAmount.Drops(wrong),
            };
            for (int i = 0; i < refused.Length; i++)
            {
                ArgumentException error = Assert.ThrowsExactly<ArgumentException>(refused[i], $"{i}");
                foreach (string value in new[] { wrong, "hi\u0001", "7654321", AccountOne })
                    Assert.IsFalse(error.ToString().Contains(value, StringComparison.Ordinal), $"{i}: {error.Message}");
            }

            JsonException read = Assert.ThrowsExactly<JsonException>(
                () => Read<XahauAmount>($$"""{"currency":"USD","issuer":"{{wrong}}","value":"1"}"""));
            Assert.IsFalse(read.ToString().Contains(wrong, StringComparison.Ordinal), read.ToString());
        }

        [TestMethod]
        public void TestUValues_AccountOneIsNoIssuerToCreateAndIsRead()
        {
            ArgumentException amount = Assert.ThrowsExactly<ArgumentException>(
                () => XahauAmount.Issued("USD", AccountOne, "1"));
            ArgumentException issue = Assert.ThrowsExactly<ArgumentException>(
                () => XahauIssue.Issued("USD", AccountOne));

            StringAssert.Contains(amount.Message, "ACCOUNT_ONE");
            StringAssert.Contains(issue.Message, "ACCOUNT_ONE");
            // The balance of every trust line has it as its issuer.
            XahauAmount balance = Read<XahauAmount>($$"""{"currency":"USD","issuer":"{{AccountOne}}","value":"-5"}""");
            Assert.AreEqual(AccountOne, balance.Issuer);
            ThroughCodec("Balance", balance);
            Assert.AreEqual(
                AccountOne, Read<XahauIssue>($$"""{"currency":"USD","issuer":"{{AccountOne}}"}""").Issuer);
        }

        [TestMethod]
        [DataRow("007")]
        [DataRow("00")]
        [DataRow("-01.5")]
        [DataRow(".5")]
        [DataRow("5.")]
        [DataRow("5.e2")]
        [DataRow("100000000000000000000")]
        [DataRow("0.00000000000000000000000000000001")]
        public void TestUAmount_CreatingRefusesAValueThatTheNodeDoesNotRead(string value)
        {
            ArgumentException error = Assert.ThrowsExactly<ArgumentException>(
                () => XahauAmount.Issued("USD", Issuer, value));

            StringAssert.Contains(error.Message, "scientific");
            Assert.AreEqual(
                value, Read<XahauAmount>($$"""{"currency":"USD","issuer":"{{Issuer}}","value":"{{value}}"}""").Value);
        }

        [TestMethod]
        [DataRow("0")]
        [DataRow("+1")]
        [DataRow("-0.50")]
        [DataRow("1E+20")]
        [DataRow("10000000000000000000")]
        [DataRow("0.0000000000000000000000000000001")]
        public void TestUAmount_CreatingTakesWhatTheNodeReads(string value)
            => Assert.AreEqual(value, XahauAmount.Issued("USD", Issuer, value).Value);

        private sealed class Dated
        {
            public DateTimeOffset When { get; set; }
        }

        [TestMethod]
        [DataRow("""{"When":{"x":1}}""")]
        [DataRow("""{"When":[1]}""")]
        public void TestUOptions_StrictModeRefusesMembersWhereThereIsNoContract(string json)
        {
            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(
                () => JsonSerializer.Deserialize<Dated>(json, XahauJsonOptions.CreateStrict(new List<string>())));

            StringAssert.Contains(error.Message, "'When'");
        }

        [TestMethod]
        public void TestUDeliveredAmount_IsAnAmountOrUnavailable()
        {
            XahauDeliveredAmount unavailable = Read<XahauDeliveredAmount>("\"unavailable\"");
            XahauDeliveredAmount drops = Read<XahauDeliveredAmount>("\"10\"");

            Assert.AreEqual(XahauDeliveredAmount.Unavailable, unavailable);
            Assert.IsFalse(unavailable.IsAvailable);
            Assert.IsNull(unavailable.Amount);
            Assert.AreEqual("\"unavailable\"", Json(unavailable));
            Assert.IsTrue(drops.IsAvailable);
            Assert.AreEqual(XahauAmount.Native(10), drops.Amount);
            Assert.AreEqual(XahauDeliveredAmount.Of(XahauAmount.Native(10)), drops);
            Assert.AreEqual("\"10\"", Json(drops));
            Assert.AreNotEqual(drops, unavailable);
        }

        [TestMethod]
        public void TestURawJson_KeepsTheTextOfTheValue()
        {
            const string Text = """{"a": 1.50, "b":[ null ]}""";

            string json = "{\"Raw\":" + Text + "}";

            Holder holder = Read<Holder>(json);

            Assert.AreEqual(Text, holder.Raw!.Value.ToString());
            Assert.AreEqual(json, Json(holder));
            Assert.AreEqual(holder.Raw.Value, new XahauRawJson(Encoding.UTF8.GetBytes(Text)));
            Assert.AreEqual(1.5m, holder.Raw.Value.ToJsonElement().GetProperty("a").GetDecimal());
            Assert.IsTrue(default(XahauRawJson).IsEmpty);
            Assert.AreEqual("null", Json(default(XahauRawJson)));
            Assert.Throws<JsonException>(() => new XahauRawJson("1 2"u8.ToArray()));
        }

        [TestMethod]
        public void TestUOptions_DefaultIsReadOnlyAndKnowsNothingOfXrpl()
        {
            Assert.IsTrue(XahauJsonOptions.Default.IsReadOnly);
            Assert.ThrowsExactly<InvalidOperationException>(() => XahauJsonOptions.Default.WriteIndented = true);
            Assert.IsTrue(XahauJsonOptions.CreateStrict(new List<string>()).IsReadOnly);
            Assert.IsFalse(typeof(XahauJsonOptions).Assembly.GetReferencedAssemblies().Any(name => name.Name == "Xrpl"));
        }

        [TestMethod]
        public void TestUOptions_StrictModeNamesEveryUnknownMemberWithItsPath()
        {
            string json = $$$"""
                {
                  "top": 1,
                  "Amount": {"currency":"USD","issuer":"{{{Issuer}}}","value":"1","inAmount":{"deep":1}},
                  "Delivered": {"currency":"USD","issuer":"{{{Issuer}}}","value":"1","inDelivered":1},
                  "Nested": {"Asset": {"currency":"XAH","inIssue":1}, "inNested": 1},
                  "Items": [ {}, {"inItem": [1]} ],
                  "Named": {"first": {"inNamed": 1}},
                  "Paths": [ [], [ {"currency":"XAH"}, {"currency":"XAH","type_hex":"10"} ] ],
                  "Raw": {"anything": 1},
                  "Element": {"anything": 1}
                }
                """;
            List<string> unknown = new();

            Holder holder = JsonSerializer.Deserialize<Holder>(json, XahauJsonOptions.CreateStrict(unknown))!;

            CollectionAssert.AreEquivalent(
                new[]
                {
                    "top", "Amount.inAmount", "Delivered.inDelivered", "Nested.Asset.inIssue", "Nested.inNested",
                    "Items[1].inItem", "Named.first.inNamed", "Paths[1][1].type_hex",
                },
                unknown,
                string.Join(' ', unknown));
            Assert.AreEqual(XahauAmount.Issued("USD", Issuer, "1"), holder.Amount);
            Assert.AreEqual(XahauIssue.Native, holder.Nested!.Asset);
            Assert.AreEqual(2, holder.Paths![1].Count);
        }

        [TestMethod]
        public void TestUOptions_StrictModeSeesTheElementsOfAList()
        {
            List<string> unknown = new();

            JsonSerializer.Deserialize<List<Entry>>("""[{},{"Asset":null,"other":1}]""", XahauJsonOptions.CreateStrict(unknown));

            CollectionAssert.AreEqual(new[] { "[1].other" }, unknown);
        }

        [TestMethod]
        public void TestUOptions_StrictModeStillRefusesContradictions()
            => Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<Holder>(
                """{"Amount":{"currency":"XAH","value":"1"}}""", XahauJsonOptions.CreateStrict(new List<string>())));

        [TestMethod]
        public void TestUOptions_DefaultIgnoresAnUnknownMemberOfAnObjectThatIsNotAValue()
            => Assert.IsNull(Read<Holder>("""{"top":1}""").Amount);

        /// <summary>Every amount and path set of the vectors, found by the type of its field, reads and writes back.</summary>
        [TestMethod]
        public void TestUVectors_EveryValueReadsAndWritesBackTheSameJson()
        {
            ProtocolDefinitions definitions = XahauProtocol.Definitions;
            Dictionary<string, int> found = new() { ["Amount"] = 0, ["PathSet"] = 0, ["Issue"] = 0, ["delivered_amount"] = 0 };
            List<string> failures = new();

            void Check<T>(string kind, string where, JsonNode node)
            {
                found[kind]++;
                try
                {
                    string written = Json(Read<T>(node.ToJsonString()));
                    if (!JsonNode.DeepEquals(node, JsonNode.Parse(written)))
                        failures.Add($"{where}: {node.ToJsonString()} was written as {written}");
                }
                catch (Exception e)
                {
                    failures.Add($"{where}: {node.ToJsonString()}: {e.Message}");
                }
            }

            void Walk(JsonNode? node, string where)
            {
                if (node is JsonArray array)
                {
                    foreach (JsonNode? element in array)
                        Walk(element, where);
                }
                if (node is not JsonObject members)
                    return;
                foreach ((string name, JsonNode? value) in members)
                {
                    FieldType? type = definitions.TryGetField(name, out Field field) ? field.Type : null;
                    if (type == FieldType.Amount)
                        Check<XahauAmount>("Amount", where, value!);
                    else if (type == FieldType.PathSet)
                        Check<List<List<XahauPathStep>>>("PathSet", where, value!);
                    else if (type == FieldType.Issue)
                        Check<XahauIssue>("Issue", where, value!);
                    else if (name == "delivered_amount")
                        Check<XahauDeliveredAmount>("delivered_amount", where, value!);
                    else
                        Walk(value, where);
                }
            }

            foreach (string kind in new[] { "tx", "meta", "entry" })
            {
                string path = Path.Combine(AppContext.BaseDirectory, "Vectors", kind + ".json");
                foreach (JsonNode? vector in JsonNode.Parse(File.ReadAllText(path))!.AsArray())
                    Walk(vector!["json"], $"{kind} {vector["hash"]}");
            }

            Assert.AreEqual(0, failures.Count, $"{failures.Count} fail:\n{string.Join('\n', failures.Take(30))}");
            // No vector holds an Issue field, so those are covered by hand above.
            Assert.AreEqual(1648, found["Amount"]);
            Assert.AreEqual(3, found["PathSet"]);
            Assert.AreEqual(0, found["Issue"]);
            Assert.AreEqual(14, found["delivered_amount"]);
        }
    }
}
