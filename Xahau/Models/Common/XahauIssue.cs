using System;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;

namespace Xahau.Models.Common;

/// <summary>A currency without a value: XAH, or a token of an issuer. Immutable.</summary>
/// <remarks>
/// Equality compares the 20 bytes of the currency, so that three characters equal their hex form, and the issuer.
/// </remarks>
[JsonConverter(typeof(XahauIssueConverter))]
public sealed class XahauIssue : IEquatable<XahauIssue>
{
    private readonly string _currencyBytes;

    private XahauIssue(string currency, string currencyBytes, string? issuer)
    {
        Currency = currency;
        _currencyBytes = currencyBytes;
        Issuer = issuer;
    }

    /// <summary>XAH.</summary>
    public static XahauIssue Native { get; } =
        new(LedgerText.NativeCode, LedgerText.CurrencyBytes(LedgerText.NativeCode), null);

    /// <summary>Whether this is XAH.</summary>
    public bool IsNative => Issuer is null;

    /// <summary><c>XAH</c>, or the currency code of the token: three characters or 40 hex digits.</summary>
    public string Currency { get; }

    /// <summary>The issuer of the token; <c>null</c> for XAH.</summary>
    public string? Issuer { get; }

    /// <summary>A token.</summary>
    /// <remarks>Refuses what the node refuses. Reading JSON takes more, everything that a ledger can hold.</remarks>
    /// <param name="currency">
    /// Three letters, digits or <c>&lt;&gt;(){}[]|?!@#$%^&amp;*</c>, or 40 hex digits; not XAH.
    /// </param>
    /// <param name="issuer">The classic address of the issuer; not the zero account and not ACCOUNT_ONE.</param>
    /// <exception cref="ArgumentException">
    /// The currency is XAH, looks like it, is 0x00..01 or is not a currency code, or the issuer is not an account
    /// or is the zero account or ACCOUNT_ONE.
    /// </exception>
    public static XahauIssue Issued(string currency, string issuer)
    {
        string bytes = LedgerText.CreatedCurrencyBytes(currency);
        if (LedgerText.IsNoCurrency(bytes))
            throw new ArgumentException("The node takes no issue of the currency 0x00..01.", nameof(currency));
        XahauIssue issue = Token(currency, bytes, issuer);
        LedgerText.CheckCreatedIssuer(issuer);
        return issue;
    }

    private static XahauIssue Token(string currency, string bytes, string issuer)
    {
        if (LedgerText.IsNativeCurrency(bytes))
            throw new ArgumentException("XAH is the native currency and has no issuer.", nameof(currency));
        LedgerText.CheckIssuer(issuer);
        return new XahauIssue(currency, bytes, issuer);
    }

    /// <summary>Reads the two members of the JSON form.</summary>
    internal static XahauIssue Read(string currency, string? issuer)
    {
        string bytes = LedgerText.CurrencyBytes(currency);
        if (issuer is not null)
            return Token(currency, bytes, issuer);

        if (!LedgerText.IsNativeCurrency(bytes))
            throw new ArgumentException($"The token '{currency}' needs an issuer; only XAH has none.", nameof(issuer));
        // The text is kept when it is another spelling of XAH, such as the 40 zeros.
        return currency == LedgerText.NativeCode ? Native : new XahauIssue(currency, bytes, null);
    }

    /// <inheritdoc />
    public bool Equals(XahauIssue? other)
        => other is not null && Issuer == other.Issuer && _currencyBytes == other._currencyBytes;

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as XahauIssue);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Issuer, _currencyBytes);

    /// <summary>Whether two issues are equal.</summary>
    public static bool operator ==(XahauIssue? left, XahauIssue? right) => Equals(left, right);

    /// <summary>Whether two issues differ.</summary>
    public static bool operator !=(XahauIssue? left, XahauIssue? right) => !Equals(left, right);

    /// <summary><c>XAH</c>, or the currency code and the issuer.</summary>
    public override string ToString() => IsNative ? Currency : $"{Currency}/{Issuer}";
}
