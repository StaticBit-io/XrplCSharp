using System.Collections.Generic;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Allows or stops allowing who can pay an account that only takes approved payers.</summary>
public sealed class DepositPreauthResponse : XahauTransactionResponse
{
    /// <summary>The account to allow.</summary>
    public string? Authorize { get; init; }

    /// <summary>The account to stop allowing.</summary>
    public string? Unauthorize { get; init; }

    /// <summary>The set of credentials whose holders are to be allowed.</summary>
    [WrappedList("Credential")]
    public IReadOnlyList<AcceptedCredential>? AuthorizeCredentials { get; init; }

    /// <summary>The set of credentials to stop allowing.</summary>
    [WrappedList("Credential")]
    public IReadOnlyList<AcceptedCredential>? UnauthorizeCredentials { get; init; }
}
