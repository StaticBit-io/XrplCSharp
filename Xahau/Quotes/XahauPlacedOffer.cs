using Xahau.Models.Common;

namespace Xahau.Quotes;

/// <summary>The rest of an offer that is placed in the book.</summary>
public sealed record XahauPlacedOffer
{
    internal XahauPlacedOffer(string offerId, XahauAmount takerPays, XahauAmount takerGets, XahauQuality quality)
    {
        OfferId = offerId;
        TakerPays = takerPays;
        TakerGets = takerGets;
        Quality = quality;
    }

    /// <summary>The id of the ledger object.</summary>
    public string OfferId { get; }

    /// <summary>What it asks for.</summary>
    public XahauAmount TakerPays { get; }

    /// <summary>What it gives.</summary>
    public XahauAmount TakerGets { get; }

    /// <summary>The price at which the ledger orders it.</summary>
    public XahauQuality Quality { get; }
}
