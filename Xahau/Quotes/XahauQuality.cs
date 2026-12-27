using System;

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
    /// <summary>From the last 16 digits of a <c>BookDirectory</c> of this book.</summary>
    /// <param name="bookDirectory">The 64 hex digits.</param>
    /// <param name="takerPays">What the offers of the book ask for.</param>
    /// <param name="takerGets">What the offers of the book give.</param>
    public static XahauQuality FromBookDirectory(string bookDirectory, XahauIssue takerPays, XahauIssue takerGets)
        => throw new NotImplementedException();

    /// <summary>Whether an offer at this price is better for who takes it than one at <paramref name="other"/>.</summary>
    /// <param name="other">A quality of the same book.</param>
    /// <exception cref="ArgumentException">The quality of another book, the opposite one included.</exception>
    public bool IsBetterThan(XahauQuality other) => throw new NotImplementedException();
}
