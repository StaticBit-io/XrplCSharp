using System;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Client.Exceptions;
using Xrpl.Utils;
using Xrpl.Utils.Hashes;

namespace XrplTests.Xrpl.Utils
{
    /// <summary>
    /// Currency code rules of rippled's <c>toCurrency</c> / <c>to_string(Currency)</c> and the
    /// xrpl.org currency-format page (issue #360).
    /// </summary>
    [TestClass]
    public class TestUCurrencyCodec
    {
        private const string NativeHex = "0000000000000000000000000000000000000000";
        private const string StandardXrpHex = "0000000000000000000000005852500000000000";
        private const string StandardUsdHex = "0000000000000000000000005553440000000000";

        [TestMethod]
        [DataRow("USD")]
        [DataRow("usd")]
        [DataRow("xrp")]
        [DataRow("Xrp")]
        [DataRow("$*&")]
        [DataRow("<|>")]
        [DataRow("{}!")]
        public void TryEncode_StandardCode_IsReturnedAsIs(string code)
        {
            Assert.IsTrue(CurrencyCodec.TryEncode(code, out string wire, out string error), error);
            Assert.AreEqual(code, wire);
            Assert.IsNull(error);
            Assert.IsTrue(CurrencyCodec.IsValidWire(wire));
        }

        [TestMethod]
        [DataRow("US ")]
        [DataRow(" US")]
        [DataRow("U-D")]
        [DataRow("U.D")]
        [DataRow("UÉD")]
        [DataRow("U\0D")]
        public void TryEncode_StandardCode_OutsideTheIsoSet_IsRefused(string code)
        {
            Assert.IsFalse(CurrencyCodec.TryEncode(code, out string wire, out string error));
            Assert.IsNull(wire);
            StringAssert.Contains(error, "three-character");
            Assert.IsFalse(CurrencyCodec.IsValidWire(code));
        }

        [TestMethod]
        public void TryEncode_Xrp_IsRefusedForAToken()
        {
            Assert.IsFalse(CurrencyCodec.TryEncode("XRP", out _, out string error));
            StringAssert.Contains(error, "reserved for native XRP");
            Assert.IsFalse(CurrencyCodec.IsValidWire("XRP"));
        }

        [TestMethod]
        public void TryEncode_HexCode_IsUpperCased()
        {
            Assert.IsTrue(CurrencyCodec.TryEncode("524c555344000000000000000000000000000000", out string wire, out _));
            Assert.AreEqual("524C555344000000000000000000000000000000", wire);
            Assert.IsTrue(CurrencyCodec.IsValidWire("524c555344000000000000000000000000000000"));
        }

        [TestMethod]
        [DataRow(NativeHex, "all zeroes")]
        [DataRow(StandardXrpHex, "always refuses")]
        public void TryEncode_ReservedHex_IsRefused(string code, string reason)
        {
            Assert.IsFalse(CurrencyCodec.TryEncode(code, out _, out string error));
            StringAssert.Contains(error, reason);
            Assert.IsFalse(CurrencyCodec.IsValidWire(code));
            Assert.IsFalse(CurrencyCodec.IsValidWire(code.ToLowerInvariant()));
        }

        [TestMethod]
        public void TryEncode_HexCode_StartingWithZeroByte_IsAccepted()
        {
            // The protocol allows a nonstandard code that begins with 0x00 (xrpl.org: "SHOULD NOT",
            // rippled parses any 160 bits).
            Assert.IsTrue(CurrencyCodec.TryEncode("00FF000000000000000000000000000000000001", out string wire, out _));
            Assert.AreEqual("00FF000000000000000000000000000000000001", wire);
        }

        [TestMethod]
        [DataRow(StandardUsdHex, "USD")]
        [DataRow("0000000000000000000000005553440000000000", "USD")]
        [DataRow("000000000000000000000000757364000000000a", "000000000000000000000000757364000000000A")]
        [DataRow("0000000000000000000000007573640000000000", "usd")]
        [DataRow("0000000000000000000000003F53440000000000", "?SD")]
        public void TryEncode_StandardFormatHex_IsItsThreeCharacters(string hex, string expected)
        {
            // rippled writes a standard-format currency as its three characters; returning the hex
            // would give one currency two wire codes that asset comparisons treat as different.
            Assert.IsTrue(CurrencyCodec.TryEncode(hex, out string wire, out string error), error);
            Assert.AreEqual(expected, wire);
            Assert.AreEqual(expected, CurrencyCodec.Encode(hex.ToLowerInvariant()));
        }

        [TestMethod]
        [DataRow("0000000000000000000000002D2D2D0000000000")]
        [DataRow("000000000000000000000000FF53440000000000")]
        [DataRow("000000000000000000000000D553440000000000")]
        [DataRow("0000000000000000000000005500440000000000")]
        public void TryEncode_StandardLayoutOutsideTheIsoSet_StaysHex(string hex)
        {
            Assert.IsTrue(CurrencyCodec.TryEncode(hex, out string wire, out _));
            Assert.AreEqual(hex, wire);
        }

        [TestMethod]
        public void Encode_GivesOneCurrencyOneWireCode()
        {
            Assert.IsTrue(global::Xrpl.Models.Common.AssetIdentity.CurrencyEquals(
                CurrencyCodec.Encode(StandardUsdHex),
                CurrencyCodec.Encode("USD")));
        }

        [TestMethod]
        [DataRow("RLUSD", "524C555344000000000000000000000000000000")]
        [DataRow("Bitcoin", "426974636F696E00000000000000000000000000")]
        [DataRow("BT", "4254000000000000000000000000000000000000")]
        [DataRow("A", "4100000000000000000000000000000000000000")]
        [DataRow("XRP2", "5852503200000000000000000000000000000000")]
        [DataRow("My Token", "4D7920546F6B656E000000000000000000000000")]
        [DataRow("ABCDEFGHIJKLMNOPQRST", "4142434445464748494A4B4C4D4E4F5051525354")]
        public void TryEncode_Name_IsPaddedHex(string name, string expected)
        {
            Assert.IsTrue(CurrencyCodec.TryEncode(name, out string wire, out string error), error);
            Assert.AreEqual(expected, wire);
            Assert.AreEqual(expected, CurrencyCodec.Encode(name));
        }

        [TestMethod]
        [DataRow("ABCDEFGHIJKLMNOPQRSTU", "at most 20")]
        [DataRow("4142434445464748494A4B4C4D4E4F505152535", "at most 20")]
        [DataRow("4142434445464748494A4B4C4D4E4F50515253ZZ", "at most 20")]
        [DataRow("Bitcöin", "printable ASCII")]
        [DataRow("Bit\tcoin", "printable ASCII")]
        [DataRow("Bit\u007Fcoin", "printable ASCII")]
        [DataRow("\U0001F600\U0001F600", "printable ASCII")]
        [DataRow(" RLUSD", "start or end with a space")]
        [DataRow("RLUSD ", "start or end with a space")]
        [DataRow("", "empty")]
        public void TryEncode_InvalidName_IsRefused(string code, string reason)
        {
            Assert.IsFalse(CurrencyCodec.TryEncode(code, out string wire, out string error));
            Assert.IsNull(wire);
            StringAssert.Contains(error, reason);
            ValidationException thrown = Helper.ThrowsException<ValidationException>(() => CurrencyCodec.Encode(code));
            Assert.AreEqual(error, thrown.Message);
        }

        [TestMethod]
        public void TryEncode_Null_IsRefused()
        {
            Assert.IsFalse(CurrencyCodec.TryEncode(null, out _, out string error));
            StringAssert.Contains(error, "null");
            Assert.IsFalse(CurrencyCodec.IsValidWire(null));
        }

        [TestMethod]
        public void Errors_NameTheCodePoint_NotTheCharacter()
        {
            Assert.IsFalse(CurrencyCodec.TryEncode("AB\u001BC", out _, out string error));
            StringAssert.Contains(error, "U+001B");
            Assert.IsFalse(error.Contains('\u001B'));
        }

        [TestMethod]
        [DataRow("USD", "USD")]
        [DataRow("xrp", "xrp")]
        [DataRow(NativeHex, "XRP")]
        [DataRow(StandardUsdHex, "USD")]
        [DataRow(StandardXrpHex, StandardXrpHex)]
        [DataRow("0000000000000000000000002D2D2D0000000000", "0000000000000000000000002D2D2D0000000000")]
        [DataRow("000000000000000000000000FF53440000000000", "000000000000000000000000FF53440000000000")]
        [DataRow("000000000000000000000000D553440000000000", "000000000000000000000000D553440000000000")]
        [DataRow("0000000000000000000000003F53440000000000", "?SD")]
        [DataRow("524C555344000000000000000000000000000000", "RLUSD")]
        [DataRow("524c555344000000000000000000000000000000", "RLUSD")]
        [DataRow("4254000000000000000000000000000000000000", "BT")]
        [DataRow("4142434445464748494A4B4C4D4E4F5051525354", "ABCDEFGHIJKLMNOPQRST")]
        public void ToDisplay_ReadsLikeRippled(string wire, string expected)
        {
            Assert.AreEqual(expected, CurrencyCodec.ToDisplay(wire));
        }

        [TestMethod]
        // Three letters at byte 0: shown as text it would read as the standard code USD.
        [DataRow("5553440000000000000000000000000000000000")]
        // A zero byte inside the text.
        [DataRow("4142004300000000000000000000000000000000")]
        // Non-printable and non-ASCII bytes.
        [DataRow("41421B4300000000000000000000000000000000")]
        [DataRow("C3A9000000000000000000000000000000000000")]
        // Spaces at either end would make a lookalike of a shorter name.
        [DataRow("2055534400000000000000000000000000000000")]
        [DataRow("5553442000000000000000000000000000000000")]
        // Legacy prefixes: demurrage, XLS-16d, AMM LP token.
        [DataRow("015841551A748AD2C1F76FF6ECB0CCCD00000000")]
        [DataRow("02000000000000004D79546F6B656E0000000000")]
        [DataRow("03B5E2A6F7A38E6F4E0E5D1B2C3A4F5E6D7C8B9A")]
        public void ToDisplay_KeepsHex_WhenTextWouldMislead(string wire)
        {
            Assert.AreEqual(wire, CurrencyCodec.ToDisplay(wire));
        }

        [TestMethod]
        [DataRow("524C555344000000000000000000000000000000")]
        [DataRow("4254000000000000000000000000000000000000")]
        [DataRow("4142434445464748494A4B4C4D4E4F5051525354")]
        [DataRow("5553440000000000000000000000000000000000")]
        [DataRow("4D7920546F6B656E000000000000000000000000")]
        public void ToDisplay_OfANonstandardCode_EncodesBackToTheSameCode(string wire)
        {
            Assert.AreEqual(wire, CurrencyCodec.Encode(CurrencyCodec.ToDisplay(wire)));
        }

        [TestMethod]
        [DataRow("RLUSD")]
        [DataRow("USDX")]
        [DataRow("ab")]
        public void ToDisplay_ReversesEncode(string name)
        {
            Assert.AreEqual(name, CurrencyCodec.ToDisplay(CurrencyCodec.Encode(name)));
        }

        [TestMethod]
        public void ToDisplay_RefusesWhatIsNotAWireCode()
        {
            Helper.ThrowsException<ArgumentNullException>(() => CurrencyCodec.ToDisplay(null));
            Helper.ThrowsException<ArgumentException>(() => CurrencyCodec.ToDisplay("RLUSD"));
            Helper.ThrowsException<ArgumentException>(() => CurrencyCodec.ToDisplay("524C5553440000000000000000000000000000ZZ"));
        }

        [TestMethod]
        public void CurrencyToHex_AcceptsNativeXrp_ForCurrencyFields()
        {
            Assert.AreEqual("XRP", "XRP".CurrencyToHex());
            Assert.AreEqual(NativeHex, NativeHex.CurrencyToHex());
        }

        [TestMethod]
        public void CurrencyToHex_TrimsAndDelegates()
        {
            Assert.AreEqual("USD", " USD ".CurrencyToHex());
            Assert.AreEqual("524C555344000000000000000000000000000000", "RLUSD\n".CurrencyToHex());
            Assert.AreEqual("524C555344000000000000000000000000000000", "524c555344000000000000000000000000000000".CurrencyToHex());
        }

        [TestMethod]
        public void CurrencyToHex_RefusesWhatItUsedToPassThrough()
        {
            // Each of these was returned unchanged, or turned into all zeroes, before #360.
            Helper.ThrowsException<ValidationException>(() => "U-D".CurrencyToHex());
            Helper.ThrowsException<ValidationException>(() => "\u20ACUR".CurrencyToHex());
            Helper.ThrowsException<ValidationException>(() => "".CurrencyToHex());
            Helper.ThrowsException<ValidationException>(() => "   ".CurrencyToHex());
            Helper.ThrowsException<ValidationException>(() => "Bitcöin".CurrencyToHex());
            Helper.ThrowsException<ArgumentNullException>(() => ((string)null).CurrencyToHex());
        }

        [TestMethod]
        public void CurrencyToHex_AcceptsEveryHexCode_ForCurrencyFields()
        {
            // An Oracle's BaseAsset takes any 160 bits; only a token refuses the standard-format XRP.
            Assert.AreEqual(StandardXrpHex, StandardXrpHex.CurrencyToHex());
            Assert.IsFalse(CurrencyCodec.TryEncode(StandardXrpHex, out _, out _));
        }

        [TestMethod]
        public void CurrencyToHex_GivesAStandardFormatHexAsItsThreeCharacters()
        {
            Assert.AreEqual("USD", StandardUsdHex.CurrencyToHex());
        }

        [TestMethod]
        public void HashTrustline_ChecksAThreeCharacterCode()
        {
            const string Holder = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
            const string Issuer = "rMxCKbEDwqr76QuheSUMdEGf4B9xJ8m5De";

            // rippled refuses both in three-character form; both used to be hashed anyway: "U-D" as
            // is, "\u20ACUR" with the euro sign cut to the byte 0xAC, a currency nobody meant. The
            // bytes of "U-D" are still reachable as 40 hex digits, which are hashed as given.
            Helper.ThrowsException<ValidationException>(() => Hashes.HashTrustline(Holder, Issuer, "U-D"));
            Helper.ThrowsException<ValidationException>(() => Hashes.HashTrustline(Holder, Issuer, "\u20ACUR"));
            Assert.AreEqual(64, Hashes.HashTrustline(Holder, Issuer, "000000000000000000000000552D440000000000").Length);

            Assert.AreEqual(Hashes.HashTrustline(Holder, Issuer, "USD"), Hashes.HashTrustline(Holder, Issuer, StandardUsdHex));
            Assert.AreEqual(Hashes.HashTrustline(Holder, Issuer, "USD"), Hashes.HashTrustline(Holder, Issuer, " USD "));
            Helper.ThrowsException<ArgumentException>(() => Hashes.HashTrustline(Holder, Issuer, "XRP"));
            Helper.ThrowsException<ArgumentException>(() => Hashes.HashTrustline(Holder, Issuer, StandardXrpHex));
            Helper.ThrowsException<ArgumentException>(() => Hashes.HashTrustline(Holder, Issuer, StandardXrpHex.ToLowerInvariant()));
        }

        [TestMethod]
        public void CurrencyToHex_ThrowsAnXrplException_AsBefore()
        {
            // OracleCurrencyConverter and AggregatePriceAssetConverter catch XrplException.
            Helper.ThrowsException<XrplException>(() => "ABCDEFGHIJKLMNOPQRSTUVWXYZ".CurrencyToHex());
        }
    }
}
