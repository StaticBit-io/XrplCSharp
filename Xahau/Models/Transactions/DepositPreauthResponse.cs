using System.Collections.Generic;

using Xahau.Json.Converters;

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

/// <summary>A kind of credential, named by who issues it.</summary>
public sealed class AcceptedCredential
{
    /// <summary>The account that issues the credential.</summary>
    public string? Issuer { get; init; }

    /// <summary>What the credential states, as bytes in hex.</summary>
    public string? CredentialType { get; init; }
}
