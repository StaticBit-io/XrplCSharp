using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>
/// Starts or restarts the count that a reward on a balance is worked out from, and calls the hook that pays it; with
/// <see cref="ClaimRewardFlags.tfOptOut"/> ends the count. <b>The transaction pays nothing itself.</b> The money comes from that
/// hook, in another transaction and a later ledger, or not at all.
/// </summary>
/// <remarks>
/// <para>
/// <b>What is rewarded.</b> Without <see cref="ClaimCurrency"/> the XAH of the sender; with it what the sender holds of that
/// token, on its trust line (<c>tecNO_LINE</c> without one). The two are counted apart.
/// </para>
/// <para>
/// <b>Counting starts</b> in the ledger of the first claim; before it nothing is counted. From then on every change of the balance
/// adds the balance held, times the ledgers it was held for. Of XAH only whole units count. The count of a token is kept on the
/// trust line. The node removes a line with a balance of zero and both sides back at their defaults, whatever is counted on it:
/// the count goes with it, and on a new line nothing is counted before the next claim.
/// </para>
/// <para>
/// <b>Every successful claim starts the count again from zero, whether or not anything is paid.</b> What the hook does not pay
/// for is gone. A claim that fails costs its fee and leaves the count as it was.
/// </para>
/// <para>
/// <b>XAH.</b> <see cref="Issuer"/> is the genesis account, <c>rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh</c>; the wallet refuses another
/// one, which the node answers with <c>temBAD_ISSUER</c>. Its reward hook is set by the governance of the network, so <b>the hook
/// installed on a network and its settings can differ</b> from what follows, which is what the hook in the sources of
/// <c>xahaud</c> (<c>hook/genesis/reward.c</c>) does. It pays nothing for the first claim; refuses a claim that comes before a
/// waiting time has passed since the one before (<c>tecHOOK_REJECTED</c>); and then pays a rate of the average balance since that
/// claim, so a claim made later than it could be does not pay for the time that was lost. The waiting time and the rate are set
/// by governance; without settings the hook takes 2,600,000 seconds, about 30 days, and 0.333%. It refuses every claim while
/// either is zero. A network without a reward hook answers <c>tecNO_TARGET</c>.
/// </para>
/// <para>
/// <b>A token.</b> <see cref="Issuer"/> is the account whose hook is called. It needs a hook that runs on <c>ClaimReward</c>
/// (<c>tecNO_TARGET</c>; an account that does not exist gives <c>tecNO_ISSUER</c>), which can refuse the claim
/// (<c>tecHOOK_REJECTED</c>). <b>The node does not compare it with the issuer of the token.</b> Name the account that the issuer
/// of the token names: with another one whose hook accepts, the count starts again, and the hook of the token's issuer is not
/// called, so it pays nothing; the other hook may do anything. The issuer decides what is paid, and whether anything is.
/// </para>
/// <para>
/// <b>Ending the count</b> takes <see cref="ClaimRewardFlags.tfOptOut"/> and no <see cref="Issuer"/>. It removes the count of
/// XAH, or with <see cref="ClaimCurrency"/> that of the token, and <b>what was counted is lost</b>. No hook of an issuer is
/// called. Where there is no count it succeeds, takes the fee and changes nothing.
/// </para>
/// <para>The fee covers the hooks of <see cref="Issuer"/> that the claim runs, besides those of the sender.</para>
/// </remarks>
public sealed record ClaimReward : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.ClaimReward;

    /// <summary>
    /// The account whose hook is to pay: the genesis account for XAH, another one for a token. Not the sender. Absent only with
    /// <see cref="ClaimRewardFlags.tfOptOut"/>.
    /// </summary>
    public string? Issuer { get; init; }

    /// <summary>The token whose balance is rewarded; <c>null</c> for XAH.</summary>
    public XahauIssue? ClaimCurrency { get; init; }

    /// <summary><see cref="XahauTransaction.Flags"/> by name.</summary>
    /// <remarks>
    /// The node ends the count only when the flags are exactly <see cref="ClaimRewardFlags.tfOptOut"/>. With another flag beside
    /// it, <see cref="ClaimRewardFlags.tfFullyCanonicalSig"/> too, it reads the transaction as a claim, so the wallet refuses
    /// that.
    /// </remarks>
    [JsonIgnore]
    public ClaimRewardFlags? TypeFlags
    {
        get => (ClaimRewardFlags?)Flags;
        init => Flags = (uint?)value;
    }
}
