using System;

namespace Xahau.Client;

/// <summary>A transaction costs more than the limit of <see cref="AutofillOptions.MaxFeeDrops"/>. Nothing was filled in.</summary>
/// <remarks>
/// The fee is not cut to the limit, because a transaction with less than its cost cannot succeed. The cause is a busy network,
/// or hooks that are expensive to run, those of the receiver included. To pay it all the same, raise the limit.
/// </remarks>
public sealed class FeeLimitExceededException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="requiredDrops">What the transaction costs.</param>
    /// <param name="limitDrops">The limit.</param>
    public FeeLimitExceededException(ulong requiredDrops, ulong limitDrops)
        : base(FormattableString.Invariant(
            $"The transaction costs {requiredDrops} drops of XAH, and the limit is {limitDrops} drops."))
    {
        RequiredDrops = requiredDrops;
        LimitDrops = limitDrops;
    }

    /// <summary>What the node asks for the transaction at the moment, in drops of XAH.</summary>
    public ulong RequiredDrops { get; }

    /// <summary>The limit that applied, in drops of XAH.</summary>
    public ulong LimitDrops { get; }
}
