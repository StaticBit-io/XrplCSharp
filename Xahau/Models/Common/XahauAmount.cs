using System;
using System.Globalization;
using System.Numerics;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Wallet;

namespace Xahau.Models.Common;

/// <summary>
/// An amount on Xahau: drops of XAH, the native currency, or a value of a token of an issuer. In JSON the first is a
/// string and the second an object. Immutable.
/// </summary>
/// <remarks>
/// <para>
/// What the amount is follows from its form, never from the currency code: a token whose code spells <c>XRP</c> is an
/// ordinary token here.
/// </para>
/// <para>
/// <see cref="Value"/> and <see cref="Currency"/> keep the text they were made from, so that writing gives the same
/// JSON. Equality compares what the ledger would store: the number (<c>"1"</c> equals <c>"1.0"</c> and <c>"-0"</c>
/// equals <c>"0"</c>), the 20 bytes of the currency (three characters equal their hex form) and the issuer.
/// </para>
/// <para>
/// Amounts of one asset have the operators of an order. There is no <see cref="IComparable{T}"/>: amounts of different
/// assets have no order, and a sort of a mixed list would fail only when it happens to compare two of them.
/// </para>
/// </remarks>
[JsonConverter(typeof(XahauAmountConverter))]
public sealed class XahauAmount : IEquatable<XahauAmount>
{
    private const long DropsPerXah = 1_000_000;

    private readonly LedgerNumber _number;
    private readonly string _currencyBytes;

    private XahauAmount(string currency, string currencyBytes, string? issuer, string value, LedgerNumber number)
    {
        Currency = currency;
        _currencyBytes = currencyBytes;
        Issuer = issuer;
        Value = value;
        _number = number;
    }

    /// <summary>Whether this is an amount of XAH.</summary>
    public bool IsNative => Issuer is null;

    /// <summary><c>XAH</c>, or the currency code of the token: three characters or 40 hex digits.</summary>
    public string Currency { get; }

    /// <summary>The issuer of the token; <c>null</c> for XAH.</summary>
    public string? Issuer { get; }

    /// <summary>
    /// The number as text: whole drops for XAH, otherwise the value of the token, which may be in scientific form.
    /// Either may be negative, as in metadata.
    /// </summary>
    public string Value { get; }

    /// <summary>An amount of XAH.</summary>
    /// <param name="drops">Drops, one XAH being 1,000,000 of them.</param>
    /// <exception cref="ArgumentOutOfRangeException">More than 100,000,000,000,000,000 drops either way.</exception>
    public static XahauAmount Native(long drops)
    {
        if (drops is > LedgerText.MaxDrops or < -LedgerText.MaxDrops)
        {
            throw new ArgumentOutOfRangeException(
                nameof(drops), drops, $"There are at most {LedgerText.MaxDrops} drops either way.");
        }
        return FromDrops(drops.ToString(CultureInfo.InvariantCulture), drops);
    }

    /// <summary>An amount of XAH, given in XAH: <c>XahauAmount.Xah(12.5m)</c> is 12,500,000 drops.</summary>
    /// <param name="xah">From 0 to 100,000,000,000, with at most 6 decimal places that are not 0. Nothing is rounded.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// It is negative, more than there is, or no whole number of drops.
    /// </exception>
    public static XahauAmount Xah(decimal xah)
    {
        if (xah is < 0 or > LedgerText.MaxDrops / DropsPerXah)
        {
            throw new ArgumentOutOfRangeException(
                nameof(xah), xah, $"An amount of XAH is from 0 to {LedgerText.MaxDrops / DropsPerXah}.");
        }
        return decimal.Round(xah, 6) == xah
            ? Native((long)(xah * DropsPerXah))
            : throw new ArgumentOutOfRangeException(nameof(xah), xah, "An amount of XAH has at most 6 decimal places.");
    }

    /// <summary>An amount of a token.</summary>
    /// <remarks>
    /// Refuses what the node refuses. Reading JSON takes more, everything that a ledger can hold.
    /// </remarks>
    /// <param name="currency">
    /// Three letters, digits or <c>&lt;&gt;(){}[]|?!@#$%^&amp;*</c>, or 40 hex digits; not XAH.
    /// </param>
    /// <param name="issuer">The classic address of the issuer; not the zero account and not ACCOUNT_ONE.</param>
    /// <param name="value">
    /// The number, with at most 16 significant digits. Written with 16 digits its exponent is from -96 to 80. In
    /// the text there is no leading zero, a point has digits on both sides, and the digits before the exponent, read
    /// as one integer, fit into 64 bits; <c>1e20</c> is taken and <c>100000000000000000000</c> is not.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The currency is XAH, looks like it or is not a currency code, the issuer is not an account or is the zero
    /// account or ACCOUNT_ONE, or the value is not a number that a token amount can hold, written as the node reads
    /// it.
    /// </exception>
    public static XahauAmount Issued(string currency, string issuer, string value)
    {
        XahauAmount amount = Token(currency, LedgerText.CreatedCurrencyBytes(currency), issuer, value);
        LedgerText.CheckCreatedIssuer(issuer);
        LedgerText.CheckNodeValue(value);
        return amount;
    }

    /// <summary>Reads the three members of the JSON object form.</summary>
    internal static XahauAmount ReadToken(string currency, string issuer, string value)
        => Token(currency, LedgerText.CurrencyBytes(currency), issuer, value);

    private static XahauAmount Token(string currency, string bytes, string issuer, string value)
    {
        if (LedgerText.IsNativeCurrency(bytes))
        {
            throw new ArgumentException(
                "XAH is the native currency: an amount of it has no issuer and is a string of drops.", nameof(currency));
        }
        LedgerText.CheckIssuer(issuer);
        return new XahauAmount(currency, bytes, issuer, value, LedgerText.ParseIssued(value));
    }

    /// <summary>Reads the JSON string form, which is drops of XAH.</summary>
    internal static XahauAmount Drops(string value)
    {
        long drops = LedgerText.ParseDrops(value);
        return FromDrops(value, drops);
    }

    private static XahauAmount FromDrops(string text, long drops)
    {
        // long.MinValue has no positive counterpart in a long.
        ulong mantissa = drops < 0 ? unchecked((ulong)-drops) : (ulong)drops;
        int exponent = 0;
        while (mantissa != 0 && mantissa % 10 == 0)
        {
            mantissa /= 10;
            exponent++;
        }
        LedgerNumber number = new(drops < 0, mantissa, exponent);
        return new XahauAmount(
            LedgerText.NativeCode, LedgerText.CurrencyBytes(LedgerText.NativeCode), null, text, number);
    }

    /// <summary>Whether both count the same: XAH, or the same currency of the same issuer, however it is written.</summary>
    internal bool IsSameAsset(XahauAmount other)
        => IsNative == other.IsNative && Issuer == other.Issuer && _currencyBytes == other._currencyBytes;

    /// <summary>
    /// A balance of a trust line as its other side sees it: the sign turned round and <paramref name="issuer"/>, the
    /// account that saw it so far, as issuer.
    /// </summary>
    internal XahauAmount Negated(string issuer)
    {
        string value = _number.Mantissa == 0 ? Value : Value[0] == '-' ? Value[1..] : "-" + Value.TrimStart('+');
        return ReadToken(Currency, issuer, value);
    }

    internal bool IsNegative => _number.Negative && _number.Mantissa != 0;

    /// <summary>Whether the number is above that of another amount; neither is negative.</summary>
    internal bool IsAbove(XahauAmount other)
        => _number.Mantissa != 0
            && (other._number.Mantissa == 0 || AsQuantity().IsMoreThan(other.AsQuantity()));

    private Quantity AsQuantity() => new(_currencyBytes, Issuer ?? string.Empty, _number);

    /// <summary>Gives the drops of an amount of XAH.</summary>
    /// <returns><c>false</c> for a token, which has no drops.</returns>
    public bool TryGetDrops(out long drops)
    {
        drops = IsNative ? long.Parse(Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : 0;
        return IsNative;
    }

    /// <summary>Gives an amount of XAH in XAH, exactly: 12.5 for 12,500,000 drops. It is negative when the amount is.</summary>
    /// <returns><c>false</c>, with <paramref name="xah"/> zero, for a token.</returns>
    public bool TryGetXah(out decimal xah)
    {
        bool isNative = TryGetDrops(out long drops);
        xah = (decimal)drops / DropsPerXah;
        return isNative;
    }

    /// <summary>
    /// Gives the number as a <see cref="decimal"/>: <b>drops</b> for XAH, the value for a token. For XAH in XAH there is
    /// <see cref="TryGetXah"/>.
    /// </summary>
    /// <remarks>
    /// Never rounds. A token value reaches about 9.999999999999999e95 and down to 1e-81, while
    /// <see cref="decimal"/> ends near 7.9e28 and has 28 decimal places.
    /// </remarks>
    /// <returns>
    /// <c>false</c>, with <paramref name="value"/> zero, when the number does not fit without loss. <see cref="Value"/>
    /// has it then.
    /// </returns>
    public bool TryGetDecimal(out decimal value)
    {
        value = 0;
        int scale = Math.Max(0, -_number.Exponent);
        if (scale > 28 || _number.Exponent > 28)
            return false;

        BigInteger mantissa = _number.Mantissa * BigInteger.Pow(10, Math.Max(0, _number.Exponent));
        if (mantissa > (BigInteger)decimal.MaxValue)
            return false;

        int[] bits = decimal.GetBits((decimal)mantissa);
        value = new decimal(bits[0], bits[1], bits[2], _number.Negative, (byte)scale);
        return true;
    }

    /// <inheritdoc />
    public bool Equals(XahauAmount? other)
        => other is not null
            && IsNative == other.IsNative
            && Issuer == other.Issuer
            && _currencyBytes == other._currencyBytes
            && _number == other._number;

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as XahauAmount);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Issuer, _currencyBytes, _number);

    /// <summary>Whether two amounts are equal.</summary>
    public static bool operator ==(XahauAmount? left, XahauAmount? right) => Equals(left, right);

    /// <summary>Whether two amounts differ.</summary>
    public static bool operator !=(XahauAmount? left, XahauAmount? right) => !Equals(left, right);

    /// <summary>Whether the left amount is below the right one. Only amounts of one asset have an order.</summary>
    /// <exception cref="ArgumentNullException">One of the two is null: there is no amount to compare with.</exception>
    /// <exception cref="ArgumentException">The two are amounts of different assets.</exception>
    public static bool operator <(XahauAmount left, XahauAmount right) => Compare(left, right) < 0;

    /// <summary>Whether the left amount is above the right one. Only amounts of one asset have an order.</summary>
    /// <exception cref="ArgumentNullException">One of the two is null: there is no amount to compare with.</exception>
    /// <exception cref="ArgumentException">The two are amounts of different assets.</exception>
    public static bool operator >(XahauAmount left, XahauAmount right) => Compare(left, right) > 0;

    /// <summary>Whether the left amount is not above the right one. Only amounts of one asset have an order.</summary>
    /// <exception cref="ArgumentNullException">One of the two is null: there is no amount to compare with.</exception>
    /// <exception cref="ArgumentException">The two are amounts of different assets.</exception>
    public static bool operator <=(XahauAmount left, XahauAmount right) => Compare(left, right) <= 0;

    /// <summary>Whether the left amount is not below the right one. Only amounts of one asset have an order.</summary>
    /// <exception cref="ArgumentNullException">One of the two is null: there is no amount to compare with.</exception>
    /// <exception cref="ArgumentException">The two are amounts of different assets.</exception>
    public static bool operator >=(XahauAmount left, XahauAmount right) => Compare(left, right) >= 0;

    private static int Compare(XahauAmount left, XahauAmount right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (!left.IsSameAsset(right))
            throw new ArgumentException("Only amounts of one asset have an order.", nameof(right));

        int sign = left.Sign;
        if (sign != right.Sign)
            return sign.CompareTo(right.Sign);
        // Equal numbers have equal parts; the comparison of sizes does not take zero.
        if (left._number == right._number)
            return 0;
        return left.AsQuantity().IsMoreThan(right.AsQuantity()) ? sign : -sign;
    }

    private int Sign => _number.Mantissa == 0 ? 0 : _number.Negative ? -1 : 1;

    /// <summary>The number and what it counts, with the texts as they are.</summary>
    public override string ToString() => IsNative ? $"{Value} drops of XAH" : $"{Value} {Currency}/{Issuer}";
}
