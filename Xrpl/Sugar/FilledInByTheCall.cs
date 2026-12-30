#nullable enable
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace Xrpl.Sugar;

/// <summary>
/// What a transaction in the caller's dictionary had before a call filled it in, so that a call that has certainly submitted
/// nothing can take back the numbers it wrote there.
/// </summary>
/// <remarks>
/// Left in the dictionary, a second try with it would make a transaction with the numbers of the first one. Another call can
/// have been given the same ones meanwhile, as one that was refused as a duplicate has: the second try would then make that
/// call's transaction again, find it in a ledger and report a success for a payment that was made once. Only the numbers that
/// make a transaction one of its own are taken back: what else the autofill writes, such as a tag taken out of an X-address,
/// belongs to what the caller asked for.
/// </remarks>
internal sealed class FilledInByTheCall
{
    private static readonly string[] Numbers = { "Sequence", "Fee", "LastLedgerSequence" };

    private readonly Dictionary<string, object> _transaction;
    private readonly (string Name, bool WasThere, object? Value)[] _fields;

    // A Batch: the list of its inner transactions, and what each wrapper of it held. The autofill numbers them too.
    private readonly (IDictionary<string, object> Wrapper, object Inner)[] _inner;

    private FilledInByTheCall(Dictionary<string, object> transaction)
    {
        _transaction = transaction;
        bool isBatch = transaction.TryGetValue("TransactionType", out object? type) && $"{type}" == "Batch";
        _fields = (isBatch ? Numbers.Append("RawTransactions") : Numbers)
            .Select(name => (name, transaction.TryGetValue(name, out object? value), (object?)value))
            .ToArray();
        _inner = isBatch && transaction.TryGetValue("RawTransactions", out object? raw) && raw is IEnumerable list and not string
            ? list.OfType<IDictionary<string, object>>()
                .Where(wrapper => wrapper.ContainsKey("RawTransaction"))
                .Select(wrapper => (wrapper, wrapper["RawTransaction"]))
                .ToArray()
            : System.Array.Empty<(IDictionary<string, object>, object)>();
    }

    /// <summary>Notes what the dictionary holds now, before anything is filled in; null for no dictionary.</summary>
    internal static FilledInByTheCall? Of(Dictionary<string, object>? transaction) =>
        transaction is null ? null : new FilledInByTheCall(transaction);

    /// <summary>Whether the call itself wrote the <c>LastLedgerSequence</c> that the transaction has now.</summary>
    internal bool FilledInLastLedgerSequence =>
        _transaction.ContainsKey("LastLedgerSequence")
        && _fields.Any(noted => noted.Name == "LastLedgerSequence" && !noted.WasThere);

    /// <summary>Puts the numbers back as they were: what the caller set stays, what was filled in is taken out.</summary>
    internal void TakeBack()
    {
        foreach ((string name, bool wasThere, object? value) in _fields)
        {
            if (wasThere)
                _transaction[name] = value!;
            else
                _transaction.Remove(name);
        }

        foreach ((IDictionary<string, object> wrapper, object inner) in _inner)
            wrapper["RawTransaction"] = inner;
    }
}
