using System;
using System.Numerics;
using System.Text;
using System.Linq;
using System.Globalization;
using Xrpl.Amounts;
using Xrpl.BinaryCodec.Numbers;
using Xrpl.Client.Exceptions;


// https://github.com/XRPLF/xrpl.js/blob/main/packages/xrpl/src/utils/xrpConversion.ts

namespace Xrpl.Utils
{
    public static partial class BigIntegerExtensions
    {
        // this have to be used for extend BigInteger
        public static String ToRadixString(this BigInteger value, int radix)
        {
            if (radix <= 1 || radix > 36)
                throw new ArgumentOutOfRangeException(nameof(radix));
            if (value == 0)
                return "0";

            bool negative = value < 0;

            if (negative)
                value = -value;

            StringBuilder sb = new StringBuilder();

            for (; value > 0; value /= radix)
            {
                int d = (int)(value % radix);

                sb.Append((char)(d < 10 ? '0' + d : 'A' - 10 + d));
            }

            return (negative ? "-" : "") + string.Concat(sb.ToString().Reverse());
        }
        // this have to be used for extend BigInteger
        public static String ToRadixString(this double value, int radix)
        {
            if (radix <= 1 || radix > 36)
                throw new ArgumentOutOfRangeException(nameof(radix));
            if (value == 0)
                return "0";

            bool negative = value < 0;

            if (negative)
                value = -value;

            StringBuilder sb = new StringBuilder();

            for (; value > 0; value /= radix)
            {
                int d = (int)(value % radix);

                sb.Append((char)(d < 10 ? '0' + d : 'A' - 10 + d));
            }

            return (negative ? "-" : "") + string.Concat(sb.ToString().Reverse());
        }
    }

    // XRP Conversion
    public static class XrpConversion
    {

        private static double DROPS_PER_XRP = 1000000.0;
        // One drop is 0.000001 XRP on every network; a seventh digit is a fraction of a drop.
        private static int MAX_FRACTION_LENGTH = 6;
        private static int BASE_TEN = 10;
        private static string SANITY_CHECK = "/ ^-?[0 - 9.] +$/u";

        /// <summary>
        /// Convert Drops to XRP.
        /// </summary>
        /// <param name="dropsToConvert"> Drops to convert to XRP. This can be a string, number, or BigNumber.</param>
        /// <returns>Amount in XRP.</returns>
        public static string DropsToXrp(double dropsToConvert)
        {
            return DropsToXrp(dropsToConvert.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Convert Drops to XRP.
        /// </summary>
        /// <param name="dropsToConvert"> Drops to convert to XRP. This can be a string, number, or BigNumber.</param>
        /// <returns>Amount in XRP.</returns>
        public static string DropsToXrp(string dropsToConvert)
        {
            /*
            * Converting to BigNumber and then back to string should remove any
            * decimal point followed by zeros, e.g. '1.00'.
            * Important: specify base BASE_10 to avoid exponential notation, e.g. '1e-7'.
            */
            string drops = BigInteger.Parse(dropsToConvert, NumberStyles.AllowLeadingSign
                    | (NumberStyles.AllowLeadingSign & NumberStyles.AllowDecimalPoint)
                    | (NumberStyles.AllowLeadingSign & NumberStyles.AllowExponent)
                    | (NumberStyles.AllowLeadingSign & NumberStyles.AllowExponent & NumberStyles.AllowDecimalPoint)
                    | (NumberStyles.AllowExponent & NumberStyles.AllowDecimalPoint)
                    | NumberStyles.AllowExponent
                    | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture).ToRadixString(BASE_TEN);
            // check that the value is valid and actually a number
            if (!(dropsToConvert is string) && drops != null)
            {
                throw new ValidationException($"dropsToXrp: invalid value '{dropsToConvert}', should be a BigNumber or string - encoded number.");
            }

            // drops are only whole units
            if (drops.Contains("."))
            {
                throw new ValidationException("dropsToXrp: value '${drops}' has too many decimal places.");
            }

            /*
             * This should never happen; the value has already been
             * validated above. This just ensures BigNumber did not do
             * something unexpected.
             */
            //if (!SANITY_CHECK.exec(drops))
            //{
            //    throw new ValidationException(
            //        "dropsToXrp: failed sanity check -" +
            //        " value '${drops}'," +
            //        " does not match(^-?[0 - 9] +$)."
            //    );
            //}

            // TODO: SHOULD BE BASE 10
            return ((decimal)BigInteger.Parse(dropsToConvert, NumberStyles.AllowLeadingSign
                                                              | (NumberStyles.AllowLeadingSign & NumberStyles.AllowDecimalPoint)
                                                              | (NumberStyles.AllowLeadingSign & NumberStyles.AllowExponent)
                                                              | (NumberStyles.AllowLeadingSign & NumberStyles.AllowExponent & NumberStyles.AllowDecimalPoint)
                                                              | (NumberStyles.AllowExponent & NumberStyles.AllowDecimalPoint)
                                                              | NumberStyles.AllowExponent
                                                              | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) / (decimal)new BigInteger(DROPS_PER_XRP)).ToString(CultureInfo.InvariantCulture);
            //return ((decimal)BigInteger.Parse(dropsToConvert, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) / (decimal)new BigInteger(DROPS_PER_XRP)).ToString("F"+BASE_TEN).TrimEnd('0');
        }

        /// <summary>
        /// Convert XRP to Drops.
        /// </summary>
        /// <param name="xrpToConvert"> XRP to convert to Drops. This can be a string, number, or BigNumber.</param>
        /// <returns>Amount in drops.</returns>
        public static string XrpToDrops(double xrpToConvert)
        {
            // Invariant: the string overload parses with InvariantCulture, so a current-culture
            // "1,5" would be rejected as malformed.
            return XrpToDrops(xrpToConvert.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Convert an amount in XRP to an amount in drops.
        /// </summary>
        /// <param name="xrpToConvert">Amount in XRP.</param>
        /// <returns>Amount in drops.</returns>
        public static string XrpToDrops(string xrpToConvert)
        {
            // Important: specify base BASE_TEN to avoid exponential notation, e.g. '1e-7'.
            // TODO: SHOULD BE BASE 10
            decimal xrpValue = decimal.Parse(xrpToConvert, NumberStyles.AllowLeadingSign
                                                     | (NumberStyles.AllowLeadingSign & NumberStyles.AllowDecimalPoint)
                                                     | (NumberStyles.AllowLeadingSign & NumberStyles.AllowExponent)
                                                     | (NumberStyles.AllowLeadingSign & NumberStyles.AllowExponent & NumberStyles.AllowDecimalPoint)
                                                     | (NumberStyles.AllowExponent & NumberStyles.AllowDecimalPoint)
                                                     | NumberStyles.AllowExponent
                                                     | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            string xrp = xrpValue.ToString(CultureInfo.InvariantCulture);
            // check that the value is valid and actually a number
            if (!(xrpToConvert is string) && xrp != null)
            {
                throw new ValidationException($"xrpToConvert: invalid value '{xrpToConvert}', should be a BigInteger or string - encoded number.");
            }

            // drops are only whole units

            string[] components = xrp.TrimEnd('0').Split('.');
            if (components.Length > 2)
            {
                throw new ValidationException("xrpToDrops: failed sanity check - value '${xrp}' has too many decimal points.");
            }
            string fraction = components.Length > 1 && components[1] != null ? components[1] : "0";
            if (fraction.Length > MAX_FRACTION_LENGTH)
            {
                throw new ValidationException($"xrpToDrops: value '{xrp}' has too many decimal places.");
            }
            decimal drops = xrpValue * (decimal)new BigInteger(DROPS_PER_XRP);
            // new BigInteger(decimal) truncates. The digit check above already rules out a
            // fractional drop, so this only guards against that check being loosened again: a
            // payment channel claim signed for less than the caller asked for is the failure.
            if (drops != decimal.Truncate(drops))
            {
                throw new ValidationException($"xrpToDrops: value '{xrp}' is not a whole number of drops.");
            }
            return new BigInteger(drops).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Converts an amount in XRP to drops; the amount must be a whole number of drops.
        /// </summary>
        /// <param name="xrp">The amount in XRP: 0 to 100 billion, at most six decimal places.</param>
        /// <returns>The amount in drops.</returns>
        /// <exception cref="ValidationException">The amount is negative, above 100 billion XRP, or a fraction of a drop.</exception>
        public static ulong ToDrops(decimal xrp)
        {
            decimal drops = ScaleToDrops(xrp);
            if (drops != decimal.Truncate(drops))
            {
                throw new ValidationException(
                    $"xrpToDrops: {xrp.ToString(CultureInfo.InvariantCulture)} XRP is not a whole number of drops; pass a NumberRounding to round it.");
            }

            return (ulong)drops;
        }

        /// <summary>
        /// Converts an amount in XRP to drops, rounding a fraction of a drop in <paramref name="rounding"/>.
        /// </summary>
        /// <param name="xrp">The amount in XRP: 0 to 100 billion.</param>
        /// <param name="rounding">
        /// <see cref="NumberRounding.Downward"/> or <see cref="NumberRounding.TowardsZero"/> drop the
        /// fraction, <see cref="NumberRounding.Upward"/> takes the next drop, and
        /// <see cref="NumberRounding.ToNearest"/> the nearest one, a tie going to the even drop.
        /// </param>
        /// <returns>The amount in drops.</returns>
        /// <exception cref="ValidationException">The amount is negative or above 100 billion XRP.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="rounding"/> is not a defined mode.</exception>
        public static ulong ToDrops(decimal xrp, NumberRounding rounding)
        {
            MidpointRounding mode = rounding switch
            {
                NumberRounding.ToNearest => MidpointRounding.ToEven,
                NumberRounding.TowardsZero => MidpointRounding.ToZero,
                NumberRounding.Downward => MidpointRounding.ToNegativeInfinity,
                NumberRounding.Upward => MidpointRounding.ToPositiveInfinity,
                _ => throw new ArgumentOutOfRangeException(nameof(rounding), rounding, "Unknown rounding mode."),
            };

            // The directed MidpointRounding modes round every value, not only a midpoint. A value
            // within the range rounds to at most MaxDrops, which is a whole number of drops.
            return (ulong)Math.Round(ScaleToDrops(xrp), 0, mode);
        }

        /// <summary>
        /// The amount in drops, still with any fraction of a drop. Exact: a decimal of at most 100
        /// billion times 10^6 needs no more digits than the decimal already has.
        /// </summary>
        private static decimal ScaleToDrops(decimal xrp)
        {
            if (xrp < 0)
            {
                throw new ValidationException(
                    $"xrpToDrops: {xrp.ToString(CultureInfo.InvariantCulture)} XRP is negative; an XRP amount is never below zero.");
            }

            // Compared before scaling: a decimal near its maximum would overflow the multiplication.
            if (xrp > MaxXrp)
            {
                throw new ValidationException(
                    $"xrpToDrops: {xrp.ToString(CultureInfo.InvariantCulture)} XRP is more than the 100 billion XRP that exist.");
            }

            return xrp * DropsPerXrp;
        }

        private const decimal DropsPerXrp = 1_000_000m;
        private const decimal MaxXrp = XrplAmount.MaxDrops / DropsPerXrp;
    }
}