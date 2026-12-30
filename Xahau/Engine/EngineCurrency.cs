using System;
using System.Collections.Generic;

using Xahau.Models.Common;

using Xrpl.Amounts;

using static Xrpl.Models.Common.Common;

namespace Xahau.Engine;

/// <summary>Amounts, issues and path steps of Xahau as the engine takes them, and back. One for each quote.</summary>
/// <remarks>
/// <para>
/// The engine knows the native currency by the text <c>XRP</c>. That is XAH here, and a token is handed over as the
/// 40 hex digits of its code, so that no token, the one named <c>XRP</c> included, can be taken for it, and so that
/// two spellings of one code are one asset.
/// </para>
/// <para>
/// What comes back is spelled as it was first handed over: the transaction goes first. A code that was never handed
/// over is spelled as the node prints it.
/// </para>
/// </remarks>
internal sealed class EngineCurrency
{
    private const string Native = "XRP";

    // The 24 digits before and the 10 after the three bytes of a code of three characters.
    private const int CodeStart = 24;
    private const int CodeEnd = 30;

    private readonly Dictionary<string, string> _spellings = new(StringComparer.Ordinal);

    internal XrplAmount In(XahauAmount amount)
    {
        IssuedCurrency asset = amount.IsNative ? NativeAsset() : Token(amount.Currency, amount.Issuer);
        return XrplAmount.Parse(asset, amount.Value);
    }

    internal PathElement In(XahauPathStep step)
    {
        string? currency = step.Currency is null ? null : Code(step.Currency);
        return new PathElement(step.Account, currency, step.Issuer);
    }

    internal IssuedCurrency In(XahauIssue issue)
        => issue.IsNative ? NativeAsset() : Token(issue.Currency, issue.Issuer);

    internal XahauAmount Out(XrplAmount amount)
    {
        switch (amount.Kind)
        {
            case AmountKind.Xrp:
                long drops = (long)amount.StMantissa;
                return XahauAmount.Native(amount.IsNegative ? -drops : drops);

            case AmountKind.Iou:
                string bytes = amount.Asset.Currency;
                string spelling = _spellings.TryGetValue(bytes, out string? given) ? given : Printed(bytes);
                return XahauAmount.ReadToken(spelling, amount.Asset.Issuer, amount.ToString());

            default:
                throw new InvalidOperationException("Xahau has no multi-purpose tokens.");
        }
    }

    private static IssuedCurrency NativeAsset() => new() { Currency = Native };

    // An asset without an issuer is the native one to the engine: a token never goes in without.
    private IssuedCurrency Token(string currency, string? issuer)
    {
        ArgumentException.ThrowIfNullOrEmpty(issuer);
        string code = Code(currency);
        return code == Native
            ? throw new ArgumentException("XAH is the native currency and has no issuer.", nameof(currency))
            : new IssuedCurrency { Currency = code, Issuer = issuer };
    }

    private string Code(string currency)
    {
        string bytes = LedgerText.CurrencyBytes(currency);
        if (LedgerText.IsNativeCurrency(bytes))
            return Native;

        _spellings.TryAdd(bytes, currency);
        return bytes;
    }

    // to_string of a currency (UintTypes.h).
    private static string Printed(string bytes)
    {
        if (LedgerText.IsNoCurrency(bytes))
            return "1";
        if (bytes.AsSpan(0, CodeStart).IndexOfAnyExcept('0') >= 0 || bytes.AsSpan(CodeEnd).IndexOfAnyExcept('0') >= 0)
            return bytes;

        byte[] code = Convert.FromHexString(bytes.AsSpan(CodeStart, CodeEnd - CodeStart));
        string text = new(new[] { (char)code[0], (char)code[1], (char)code[2] });
        return text != LedgerText.NativeCode && text.AsSpan().IndexOfAnyExcept(LedgerText.CodeCharacters) < 0
            ? text
            : bytes;
    }
}
