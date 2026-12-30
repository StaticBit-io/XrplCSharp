using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Schedules runs of the hooks of the sender at later times, or removes the schedule.</summary>
public sealed class CronSetResponse : XahauTransactionResponse
{
    /// <summary>The seconds between two runs, up to 365 days. It comes with <see cref="RepeatCount"/>.</summary>
    public uint? DelaySeconds { get; init; }

    /// <summary>How often to run again after the first time, 1 to 256.</summary>
    public uint? RepeatCount { get; init; }

    /// <summary>
    /// When to run first, in seconds since 2000-01-01T00:00:00Z, up to 365 days ahead; 0 means as soon as possible.
    /// A schedule needs it.
    /// </summary>
    public uint? StartTime { get; init; }

    /// <summary>
    /// <see cref="StartTime"/> as a time in UTC. The number 0, which means as soon as possible, reads as 2000-01-01T00:00:00Z.
    /// </summary>
    [JsonIgnore]
    public DateTimeOffset? StartTimeDate => LedgerTime.Read(StartTime);

    /// <summary><see cref="XahauTransactionResponse.Flags"/> as the flags of this type; bits without a name are kept.</summary>
    [JsonIgnore]
    public CronSetFlags? TypeFlags => (CronSetFlags?)Flags;
}

/// <summary>The flags of a <c>CronSet</c>.</summary>
[Flags]
public enum CronSetFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>Removes the schedule.</summary>
    tfCronUnset = 0x00000001,

    /// <summary>The signature has to be in its one canonical form; every new transaction has it anyway.</summary>
    tfFullyCanonicalSig = 0x80000000,
}
