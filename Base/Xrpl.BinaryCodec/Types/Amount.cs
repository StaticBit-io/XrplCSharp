using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xrpl.BinaryCodec.Binary;

// https://github.com/XRPLF/xrpl.js/blob/main/packages/ripple-binary-codec/src/types/amount.ts

namespace Xrpl.BinaryCodec.Types
{
    public class Amount : ISerializedType
    {
        public bool IsNative()
        {
            return (this.Value.ToBytes()[0] & 0x80) == 0;
        }

        public readonly AccountId Issuer;
        public readonly Currency Currency;
        //public bool IsNative => Currency.IsNative;
        public AmountValue Value;

        public const int MaximumIouPrecision = 16;

        [XrplFacade]
        public Amount(AmountValue value, Currency currency = null, AccountId issuer = null) :
            this(ProtocolDefinitions.Xrpl, value, currency, issuer)
        {
        }

        [XrplFacade]
        public Amount(string v = "0", Currency c = null, AccountId i = null) :
                      this(AmountValue.FromString(v, c == null || c.IsNative), c, i)
        {
        }

        [XrplFacade]
        public Amount(decimal value, Currency currency, AccountId issuer = null) :
            this(value.ToString(CultureInfo.InvariantCulture), currency, issuer)
        {
        }

        /// <param name="definitions">The network whose native currency a missing <paramref name="currency"/> means.</param>
        /// <param name="value">The value.</param>
        /// <param name="currency">The currency, or <c>null</c> for the native one.</param>
        /// <param name="issuer">The issuer, or <c>null</c> for the default of the currency.</param>
        internal Amount(ProtocolDefinitions definitions, AmountValue value, Currency currency = null, AccountId issuer = null)
        {
            Currency = currency ?? definitions.Native;
            Issuer = issuer ?? DefaultIssuer(Currency, definitions);
            Value = value;
        }

        private Amount(Currency currency, AccountId issuer, AmountValue value)
        {
            Currency = currency;
            Issuer = issuer;
            Value = value;
        }

        /// <summary>
        /// The issuer of an amount that names none. The XRP Ledger's amounts have always held the public objects; the
        /// bytes of those can be changed, so an amount of a parsed set gets its own.
        /// </summary>
        private static AccountId DefaultIssuer(Currency currency, ProtocolDefinitions definitions)
        {
            if (definitions.IsBuiltIn)
                return currency.IsNative ? AccountId.Zero : AccountId.Neutral;

            byte[] account = new byte[20];
            account[19] = currency.IsNative ? (byte)0 : (byte)1;
            // The address is left out, so that it is computed only when somebody reads it.
            return new AccountId(account, null);
        }

        public virtual void ToBytes(IBytesSink sink)
        {
            sink.Put(Value.ToBytes());
            if (!IsNative())
            {
                Currency.ToBytes(sink);
                Issuer.ToBytes(sink);
            }
        }

        public virtual JsonNode ToJson()
        {
            if (this.IsNative())
            {
                return JsonValue.Create(Value.ToString());
            }
            return new JsonObject
            {
                ["value"] = Value.ToString(),
                ["currency"] = (JsonNode)Currency,
                ["issuer"] = (JsonNode)Issuer,
            };
        }

        [XrplFacade]
        public static Amount FromJson(JsonNode token) => FromJson(token, ProtocolDefinitions.Xrpl);

        internal static Amount FromJson(JsonNode token, ProtocolDefinitions definitions)
        {
            if (token == null)
                throw new InvalidJsonException("Cannot create Amount from null JSON.");

            JsonValueKind kind = token.GetValueKind();
            if (kind == JsonValueKind.String)
            {
                return NativeFromString(token.GetValue<string>(), definitions);
            }
            else if (kind == JsonValueKind.Number)
            {
                try
                {
                    return NativeFromString(token.GetValue<ulong>().ToString("D", CultureInfo.InvariantCulture), definitions);
                }
                catch (Exception ex) when (ex is FormatException or OverflowException or InvalidOperationException)
                {
                    throw new InvalidJsonException(
                        $"Cannot convert numeric JSON value to a valid {definitions.NativeCurrencyCode} drops amount: {ex.Message}", ex);
                }
            }
            else if (token is JsonObject)
            {
                JsonNode mptIssuanceId = token["mpt_issuance_id"];
                if (mptIssuanceId != null)
                {
                    JsonNode mptValue = token["value"];
                    if (mptValue == null)
                        throw new InvalidJsonException("MPT Amount object must contain property `value`.");
                    if (!(mptIssuanceId is JsonValue idJv) || idJv.GetValueKind() != JsonValueKind.String)
                        throw new InvalidJsonException("MPT Amount property `mpt_issuance_id` must be a JSON string.");
                    if (!(mptValue is JsonValue valJv) || valJv.GetValueKind() != JsonValueKind.String)
                        throw new InvalidJsonException("MPT Amount property `value` must be a JSON string.");
                    if (token.AsObject().Count > 2)
                        throw new InvalidJsonException("MPT Amount object has too many properties.");
                    return new MptAmount(valJv.GetValue<string>(), idJv.GetValue<string>(), definitions);
                }

                JsonNode currencyNodeForNative = token["currency"];
                if (currencyNodeForNative is JsonValue currencyJv
                    && currencyJv.GetValueKind() == JsonValueKind.String
                    && string.Equals(currencyJv.GetValue<string>(), definitions.NativeCurrencyCode, StringComparison.Ordinal))
                {
                    if (token.AsObject().Count != 2)
                        throw new InvalidJsonException($"{definitions.NativeCurrencyCode} Amount object must contain only `currency` and `value`.");

                    JsonNode valueTokenForNative = token["value"];
                    if (valueTokenForNative == null || valueTokenForNative.GetValueKind() != JsonValueKind.String)
                        throw new InvalidJsonException($"{definitions.NativeCurrencyCode} Amount object must contain string property `value`.");
                    return NativeFromString(valueTokenForNative.GetValue<string>(), definitions);
                }
                JsonNode valueToken = token["value"];
                JsonNode currencyToken = token["currency"];
                JsonNode issuerToken = token["issuer"];

                if (valueToken == null)
                    throw new InvalidJsonException("Amount object must contain property `value`.");

                if (currencyToken == null)
                    throw new InvalidJsonException("Amount object must contain property `currency`.");

                if (issuerToken == null)
                    throw new InvalidJsonException("Amount object must contain property `issuer`.");

                if (token.AsObject().Count > 3)
                    throw new InvalidJsonException("Amount object has too many properties.");

                if (valueToken.GetValueKind() != JsonValueKind.String)
                    throw new InvalidJsonException("Property `value` must be string.");

                if (currencyToken.GetValueKind() != JsonValueKind.String)
                    throw new InvalidJsonException("Property `currency` must be string.");

                if (issuerToken.GetValueKind() != JsonValueKind.String)
                    throw new InvalidJsonException("Property `issuer` must be string.");

                string value = valueToken.GetValue<string>();
                Currency currency = Currency.FromString(currencyToken.GetValue<string>(), definitions);
                if (HasNoPlaceForAnIssuer(currency, definitions))
                    throw new InvalidJsonException($"An amount with an issuer cannot be in {definitions.NativeCurrencyCode}, the native currency.");
                AccountId issuer = new AccountId(issuerToken.GetValue<string>());
                return new Amount(definitions, AmountValue.FromString(value, currency.IsNative), currency, issuer);
            }
            else
            {
                throw new InvalidJsonException($"Can not create Amount from `{kind}`");
            }
        }

        /// <summary>
        /// Whether an amount that has an issuer names the native currency. The servers refuse it, in JSON and in
        /// bytes. For the XRP Ledger this codec has always taken it and dropped the issuer, and still does.
        /// </summary>
        private static bool HasNoPlaceForAnIssuer(Currency currency, ProtocolDefinitions definitions)
            => currency.IsNative && !definitions.IsBuiltIn;

        private static Amount NativeFromString(string value, ProtocolDefinitions definitions)
            => new Amount(definitions, AmountValue.FromString(value, native: true));

        [XrplFacade]
        public static implicit operator Amount(ulong a)
        {
            return new Amount(a.ToString("D"));
        }

        [XrplFacade]
        public static implicit operator Amount(string v)
        {
            return new Amount(v);
        }

        public static Amount FromParser(BinaryParser parser, int? hint = null)
        {
            var firstByte = parser.Peek();
            var isIou = (firstByte & 0x80) != 0;
            
            if (isIou)
            {
                var bytes = parser.Read(48);
                
                var valueBytes = new byte[8];
                System.Array.Copy(bytes, 0, valueBytes, 0, 8);
                var value = AmountValue.FromParser(new BufferParser(valueBytes, parser.Definitions));
                
                var currBytes = new byte[20];
                System.Array.Copy(bytes, 8, currBytes, 0, 20);
                var curr = Currency.FromParser(new BufferParser(currBytes, parser.Definitions));
                if (HasNoPlaceForAnIssuer(curr, parser.Definitions))
                {
                    throw new BinaryCodecException(
                        $"An amount with an issuer cannot be in {parser.Definitions.NativeCurrencyCode}, the native currency.");
                }
                
                var issuerBytes = new byte[20];
                System.Array.Copy(bytes, 28, issuerBytes, 0, 20);
                var issuer = AccountId.FromParser(new BufferParser(issuerBytes, parser.Definitions));
                
                return new Amount(parser.Definitions, value, curr, issuer);
            }
            
            var isMpt = (firstByte & 0x20) != 0;
            if (isMpt)
            {
                var bytes = parser.Read(33);
                return MptAmount.FromBytes(bytes, parser.Definitions);
            }

            var bytes8 = parser.Read(8);
            var nativeValue = AmountValue.FromParser(new BufferParser(bytes8, parser.Definitions));
            return new Amount(parser.Definitions, nativeValue);
        }

        public decimal DecimalValue()
        {
            return decimal.Parse(Value.ToString(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        }

        public static Amount operator *(Amount a, decimal b)
        {
            return WithValue(a.DecimalValue() * b, a.Currency, a.Issuer);
        }

        public static bool operator <(decimal a, Amount b)
        {
            return a < b.DecimalValue();
        }

        public static bool operator >(decimal a, Amount b)
        {
            return a > b.DecimalValue();
        }

        public Amount NewValue(decimal @decimal)
        {
            return WithValue(@decimal, Currency, Issuer);
        }

        private static Amount WithValue(decimal value, Currency currency, AccountId issuer)
            => new Amount(
                currency,
                issuer,
                AmountValue.FromString(value.ToString(CultureInfo.InvariantCulture), currency.IsNative));
    }
}