using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Protocol;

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
        [DataRow("""{"currency":"USD","issuer":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh","value":"1","extra":1}""", "extra")]
        [DataRow("""{"mpt_issuance_id":"00000001B5F762798A53D543A014CAF8B297CFF8F2F937E8","value":"1"}""", "mpt_issuance_id")]
        [DataRow("""{"currency":"USD","currency":"EUR","issuer":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh","value":"1"}""", "currency")]
        [DataRow("1000000", "string")]
        [DataRow("\"1.0\"", "drops")]
        [DataRow("\"1e3\"", "drops")]
        [DataRow("\"+1\"", "drops")]
        [DataRow("\"\"", "drops")]
        [DataRow("\"unavailable\"", "drops")]
        [DataRow("\"100000000000000001\"", "drops")]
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

            Assert.AreEqual(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), number);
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
        [DataRow("""{"currency":"XAH","value":"1"}""", "value")]
        [DataRow("""{"mpt_issuance_id":"00000001B5F762798A53D543A014CAF8B297CFF8F2F937E8"}""", "mpt_issuance_id")]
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
            Assert.AreEqual(0x31, XahauPathStep.Create(Other, "USD", Issuer).Type);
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
            Assert.AreNotEqual(built, XahauPathStep.Create(Issuer, "XRP", null));
        }

        [TestMethod]
        [DataRow("""{}""", "at least one")]
        [DataRow("""{"type":0}""", "at least one")]
        [DataRow("""{"currency":"XAH","issuer":"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh"}""", "XAH")]
        [DataRow("""{"currency":""}""", "currency")]
        [DataRow("""{"account":""}""", "address")]
        [DataRow("""{"issuer":"rrrrrrrrrrrrrrrrrrrrrhoLvTp"}""", "zero account")]
        [DataRow("""{"currency":"XAH","type":48}""", "type")]
        [DataRow("""{"currency":"XAH","type_hex":"0000000000000010"}""", "type_hex")]
        [DataRow("""{"mpt_issuance_id":"00000001B5F762798A53D543A014CAF8B297CFF8F2F937E8"}""", "mpt_issuance_id")]
        public void TestUPathStep_RefusesWhatItCannotMean(string json, string inMessage)
        {
            JsonException error = Assert.ThrowsExactly<JsonException>(() => Read<XahauPathStep>(json));

            StringAssert.Contains(error.Message, inMessage);
        }

        [TestMethod]
        public void TestUCurrency_NativeCodeAtTheIsoPositionIsAToken()
        {
            XahauAmount amount = XahauAmount.Issued(IsoXah, Issuer, "1");

            Assert.IsFalse(amount.IsNative);
            Assert.AreEqual(IsoXah, amount.Currency);
            StringAssert.EndsWith(ThroughCodec("Amount", amount), IsoXah + IssuerHex);
            Assert.AreNotEqual(XahauIssue.Native, XahauIssue.Issued(IsoXah, Issuer));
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
            Assert.ThrowsExactly<JsonException>(() => new XahauRawJson("1 2"u8.ToArray()));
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
            Assert.AreEqual(1636, found["Amount"]);
            Assert.AreEqual(3, found["PathSet"]);
            Assert.AreEqual(0, found["Issue"]);
            Assert.AreEqual(14, found["delivered_amount"]);
        }
    }
}
