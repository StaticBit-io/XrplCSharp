using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Starts collecting the reward for a balance, claims it, or stops. The transaction resets the counters; a hook pays.</summary>
public sealed class ClaimRewardResponse : XahauTransactionResponse
{
    /// <summary>
    /// The account whose hook pays the reward: for XAH the genesis account; with <see cref="ClaimCurrency"/> another
    /// account, never the genesis account. Absent with <see cref="ClaimRewardFlags.tfOptOut"/>.
    /// </summary>
    public string? Issuer { get; init; }

    /// <summary>The token whose balance is rewarded, for which the sender has a trust line; absent for XAH.</summary>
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

    /// <summary>
    /// Stops collecting rewards. The node takes it only as the sole flag, without
    /// <see cref="tfFullyCanonicalSig"/>.
    /// </summary>
    tfOptOut = 0x00000001,

    /// <summary>The signature has to be in its one canonical form; every new transaction has it anyway.</summary>
    tfFullyCanonicalSig = 0x80000000,
}
