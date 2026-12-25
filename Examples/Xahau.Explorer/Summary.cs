using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Xahau.Models.Metadata;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;

namespace Xahau.Examples.Explorer;

/// <summary>Prints the ledgers as they are read and counts what was in them.</summary>
internal sealed class Summary
{
    private readonly bool _quiet;
    private readonly Findings _findings;

    private readonly SortedDictionary<string, long> _types = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, long> _results = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, long> _hookResults = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, long> _entryTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, uint> _announced = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(uint First, uint Last)> _gaps = new();

    private long _ledgers;
    private long _transactions;
    private long _emissions;
    private long _emitted;
    private long _emittedWithParent;
    private long _chained;
    private (uint Index, string Hash)? _first;
    private (uint Index, string Hash)? _last;

    internal Summary(bool quiet, Findings findings)
    {
        _quiet = quiet;
        _findings = findings;
    }

    internal long LedgersRead => _ledgers;

    /// <summary>A ledger that the node does not have.</summary>
    internal void Gap(uint index, uint step)
    {
        if (_gaps.Count > 0 && _gaps[^1].Last + step == index)
            _gaps[^1] = (_gaps[^1].First, index);
        else
            _gaps.Add((index, index));
    }

    internal void Ledger(uint index, XahauLedgerHeader header, string hash)
    {
        // The only statement of a ledger about another one that can be checked without computing hashes.
        if (_last is (uint previous, string parent) && previous + 1 == index && header.ParentHash is string stated)
        {
            if (string.Equals(stated, parent, StringComparison.OrdinalIgnoreCase))
                _chained++;
            else
                _findings.Add("ledger chain", "parent_hash", $"ledger {index}: {stated}, but ledger {previous} is {parent}");
        }
        _ledgers++;
        _first ??= (index, hash);
        _last = (index, hash);
        if (!_quiet)
            Console.WriteLine($"ledger {index} {hash} closed {header.CloseTimeIso} with {header.Transactions?.Count ?? 0} transactions");
    }

    internal void Transaction(uint ledger, XahauTransactionResponse transaction)
    {
        _transactions++;
        string type = transaction.TransactionTypeName ?? "(no type)";
        string result = transaction.Result ?? "(no result)";
        Count(_types, type);
        Count(_results, result);
        if (!_quiet)
        {
            string delivered = transaction.DeliveredAmount is { } amount ? $" delivered {Text.Delivered(amount)}" : "";
            Console.WriteLine(
                $"  #{transaction.Meta?.TransactionIndex} {type} {transaction.Account} {result} fee {Text.Amount(transaction.Fee)}{delivered} {transaction.Hash}");
        }
        foreach (AffectedNode node in transaction.Meta?.AffectedNodes ?? [])
            Count(_entryTypes, node.LedgerEntryTypeName ?? "(no type)");
        foreach (HookExecution hook in transaction.Meta?.HookExecutions ?? [])
        {
            Count(_hookResults, hook.Result);
            if (!_quiet)
                Console.WriteLine($"      hook of {hook.HookAccount}: {hook.Result}, code {hook.ReturnCode}{Text.Said(hook)}");
        }
        foreach (HookEmission emission in transaction.Meta?.HookEmissions ?? [])
        {
            _emissions++;
            _announced[emission.EmittedTxnId] = ledger;
            if (!_quiet)
                Console.WriteLine($"      emits {emission.EmittedTxnId} by the hook of {emission.HookAccount}");
        }
        if (transaction.EmitDetails is { } details)
        {
            _emitted++;
            string seen = "";
            if (transaction.Hash is string hash && _announced.TryGetValue(hash, out uint parent))
            {
                _emittedWithParent++;
                seen = $", announced in ledger {parent}";
            }
            if (!_quiet)
                Console.WriteLine($"      emitted: parent {details.EmitParentTxnId}{seen}");
        }
    }

    internal void Print(Options options, NodeReader node, BinaryCheck binary, bool completed, bool interrupted)
    {
        Console.WriteLine();
        Console.WriteLine(completed ? "Summary" : interrupted ? "Summary (interrupted)" : "Summary (stopped by an error)");
        Console.WriteLine($"ledgers read: {_ledgers} of {options.Count}");
        if (_first is (uint firstIndex, string firstHash) && _last is (uint lastIndex, string lastHash))
        {
            Console.WriteLine($"first: {firstIndex} {firstHash}");
            Console.WriteLine($"last:  {lastIndex} {lastHash}");
        }
        string missing = string.Join(", ", _gaps.Select(g => g.First == g.Last ? $"{g.First}" : $"{g.First}-{g.Last}"));
        Console.WriteLine($"ledgers the node does not have: {(_gaps.Count == 0 ? "none" : missing)}");
        Console.WriteLine($"parent hashes checked against the ledger before: {_chained}");
        Console.WriteLine($"transactions: {_transactions}");
        Print("by type", _types);
        Print("by result", _results);
        Print("hook executions by result", _hookResults);
        Print("ledger entry types in metadata", _entryTypes);
        Console.WriteLine($"emissions announced by hooks: {_emissions}");
        Console.WriteLine($"emitted transactions: {_emitted}, of which {_emittedWithParent} announced in a ledger read before");
        if (options.Binary)
            Console.WriteLine($"transactions compared as JSON and as bytes: {binary.Compared}");
        Console.WriteLine($"requests: {node.Requests}, back-offs: {node.BackOffs}");
        // Only a run that read something to its end can say that there is nothing.
        Console.WriteLine(_findings.Any ? "found:"
            : !completed ? "the run was not completed: nothing was found in what was read"
            : _ledgers == 0 ? "no ledger was read"
            : "found: no unknown member or type, nothing unreadable, no mismatch, no exception");
        _findings.Print();
    }

    private static void Print(string title, SortedDictionary<string, long> counts)
    {
        Console.WriteLine($"{title}:");
        foreach ((string name, long count) in counts.OrderByDescending(c => c.Value))
            Console.WriteLine($"  {name}: {count.ToString(CultureInfo.InvariantCulture)}");
    }

    private static void Count(SortedDictionary<string, long> counts, string key)
        => counts[key] = counts.GetValueOrDefault(key) + 1;
}
