using System;
using System.Collections.Generic;
using System.Linq;

using Xahau.Models.Methods;

namespace Xahau.Quotes;

/// <summary>Which ledger a market is loaded at, and how much may be read for it.</summary>
public sealed record XahauMarketOptions
{
    private readonly XahauLedgerSpecifier? _ledger;
    private readonly int _bookDepth = 50;
    private readonly int _maxBookDepth = MaxDepth;
    private readonly int _maxParallelRequests = 4;
    private readonly int _maxRequests = 5_000;
    private readonly IReadOnlyCollection<string> _acceptedAmendments = [];

    private const int MaxDepth = 400;

    /// <summary>
    /// The validated ledger to load; null for the last one. A name other than "validated" is an
    /// <see cref="ArgumentException"/>.
    /// </summary>
    public XahauLedgerSpecifier? Ledger
    {
        get => _ledger;
        init => _ledger = value?.Name is null or "validated"
            ? value
            : throw new ArgumentException("A market is loaded at a validated ledger.", nameof(Ledger));
    }

    /// <summary>Offers read of each book, 1 to 400.</summary>
    public int BookDepth
    {
        get => _bookDepth;
        init => _bookDepth = InRange(value, MaxDepth, nameof(BookDepth));
    }

    /// <summary>
    /// How deep <c>QuoteAsync</c> may go when the first depth was not enough, <see cref="BookDepth"/> to 400.
    /// </summary>
    public int MaxBookDepth
    {
        get => _maxBookDepth;
        init => _maxBookDepth = InRange(value, MaxDepth, nameof(MaxBookDepth));
    }

    /// <summary>Requests at the same time, 1 to 16.</summary>
    public int MaxParallelRequests
    {
        get => _maxParallelRequests;
        init => _maxParallelRequests = InRange(value, 16, nameof(MaxParallelRequests));
    }

    /// <summary>
    /// Requests in all, 1 and up. What is missing when they are used up is unknown. A market takes three before anything
    /// else: the ledger, its amendments and its fees; with fewer the load fails.
    /// </summary>
    public int MaxRequests
    {
        get => _maxRequests;
        init => _maxRequests = InRange(value, int.MaxValue, nameof(MaxRequests));
    }

    /// <summary>
    /// Ids of amendments that the library does not know, or that its release does not support, and that the caller takes
    /// responsibility for.
    /// </summary>
    public IReadOnlyCollection<string> AcceptedAmendments
    {
        get => _acceptedAmendments;
        init
        {
            ArgumentNullException.ThrowIfNull(value, nameof(AcceptedAmendments));
            _acceptedAmendments = value.ToList().AsReadOnly();
        }
    }

    /// <summary>
    /// The relation of the two depths, looked at when the options are used: while they are being set, one of the two is
    /// still its default.
    /// </summary>
    internal void CheckDepths()
    {
        if (MaxBookDepth < BookDepth)
        {
            throw new ArgumentException(
                $"{nameof(MaxBookDepth)} is {MaxBookDepth}, below {nameof(BookDepth)}, which is {BookDepth}.",
                nameof(MaxBookDepth));
        }
    }

    private static int InRange(int value, int max, string name)
        => value >= 1 && value <= max
            ? value
            : throw new ArgumentOutOfRangeException(name, value, $"{name} is from 1 to {max}.");
}
