#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

using Xrpl.Client;
using Xrpl.Client.Exceptions;

namespace Xrpl.Sugar;

/// <summary>
/// The transactions that the calls of a client are sending. It is how a call that has made the same bytes as another one that
/// runs at the same time is told from one that sends them again on purpose.
/// </summary>
/// <remarks>
/// <para>
/// A call begins (<see cref="Begin"/>) before the transaction is filled in, because two calls that overlap can be given the same
/// numbers even when one of them signs only after the other has ended. So a hash that may have been submitted is remembered
/// until every call that began before its own call ended has claimed its transaction or is over, and no longer: a call that
/// begins afterwards is not compared with it. A call claims once, so one that waits long for its outcome holds back nothing
/// but its own.
/// </para>
/// <para>All members can be used from several threads.</para>
/// </remarks>
internal sealed class TransactionsInFlight
{
    // Beside the client and not in it: the calls are extensions of any IXrplClient. An entry goes with its client.
    private static readonly ConditionalWeakTable<IXrplClient, TransactionsInFlight> Clients = new();

    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    // The moments at which the calls that can still claim a transaction have begun: not claimed yet, and not over.
    private readonly SortedSet<long> _running = new();
    private long _clock;

    private sealed class Entry
    {
        /// <summary>How many calls have the transaction and are not over yet.</summary>
        internal int Holders { get; set; }

        /// <summary>When the last call that may have submitted it was over; 0 for none.</summary>
        internal long SubmittedUntil { get; set; }

        /// <summary>
        /// A ledger that was validated before the transaction was first submitted, as the call that claimed it first knows
        /// it; null when that one knows none. A later call cannot add to it: what it reads can be after the submission.
        /// </summary>
        internal uint? LedgerBefore { get; init; }
    }

    internal static TransactionsInFlight Of(IXrplClient client) => Clients.GetValue(client, _ => new TransactionsInFlight());

    /// <summary>A call that is going to send a transaction begins.</summary>
    /// <param name="transaction">
    /// The dictionary of the caller, before the call fills it in; null for a call that has only bytes. A call that submits
    /// nothing leaves no numbers in it, see <see cref="FilledInByTheCall"/>.
    /// </param>
    internal Call Begin(Dictionary<string, object>? transaction = null)
    {
        lock (_lock)
        {
            long began = ++_clock;
            _running.Add(began);
            return new Call(this, began, FilledInByTheCall.Of(transaction));
        }
    }

    // filledBefore: the ledger the autofill of this call read, if it wrote the LastLedgerSequence. The same bytes have the
    // same number, so it is before the submission of whoever else has them.
    private void Claim(string hash, long began, bool mustBeNew, uint? lastLedger, uint? ledgerBefore, uint? filledBefore)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(hash, out Entry? entry))
                _entries.Add(hash, entry = new Entry { LedgerBefore = ledgerBefore ?? filledBefore });
            else if (mustBeNew && (entry.Holders > 0 || entry.SubmittedUntil > began))
            {
                uint? known = entry.LedgerBefore is { } first && filledBefore is { } own
                    ? Math.Min(first, own)
                    : entry.LedgerBefore ?? filledBefore;
                throw new DuplicateTransactionException(hash, lastLedger ?? 0, known ?? 0);
            }

            entry.Holders++;
            _running.Remove(began);
            Forget();
        }
    }

    private void End(long began, string? hash, bool mayBeSubmitted)
    {
        lock (_lock)
        {
            _running.Remove(began);
            if (hash is not null)
            {
                Entry entry = _entries[hash];
                entry.Holders--;
                if (mayBeSubmitted)
                    entry.SubmittedUntil = ++_clock;
            }

            Forget();
        }
    }

    // Under the lock: drops what no call can be compared with any more.
    private void Forget()
    {
        long oldest = _running.Count == 0 ? long.MaxValue : _running.Min;
        foreach (string over in _entries.Where(known => known.Value.Holders == 0 && known.Value.SubmittedUntil < oldest)
                     .Select(known => known.Key).ToArray())
        {
            _entries.Remove(over);
        }
    }

    /// <summary>How many transactions are remembered.</summary>
    internal int Count
    {
        get
        {
            lock (_lock)
                return _entries.Count;
        }
    }

    /// <summary>One call. The transaction it has claimed is not free before it is disposed.</summary>
    internal sealed class Call : IDisposable
    {
        private readonly TransactionsInFlight _known;
        private readonly long _began;
        private readonly FilledInByTheCall? _filledIn;
        private string? _hash;
        private bool _isOver;

        internal Call(TransactionsInFlight known, long began, FilledInByTheCall? filledIn)
        {
            _known = known;
            _began = began;
            _filledIn = filledIn;
        }

        /// <summary>
        /// Whether this call may have submitted the transaction. It is set before the request is sent, and taken back only with
        /// a proof that nothing was submitted.
        /// </summary>
        internal bool MayBeSubmitted { get; set; }

        /// <summary>
        /// A ledger from before the submission of this call, known once it has claimed: one it has read, or the one the
        /// autofill counted <c>LastLedgerSequence</c> from. Null when it knows none.
        /// </summary>
        internal uint? LedgerBefore { get; private set; }

        /// <summary>Whether this call itself wrote the <c>LastLedgerSequence</c> of its transaction.</summary>
        internal bool FilledInLastLedgerSequence => _filledIn?.FilledInLastLedgerSequence == true;

        /// <summary>The call takes the transaction, before it is sent. Once for a call.</summary>
        /// <param name="hash">Its hash.</param>
        /// <param name="mustBeNew">Whether this call has made the bytes: then no call that overlaps it may have them.</param>
        /// <param name="lastLedger">Its <c>LastLedgerSequence</c>, if it has one.</param>
        /// <param name="ledgerBefore">
        /// A validated ledger the call has read before this, for one that waits for the outcome of a transaction it has numbered
        /// itself.
        /// </param>
        /// <exception cref="DuplicateTransactionException">
        /// It must be new, and a call that overlaps this one is sending it or may have submitted it.
        /// </exception>
        internal void Claim(string hash, bool mustBeNew, uint? lastLedger, uint? ledgerBefore = null)
        {
            uint? filledBefore = FilledInLastLedgerSequence && lastLedger > AutofillSugar.LEDGER_OFFSET
                ? lastLedger - AutofillSugar.LEDGER_OFFSET
                : null;
            _known.Claim(hash, _began, mustBeNew, lastLedger, ledgerBefore, filledBefore);
            _hash = hash;
            LedgerBefore = ledgerBefore ?? filledBefore;
        }

        public void Dispose()
        {
            if (_isOver)
                return;
            _isOver = true;
            // A call that has certainly submitted nothing, refused as a duplicate included, leaves no numbers behind. One
            // that may have submitted keeps them: the same bytes on a second try are what keeps it from paying twice.
            if (!MayBeSubmitted)
                _filledIn?.TakeBack();
            _known.End(_began, _hash, MayBeSubmitted);
        }
    }
}
