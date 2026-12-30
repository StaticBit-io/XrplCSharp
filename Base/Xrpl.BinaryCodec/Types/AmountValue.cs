using System;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Util;

//https://xrpl.org/serialization.html#token-amount-format

namespace Xrpl.BinaryCodec.Types
{
    public abstract class AmountValue
    {
        public new abstract string ToString();
        public abstract byte[] ToBytes();

        [XrplFacade]
        public static AmountValue FromString(string value, bool native = false)
            => FromString(value, native, ProtocolDefinitions.XrplNativeCurrencyCode);

        /// <param name="value">The number.</param>
        /// <param name="native">Whether it counts drops.</param>
        /// <param name="nativeCode">The native currency of the network, which errors name.</param>
        internal static AmountValue FromString(string value, bool native, string nativeCode)
        {
            if (native)
            {
                return new NativeValue(value, nativeCode);
            }
            return IouValue.FromString(value);
        }

        public static AmountValue FromMpt(string value)
        {
            return new MptValue(value);
        }

        public abstract bool IsIou { get; }

        public static AmountValue FromParser(BinaryParser parser)
        {
            AmountValue value;
            var mantissa = parser.Read(8);
            // This codec has always read such bytes for the XRP Ledger, and written others for them.
            if (!parser.Definitions.IsBuiltIn && !IsCanonical(Bits.ToUInt64(mantissa, 0)))
            {
                throw new BinaryCodecException("The bytes of an amount are not the ones a node writes for its value.");
            }
            var b1 = mantissa[0];
            var b2 = mantissa[1];

            var isIou = (b1 & 0x80) != 0;
            var isPositive = (b1 & 0x40) != 0;
            var sign = isPositive ? 1 : -1;

            if (isIou)
            {
                mantissa[0] = 0;
                var exponent = ((b1 & 0x3F) << 2) + ((b2 & 0xff) >> 6) - 97;
                mantissa[1] &= 0x3F;
                value = new IouValue(mantissa, sign, exponent);
            }
            else
            {
                mantissa[0] &= 0x3F;
                value = new NativeValue(mantissa, sign);
            }
            return value;
        }

        /// <summary>
        /// What <c>STAmount(SerialIter)</c> of the servers takes, apart from the ranges of value and exponent, which the
        /// constructors look at: a zero has one form, and the mantissa of an issued value has 16 digits.
        /// </summary>
        private static bool IsCanonical(ulong bits)
        {
            const ulong issued = 1UL << 63;
            if ((bits & issued) == 0)
            {
                // A native zero has the sign bit; without it the servers call it a negative zero.
                return bits != 0;
            }

            ulong mantissa = bits & ((1UL << 54) - 1);
            return mantissa == 0
                ? bits == issued
                : mantissa >= IouValue.MinMantissa && mantissa <= IouValue.MaxMantissa;
        }

        internal static ulong ParseMantissa(byte[] mantissa)
        {
            if (mantissa.Length > 8)
            {
                throw new PrecisionException("Encoded mantissa must be only 8 bytes maximum");
            }
            return Bits.ToUInt64(mantissa, 0);
        }
    }

    public class IouValue : AmountValue
    {
        public readonly ulong Mantissa;
        public readonly bool IsNegative;

        public bool IsZero => Mantissa == 0;
        public readonly int Exponent;
        public readonly int Precision;

        public const int MinExponent = -96;
        public const int MaxExponent = 80;
        public const int MaxPrecision = 16;

        // Tolerant of a trailing decimal point ("128700.") to align with xrpl.js / ripple-binary-codec,
        // which parse IOU values via BigNumber. The fractional group allows zero or more digits, but the
        // (?=\.?\d) lookahead requires at least one mantissa digit (before or after the dot) so that
        // bare-dot inputs like "." or ".e10" are rejected, matching BigNumber. Capture-group indices are
        // unchanged (1=sign, 2=integer, 4=fraction, 6=exponent) since the lookahead is non-capturing.
        public const string ValueRegex = @"^([-+])?(?=\.?\d)(\d+)?(\.(\d*))?([eE]([+-]?\d+))?$";
        public static readonly ulong MinMantissa = Ul("1000,0000,0000,0000");
        public static readonly ulong MaxMantissa = Ul("9999,9999,9999,9999");

        public const string IllegalOfferMantissaString = "1000000000000000100";
        public static readonly IouValue IllegalOffer = new IouValue(ulong.Parse(IllegalOfferMantissaString),
                0,
                false,
                17,
                false);

        public IouValue(ulong mantissa,
                           int exponent,
                           bool isNegative,
                           int? precision = null,
                           bool normalise = true)
        {
            Mantissa = mantissa;
            Exponent = exponent;
            if (normalise)
            {
                Normalize(ref Mantissa, ref Exponent);
            }
            IsNegative = isNegative;
            Precision = precision ?? (IsZero ? 1 :
                                      Mantissa.ToString()
                                              .Trim('0')
                                              .Length);

        }

        public IouValue(byte[] mantissa, int sign, int exponent = 0) :
                this(ParseMantissa(mantissa), exponent, sign == -1)
        { }

        public static IouValue FromString(string value)
        {
            var match = Regex.Match(value, ValueRegex);

            if (!match.Success)
            {
                throw new InvalidAmountValueException($"Value {value} must match {ValueRegex}");
            }

            var signGroup = match.Groups[1];
            var numberGroup = match.Groups[2];
            var fractionGroup = match.Groups[4];
            var exponentGroup = match.Groups[6];

            var exponent = 0;
            var mantissaString = numberGroup.Success ? numberGroup.Value : "";
            if (fractionGroup.Success)
            {
                var fraction = fractionGroup.Value;
                mantissaString += fraction;
                exponent -= fraction.Length;
            }
            if (exponentGroup.Success)
            {
                exponent += int.Parse(exponentGroup.Value, CultureInfo.InvariantCulture);
            }

            mantissaString = mantissaString.TrimStart('0');
            var trimmed = mantissaString.TrimEnd('0');
            if (trimmed.Length == 0)
            {
                trimmed = "0";
                mantissaString = "0";
            }
            exponent += mantissaString.Length - trimmed.Length;

            var mantissa = ulong.Parse(trimmed);
            var precision = trimmed.Length;
            var isNegative = signGroup.Success && signGroup.Value == "-";

            if (precision > MaxPrecision)
            {

                throw new PrecisionException();
            }

            return new IouValue(
                mantissa,
                exponent,
                isNegative,
                precision);
        }

        public override string ToString()
        {
            if (Mantissa == 0)
            {
                return "0";
            }
            var e = 16 - Precision + Exponent;
            var str = Mantissa.ToString().Substring(0, Precision);
            while (e > 0)
            {
                str += 0;
                e--;
            }
            var decimalPos = 0;
            while (e <= 0)
            {
                decimalPos++;
                e++;
            }
            while (decimalPos > str.Length)
            {
                str = "0" + str;
            }
            if (decimalPos != 0)
            {
                var startIndex = str.Length + 1 - decimalPos;
                if (startIndex != str.Length)
                {
                    str = str.Insert(startIndex, ".");
                }
            }
            if (IsNegative)
            {
                str = "-" + str;
            }
            return str;
        }

        private static void Normalize(ref ulong mantissa, ref int exponent)
        {
            if (mantissa == 0) return;
            while (mantissa < MinMantissa)
            {
                mantissa *= 10;
                exponent -= 1;
            }
            while (mantissa > MaxMantissa)
            {
                mantissa /= 10;
                exponent += 1;
            }
            if (exponent > MaxExponent || exponent < MinExponent)
            {
                throw new PrecisionException();
            }
        }

        private static ulong Ul(string s)
        {
            return ulong.Parse(s.Replace(",", ""));
        }

        public override byte[] ToBytes()
        {
            var notNegative = !IsNegative;
            var mantissa = MantissaBytes();

            // Set the top bit for IOU
            mantissa[0] |= 0x80;
            if (IsZero) return mantissa;

            if (notNegative)
            {
                mantissa[0] |= 0x40;
            }

            var exponent = Exponent;
            var exponentByte = 97 + exponent;
            mantissa[0] |= (byte)(exponentByte >> 2);
            mantissa[1] |= (byte)((exponentByte & 0x03) << 6);
            return mantissa;
        }

        public override bool IsIou => true;

        public byte[] MantissaBytes()
        {
            return Bits.GetBytes(Mantissa);
        }
    }

    internal class NativeValue : AmountValue
    {
        public bool IsNegative;
        public ulong Mantissa;

        public override bool IsIou => false;

        private const ulong MaxNativeDrops = 100_000_000_000_000_000UL; // 1e17

        public NativeValue(string value, string nativeCode)
        {
            decimal parsed = decimal.Parse(value,
                NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture);
            if (parsed != Math.Truncate(parsed))
                throw new BinaryCodecException($"Native ({nativeCode}) amounts must be integer drops, got: {value}");
            IsNegative = parsed < 0;
            Mantissa = (ulong)Math.Abs(parsed);
            if (Mantissa > MaxNativeDrops)
                throw new BinaryCodecException($"Native ({nativeCode}) amount {value} exceeds maximum ({MaxNativeDrops} drops).");
        }
        public NativeValue(byte[] mantissa, int sign)
        {
            Mantissa = ParseMantissa(mantissa);
            IsNegative = sign == -1;
        }

        public override string ToString()
        {
            var mantissa = Mantissa.ToString();
            if (IsNegative)
            {
                return "-" + mantissa;
            }
            return mantissa;
        }

        public override byte[] ToBytes()
        {
            var notNegative = !IsNegative;
            var mantissa = Bits.GetBytes(Mantissa);
            mantissa[0] |= (byte)(notNegative ? 0x40 : 0x00);
            return mantissa;
        }
    }

    internal class MptValue : AmountValue
    {
        public bool IsNegative;
        public ulong Mantissa;

        public override bool IsIou => false;
        public bool IsMpt => true;

        private static readonly Regex MptAmountPattern = new Regex(
            @"\A([+-]?)(\d*)(?:\.(\d*))?(?:[eE]([+-]?\d+))?\z", RegexOptions.CultureInvariant);

        public MptValue(string value)
        {
            // Read exactly, not through decimal: decimal keeps 28 digits and would round a fraction
            // beyond them to a whole number that passes the integer check.
            Match match = value is null ? Match.Empty : MptAmountPattern.Match(value);
            string digits = match.Success ? match.Groups[2].Value + match.Groups[3].Value : "";
            if (digits.Length == 0)
                throw new BinaryCodecException($"Invalid MPT amount: {value}");

            BigInteger magnitude = BigInteger.Parse(digits, CultureInfo.InvariantCulture);
            long exponent = -(long)match.Groups[3].Value.Length;
            if (match.Groups[4].Success)
            {
                if (!int.TryParse(match.Groups[4].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int written))
                    throw new BinaryCodecException($"Invalid MPT amount: {value}");
                exponent += written;
            }

            if (!magnitude.IsZero)
            {
                if (exponent < 0)
                {
                    BigInteger divisor = -exponent > digits.Length ? BigInteger.Zero : BigInteger.Pow(10, (int)-exponent);
                    if (divisor.IsZero || !(magnitude % divisor).IsZero)
                        throw new BinaryCodecException($"MPT amounts must be integers, got: {value}");
                    magnitude /= divisor;
                }
                else if (exponent > 0)
                {
                    // Anything past 19 digits is beyond INT64_MAX already.
                    if (exponent > 19)
                        throw new BinaryCodecException($"MPT amount {value} exceeds maximum ({long.MaxValue}).");
                    magnitude *= BigInteger.Pow(10, (int)exponent);
                }
            }

            // The mantissa shares 64 bits with the sign and type flags; rippled caps MPT amounts at INT64_MAX.
            if (magnitude > long.MaxValue)
                throw new BinaryCodecException($"MPT amount {value} exceeds maximum ({long.MaxValue}).");

            IsNegative = match.Groups[1].Value == "-" && !magnitude.IsZero;
            Mantissa = (ulong)magnitude;
        }

        public MptValue(byte[] mantissa, int sign)
        {
            Mantissa = ParseMantissa(mantissa);
            IsNegative = sign == -1;
        }

        public override string ToString()
        {
            var mantissa = Mantissa.ToString();
            if (IsNegative)
            {
                return "-" + mantissa;
            }
            return mantissa;
        }

        public override byte[] ToBytes()
        {
            var notNegative = !IsNegative;
            var mantissa = Bits.GetBytes(Mantissa);
            mantissa[0] &= 0x1F;
            mantissa[0] |= (byte)(notNegative ? 0x60 : 0x20);
            return mantissa;
        }

        public static MptValue FromParser(BinaryParser parser)
        {
            var mantissa = parser.Read(8);
            var b1 = mantissa[0];
            var isPositive = (b1 & 0x40) != 0;
            var sign = isPositive ? 1 : -1;
            mantissa[0] &= 0x1F;
            return new MptValue(mantissa, sign);
        }
    }

    public class InvalidAmountValueException : Exception
    {
        public InvalidAmountValueException()
        {
        }

        public InvalidAmountValueException(string message) : base(message)
        {
        }
    }

    public class PrecisionException : Exception
    {
        public PrecisionException()
        {
        }

        public PrecisionException(string message) : base(message)
        {
        }
    }
}
