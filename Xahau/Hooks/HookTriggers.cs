using System;

namespace Xahau.Hooks;

/// <summary>
/// On which transactions a hook runs: one mask for all of them (<c>HookOn</c>), or one for those that reach the account and
/// one for those that it sends (<c>HookOnIncoming</c> and <c>HookOnOutgoing</c>). A <see cref="HookMask"/> is taken where
/// this is asked for.
/// </summary>
public sealed class HookTriggers
{
    private HookTriggers(HookMask? both, HookMask? incoming, HookMask? outgoing)
    {
        On = both;
        Incoming = incoming;
        Outgoing = outgoing;
    }

    internal HookMask? On { get; }

    internal HookMask? Incoming { get; }

    internal HookMask? Outgoing { get; }

    /// <summary>One mask for both directions.</summary>
    /// <param name="mask">The mask.</param>
    /// <exception cref="ArgumentNullException"><paramref name="mask"/> is <c>null</c>.</exception>
    public static implicit operator HookTriggers(HookMask mask)
    {
        ArgumentNullException.ThrowIfNull(mask);
        return new HookTriggers(mask, null, null);
    }

    /// <summary>
    /// A mask for each direction. The two have to differ; for one mask use a <see cref="HookMask"/> alone. Name the
    /// arguments, because a swapped pair lets through what the hook is meant to stop.
    /// </summary>
    /// <param name="incoming">
    /// For transactions of other accounts that the account of the hook takes part in, such as a payment to it.
    /// </param>
    /// <param name="outgoing">For transactions that the account of the hook sends.</param>
    /// <returns>The two masks.</returns>
    /// <exception cref="ArgumentNullException">A mask is <c>null</c>.</exception>
    public static HookTriggers ByDirection(HookMask incoming, HookMask outgoing)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(outgoing);
        return new HookTriggers(null, incoming, outgoing);
    }
}
