using System.Globalization;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec.Types;

namespace Xrpl.BinaryCodec.Tests
{
    /// <summary>The bytes and the JSON are the same wherever the program runs. Some cultures have another minus sign.</summary>
    [TestClass]
    public class TestUCulture
    {
        private CultureInfo _before = CultureInfo.InvariantCulture;

        [TestInitialize]
        public void UseTheSignOfArabic()
        {
            _before = CultureInfo.CurrentCulture;
            // This project runs without culture data. Xahau.Tests has the test in the real culture.
            CultureInfo culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.NumberFormat.NegativeSign = "\u061C-";
            CultureInfo.CurrentCulture = culture;
        }

        [TestCleanup]
        public void Restore() => CultureInfo.CurrentCulture = _before;

        private static JsonObject Limit(string value) => new JsonObject
        {
            ["LimitAmount"] = new JsonObject
            {
                ["currency"] = "USD",
                ["issuer"] = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh",
                ["value"] = value,
            },
        };

        [TestMethod]
        [DataRow("15e-1", "1.5")]
        [DataRow("-25E-3", "-0.025")]
        [DataRow("2e+3", "2000")]
        public void TestUExponent_IsReadAsEverywhere(string value, string plain)
        {
            string blob = XrplBinaryCodec.Encode(Limit(value));

            Assert.AreEqual(XrplBinaryCodec.Encode(Limit(plain)), blob);
            Assert.AreEqual(plain, XrplBinaryCodec.Decode(blob)["LimitAmount"]["value"].GetValue<string>());
        }

        [TestMethod]
        public void TestUExponent_OfTheHelpersToo()
        {
            Assert.AreEqual(-1, "15e-1".Exponent());
            Assert.AreEqual(-1, "15e-1".NumFuncAll().Exponent);
        }

        [TestMethod]
        public void TestUNegativeIntegers_AreWrittenAndReadAsEverywhere()
        {
            Assert.AreEqual("-7", new Int32Type(-7).ToString());
            Assert.AreEqual("-7", new Int64Type(-7).ToString());
            Assert.AreEqual("-7", new Int64Type(-7).ToJson().GetValue<string>());
            Assert.AreEqual(-7L, Int64Type.FromJson(JsonValue.Create("-7")).Value);
        }
    }
}
