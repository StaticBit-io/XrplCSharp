using System;
using System.Text.Json;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Amounts;
using Xrpl.BinaryCodec.Numbers;
using Xrpl.Client.Exceptions;
using Xrpl.Client.Json;
using Xrpl.Models.Common;
using Xrpl.Utils;

namespace XrplTests.Xrpl.Utils
{
    /// <summary>
    /// <see cref="XrpConversion.ToDrops(decimal)"/> with and without rounding, and the
    /// <see cref="Currency"/> factories (issue #361).
    /// </summary>
    [TestClass]
    public class TestUXrpAmountFactories
    {
        private const string Issuer = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

        [TestMethod]
        [DataRow("0", 0UL)]
        [DataRow("0.000001", 1UL)]
        [DataRow("1.5", 1_500_000UL)]
        [DataRow("12.345678", 12_345_678UL)]
        [DataRow("100000000000", 100_000_000_000_000_000UL)]
        public void ToDrops_WholeDrops(string xrp, ulong drops)
        {
            decimal value = decimal.Parse(xrp, System.Globalization.CultureInfo.InvariantCulture);
            Assert.AreEqual(drops, XrpConversion.ToDrops(value));
            foreach (NumberRounding rounding in Enum.GetValues<NumberRounding>())
                Assert.AreEqual(drops, XrpConversion.ToDrops(value, rounding));
        }

        [TestMethod]
        public void ToDrops_FractionOfADrop_ThrowsWithoutRounding()
        {
            ValidationException error = Helper.ThrowsException<ValidationException>(() => XrpConversion.ToDrops(0.0000015m));
            StringAssert.Contains(error.Message, "not a whole number of drops");
        }

        [TestMethod]
        [DataRow("0.0000015", NumberRounding.Downward, 1UL)]
        [DataRow("0.0000015", NumberRounding.TowardsZero, 1UL)]
        [DataRow("0.0000015", NumberRounding.Upward, 2UL)]
        [DataRow("0.0000015", NumberRounding.ToNearest, 2UL)]
        [DataRow("0.0000025", NumberRounding.ToNearest, 2UL)]
        [DataRow("0.0000026", NumberRounding.ToNearest, 3UL)]
        [DataRow("0.0000000001", NumberRounding.Upward, 1UL)]
        [DataRow("0.0000000001", NumberRounding.Downward, 0UL)]
        [DataRow("0.9999999", NumberRounding.Downward, 999_999UL)]
        [DataRow("0.9999999", NumberRounding.Upward, 1_000_000UL)]
        public void ToDrops_FractionOfADrop_IsRounded(string xrp, NumberRounding rounding, ulong drops)
        {
            decimal value = decimal.Parse(xrp, System.Globalization.CultureInfo.InvariantCulture);
            Assert.AreEqual(drops, XrpConversion.ToDrops(value, rounding));
        }

        [TestMethod]
        public void ToDrops_PriceTimesVolume_RoundsInTheDirectionAsked()
        {
            decimal xrp = 0.123456789m * 3m;

            Helper.ThrowsException<ValidationException>(() => XrpConversion.ToDrops(xrp));
            Assert.AreEqual(370_370UL, XrpConversion.ToDrops(xrp, NumberRounding.Downward));
            Assert.AreEqual(370_371UL, XrpConversion.ToDrops(xrp, NumberRounding.Upward));
        }

        [TestMethod]
        public void ToDrops_OutOfRange_Throws()
        {
            Helper.ThrowsException<ValidationException>(() => XrpConversion.ToDrops(-0.000001m));
            Helper.ThrowsException<ValidationException>(() => XrpConversion.ToDrops(-1m, NumberRounding.Upward));
            Helper.ThrowsException<ValidationException>(() => XrpConversion.ToDrops(100_000_000_000.000001m));
            Helper.ThrowsException<ValidationException>(() => XrpConversion.ToDrops(100_000_000_000.0000001m, NumberRounding.Downward));

            // Refused before the multiplication by 10^6, which would overflow.
            Helper.ThrowsException<ValidationException>(() => XrpConversion.ToDrops(decimal.MaxValue));
            Helper.ThrowsException<ValidationException>(() => XrpConversion.ToDrops(decimal.MaxValue, NumberRounding.Downward));
        }

        [TestMethod]
        public void ToDrops_UnknownRounding_Throws()
        {
            Helper.ThrowsException<ArgumentOutOfRangeException>(() => XrpConversion.ToDrops(1m, (NumberRounding)99));
        }

        [TestMethod]
        public void FromXrp_IsDropsWithTheXrpCode()
        {
            Currency amount = Currency.FromXrp(1.5m);

            Assert.AreEqual("1500000", amount.Value);
            Assert.AreEqual("XRP", amount.CurrencyCode);
            Assert.IsNull(amount.Issuer);
            Assert.IsTrue(amount.IsXrp());
            Assert.AreEqual(1.5m, amount.ValueAsXrp);
            Assert.AreEqual("\"1500000\"", JsonSerializer.Serialize(amount, XrplJsonOptions.Default));
        }

        [TestMethod]
        public void FromXrp_Rounding()
        {
            Helper.ThrowsException<ValidationException>(() => Currency.FromXrp(0.0000015m));
            Assert.AreEqual("1", Currency.FromXrp(0.0000015m, NumberRounding.Downward).Value);
            Assert.AreEqual("2", Currency.FromXrp(0.0000015m, NumberRounding.Upward).Value);
        }

        [TestMethod]
        public void FromDrops_Range()
        {
            Assert.AreEqual("0", Currency.FromDrops(0).Value);
            Assert.AreEqual("100000000000000000", Currency.FromDrops(XrplAmount.MaxDrops).Value);
            Helper.ThrowsException<ValidationException>(() => Currency.FromDrops(XrplAmount.MaxDrops + 1));
        }

        [TestMethod]
        public void FromIssued_StandardCode()
        {
            Currency amount = Currency.FromIssued("USD", Issuer, 1.50m);

            Assert.AreEqual("USD", amount.CurrencyCode);
            Assert.AreEqual(Issuer, amount.Issuer);
            Assert.AreEqual("1.5", amount.Value);
            Assert.IsFalse(amount.IsXrp());

            string json = JsonSerializer.Serialize(amount, XrplJsonOptions.Default);
            StringAssert.Contains(json, "\"currency\":\"USD\"");
            StringAssert.Contains(json, $"\"issuer\":\"{Issuer}\"");
            StringAssert.Contains(json, "\"value\":\"1.5\"");
        }

        [TestMethod]
        public void FromIssued_NameIsEncodedToHex()
        {
            Currency amount = Currency.FromIssued("RLUSD", Issuer, 10m);

            Assert.AreEqual("524C555344000000000000000000000000000000", amount.CurrencyCode);
            Assert.AreEqual("10", amount.Value);
        }

        [TestMethod]
        public void FromIssued_RoundsToSixteenDigits_LikeRippled()
        {
            Currency amount = Currency.FromIssued("USD", Issuer, 1.2345678901234567890123456789m);

            Assert.AreEqual("1.234567890123457", amount.Value);
            Assert.AreEqual(XrplAmount.FromCurrency(amount), XrplAmount.Parse(XrplAmount.AssetOf(amount), "1.2345678901234567890123456789"));
        }

        [TestMethod]
        public void FromIssued_SignAndZero()
        {
            Assert.AreEqual("-2.5", Currency.FromIssued("USD", Issuer, -2.5m).Value);
            Assert.AreEqual("0", Currency.FromIssued("USD", Issuer, 0m).Value);

            // rippled writes an exponent below -25 in scientific notation.
            Currency tiny = Currency.FromIssued("USD", Issuer, 0.0000000000000000000000000001m);
            Assert.AreEqual("1000000000000000e-43", tiny.Value);
        }

        [TestMethod]
        public void FromIssued_RefusesXrpAndBadIssuer()
        {
            Helper.ThrowsException<ValidationException>(() => Currency.FromIssued("XRP", Issuer, 1m));
            Helper.ThrowsException<ValidationException>(() => Currency.FromIssued("0000000000000000000000000000000000000000", Issuer, 1m));
            Helper.ThrowsException<ValidationException>(() => Currency.FromIssued("U-D", Issuer, 1m));
            Helper.ThrowsException<ValidationException>(() => Currency.FromIssued("USD", null, 1m));
            Helper.ThrowsException<ValidationException>(() => Currency.FromIssued("USD", "not-an-address", 1m));
            Helper.ThrowsException<ValidationException>(() => Currency.FromIssued("USD", "X7AcgcsBL6XDcUb289X4mJ8djcdyKaB5hJDWMArnXr61cqZ", 1m));
        }
    }
}
