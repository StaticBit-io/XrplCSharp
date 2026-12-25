using System.Collections.Generic;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Emitted by a hook of the genesis account: creates XAH and sets what governance records of accounts.</summary>
public sealed class GenesisMintResponse : XahauTransactionResponse
{
    /// <summary>What each destination receives.</summary>
    [WrappedList("GenesisMint")]
    public IReadOnlyList<GenesisMint>? GenesisMints { get; init; }
}

/// <summary>What one account receives from a <c>GenesisMint</c>.</summary>
public sealed class GenesisMint
{
    /// <summary>The account.</summary>
    public string? Destination { get; init; }

    /// <summary>The XAH that is created for it, in drops.</summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>The new governance flags of the account, 256 bits in hex.</summary>
    public string? GovernanceFlags { get; init; }

    /// <summary>The new governance marks of the account, 256 bits in hex.</summary>
    public string? GovernanceMarks { get; init; }
}
