using System;
using System.Globalization;
using System.Linq;
using System.Text;

using Xahau.Models.Common;
using Xahau.Models.Metadata;

namespace Xahau.Examples.Explorer;

/// <summary>Values of the ledger as a reader wants to see them.</summary>
internal static class Text
{
    private const decimal DropsPerXah = 1_000_000m;

    internal static string Xah(long drops) => (drops / DropsPerXah).ToString("0.######", CultureInfo.InvariantCulture) + " XAH";

    internal static string Amount(XahauAmount? amount)
        => amount is null ? "-"
            : amount.TryGetDrops(out long drops) ? Xah(drops)
            : $"{amount.Value} {Currency(amount.Currency)} of {amount.Issuer}";

    internal static string Delivered(XahauDeliveredAmount delivered)
        => delivered.Amount is XahauAmount amount ? Amount(amount) : "unavailable";

    /// <summary>What a hook said when it ended: text when the bytes are text, otherwise hex.</summary>
    internal static string Said(HookExecution hook)
        => hook.ReturnData.Length == 0 ? ""
            : hook.ReturnText is string text ? $" \"{Printable(text)}\""
            : $" 0x{Convert.ToHexString(hook.ReturnData.Span)}";

    /// <summary>Text that others wrote must not move the cursor or start a line of its own.</summary>
    internal static string Printable(string text)
        => text.Any(char.IsControl)
            ? string.Concat(text.Select(c => char.IsControl(c) ? $"\\u{(int)c:x4}" : c.ToString()))
            : text;

    private static string Currency(string code)
    {
        if (code.Length != 40)
            return Printable(code);
        byte[] bytes = Convert.FromHexString(code);
        int length = Array.FindLastIndex(bytes, b => b != 0) + 1;
        return length > 0 && bytes.Take(length).All(b => b is >= 0x20 and < 0x7F)
            ? Encoding.ASCII.GetString(bytes, 0, length)
            : code;
    }
}
