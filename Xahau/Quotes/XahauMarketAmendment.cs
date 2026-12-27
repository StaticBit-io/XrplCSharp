using System;

namespace Xahau.Quotes;

/// <summary>An amendment of the network, as far as a quote is concerned.</summary>
/// <param name="Id">The id in the ledger, 64 upper-case hex digits.</param>
/// <param name="Name">The name; null for an amendment the library does not know.</param>
/// <param name="IsSupported">
/// Whether the library can quote under it; false for one it does not know and for one whose behaviour it does not have.
/// </param>
/// <param name="MajoritySince">
/// Since when the amendment has had a majority; null for an amendment that is not listed for its majority.
/// </param>
public sealed record XahauMarketAmendment(string Id, string? Name, bool IsSupported, DateTimeOffset? MajoritySince);
