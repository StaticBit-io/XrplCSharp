using Xahau.Models.Common;

namespace Xahau.Quotes;

/// <summary>The rest of an offer that is placed in the book.</summary>
/// <param name="OfferId">The id of the ledger object.</param>
/// <param name="TakerPays">What it asks for.</param>
/// <param name="TakerGets">What it gives.</param>
/// <param name="Quality">The price at which the ledger orders it.</param>
public sealed record XahauPlacedOffer(string OfferId, XahauAmount TakerPays, XahauAmount TakerGets, XahauQuality Quality);
