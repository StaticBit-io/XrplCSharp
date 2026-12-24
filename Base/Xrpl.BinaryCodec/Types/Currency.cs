using System;
using System.Text.Json.Nodes;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Util;

//https://github.com/XRPLF/xrpl.js/blob/8a9a9bcc28ace65cde46eed5010eb8927374a736/packages/ripple-binary-codec/src/types/currency.ts
//https://xrpl.org/currency-formats.html#currency-formats

namespace Xrpl.BinaryCodec.Types
{
    /// <summary>
    /// Class defining how to encode and decode Currencies
    /// </summary>
    public class Currency : Hash160
    {
        /// <summary>
        /// The code of this currency: three characters, or <c>null</c> for a currency that is shown as hex.
        /// </summary>
        public readonly string IsoCode;
        /// <summary>
        /// Test if this amount is in units of Native Currency(XRP)
        /// </summary>
        public readonly bool IsNative;
        /// <summary>
        /// Native XRP Currency
        /// </summary>
        public static readonly Currency Xrp = new Currency(new byte[20], ProtocolDefinitions.XrplNativeCurrencyCode);
        /// <summary>
        /// Constructs a Currency object
        /// </summary>
        /// <param name="buffer">bytes buffer</param>
        [XrplFacade]
        public Currency(byte[] buffer) : this(buffer, ProtocolDefinitions.XrplNativeCurrencyCode)
        {
        }

        /// <summary>
        /// Constructs a Currency object of a network
        /// </summary>
        /// <param name="buffer">bytes buffer</param>
        /// <param name="nativeCode">the text of the zero currency on that network</param>
        internal Currency(byte[] buffer, string nativeCode) : base(buffer)
        {
            NativeCode = nativeCode;
            IsoCode = GetCurrencyCodeFromTlcBytes(buffer, nativeCode, out IsNative);
        }

        /// <summary>The text of the zero currency on the network this object was made for.</summary>
        internal string NativeCode { get; }

        /// <summary>
        /// Whether an object of <paramref name="definitions"/> can hold this currency without a change of meaning. The zero
        /// currency of another network cannot be taken, and neither can the native code of one of the two in the ISO
        /// position: one network writes it as text and the other as hex. Every other code reads alike everywhere.
        /// </summary>
        /// <remarks>
        /// The public <see cref="Hash.Buffer"/> can be changed after the text was read from it, so the bytes are read again.
        /// Only a currency of the XRP Ledger in one of its own objects is taken as it is, as it always was.
        /// </remarks>
        internal bool MeansTheSameIn(ProtocolDefinitions definitions)
        {
            bool sameNetwork = string.Equals(NativeCode, definitions.NativeCurrencyCode, StringComparison.Ordinal);
            if (sameNetwork && definitions.IsBuiltIn)
                return true;

            string code = GetCurrencyCodeFromTlcBytes(Buffer, NativeCode, out bool isNative);
            if (isNative != IsNative || !string.Equals(code, IsoCode, StringComparison.Ordinal))
                return false;

            return sameNetwork
                   || string.Equals(
                       code,
                       GetCurrencyCodeFromTlcBytes(Buffer, definitions.NativeCurrencyCode, out _),
                       StringComparison.Ordinal);
        }

        /// <summary>
        /// get currency code from bytes: <c>XRP</c> for the zero currency, the three characters of a
        /// standard code (bytes 12-14, every other byte zero), and <c>null</c> for anything else, which
        /// is then shown as hex. A code whose text starts at byte 0 is a nonstandard code, not the
        /// standard code with the same letters, so it is not read as one. <c>XRP</c> at bytes 12-14 gives
        /// <c>null</c> too, as in rippled: read as text it would turn into the zero currency.
        /// </summary>
        /// <param name="bytes">bytes</param>
        /// <param name="isNative">will true if currency is XRP</param>
        /// <returns></returns>
        [XrplFacade]
        public static string GetCurrencyCodeFromTlcBytes(byte[] bytes, out bool isNative)
            => GetCurrencyCodeFromTlcBytes(bytes, ProtocolDefinitions.XrplNativeCurrencyCode, out isNative);

        private static string GetCurrencyCodeFromTlcBytes(byte[] bytes, string nativeCode, out bool isNative)
        {
            int i;
            var zeroInNonCurrencyBytes = true;
            var allZero = true;

            for (i = 0; i < 20; i++)
            {
                allZero = allZero && bytes[i] == 0;
                zeroInNonCurrencyBytes = zeroInNonCurrencyBytes && 
                    (i == 12 || i == 13 || i == 14 || bytes[i] == 0); 
            }
            if (allZero)
            {
                isNative = true;
                return nativeCode;
            }
            // Standard XRPL format: currency code at bytes 12-14
            if (zeroInNonCurrencyBytes)
            {
                isNative = false;
                string code = IsoCodeFromBytesAndOffset(bytes, 12);
                return string.Equals(code, nativeCode, StringComparison.Ordinal) ? null : code;
            }
            isNative = false;
            return null;
        }

        /// <inheritdoc />
        internal override byte[] BytesForSink() => IsNative ? new byte[20] : Buffer;

        private static char CharFrom(byte[] bytes, int i)
        {
            return (char)bytes[i];
        }
        /// <summary>
        /// Return the ISO code of this currency
        /// </summary>
        /// <param name="bytes"></param>
        /// <param name="offset"></param>
        /// <returns></returns>
        private static string IsoCodeFromBytesAndOffset(byte[] bytes, int offset)
        {
            var a = CharFrom(bytes, offset);
            var b = CharFrom(bytes, offset + 1);
            var c = CharFrom(bytes, offset + 2);
            return "" + a + b + c;
        }
        /// <summary>
        /// decode currency from json field
        /// </summary>
        /// <param name="token">json field</param>
        /// <returns></returns>
        [XrplFacade]
        public new static Currency FromJson(JsonNode token) => FromJson(token, ProtocolDefinitions.Xrpl);

        internal static Currency FromJson(JsonNode token, ProtocolDefinitions definitions)
        {
            return token == null ? null : FromString(token.GetValue<string>(), definitions);
        }
        /// <summary>
        /// decode currency from string
        /// </summary>
        /// <param name="str">string currency code</param>
        /// <returns></returns>
        /// <exception cref="InvalidOperationException"></exception>
        [XrplFacade]
        public static Currency FromString(string str) => FromString(str, ProtocolDefinitions.Xrpl);

        internal static Currency FromString(string str, ProtocolDefinitions definitions)
        {
            // Both servers read an empty string as the native currency. This codec has always refused it for the XRP Ledger.
            if (string.Equals(str, definitions.NativeCurrencyCode, StringComparison.Ordinal)
                || (str.Length == 0 && !definitions.IsBuiltIn))
            {
                return definitions.Native;
            }
            // ReSharper disable once SwitchStatementMissingSomeCases
            switch (str.Length)
            {
                case 40:
                    return new Currency(B16.Decode(str), definitions.NativeCurrencyCode);
                case 3:
                    // Standard XRPL currency format: code at bytes 12-14
                    return new Currency(EncodeCurrency(str), definitions.NativeCurrencyCode);
            }
            throw new InvalidOperationException(
                "Currency must either be a 3 letter iso code " +
                "or a 20 byte hash encoded in hexadecimal"
            );
        }

        /// <summary>
        /// Encode a standard three-character currency code (bytes 12-14), as rippled and xrpl.js do
        /// for every Currency field: issued currencies and Oracle <c>BaseAsset</c> / <c>QuoteAsset</c> alike.
        /// </summary>
        /// <param name="currencyCode">currency code</param>
        /// <returns></returns>
        public static byte[] EncodeCurrency(string currencyCode)
        {
            byte[] currencyBytes = new byte[20];
            currencyBytes[12] = (byte)char.ConvertToUtf32(currencyCode, 0);
            currencyBytes[13] = (byte)char.ConvertToUtf32(currencyCode, 1);
            currencyBytes[14] = (byte)char.ConvertToUtf32(currencyCode, 2);
            return currencyBytes;
        }

        [XrplFacade]
        public static implicit operator Currency(string v)
        {
            return FromString(v);
        }
        [XrplFacade]
        public static implicit operator Currency(JsonNode v)
        {
            return FromJson(v);
        }
        public static implicit operator JsonNode(Currency v)
        {
            return JsonValue.Create(v.ToString());
        }

        /// <inheritdoc />
        public override string ToString()
        {
            if (IsoCode != null)
            {
                return IsoCode;
            }
            return base.ToString();
        }
        /// <summary>
        /// Defines how to read a Currency from a BinaryParser
        /// </summary>
        /// <param name="parser">The binary parser to read Currency</param>
        /// <returns>A Blob object</returns>
        public new static Currency FromParser(BinaryParser parser, int? hint = null)
        {
            return new Currency(parser.Read(20), parser.Definitions.NativeCurrencyCode);
        }
    }
}