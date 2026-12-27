using System;

using Xahau.Models.Common;
using Xahau.Models.Transactions;

namespace Xahau.Quotes;

/// <summary>What an offer would do.</summary>
public sealed class XahauOfferQuote : XahauQuote
{
    internal XahauOfferQuote(OfferCreate transaction, QuoteValues values, XahauAmount? forecastTotal = null,
        XahauPlacedOffer? placed = null, bool? isFilled = null)
        : base(values)
    {
        if (!IsSuccess && (forecastTotal is not null || placed is not null || isFilled is not null))
            throw new ArgumentException("Only a success has a forecast, a placed rest and a fill.");
        Transaction = transaction;
        ForecastTotal = forecastTotal;
        Placed = placed;
        IsFilled = isFilled;
    }

    /// <inheritdoc />
    public override OfferCreate Transaction { get; }

    /// <summary>
    /// A forecast: <see cref="XahauQuote.Spent"/>, and what the placed rest would cost if it were taken whole at today's
    /// transfer rate, without <c>Fee</c>. Nothing holds the ledger to it. See
    /// <see cref="XahauMarket.LargestTakerGets"/>.
    /// </summary>
    public XahauAmount? ForecastTotal { get; }

    /// <summary>The rest in the book; null when nothing is placed.</summary>
    public XahauPlacedOffer? Placed { get; }

    /// <summary>Whether nothing was left of the offer; null unless <c>tesSUCCESS</c>.</summary>
    public bool? IsFilled { get; }

    /// <inheritdoc />
    public override XahauOfferQuote RequireExact(params XahauAccepted[] accepted)
    {
        CheckExact(accepted);
        return this;
    }

    /// <inheritdoc />
    public override XahauOfferQuote RequireSuccess(params XahauAccepted[] accepted)
    {
        CheckSuccess(accepted);
        return this;
    }
}
