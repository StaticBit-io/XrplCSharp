using System;
using System.Globalization;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.BinaryCodec;
using Xrpl.Core;

namespace Xahau.Tests
{
    /// <summary>
    /// The shared packages in real cultures. The test projects of those packages run without culture data, so it stands here.
    /// </summary>
    [TestClass]
    public class TestUCulture
    {
        private const string Phrase = "CAB BETH HANK BIRD MEND SIGN GILD ANY KERN HYDE CHAT STUB";

        [TestMethod]
        [DataRow("15e-1", "1.5")]
        [DataRow("-25E-3", "-0.025")]
        public void TestUExponent_IsReadInArabicAsEverywhere(string value, string plain) => In("ar-SA", () =>
        {
            Assert.AreNotEqual("-", CultureInfo.CurrentCulture.NumberFormat.NegativeSign);

            string blob = XrplBinaryCodec.Encode(Limit(value));

            Assert.AreEqual(XrplBinaryCodec.Encode(Limit(plain)), blob);
            Assert.AreEqual(plain, XrplBinaryCodec.Decode(blob)["LimitAmount"]!["value"]!.GetValue<string>());
        });

        /// <summary>In Turkish the capital of i is another letter than I.</summary>
        [TestMethod]
        public void TestUWords_AreFoundInTurkishAsEverywhere() => In("tr-TR", () =>
        {
            using LedgerKey upper = LedgerKey.FromMnemonic(Phrase, encoding: "rfc1751");
            using LedgerKey lower = LedgerKey.FromMnemonic(Phrase.ToLowerInvariant(), encoding: "rfc1751");

            Assert.AreEqual(upper.PublicKey, lower.PublicKey);
        });

        private static JsonObject Limit(string value) => new()
        {
            ["LimitAmount"] = new JsonObject
            {
                ["currency"] = "USD", ["issuer"] = WalletTransactions.Genesis, ["value"] = value,
            },
        };

        private static void In(string culture, Action test)
        {
            CultureInfo before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                test();
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }
    }
}
