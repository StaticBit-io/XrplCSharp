using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>
/// Has the network run the hooks of the sender at a later time, once or several times; with
/// <see cref="CronSetFlags.tfCronUnset"/> removes what was scheduled.
/// </summary>
/// <remarks>
/// <para>
/// <b>It runs the hooks of the sender and nothing else.</b> For each run the network makes a <c>Cron</c> transaction, which
/// calls them. That takes all of: a hook on the account that has the flag <c>hsfCOLLECT</c> and that runs on
/// <c>Cron</c>, and the setting <see cref="AccountSetAsfFlag.asfTshCollect"/>. Without any of them the <c>CronSet</c> is paid and
/// succeeds, the runs happen and are counted, and nothing is executed. The hook cannot reject a run.
/// </para>
/// <para>
/// <b>Which hooks have <c>hsfCOLLECT</c>.</b> A hook installed with <c>Flags</c> has those. One installed without takes the ones
/// of its definition, which all accounts with the same code share and which the first installation of the code set, and an
/// update without <c>Flags</c> goes back to them. So an account can have the flag without having asked for it, and pay for
/// runs, or lack it. <see cref="Xahau.Hooks.HookOperation.Create"/> and <see cref="Xahau.Hooks.HookOperation.Update"/> always
/// write the flags from their <c>collect</c>; <see cref="Xahau.Hooks.HookOperation.Install"/> writes them when
/// <c>collect</c> is given, so give <c>false</c> there for none.
/// </para>
/// <para>
/// <b>What it costs.</b> The fee of the <c>CronSet</c> pays for all runs in advance: its base fee, hooks of the sender on it
/// included, times 2 plus <see cref="RepeatCount"/>. Each run also takes the fee of the hooks it calls from the balance of the
/// account at that time. <b>When the balance above the reserve does not cover it, the hooks are not called</b>: the run is
/// counted all the same, and nothing tells the account. The schedule is an object of the account that counts towards its reserve
/// (<c>tecINSUFFICIENT_RESERVE</c>) until the last run or the removal; the last run frees it before it calls the hooks.
/// </para>
/// <para>
/// <b>One schedule for an account.</b> Another <c>CronSet</c> replaces it without a word: the runs that were left are dropped,
/// and nothing that was paid for them comes back.
/// </para>
/// <para>
/// <b>Seeing where it stands.</b> While runs are left, <see cref="Ledger.AccountRootEntry.Cron"/> of the account is the id of the
/// schedule, a <see cref="Ledger.CronEntry"/>; its <see cref="Ledger.CronEntry.RepeatCount"/> is the number of runs after the
/// next one, and its <see cref="Ledger.CronEntry.StartTime"/> the time of the next one. Every run makes a new object with a new
/// id. Without the member nothing is scheduled: the last run has happened, or the schedule was removed. Neither says whether a
/// run called any hook; the <c>HookExecutions</c> of the <c>Cron</c> transaction say that.
/// </para>
/// <para>
/// <b>Times</b> are whole seconds since 2000-01-01T00:00:00Z, not since 1970; <see cref="StartTimeDate"/> takes a
/// <see cref="DateTimeOffset"/>. <see cref="StartTime"/> is 0 for the next ledger, or
/// a time that is not before the last ledger and at most 365 days after it (<c>tecEXPIRED</c>). A run can come later than
/// planned: a ledger takes one run of an account and a limited number in all. The following runs are counted from the planned
/// time, but none is set in the past.
/// </para>
/// </remarks>
public sealed record CronSet : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.CronSet;

    /// <summary>
    /// When to run first: seconds since 2000-01-01T00:00:00Z, or 0 for as soon as possible. Needed without
    /// <see cref="CronSetFlags.tfCronUnset"/>.
    /// </summary>
    public uint? StartTime { get; init; }

    /// <summary>
    /// <see cref="StartTime"/> as a time, which is the same value: of the two, the one that is set last counts, and only the
    /// number is written. A time with any offset is taken; parts of a second are cut off, and it is read back in UTC.
    /// 2000-01-01T00:00:00Z is the number 0, which is as soon as possible.
    /// </summary>
    /// <exception cref="ArgumentException">The time is before 2000 or after 2136-02-07T06:28:15Z.</exception>
    [JsonIgnore]
    public DateTimeOffset? StartTimeDate
    {
        get => LedgerTime.Read(StartTime);
        init => StartTime = LedgerTime.From(value, nameof(StartTimeDate));
    }

    /// <summary>
    /// The seconds between two runs, at most 31,536,000, which is 365 days; 0 runs in every ledger while repeats are left. It
    /// comes with <see cref="RepeatCount"/>.
    /// </summary>
    public uint? DelaySeconds { get; init; }

    /// <summary>
    /// How often to run again after the first time, 1 to 256: there is one run more than this number. It comes with
    /// <see cref="DelaySeconds"/>; without both there is one run.
    /// </summary>
    public uint? RepeatCount { get; init; }

    /// <summary><see cref="XahauTransaction.Flags"/> by name.</summary>
    /// <remarks>
    /// <see cref="CronSetFlags.tfCronUnset"/> takes none of the other members. It costs the base fee alone, gives no fee back, and
    /// succeeds also when nothing is scheduled.
    /// </remarks>
    [JsonIgnore]
    public CronSetFlags? TypeFlags
    {
        get => (CronSetFlags?)Flags;
        init => Flags = (uint?)value;
    }
}
