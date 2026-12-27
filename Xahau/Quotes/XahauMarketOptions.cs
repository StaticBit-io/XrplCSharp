using System.Collections.Generic;

using Xahau.Models.Methods;

namespace Xahau.Quotes;

/// <summary>Which ledger a market is loaded at, and how much may be read for it.</summary>
public sealed record XahauMarketOptions
{
    /// <summary>
    /// The validated ledger to load; null for the last one. A name other than "validated" is an
    /// <see cref="System.ArgumentException"/>.
    /// </summary>
    public XahauLedgerSpecifier? Ledger { get; init; }

    /// <summary>Offers read of each book, 1 to 400.</summary>
    public int BookDepth { get; init; } = 50;

    /// <summary>
    /// How deep <c>QuoteAsync</c> may go when the first depth was not enough, <see cref="BookDepth"/> to 400.
    /// </summary>
    public int MaxBookDepth { get; init; } = 400;

    /// <summary>Requests at the same time, 1 to 16.</summary>
    public int MaxParallelRequests { get; init; } = 4;

    /// <summary>Requests in all, 1 and up. What is missing when they are used up is unknown.</summary>
    public int MaxRequests { get; init; } = 5_000;

    /// <summary>Ids of amendments that the library does not know and that the caller takes responsibility for.</summary>
    public IReadOnlyCollection<string> AcceptedAmendments { get; init; } = [];

    internal void CheckDepths()
    {
    }
}
