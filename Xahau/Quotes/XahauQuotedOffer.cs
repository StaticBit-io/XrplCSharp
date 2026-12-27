using Xahau.Models.Common;

namespace Xahau.Quotes;

/// <summary>What a transaction does to an offer in the book.</summary>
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
/// <param name="OfferId">The id of the ledger object.</param>
/// <param name="Owner">The account that placed it.</param>
/// <param name="Change">What happens to it.</param>
/// <param name="TakerPays">What is left of what it asks for; null when the offer is gone.</param>
/// <param name="TakerGets">What is left of what it gives; null when the offer is gone.</param>
/// <param name="Received">What its owner receives.</param>
/// <param name="Paid">What its owner pays.</param>
public sealed record XahauQuotedOffer(string OfferId, string Owner, XahauOfferChange Change,
    XahauAmount? TakerPays, XahauAmount? TakerGets, XahauAmount Received, XahauAmount Paid);
