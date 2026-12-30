using Xrpl.Client.Exceptions;

namespace Xahau.Quotes;

/// <summary>The quote is exact as far as the caller asks for it, and its result is not <c>tesSUCCESS</c>.</summary>
public sealed class XahauQuoteNotSuccessfulException : XrplException
{
    internal XahauQuoteNotSuccessfulException(XahauQuote quote, string engineResult)
        : base($"The transaction would not succeed: {engineResult}.")
    {
        Quote = quote;
        EngineResult = engineResult;
    }

    /// <summary>The quote.</summary>
    public XahauQuote Quote { get; }

    /// <summary>The code that the ledger would give.</summary>
    public string EngineResult { get; }
}
