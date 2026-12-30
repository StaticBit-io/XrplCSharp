using System;

using Xrpl.Models.Common;

using static Xrpl.Models.Common.Common;

namespace Xrpl.Amounts
{
    /// <summary>
    /// An amount of one asset, held the way rippled's <c>STAmount</c> holds it: XRP as a whole
    /// number of drops, an MPT as a whole number of units, an issued currency as a 16-digit
    /// mantissa with an exponent from -96 to 80. The whole range of the ledger is representable.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="Currency"/> is the wire model and keeps its value as text; this is the value to
    /// compute with. <see cref="XrplAmountMath"/> holds the ledger's arithmetic on it and
    /// <see cref="XrplQuality"/> the exchange rate of an offer.
    /// </para>
    /// <para>
    /// A value is always canonical: every way of building one rounds it to what the asset can
    /// hold, as <c>STAmount::canonicalize</c> does.
    /// </para>
    /// </remarks>
    public readonly partial struct XrplAmount
    {
        /// <summary>The amount a <see cref="Currency"/> carries, read over the ledger's whole range.</summary>
        /// <exception cref="FormatException">The value is not an amount.</exception>
        /// <exception cref="OverflowException">The value is beyond what the asset can hold.</exception>
        public static XrplAmount FromCurrency(Currency currency)
        {
            if (currency == null)
                throw new ArgumentNullException(nameof(currency));

            return Parse(AssetOf(currency), string.IsNullOrWhiteSpace(currency.Value) ? "0" : currency.Value);
        }

        /// <summary>The asset a <see cref="Currency"/> is an amount of.</summary>
        public static IssuedCurrency AssetOf(Currency currency)
        {
            if (currency == null)
                throw new ArgumentNullException(nameof(currency));

            if (!string.IsNullOrWhiteSpace(currency.MPTokenIssuanceID))
                return new IssuedCurrency { MptIssuanceId = currency.MPTokenIssuanceID };

            return currency.IsXrp()
                ? new IssuedCurrency { Currency = "XRP" }
                : new IssuedCurrency { Currency = currency.CurrencyCode, Issuer = currency.Issuer };
        }

        /// <summary>Whether a token code is the one an offer may not use: that of the native currency.</summary>
        internal static bool IsReservedCode(string currency) => string.Equals(currency, "XRP", StringComparison.Ordinal);

        /// <summary>The same for a payment. The node checks it there too, and this engine does not yet.</summary>
        internal static bool IsReservedCodeOfPayment(string currency) => false;

        /// <summary>The amount as the wire model, its value written the way rippled writes it.</summary>
        public Currency ToCurrency()
        {
            if (_asset == null)
                throw new InvalidOperationException("A rate has no asset to write it as.");

            return Kind switch
            {
                AmountKind.Xrp => new Currency { CurrencyCode = "XRP", Value = ToString() },
                AmountKind.Mpt => new Currency { MPTokenIssuanceID = _asset.MptIssuanceId, Value = ToString() },
                _ => new Currency { CurrencyCode = _asset.Currency, Issuer = _asset.Issuer, Value = ToString() },
            };
        }
    }
}
