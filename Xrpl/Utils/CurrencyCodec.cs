using System;
using System.Text;

using Xrpl.Client.Exceptions;
using Xrpl.Models.Common;

// https://xrpl.org/docs/references/protocol/data-types/currency-formats#currency-codes
// https://github.com/XRPLF/rippled/blob/develop/src/libxrpl/protocol/UintTypes.cpp (toCurrency, to_string)

namespace Xrpl.Utils
{
    /// <summary>
    /// Currency codes of issued currencies (tokens): checks a code a person typed, turns it into the
    /// form the ledger's JSON carries (the <em>wire code</em>), and turns a wire code back into text
    /// fit to show.
    /// </summary>
    /// <remarks>
    /// <para>A wire code is one of:</para>
    /// <list type="bullet">
    /// <item><description>A <b>standard code</b>: exactly three characters from the ISO-style set
    /// (letters, digits and <c>&lt;&gt;(){}[]|?!@#$%^&amp;*</c>), case-sensitive. The exact code
    /// <c>XRP</c> is reserved for native XRP; <c>xrp</c> and <c>Xrp</c> are legal token codes.</description></item>
    /// <item><description>A <b>nonstandard code</b>: 40 hex digits, the 160 bits of the currency. Two values
    /// are never a token: all zeroes (native XRP) and the standard-format encoding of <c>XRP</c>
    /// (<c>0000000000000000000000005852500000000000</c>), which every transaction refuses. A standard
    /// code written in hex, such as <c>0000000000000000000000005553440000000000</c>, is the same
    /// currency as <c>USD</c>, and <see cref="Encode"/> returns it as <c>USD</c>.</description></item>
    /// </list>
    /// <para>
    /// A name of 1-2 or 4-20 printable ASCII characters (such as <c>RLUSD</c>) has no wire form of
    /// its own: <see cref="Encode"/> writes its bytes at the start of a 160-bit code and pads the rest
    /// with zeroes, the convention wallets and explorers decode. The ledger does not know that
    /// convention; rippled only reads three-character codes and 40 hex digits. A name never starts or
    /// ends with a space, so <c>"USD "</c> cannot pass for <c>USD</c>.
    /// </para>
    /// <para>
    /// <see cref="ToDisplay"/> never returns a text that <see cref="Encode"/> would turn into another
    /// currency: decoding a nonstandard code to three letters would make it read as the standard code
    /// of the same letters, so such a code stays hex.
    /// </para>
    /// </remarks>
    public static class CurrencyCodec
    {
        /// <summary>The longest name <see cref="Encode"/> writes into a 160-bit code: one character per byte.</summary>
        public const int MaxNameLength = CurrencyBytes;

        internal const string IsoCharSet =
            "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789<>(){}[]|?!@#$%^&*";

        private const string NativeCode = "XRP";
        private const int IsoCodeLength = 3;
        private const int IsoCodeOffset = 12;
        private const int CurrencyBytes = 20;
        private const int WireHexLength = 40;
        private const string NativeCurrencyHex = "0000000000000000000000000000000000000000";
        private const string BadCurrencyHex = "0000000000000000000000005852500000000000";

        /// <summary>
        /// Checks <paramref name="code"/> as the currency of a token and gives its wire code: a
        /// standard code as it is; 40 hex digits upper-cased, or as its three characters when they hold
        /// a standard code in the standard format, which is how rippled writes that currency; and a
        /// name of 1-2 or 4-20 printable ASCII characters encoded to 40 hex digits padded with zeroes.
        /// So one currency always has one wire code.
        /// </summary>
        /// <param name="code">The code as typed. It is not trimmed: surrounding whitespace is an error.</param>
        /// <param name="wireCode">The wire code, or <c>null</c> when the code is refused.</param>
        /// <param name="error">Why the code is refused, or <c>null</c> when it is accepted.</param>
        /// <returns><c>true</c> when <paramref name="code"/> is a token currency code.</returns>
        public static bool TryEncode(string code, out string wireCode, out string error) =>
            TryEncodeCore(code, allowNative: false, out wireCode, out error);

        /// <summary>
        /// <see cref="TryEncode"/> that throws instead of reporting.
        /// </summary>
        /// <returns>The wire code.</returns>
        /// <exception cref="ValidationException">The code is not a token currency code; the message says why.</exception>
        public static string Encode(string code)
        {
            if (!TryEncode(code, out string wireCode, out string error))
                throw new ValidationException(error);

            return wireCode;
        }

        /// <summary>
        /// Whether <paramref name="wireCode"/> is the wire code of a token: a standard code other than
        /// <c>XRP</c>, or 40 hex digits in either case other than all zeroes and the standard-format
        /// <c>XRP</c>. A name such as <c>RLUSD</c> is not a wire code; <see cref="Encode"/> it first.
        /// </summary>
        public static bool IsValidWire(string wireCode)
        {
            if (wireCode is null)
                return false;

            if (wireCode.Length == IsoCodeLength)
                return IsIsoCode(wireCode) && !string.Equals(wireCode, NativeCode, StringComparison.Ordinal);

            return AssetIdentity.IsHexCurrencyCode(wireCode) && !IsReservedHex(wireCode);
        }

        /// <summary>
        /// The text to show for a wire code, as rippled's <c>to_string(Currency)</c> and the usual
        /// decoding of names read it: a three-character code as it is; <c>XRP</c> for all zeroes; the
        /// three characters of a standard-format code; the name a nonstandard code holds when it is
        /// printable ASCII followed only by zero bytes; otherwise the 40 hex digits, upper-cased.
        /// </summary>
        /// <remarks>
        /// A nonstandard code holding exactly three characters, or a name with a space at either end,
        /// is shown as hex: as text it would read as a different currency. Codes of the legacy
        /// prefixes - <c>01</c> demurrage, <c>02</c> XLS-16d, <c>03</c> AMM LP tokens - start with a
        /// non-printable byte and are shown as hex; <see cref="CurrencyExtensions.NormalizeCurrencyCode"/>
        /// renders those for a user interface.
        /// <para>A three-character code is returned as it is, without checking its characters: use
        /// <see cref="IsValidWire"/> to check a code before showing it as a token.</para>
        /// </remarks>
        /// <exception cref="ArgumentNullException"><paramref name="wireCode"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="wireCode"/> is neither three characters nor 40 hex digits.</exception>
        public static string ToDisplay(string wireCode)
        {
            ArgumentNullException.ThrowIfNull(wireCode);

            if (wireCode.Length == IsoCodeLength)
                return wireCode;

            if (!AssetIdentity.IsHexCurrencyCode(wireCode))
            {
                throw new ArgumentException(
                    $"A wire currency code is three characters or {WireHexLength} hex digits; this one is {wireCode.Length} characters long.",
                    nameof(wireCode));
            }

            string hex = wireCode.ToUpperInvariant();
            byte[] bytes = Convert.FromHexString(hex);

            if (string.Equals(hex, NativeCurrencyHex, StringComparison.Ordinal))
                return NativeCode;

            if (IsStandardLayout(bytes))
                return TryReadStandardCode(bytes, out string iso) ? iso : hex;

            return TryDecodeName(bytes, out string name) ? name : hex;
        }

        /// <summary>
        /// The encoder behind <see cref="TryEncode"/> and <c>Hashes.CurrencyToHex</c>. With
        /// <paramref name="allowNative"/> the code is read as a currency field rather than a token
        /// (an Oracle's base asset): <c>XRP</c> and every 40-hex code are accepted, all zeroes and the
        /// standard-format <c>XRP</c> included, as rippled's <c>toCurrency</c> accepts them.
        /// </summary>
        internal static bool TryEncodeCore(string code, bool allowNative, out string wireCode, out string error)
        {
            wireCode = null;
            error = null;

            if (code is null)
            {
                error = "The currency code is null.";
                return false;
            }

            if (code.Length == 0)
            {
                error = "The currency code is empty.";
                return false;
            }

            if (string.Equals(code, NativeCode, StringComparison.Ordinal))
            {
                if (allowNative)
                {
                    wireCode = NativeCode;
                    return true;
                }

                error = "The currency code 'XRP' is reserved for native XRP; a token cannot use it.";
                return false;
            }

            if (code.Length == IsoCodeLength)
            {
                int invalid = IndexOfNonIsoChar(code);
                if (invalid >= 0)
                {
                    error = $"A three-character currency code takes letters, digits and <>(){{}}[]|?!@#$%^&* only; character {DescribeChar(code[invalid])} at index {invalid} is not one of them.";
                    return false;
                }

                wireCode = code;
                return true;
            }

            if (AssetIdentity.IsHexCurrencyCode(code))
            {
                string hex = code.ToUpperInvariant();
                if (string.Equals(hex, NativeCurrencyHex, StringComparison.Ordinal))
                {
                    if (allowNative)
                    {
                        wireCode = hex;
                        return true;
                    }

                    error = "The currency code of all zeroes is native XRP; a token cannot use it.";
                    return false;
                }

                // A currency field (an Oracle's BaseAsset) takes any 160 bits: rippled's OracleSet
                // stores the code without a badCurrency check, and the JSON reader hands it back as
                // it is, so refusing it here would make a model read from a node fail to write.
                if (!allowNative && string.Equals(hex, BadCurrencyHex, StringComparison.Ordinal))
                {
                    error = $"The currency code {BadCurrencyHex} is 'XRP' in the standard format, which the ledger always refuses.";
                    return false;
                }

                // A standard-format code in hex is the same currency as its three characters, and
                // rippled writes it as those characters: returning the hex would give one currency
                // two wire codes, which asset comparisons treat as two currencies.
                byte[] bytes = Convert.FromHexString(hex);
                wireCode = IsStandardLayout(bytes) && TryReadStandardCode(bytes, out string iso) ? iso : hex;
                return true;
            }

            if (code.Length > MaxNameLength)
            {
                error = $"The currency code is {code.Length} characters long: a name is at most {MaxNameLength} characters and a hex code exactly {WireHexLength} hex digits.";
                return false;
            }

            for (int i = 0; i < code.Length; i++)
            {
                char c = code[i];
                if (c < (char)0x20 || c > (char)0x7E)
                {
                    error = $"A currency name is printable ASCII only; character {DescribeChar(c)} at index {i} is not.";
                    return false;
                }
            }

            if (code[0] == ' ' || code[^1] == ' ')
            {
                error = "A currency name cannot start or end with a space; trim it first.";
                return false;
            }

            StringBuilder encoded = new StringBuilder(WireHexLength);
            encoded.Append(Convert.ToHexString(Encoding.ASCII.GetBytes(code)));
            encoded.Append('0', WireHexLength - encoded.Length);
            wireCode = encoded.ToString();
            return true;
        }

        private static bool IsIsoCode(string code) =>
            code.Length == IsoCodeLength && IndexOfNonIsoChar(code) < 0;

        private static int IndexOfNonIsoChar(string code)
        {
            for (int i = 0; i < code.Length; i++)
            {
                if (IsoCharSet.IndexOf(code[i]) < 0)
                    return i;
            }

            return -1;
        }

        private static bool IsReservedHex(string hex) =>
            string.Equals(hex, NativeCurrencyHex, StringComparison.OrdinalIgnoreCase)
            || string.Equals(hex, BadCurrencyHex, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// rippled's <c>kSIsoBits</c> mask: every byte zero but the three at <c>kIsoCodeOffset</c>.
        /// </summary>
        private static bool IsStandardLayout(byte[] bytes)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                bool isoByte = i >= IsoCodeOffset && i < IsoCodeOffset + IsoCodeLength;
                if (!isoByte && bytes[i] != 0)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// The three characters of a standard-format code, as rippled's <c>to_string(Currency)</c>
        /// reads them: each byte checked against the ISO-style set before it is decoded, because
        /// <see cref="Encoding.ASCII"/> would turn a byte above 0x7F into <c>?</c>, a character of the
        /// set, and so into a different currency. <c>XRP</c> is never one.
        /// </summary>
        private static bool TryReadStandardCode(byte[] bytes, out string iso)
        {
            iso = null;
            for (int i = IsoCodeOffset; i < IsoCodeOffset + IsoCodeLength; i++)
            {
                if (bytes[i] > 0x7F || IsoCharSet.IndexOf((char)bytes[i]) < 0)
                    return false;
            }

            string code = Encoding.ASCII.GetString(bytes, IsoCodeOffset, IsoCodeLength);
            if (string.Equals(code, NativeCode, StringComparison.Ordinal))
                return false;

            iso = code;
            return true;
        }

        /// <summary>
        /// The name a nonstandard code holds, when <see cref="TryEncodeCore"/> would write that name back
        /// to the same 160 bits: printable ASCII from the first byte, no space at either end, zeroes
        /// after it, and a length other than three.
        /// </summary>
        private static bool TryDecodeName(byte[] bytes, out string name)
        {
            name = null;

            int length = bytes.Length;
            while (length > 0 && bytes[length - 1] == 0)
                length--;

            if (length == 0 || length == IsoCodeLength)
                return false;

            for (int i = 0; i < length; i++)
            {
                if (bytes[i] < 0x20 || bytes[i] > 0x7E)
                    return false;
            }

            if (bytes[0] == (byte)' ' || bytes[length - 1] == (byte)' ')
                return false;

            name = Encoding.ASCII.GetString(bytes, 0, length);
            return true;
        }

        // The code may come from user input or a third party; naming the code point instead of
        // printing the character keeps control characters out of logs and messages.
        private static string DescribeChar(char c) => $"U+{(int)c:X4}";
    }
}
