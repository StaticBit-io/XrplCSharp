using System;

namespace Xahau.Quotes;

/// <summary>An amendment of the network, as far as a quote is concerned.</summary>
/// <param name="Id">The id in the ledger, 64 upper-case hex digits.</param>
/// <param name="Name">The name; null for an amendment the library does not know.</param>
/// <param name="IsSupported">See <see cref="IsSupported"/>.</param>
/// <param name="MajoritySince">
/// Since when the amendment has had a majority; null for an amendment that is not listed for its majority.
/// </param>
public sealed record XahauMarketAmendment(string Id, string? Name, bool IsSupported, DateTimeOffset? MajoritySince)
{
    /// <summary>
    /// Whether this version of the library quotes under the amendment. False for one it does not know; for one that the
    /// release it was written for does not support, which has a <see cref="Name"/> and, like an unknown one, can be
    /// accepted by its id; and for one whose behaviour it does not have, which cannot. True for one that is in the way
    /// only because it is not enabled.
    /// </summary>
    public bool IsSupported { get; init; } = IsSupported;
}
