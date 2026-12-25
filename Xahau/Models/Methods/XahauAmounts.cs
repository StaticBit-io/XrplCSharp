using System;

using Xahau.Models.Common;

namespace Xahau.Models.Methods;

/// <summary>Makes amounts from answers that give the number and the token apart.</summary>
internal static class XahauAmounts
{
    internal static XahauAmount? Token(string? currency, string? issuer, string? value)
    {
        if (currency is null || issuer is null || value is null)
            return null;
        try
        {
            return XahauAmount.ReadToken(currency, issuer, value);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    internal static XahauAmount? Drops(string value)
    {
        try
        {
            return XahauAmount.Drops(value);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
