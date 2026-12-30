using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Xahau.Client;

/// <summary>
/// The transactions that a client submits or has submitted. It is how a call that has made the same bytes as another one is told
/// from one that sends them again on purpose.
/// </summary>
/// <remarks>
/// <para>
/// A hash is here from the moment a call takes it (<see cref="Begin"/>) until the last call that has it is over, its wait for the
/// outcome included. If none of them has submitted it, it is free again then. Otherwise it stays until
/// <see cref="KeptLedgers"/> ledgers after its last one. What goes then leaves its last ledger behind: a call that has just made a
/// transaction that ends no later is refused too, because it can be the one that is forgotten. So what was submitted once is never
/// taken for a new one, whatever a node says later.
/// </para>
/// <para>
/// With true ledgers that refuses only what no ledger can take any more. It refuses more after a network has begun anew with low
/// ledgers, as a test network can: then the program needs a new client. There is no limit for how many are kept. One with a last
/// ledger far away stays as long as the client.
/// </para>
/// <para>All members can be used from several threads.</para>
/// </remarks>
internal sealed class SubmittedTransactions
{
    /// <summary>
    /// How long a transaction is kept after its last ledger. Several nodes can answer behind one address, and one of them may
    /// not have the ledger yet with which another has shown that the transaction is over.
    /// </summary>
    internal const uint KeptLedgers = 100;

    // Beside the client and not in it: XahauSubmit takes any IXahauClient. An entry goes with its client.
    private static readonly ConditionalWeakTable<IXahauClient, SubmittedTransactions> Clients = new();

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    // The last two different ones that were told. The lower one counts: a single wrong answer, much too high, frees nothing.
    private uint _validated;
    private uint _validatedBefore;

    // The highest last ledger of those that are forgotten; 0 for none.
    private uint _forgotten;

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

    /// <summary>A call begins with a transaction.</summary>
    /// <param name="hash">Its hash.</param>
    /// <param name="lastLedger">Its last ledger.</param>
    /// <param name="mustBeNew">Whether no other call may have it, because this one has just made it.</param>
    /// <returns>
    /// What the call holds until it is over; <c>null</c> when it must be new, and another one has the transaction or it can be one that
    /// is forgotten.
    /// </returns>
    internal Attempt? Begin(string hash, uint lastLedger, bool mustBeNew)
    {
        lock (_lock)
        {
            bool isKnown = _entries.TryGetValue(hash, out Entry? entry);
            if (mustBeNew && (isKnown || lastLedger <= _forgotten))
                return null;
            if (entry is null)
                _entries.Add(hash, entry = new Entry { LastLedger = lastLedger });
            entry.Running++;
            return new Attempt(this, hash);
        }
    }

    /// <summary>The network has validated a ledger. What is over is forgotten.</summary>
    /// <param name="validated">Its index.</param>
    internal void Validated(uint validated)
    {
        lock (_lock)
        {
            if (validated == _validated)
                return;
            _validatedBefore = _validated;
            _validated = validated;
            foreach ((string hash, Entry entry) in _entries.Where(known => IsOver(known.Value)).ToArray())
                Remove(hash, entry);
        }
    }

    private void End(string hash, bool wasSubmitted)
    {
        lock (_lock)
        {
            Entry entry = _entries[hash];
            entry.Running--;
            entry.WasSubmitted |= wasSubmitted;
            if (IsOver(entry))
                Remove(hash, entry);
        }
    }

    // The sum as a ulong: the last ledger can be the largest number there is.
    private bool IsOver(Entry entry)
        => entry.Running == 0
            && (!entry.WasSubmitted || (ulong)entry.LastLedger + KeptLedgers < Math.Min(_validated, _validatedBefore));

    private void Remove(string hash, Entry entry)
    {
        _entries.Remove(hash);
        if (entry.WasSubmitted)
            _forgotten = Math.Max(_forgotten, entry.LastLedger);
    }

    /// <summary>One call that has a transaction. The transaction is not free before it is disposed.</summary>
    internal sealed class Attempt(SubmittedTransactions known, string hash) : IDisposable
    {
        private int _isOver;

        /// <summary>
        /// Whether this call may have submitted the transaction. It is set where the request leaves the hands of the caller of the
        /// transport, and taken back only with a proof that nothing was submitted.
        /// </summary>
        internal bool MayBeSubmitted { get; set; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _isOver, 1) == 0)
                known.End(hash, MayBeSubmitted);
        }
    }
}
