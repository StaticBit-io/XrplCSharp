using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;

namespace Xahau.Models.Common;

/// <summary>
/// One step of a payment path: an account to ripple through, or the currency and issuer to change to. A path is a list
/// of steps, and <c>Paths</c> of a transaction a list of paths. Immutable.
/// </summary>
/// <remarks>
/// <para>
/// A ledger can hold steps that no payment can take, because the node looks at the shape of a path only when it
/// routes a payment, and the transaction that fails there stays in the ledger. Reading JSON takes every step that
/// has at least one valid member; <see cref="Create"/> makes only those that can be routed.
/// </para>
/// <para>
/// Equality compares the account, the 20 bytes of the currency and the issuer. It does not depend on whether the JSON
/// repeated <see cref="Type"/>.
/// </para>
/// </remarks>
[JsonConverter(typeof(XahauPathStepConverter))]
public sealed class XahauPathStep : IEquatable<XahauPathStep>
{
    private const int TypeAccount = 0x01;
    private const int TypeCurrency = 0x10;
    private const int TypeIssuer = 0x20;

    private readonly string? _currencyBytes;

    private XahauPathStep(string? account, string? currency, string? currencyBytes, string? issuer, bool writesType)
    {
        Account = account;
        Currency = currency;
        _currencyBytes = currencyBytes;
        Issuer = issuer;
        WritesType = writesType;
    }

    /// <summary>The account to ripple through, or <c>null</c>.</summary>
    public string? Account { get; }

    /// <summary>The currency to change to: <c>XAH</c>, three characters or 40 hex digits; or <c>null</c>.</summary>
    public string? Currency { get; }

    /// <summary>The issuer of that currency, or <c>null</c>.</summary>
    public string? Issuer { get; }

    /// <summary>
    /// The type byte of the step in the binary format: 0x01 for an account, 0x10 for a currency and 0x20 for an
    /// issuer, added up.
    /// </summary>
    public int Type
        => (Account is null ? 0 : TypeAccount)
            | (Currency is null ? 0 : TypeCurrency)
            | (Issuer is null ? 0 : TypeIssuer);

    /// <summary>Whether the JSON this step was read from had the <c>type</c> member, and so gets it again.</summary>
    internal bool WritesType { get; }

    /// <summary>A step that a payment can take.</summary>
    /// <param name="account">The classic address of an account, or <c>null</c>.</param>
    /// <param name="currency">A currency code, or <c>null</c>.</param>
    /// <param name="issuer">The classic address of an issuer, or <c>null</c>.</param>
    /// <exception cref="ArgumentException">
    /// All three are <c>null</c>; an account stands with a currency or an issuer; a text is not an address or a
    /// currency code that the node takes; the account or the issuer is the zero account or ACCOUNT_ONE; or XAH has an
    /// issuer.
    /// </exception>
    public static XahauPathStep Create(string? account, string? currency, string? issuer)
    {
        if (account is not null)
        {
            if (currency is not null || issuer is not null)
                throw new ArgumentException("A step through an account has neither a currency nor an issuer.");
            LedgerText.CheckRoutable(account, nameof(account));
        }
        string? bytes = currency is null ? null : LedgerText.CreatedCurrencyBytes(currency);
        if (issuer is not null)
        {
            LedgerText.CheckRoutable(issuer, nameof(issuer));
            if (bytes is not null && LedgerText.IsNativeCurrency(bytes))
                throw new ArgumentException("XAH is the native currency and has no issuer.", nameof(issuer));
        }
        return Make(account, currency, bytes, issuer, type: null);
    }

    /// <summary>Reads the members of the JSON form.</summary>
    internal static XahauPathStep Read(string? account, string? currency, string? issuer, int? type)
    {
        if (account is not null)
            LedgerText.CheckAccount(account, nameof(account));
        if (issuer is not null)
            LedgerText.CheckAccount(issuer, nameof(issuer));
        string? bytes = currency is null ? null : LedgerText.CurrencyBytes(currency);
        return Make(account, currency, bytes, issuer, type);
    }

    private static XahauPathStep Make(string? account, string? currency, string? bytes, string? issuer, int? type)
    {
        if (account is null && currency is null && issuer is null)
            throw new ArgumentException("A path step needs at least one of account, currency and issuer.");

        XahauPathStep step = new(account, currency, bytes, issuer, type is not null);
        if (type is not null && type != step.Type)
            throw new ArgumentException($"The type {type} of a path step contradicts its members, which make {step.Type}.");
        return step;
    }

    /// <inheritdoc />
    public bool Equals(XahauPathStep? other)
        => other is not null
            && Account == other.Account
            && Issuer == other.Issuer
            && _currencyBytes == other._currencyBytes;

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as XahauPathStep);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Account, _currencyBytes, Issuer);

    /// <summary>Whether two steps are equal.</summary>
    public static bool operator ==(XahauPathStep? left, XahauPathStep? right) => Equals(left, right);

    /// <summary>Whether two steps differ.</summary>
    public static bool operator !=(XahauPathStep? left, XahauPathStep? right) => !Equals(left, right);

    /// <summary>The members that the step has.</summary>
    public override string ToString()
    {
        List<string> parts = new();
        if (Account is not null)
            parts.Add("account=" + Account);
        if (Currency is not null)
            parts.Add("currency=" + Currency);
        if (Issuer is not null)
            parts.Add("issuer=" + Issuer);
        return string.Join(' ', parts);
    }
}
