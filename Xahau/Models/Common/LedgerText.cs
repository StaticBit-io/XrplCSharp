using System;
using System.Globalization;
using System.Text.RegularExpressions;

using Xrpl.AddressCodec;

namespace Xahau.Models.Common;

/// <summary>A decimal number with no zeros at the end of its mantissa, so that equal numbers have equal parts.</summary>
internal readonly record struct LedgerNumber(bool Negative, ulong Mantissa, int Exponent);

/// <summary>The rules for the texts that amounts, issues and path steps are made of.</summary>
/// <remarks>No message repeats the text: somebody may have put a seed into the wrong place, and messages end up in logs.</remarks>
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

    /// <summary>ACCOUNT_ONE, which the ledger uses where an issuer stands for no account.</summary>
    private const string NoAccount = "rrrrrrrrrrrrrrrrrrrrBZbvji";

    /// <summary>What the node prints for the currency 0x00..01, its "no currency"; it does not read it back.</summary>
    private const string NoCurrencyText = "1";

    /// <summary>The characters that the node takes in a code of three (<c>UintTypes.h</c>).</summary>
    private const string CodeCharacters =
        "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789<>(){}[]|?!@#$%^&*";

    private static readonly string ZeroCurrency = new('0', 40);

    private static readonly string NoCurrency = new string('0', 39) + "1";

    [GeneratedRegex(@"\A-?[0-9]+\z")]
    private static partial Regex Drops();

    /// <summary>What <c>amountFromString</c> of the node takes (<c>STAmount.cpp</c>).</summary>
    [GeneratedRegex(@"\A[-+]?(0|[1-9][0-9]*)(?:\.([0-9]+))?(?:[eE][+-]?[0-9]+)?\z")]
    private static partial Regex NodeNumber();

    [GeneratedRegex(@"\A([-+])?(?=\.?[0-9])([0-9]*)(?:\.([0-9]*))?(?:[eE]([+-]?[0-9]+))?\z")]
    private static partial Regex Number();

    internal static long ParseDrops(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!Drops().IsMatch(value)
            || !long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long drops))
        {
            throw new ArgumentException(
                "This is not a number of drops: whole, in digits, and within a 64-bit integer.", nameof(value));
        }
        return drops;
    }

    internal static LedgerNumber ParseIssued(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Match match = Number().Match(value);
        if (!match.Success)
            throw new ArgumentException("The value is not a number.", nameof(value));

        string whole = match.Groups[2].Value;
        string fraction = match.Groups[3].Value;
        string all = (whole + fraction).TrimStart('0');
        string significant = all.TrimEnd('0');
        if (significant.Length == 0)
            return default;
        if (significant.Length > Digits)
            throw new ArgumentException($"The value has more than {Digits} significant digits.", nameof(value));

        int written = 0;
        bool readable = !match.Groups[4].Success
            || int.TryParse(match.Groups[4].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out written);
        long exponent = (long)written - fraction.Length + all.Length - significant.Length;
        long stored = exponent - (Digits - significant.Length);
        if (!readable || stored is < MinExponent or > MaxExponent)
            throw new ArgumentException("The value is outside the range of a token amount.", nameof(value));

        return new LedgerNumber(
            match.Groups[1].Value == "-", ulong.Parse(significant, CultureInfo.InvariantCulture), (int)exponent);
    }

    /// <summary>
    /// The 20 bytes of a currency code in upper-case hex: the form in which the three characters and the hex of
    /// one currency are the same text. Takes every code that can be read from the network.
    /// </summary>
    internal static string CurrencyBytes(string currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        if (currency == NativeCode)
            return ZeroCurrency;
        if (currency == NoCurrencyText)
            return NoCurrency;
        if (currency.Length == 40 && IsHex(currency))
            return currency.ToUpperInvariant();
        // A character above 0xFF does not fit in its byte and would silently become another currency.
        // Three zero characters would be the 20 zero bytes of XAH.
        if (currency.Length == 3 && currency[0] <= 0xFF && currency[1] <= 0xFF && currency[2] <= 0xFF
            && currency != "\0\0\0")
        {
            byte[] code = { (byte)currency[0], (byte)currency[1], (byte)currency[2] };
            return string.Concat(ZeroCurrency.AsSpan(0, 24), Convert.ToHexString(code), ZeroCurrency.AsSpan(0, 10));
        }
        throw new ArgumentException(
            "This is not a currency code: three characters or 40 hex digits.", nameof(currency));
    }

    /// <summary>
    /// <see cref="CurrencyBytes"/> for a value that is being made: also refuses what the node does not take.
    /// </summary>
    internal static string CreatedCurrencyBytes(string currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        if (currency == NoCurrencyText)
        {
            throw new ArgumentException(
                $"The node does not read this currency as {NoCurrencyText}; write it as {NoCurrency}.", nameof(currency));
        }
        if (currency.Length == 3 && currency != NativeCode && currency.AsSpan().IndexOfAnyExcept(CodeCharacters) >= 0)
        {
            throw new ArgumentException(
                "There is a character that the node does not take in a currency code.", nameof(currency));
        }

        string bytes = CurrencyBytes(currency);
        if (IsBadCurrency(bytes))
        {
            throw new ArgumentException(
                "The currency looks like XAH and is not: the node refuses it. XAH itself is written \"XAH\".",
                nameof(currency));
        }
        return bytes;
    }

    /// <summary>A currency code in a form that a node and the codec read, given one that a node prints.</summary>
    internal static string ReadableCurrency(string currency) => currency == NoCurrencyText ? NoCurrency : currency;

    internal static bool IsNoCurrency(string currencyBytes) => currencyBytes == NoCurrency;

    /// <summary>
    /// The bytes of the three letters XAH in either case, where a three-letter code stands: <c>isBadCurrency</c>
    /// of the node.
    /// </summary>
    private static bool IsBadCurrency(string currencyBytes)
    {
        ReadOnlySpan<char> bytes = currencyBytes;
        if (bytes[..24].IndexOfAnyExcept('0') >= 0 || bytes[30..].IndexOfAnyExcept('0') >= 0)
            return false;
        byte[] code = Convert.FromHexString(bytes[24..30]);
        // 0xDF folds a lower-case letter into its upper-case one.
        return (code[0] & 0xDF) == 'X' && (code[1] & 0xDF) == 'A' && (code[2] & 0xDF) == 'H';
    }

    internal static bool IsNativeCurrency(string currencyBytes) => currencyBytes == ZeroCurrency;

    internal static void CheckAccount(string address, string parameter)
    {
        ArgumentNullException.ThrowIfNull(address, parameter);
        if (!XrplCodec.IsValidClassicAddress(address))
            throw new ArgumentException("This is not a classic address.", parameter);
    }

    internal static void CheckIssuer(string issuer)
    {
        CheckAccount(issuer, nameof(issuer));
        if (issuer == ZeroAccount)
            throw new ArgumentException("The issuer cannot be the zero account.", nameof(issuer));
    }

    /// <summary>
    /// <see cref="CheckIssuer"/> for an issuer of a value that is being made. ACCOUNT_ONE is what the balance of a
    /// trust line has, so reading takes it; the node takes no amount of it from a transaction, and in the bytes of an
    /// issue it stands for a multi-purpose token.
    /// </summary>
    internal static void CheckCreatedIssuer(string issuer)
    {
        CheckIssuer(issuer);
        if (issuer == NoAccount)
            throw new ArgumentException("The issuer is ACCOUNT_ONE, which issues nothing.", nameof(issuer));
    }

    /// <summary>
    /// Refuses a number that the node's JSON parser does not read, though it is a number: it takes at most 32 digits
    /// that fit, read as one integer, into 64 bits, no leading zero, and digits on both sides of a point.
    /// </summary>
    internal static void CheckNodeValue(string value)
    {
        Match match = NodeNumber().Match(value);
        string digits = match.Groups[1].Value + match.Groups[2].Value;
        if (!match.Success
            || digits.Length > 32
            || !ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            throw new ArgumentException(
                "The node does not read the value like this; write it in scientific form, such as 15e-1 or 1e20.",
                nameof(value));
        }
    }

    /// <summary>The rules of <c>toStrand</c> for an account or issuer named in a path.</summary>
    internal static void CheckRoutable(string address, string parameter)
    {
        CheckAccount(address, parameter);
        if (address is ZeroAccount or NoAccount)
            throw new ArgumentException("A payment cannot be routed through the account of zeros or ACCOUNT_ONE.", parameter);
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
