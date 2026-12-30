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
        Require(
            IsSuccess == (forecastTotal is not null) && IsSuccess == (isFilled is not null),
            "A success has its forecast and says whether it is filled, and nothing else does.");
        Require(IsSuccess || placed is null, "Only a success places an offer.");
        Require(isFilled != true || placed is null, "Nothing is left of a filled offer to place.");
        Transaction = transaction;
        ForecastTotal = forecastTotal;
        Placed = placed;
        IsFilled = isFilled;
    }

    /// <inheritdoc />
    public override OfferCreate Transaction { get; }

    /// <summary>
    /// A forecast: <see cref="XahauQuote.Spent"/>, and what the placed rest would cost if it were taken whole at today's
    /// transfer rate, without <c>Fee</c>; null unless <c>tesSUCCESS</c>. Nothing holds the ledger to it. Where offers
    /// of the sender's own are taken it follows <see cref="XahauQuote.Spent"/>, which does not take off what came back
    /// through them. See <see cref="XahauMarket.LargestTakerGets"/>.
    /// </summary>
    public XahauAmount? ForecastTotal { get; }

    /// <summary>
    /// The rest in the book; null when nothing is placed, and when the result is not known: look at
    /// <see cref="XahauQuote.EngineResult"/> first.
    /// </summary>
    public XahauPlacedOffer? Placed { get; }

    /// <summary>
    /// Whether the offer exchanged all it was for: <c>TakerPays</c> received whole or, with <c>tfSell</c>,
    /// <c>TakerGets</c> given whole. False also when the rest was dropped and nothing is placed: the funds ran out, the
    /// tick size rounded the rest to zero, or the reserve was not there to place it. Null unless <c>tesSUCCESS</c>.
    /// </summary>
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
