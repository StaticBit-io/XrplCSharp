using System;
using System.Collections.Generic;

using Xrpl.Client.Exceptions;

namespace Xahau.Quotes;

/// <summary>
/// The library cannot say what the network would do: the amendments of the ledger, or the transaction, need behaviour
/// that it does not have. So also for a transaction that would leave a line with less on it than is locked, which the
/// node refuses after the engine; it can happen when all that is not locked is spent and the lock has more digits than
/// the balance keeps.
/// </summary>
public sealed class XahauQuoteUnsupportedException : XrplException
{
    internal XahauQuoteUnsupportedException(
        string message, IReadOnlyList<XahauMarketAmendment>? amendments = null, Exception? inner = null)
        : base(message, inner)
    {
        Amendments = amendments ?? Array.Empty<XahauMarketAmendment>();
    }

    /// <summary>
    /// Every amendment that stands in the way: enabled and unknown or not supported, or not enabled although the library
    /// needs it. Empty when the reason is the transaction.
    /// </summary>
    public IReadOnlyList<XahauMarketAmendment> Amendments { get; }
}
