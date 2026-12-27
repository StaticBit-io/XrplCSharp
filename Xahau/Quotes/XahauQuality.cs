using System;
using System.Globalization;
using System.Linq;

using Xahau.Models.Common;

namespace Xahau.Quotes;

/// <summary>
/// The price of an offer in one book as the ledger orders it. A smaller <see cref="Value"/> is better for who takes the
/// offer.
/// </summary>
/// <param name="Value">The price as the ledger stores it, the last 8 bytes of a <c>BookDirectory</c>.</param>
/// <param name="TakerPays">What the offers of the book ask for.</param>
/// <param name="TakerGets">What the offers of the book give.</param>
public sealed record XahauQuality(ulong Value, XahauIssue TakerPays, XahauIssue TakerGets)
{
    private readonly ulong _value = Priced(Value);
    private readonly XahauIssue _takerPays = TakerPays ?? throw new ArgumentNullException(nameof(TakerPays));
    private readonly XahauIssue _takerGets = TakerGets ?? throw new ArgumentNullException(nameof(TakerGets));

    /// <summary>The price as the ledger stores it, the last 8 bytes of a <c>BookDirectory</c>. Never 0.</summary>
    public ulong Value
    {
        get => _value;
        init => _value = Priced(value);
    }

    /// <summary>What the offers of the book ask for.</summary>
    public XahauIssue TakerPays
    {
        get => _takerPays;
        init => _takerPays = value ?? throw new ArgumentNullException(nameof(TakerPays));
    }

    /// <summary>What the offers of the book give.</summary>
    public XahauIssue TakerGets
    {
        get => _takerGets;
        init => _takerGets = value ?? throw new ArgumentNullException(nameof(TakerGets));
    }

    /// <summary>From the last 16 digits of a <c>BookDirectory</c> of this book.</summary>
    /// <param name="bookDirectory">The 64 hex digits.</param>
    /// <param name="takerPays">What the offers of the book ask for.</param>
    /// <param name="takerGets">What the offers of the book give.</param>
    public static XahauQuality FromBookDirectory(string bookDirectory, XahauIssue takerPays, XahauIssue takerGets)
    {
        ArgumentNullException.ThrowIfNull(bookDirectory);
        if (bookDirectory.Length != 64 || !bookDirectory.All(char.IsAsciiHexDigit))
            throw new ArgumentException("A BookDirectory is 64 hex digits.", nameof(bookDirectory));

        ulong value = ulong.Parse(bookDirectory.AsSpan(48), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return value != 0
            ? new XahauQuality(value, takerPays, takerGets)
            : throw new ArgumentException(
                "These digits are 0, which is no price: this is not a directory of offers of a book.",
                nameof(bookDirectory));
    }

    /// <summary>Whether an offer at this price is better for who takes it than one at <paramref name="other"/>.</summary>
    /// <param name="other">A quality of the same book.</param>
    /// <exception cref="ArgumentException">The quality of another book, the opposite one included.</exception>
    public bool IsBetterThan(XahauQuality other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (TakerPays != other.TakerPays || TakerGets != other.TakerGets)
            throw new ArgumentException("Qualities of two books have no order.", nameof(other));
        return Value < other.Value;
    }

    // 0 is below every price, so that it would pass for the best one.
    private static ulong Priced(ulong value)
        => value != 0 ? value : throw new ArgumentOutOfRangeException(nameof(Value), value, "A quality is not 0.");
}
