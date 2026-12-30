using Xahau.Models.Common;

namespace Xahau.Quotes;

/// <summary>What a transaction does to an offer in the book.</summary>
/// <remarks>A later version can have more values. Do not ignore one that you do not know.</remarks>
public enum XahauOfferChange
{
    /// <summary>It is taken whole.</summary>
    Taken,

    /// <summary>A part of it is taken and the rest stays.</summary>
    TakenInPart,

    /// <summary>Its owner does not hold what it gives, or not the rest of it, and it is removed.</summary>
    Unfunded,

    /// <summary>Its expiration has passed and it is removed.</summary>
    Expired,

    /// <summary>It asks for nothing or gives nothing and it is removed.</summary>
    Empty,

    /// <summary>A trust line of what it asks for is deep-frozen and it is removed.</summary>
    DeepFrozen,

    /// <summary>Its owner funds so little of it that taking that would give a better price than its own, and it is removed.</summary>
    TooSmall,

    /// <summary>The issuer of what it asks for requires an authorization that its owner does not have, and it is removed.</summary>
    Unauthorized,

    /// <summary>An offer of the sender that the new offer of the sender would have taken: it is removed and not taken.</summary>
    SelfCrossed,

    /// <summary>The transaction cancels it by <c>OfferSequence</c> or <c>OfferID</c>.</summary>
    Cancelled,
}

/// <summary>An offer of the book that a transaction takes, changes or removes.</summary>
public sealed record XahauQuotedOffer
{
    internal XahauQuotedOffer(string offerId, string owner, XahauOfferChange change,
        XahauAmount? takerPays, XahauAmount? takerGets, XahauAmount received, XahauAmount paid)
    {
        OfferId = offerId;
        Owner = owner;
        Change = change;
        TakerPays = takerPays;
        TakerGets = takerGets;
        Received = received;
        Paid = paid;
    }

    /// <summary>The id of the ledger object.</summary>
    public string OfferId { get; }

    /// <summary>The account that placed it.</summary>
    public string Owner { get; }

    /// <summary>What happens to it.</summary>
    public XahauOfferChange Change { get; }

    /// <summary>What is left of what it asks for; null when the offer is gone.</summary>
    public XahauAmount? TakerPays { get; }

    /// <summary>What is left of what it gives; null when the offer is gone.</summary>
    public XahauAmount? TakerGets { get; }

    /// <summary>What its owner receives: what is taken off what the offer asks for.</summary>
    public XahauAmount Received { get; }

    /// <summary>
    /// What its owner gives: what is taken off what the offer gives. A transfer fee that the owner pays on top is not in
    /// it; all that leaves the owner's balance is in
    /// <see cref="XahauQuote.Lines"/>, for XAH in <see cref="XahauQuote.Accounts"/>.
    /// </summary>
    public XahauAmount Paid { get; }
}
