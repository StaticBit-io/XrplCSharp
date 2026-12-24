using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Claims the reward for the balance that the sender held, or starts or stops collecting it.</summary>
public sealed class ClaimRewardResponse : XahauTransactionResponse
{
    /// <summary>The account whose hook pays the reward, the genesis account on the network.</summary>
    public string? Issuer { get; init; }

    /// <summary>The token whose balance is rewarded; absent for XAH.</summary>
    public XahauIssue? ClaimCurrency { get; init; }

    /// <summary><see cref="XahauTransactionResponse.Flags"/> as the flags of this type; bits without a name are kept.</summary>
    [JsonIgnore]
    public ClaimRewardFlags? TypeFlags => (ClaimRewardFlags?)Flags;
}

/// <summary>The flags of a <c>ClaimReward</c>.</summary>
[Flags]
public enum ClaimRewardFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>Stops collecting rewards.</summary>
    tfOptOut = 0x00000001,

    /// <summary>The signature has to be in its one canonical form; every new transaction has it anyway.</summary>
    tfFullyCanonicalSig = 0x80000000,
}
