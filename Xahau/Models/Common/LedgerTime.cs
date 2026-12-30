using System;

using Xrpl.Utils;

namespace Xahau.Models.Common;

/// <summary>The times of the ledger, whole seconds since 2000-01-01T00:00:00Z, as <see cref="DateTimeOffset"/>.</summary>
internal static class LedgerTime
{
    /// <exception cref="ArgumentException">The time is not one that the ledger can hold.</exception>
    internal static uint? From(DateTimeOffset? time, string member)
    {
        if (time is not DateTimeOffset value)
            return null;
        // ToRippleTime would turn such a time into another one without a word.
        long ticks = value.UtcTicks - DateTimeUtils.RippleEpoch.UtcTicks;
        if (ticks < 0 || ticks / TimeSpan.TicksPerSecond > uint.MaxValue)
        {
            throw new ArgumentException(
                "A time of the ledger is from 2000-01-01T00:00:00Z to 2136-02-07T06:28:15Z.", member);
        }
        return DateTimeUtils.ToRippleTime(value);
    }

    internal static DateTimeOffset? Read(uint? time)
        => time is uint seconds ? DateTimeUtils.FromRippleTime(seconds) : null;
}
