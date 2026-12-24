using System;
using System.Globalization;
using System.Text.RegularExpressions;

using Xrpl.AddressCodec;

namespace Xahau.Models.Common;

/// <summary>A decimal number with no zeros at the end of its mantissa, so that equal numbers have equal parts.</summary>
internal readonly record struct LedgerNumber(bool Negative, ulong Mantissa, int Exponent);

/// <summary>The rules for the texts that amounts, issues and path steps are made of.</summary>
internal static partial class LedgerText
{
    internal const string NativeCode = "XAH";

    /// <summary>All the drops there can be; the binary format refuses more.</summary>
    internal const long MaxDrops = 100_000_000_000_000_000L;

    // The range of an issued value once its mantissa has 16 digits, as the binary format stores it.
    private const int Digits = 16;
    private const int MinExponent = -96;
    private const int MaxExponent = 80;

    private const string ZeroAccount = "rrrrrrrrrrrrrrrrrrrrrhoLvTp";

    private static readonly string ZeroCurrency = new('0', 40);

    [GeneratedRegex(@"\A-?[0-9]+\z")]
    private static partial Regex Drops();

    [GeneratedRegex(@"\A([-+])?(?=\.?[0-9])([0-9]*)(?:\.([0-9]*))?(?:[eE]([+-]?[0-9]+))?\z")]
    private static partial Regex Number();

    internal static long ParseDrops(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!Drops().IsMatch(value)
            || !long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long drops)
            || drops is > MaxDrops or < -MaxDrops)
        {
            throw new ArgumentException(
                $"'{value}' is not a number of drops: whole, in digits, at most {MaxDrops} either way.", nameof(value));
        }
        return drops;
    }

    internal static LedgerNumber ParseIssued(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Match match = Number().Match(value);
        if (!match.Success)
            throw new ArgumentException($"The value '{value}' is not a number.", nameof(value));

        string whole = match.Groups[2].Value;
        string fraction = match.Groups[3].Value;
        string all = (whole + fraction).TrimStart('0');
        string significant = all.TrimEnd('0');
        if (significant.Length == 0)
            return default;
        if (significant.Length > Digits)
            throw new ArgumentException($"The value '{value}' has more than {Digits} significant digits.", nameof(value));

        int written = 0;
        bool readable = !match.Groups[4].Success
            || int.TryParse(match.Groups[4].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out written);
        long exponent = (long)written - fraction.Length + all.Length - significant.Length;
        long stored = exponent - (Digits - significant.Length);
        if (!readable || stored is < MinExponent or > MaxExponent)
            throw new ArgumentException($"The value '{value}' is outside the range of a token amount.", nameof(value));

        return new LedgerNumber(
            match.Groups[1].Value == "-", ulong.Parse(significant, CultureInfo.InvariantCulture), (int)exponent);
    }

    /// <summary>
    /// The 20 bytes of a currency code in upper-case hex: the form in which the three characters and the hex of
    /// one currency are the same text.
    /// </summary>
    internal static string CurrencyBytes(string currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        if (currency == NativeCode)
            return ZeroCurrency;
        if (currency.Length == 40 && IsHex(currency))
            return currency.ToUpperInvariant();
        // A character above 0xFF does not fit in its byte and would silently become another currency.
        if (currency.Length == 3 && currency[0] <= 0xFF && currency[1] <= 0xFF && currency[2] <= 0xFF)
        {
            byte[] code = { (byte)currency[0], (byte)currency[1], (byte)currency[2] };
            return string.Concat(ZeroCurrency.AsSpan(0, 24), Convert.ToHexString(code), ZeroCurrency.AsSpan(0, 10));
        }
        throw new ArgumentException(
            $"'{currency}' is not a currency code: three characters or 40 hex digits.", nameof(currency));
    }

    internal static bool IsNativeCurrency(string currencyBytes) => currencyBytes == ZeroCurrency;

    internal static void CheckAccount(string address, string parameter)
    {
        ArgumentNullException.ThrowIfNull(address, parameter);
        if (!XrplCodec.IsValidClassicAddress(address))
            throw new ArgumentException($"'{address}' is not a classic address.", parameter);
    }

    internal static void CheckIssuer(string issuer)
    {
        CheckAccount(issuer, nameof(issuer));
        if (issuer == ZeroAccount)
            throw new ArgumentException("The issuer cannot be the zero account.", nameof(issuer));
    }

    private static bool IsHex(string text)
    {
        foreach (char c in text)
        {
            if (!char.IsAsciiHexDigit(c))
                return false;
        }
        return true;
    }
}
