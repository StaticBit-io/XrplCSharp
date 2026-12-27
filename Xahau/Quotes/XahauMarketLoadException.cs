using System;

using Xrpl.Client.Exceptions;

namespace Xahau.Quotes;

/// <summary>
/// A market could not be loaded: an answer was about another ledger or object than asked, or about a ledger that is not
/// validated.
/// </summary>
public sealed class XahauMarketLoadException : XrplException
{
    internal XahauMarketLoadException(string message, string? command = null, Exception? innerException = null)
        : base(message, innerException)
        => Command = command;

    /// <summary>The command whose answer it is; null when it is not about one answer.</summary>
    public string? Command { get; }
}
