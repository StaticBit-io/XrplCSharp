using System.Collections.Generic;
using System.Linq;

using Xrpl.Client.Exceptions;

namespace Xahau.Quotes;

/// <summary>The ledger may differ from the quote for a reason that the caller has not accepted.</summary>
public sealed class XahauQuoteNotExactException : XrplException
{
    internal XahauQuoteNotExactException(XahauQuote quote, IReadOnlyList<XahauReservation> reservations)
        : base("The quote is not exact: " + string.Join(" ", reservations.Select(Describe)))
    {
        Quote = quote;
        Reservations = reservations;
    }

    /// <summary>The quote.</summary>
    public XahauQuote Quote { get; }

    /// <summary>The reservations that were not accepted, each with the accounts for which it was not.</summary>
    public IReadOnlyList<XahauReservation> Reservations { get; }

    private static string Describe(XahauReservation reservation)
        => reservation.Accounts.Count == 0
            ? $"{reservation.Kind}: {reservation.Detail}"
            : $"{reservation.Kind} ({string.Join(", ", reservation.Accounts)}): {reservation.Detail}";
}
