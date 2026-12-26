using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Xahau.Client;

/// <summary>
/// The transactions that a client submits or has submitted, as long as a ledger can still take them. It is how two calls that made
/// the same bytes are told apart from one that sends them again on purpose.
/// </summary>
/// <remarks>All members can be used from several threads.</remarks>
internal sealed class SubmittedTransactions
{
    /// <summary>
    /// More than one client submits in the ledgers for which a transaction is remembered. Only somebody who chooses a last
    /// ledger that is far away can reach it, and it keeps the memory of a process that runs for weeks small.
    /// </summary>
    internal const int Limit = 20_000;

    // Beside the client and not in it: XahauSubmit takes any IXahauClient. An entry goes with its client.
    private static readonly ConditionalWeakTable<IXahauClient, SubmittedTransactions> Clients = new();

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private uint _validated;

    private sealed class Entry
    {
        internal required uint LastLedger { get; init; }

        /// <summary>How many calls have begun with it and not ended yet.</summary>
        internal int Running { get; set; }

        internal bool WasSubmitted { get; set; }
    }

    internal static SubmittedTransactions Of(IXahauClient client) => Clients.GetValue(client, _ => new SubmittedTransactions());

    /// <summary>For tests.</summary>
    internal int Count
    {
        get
        {
            lock (_lock)
                return _entries.Count;
        }
    }

    /// <summary>A call begins to submit a transaction. When it is let through, <see cref="End"/> has to follow.</summary>
    /// <param name="hash">Its hash.</param>
    /// <param name="lastLedger">Its last ledger.</param>
    /// <param name="mustBeNew">Whether no other call may have it, because this one has just made it.</param>
    /// <returns>Whether the call may go on.</returns>
    internal bool TryBegin(string hash, uint lastLedger, bool mustBeNew)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(hash, out Entry? entry))
            {
                if (mustBeNew)
                    return false;
                entry.Running++;
                return true;
            }

            if (_entries.Count >= Limit)
            {
                // The one that is forgotten soonest anyway. Those that run are few.
                string? oldest = _entries.Where(known => known.Value.Running == 0)
                    .OrderBy(known => known.Value.LastLedger).Select(known => known.Key).FirstOrDefault();
                if (oldest is not null)
                    _entries.Remove(oldest);
            }
            _entries.Add(hash, new Entry { LastLedger = lastLedger, Running = 1 });
            return true;
        }
    }

    /// <summary>The call is over. A transaction that none has submitted is free again.</summary>
    /// <param name="hash">Its hash.</param>
    /// <param name="mayBeSubmitted">Whether this call may have submitted it.</param>
    internal void End(string hash, bool mayBeSubmitted)
    {
        lock (_lock)
        {
            Entry entry = _entries[hash];
            entry.Running--;
            entry.WasSubmitted |= mayBeSubmitted;
            if (entry.Running == 0 && !entry.WasSubmitted)
                _entries.Remove(hash);
        }
    }

    /// <summary>Forgets what no ledger can take any more.</summary>
    /// <param name="validated">The index of a validated ledger.</param>
    internal void Forget(uint validated)
    {
        lock (_lock)
        {
            // Most calls bring no newer ledger, so this is done once for each.
            if (validated <= _validated)
                return;
            _validated = validated;
            foreach (string hash in _entries.Where(known => known.Value.Running == 0 && known.Value.LastLedger < validated)
                .Select(known => known.Key).ToArray())
            {
                _entries.Remove(hash);
            }
        }
    }
}
