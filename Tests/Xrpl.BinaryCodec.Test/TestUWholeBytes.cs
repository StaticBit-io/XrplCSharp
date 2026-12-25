using System;
using System.IO;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec;

namespace XrplTests.BinaryCodecLib
{
    /// <summary>
    /// Bytes that are not exactly one object. The codec of a parsed set refuses them; the one of the XRP Ledger reads them
    /// as it always did.
    /// </summary>
    [TestClass]
    public class TestUWholeBytes
    {
        private const string Hash = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        private const string NativeStep = "100000000000000000000000000000000000000000";

        private static readonly ProtocolCodec Parsed = new ProtocolCodec(ProtocolDefinitions.Parse(
            File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "XahauDefinitions.json")),
            new ProtocolRules("XAH", new[] { "MaximumAmount" }, namedPermissions: false)));

        [TestMethod]
        [DataRow("F9EA7D01AB", "Memos[0].Memo")]
        [DataRow("F9EA7D01ABE1", "Memos")]
        [DataRow("F9", "Memos")]
        [DataRow("2400000007E1", "outermost")]
        [DataRow("2400000007E12200000000", "outermost")]
        [DataRow("24000000072400000008", "Sequence")]
        [DataRow("240000000722000000002400000008", "Sequence")]
        [DataRow("F9EA7D01ABE1EA7D01AB7D01CDE1F1", "Memos[1].Memo.MemoData")]
        [DataRow("2400000007F1", "outermost")]
        [DataRow("F9EA7D01ABF1E1F1", "Memos[0].Memo")]
        [DataRow("F9E1F1", "Memos[0]")]
        [DataRow("0112" + NativeStep, "Paths")]
        [DataRow("031321" + Hash + "E1", "Amendments")]
        public void TestUParsedSet_RefusesBytesThatAreNotOneObject(string blob, string place)
        {
            BinaryCodecException error = Assert.ThrowsExactly<BinaryCodecException>(() => Parsed.Decode(blob));

            StringAssert.Contains(error.Message, place);
        }

        private const string UsdOfOne = "0000000000000000000000005553440000000000" + "B5F762798A53D543A014CAF8B297CFF8F2F937E8";

        /// <summary><c>STAmount.cpp:112-183</c>: each value has one form.</summary>
        [TestMethod]
        [DataRow("63C000000000000000" + UsdOfOne)]
        [DataRow("638000000000000001" + UsdOfOne)]
        [DataRow("63D4C0000000000001" + UsdOfOne)]
        [DataRow("639000000000000000" + UsdOfOne)]
        [DataRow("610000000000000000")]
        public void TestUParsedSet_RefusesAnotherFormOfAnAmount(string blob)
            => Assert.ThrowsExactly<BinaryCodecException>(() => Parsed.Decode(blob));

        [TestMethod]
        [DataRow("638000000000000000" + UsdOfOne, "0")]
        [DataRow("63D4838D7EA4C68000" + UsdOfOne, "1")]
        [DataRow("6394838D7EA4C68000" + UsdOfOne, "-1")]
        public void TestUParsedSet_ReadsTheOneForm(string blob, string value)
        {
            Assert.AreEqual(value, Parsed.Decode(blob)["LimitAmount"]["value"].GetValue<string>());
            Assert.AreEqual("0", Parsed.Decode("614000000000000000")["Amount"].GetValue<string>());
            // The XRP Ledger's side reads the others as it did.
            Assert.AreEqual(
                "0",
                new ProtocolCodec(ProtocolDefinitions.Xrpl).Decode("63C000000000000000" + UsdOfOne)["LimitAmount"]["value"]
                    .GetValue<string>());
        }

        /// <summary>What commit caf0e341 gave, before parsed sets became stricter.</summary>
        [TestMethod]
        [DataRow("F9EA7D01AB", """{"Memos":[{"Memo":{"MemoData":"AB"}}]}""")]
        [DataRow("F9EA7D01ABE1", """{"Memos":[{"Memo":{"MemoData":"AB"}}]}""")]
        [DataRow("F9", """{"Memos":[]}""")]
        [DataRow("2400000007E1", """{"Sequence":7}""")]
        [DataRow("2400000007E12200000000", """{"Sequence":7}""")]
        [DataRow("24000000072400000008", """{"Sequence":8}""")]
        [DataRow("F9EA7D01ABE1EA7D01AB7D01CDE1F1", """{"Memos":[{"Memo":{"MemoData":"AB"}},{"Memo":{"MemoData":"CD"}}]}""")]
        [DataRow("2400000007F1", """{"Sequence":7,"ArrayEndMarker":[]}""")]
        [DataRow("F9E1F1", """{"Memos":[{"ObjectEndMarker":{"ArrayEndMarker":[]}}]}""")]
        [DataRow("0112" + NativeStep, """{"Paths":[[{"type":16,"currency":"XRP"}]]}""")]
        [DataRow("031321" + Hash + "E1", "{\"Amendments\":[\"" + Hash + "\"]}")]
        public void TestUXrpl_ReadsThemAsBefore(string blob, string json)
        {
            Assert.AreEqual(json, XrplBinaryCodec.Decode(blob).ToJsonString());
            Assert.AreEqual(json, new ProtocolCodec(ProtocolDefinitions.Xrpl).Decode(blob).ToJsonString());
        }

        [TestMethod]
        public void TestUParsedSet_ReadsWhatTheNodeReads()
        {
            // The node takes fields in any order (STObject::set) and writes them sorted.
            Assert.AreEqual("""{"Flags":0,"Sequence":7}""", Parsed.Decode("24000000072200000000").ToJsonString());
            // More drops than exist: read, although it cannot be written.
            Assert.AreEqual("""{"Amount":"200000000000000000"}""", Parsed.Decode("6142C68AF0BB140000").ToJsonString());
            // An empty array, object and vector, and nothing at all.
            Assert.AreEqual("""{"Memos":[]}""", Parsed.Decode("F9F1").ToJsonString());
            Assert.AreEqual("""{"Memos":[{"Memo":{}}]}""", Parsed.Decode("F9EAE1F1").ToJsonString());
            Assert.AreEqual("""{"Amendments":[]}""", Parsed.Decode("031300").ToJsonString());
            Assert.AreEqual("{}", Parsed.Decode("").ToJsonString());
            // The same field in two objects is not there twice.
            Assert.AreEqual(2, Parsed.Decode("F9EA7D01ABE1EA7D01ABE1F1")["Memos"]!.AsArray().Count);
        }
    }
}
