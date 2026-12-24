using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Takes a token back from a holder, by the account that issued it.</summary>
public sealed class ClawbackResponse : XahauTransactionResponse
{
    /// <summary>What to take back; the <c>issuer</c> in it names the holder.</summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>The holder, for kinds of token whose amount cannot name it.</summary>
    public string? Holder { get; init; }
}
