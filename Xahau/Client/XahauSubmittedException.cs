using System;

using Xrpl.Client.Exceptions;

namespace Xahau.Client;

/// <summary>
/// A submission did not end with success, and the transaction may have reached the network. <b>Every other exception of a method
/// that submits says that this call submitted nothing.</b>
/// </summary>
/// <remarks>
/// There are three kinds and no more, so one <c>catch</c> of this class covers all that needs care before the same thing is done
/// again:
/// <list type="bullet">
/// <item><see cref="XahauTransactionFailedException"/>: it failed for good;</item>
/// <item><see cref="XahauTransactionExpiredException"/>: it was not applied and never will be;</item>
/// <item><see cref="XahauOutcomeUnknownException"/>: it may have been applied or can still be, also when the caller cancelled. Keep
/// its <see cref="XahauOutcomeUnknownException.Pending"/>.</item>
/// </list>
/// </remarks>
public abstract class XahauSubmittedException : XrplException
{
    private protected XahauSubmittedException(string message, string hash, Exception? innerException = null)
        : base(message, innerException)
        => Hash = hash;

    /// <summary>The id of the transaction.</summary>
    public string Hash { get; }
}
