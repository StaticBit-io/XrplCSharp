using System.Collections.Generic;

using Xahau.Models.Transactions;

using Xrpl.Client.Exceptions;

namespace Xahau.Quotes;

/// <summary>Stub.</summary>
public sealed class XahauPathQuotes
{
    internal XahauPathQuotes(XahauMarket market, IReadOnlyList<XahauPaymentQuote> quotes, IReadOnlyList<XahauUnquotedPath> unquoted)
    {
        Market = market;
        Quotes = quotes;
        Unquoted = unquoted;
    }

    /// <summary>Stub.</summary>
    public XahauMarket Market { get; }

    /// <summary>Stub.</summary>
    public IReadOnlyList<XahauPaymentQuote> Quotes { get; }

    /// <summary>Stub.</summary>
    public IReadOnlyList<XahauUnquotedPath> Unquoted { get; }

    /// <summary>Stub.</summary>
    public XahauPaymentQuote? BestFullDelivery => null;
}

/// <summary>Stub.</summary>
public sealed class XahauUnquotedPath
{
    internal XahauUnquotedPath(Payment transaction, XrplException error)
    {
        Transaction = transaction;
        Error = error;
    }

    /// <summary>Stub.</summary>
    public Payment Transaction { get; }

    /// <summary>Stub.</summary>
    public XrplException Error { get; }
}
