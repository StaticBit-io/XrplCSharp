using System;
using System.Collections.Generic;
using System.Linq;

namespace Xahau.Client;

/// <summary>
/// What this process has submitted and a ledger can still take. Two calls that fill in and sign the same transaction with the
/// same open ledger make the same bytes, and a refusal of the second says nothing about the copy of the first, which another
/// node may keep. It is for the whole process, because the two can have clients of their own.
/// </summary>
/// <remarks>
/// Only transactions with a <c>LastLedgerSequence</c> are here, so each is removed once its last ledger has been validated: then
/// the <c>Sequence</c> shows whether it was applied.
/// </remarks>
internal static class SentTransactions
{
    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Notes a submission, before it is written.</summary>
    /// <param name="hash">The id of the transaction.</param>
    /// <param name="network">The id of its network.</param>
    /// <param name="last">Its last ledger.</param>
    /// <param name="validated">The last validated ledger of the network.</param>
    internal static void Add(string hash, uint network, uint last, uint validated)
    {
        lock (Entries)
        {
            foreach (string passed in Entries
                .Where(entry => entry.Value.Network == network && entry.Value.Last < validated).Select(entry => entry.Key).ToArray())
                Entries.Remove(passed);
            int count = Entries.TryGetValue(hash, out Entry? before) ? before.Count : 0;
            Entries[hash] = new Entry(network, last, count + 1);
        }
    }

    /// <summary>
    /// Forgets a transaction that was submitted once and dropped by the node. False when it was submitted more than once: then
    /// another copy may be somewhere, and it stays noted.
    /// </summary>
    internal static bool TryForget(string hash)
    {
        lock (Entries)
        {
            return Entries.TryGetValue(hash, out Entry? entry) && entry.Count == 1 && Entries.Remove(hash);
        }
    }

    private sealed record Entry(uint Network, uint Last, int Count);
}
