using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace XahauVectorsTool;

/// <summary>Reads the listed ledgers and picks the vectors out of them.</summary>
internal sealed class Collector
{
    private readonly IReadOnlyDictionary<string, NodeClient> _nodes;
    private readonly List<Candidate> _transactions = new List<Candidate>();
    private readonly List<Candidate> _metadata = new List<Candidate>();

    /// <summary>Ledger objects the metadata names, by network, ledger and index.</summary>
    private readonly Dictionary<(string Network, uint Ledger, string Index), Candidate> _entries = new();

    internal Collector(IReadOnlyDictionary<string, NodeClient> nodes) => _nodes = nodes;

    internal async Task ReadLedgerAsync(string network, uint ledger, CancellationToken cancellationToken)
    {
        JsonArray asJson = await TransactionsAsync(network, ledger, binary: false, cancellationToken);
        JsonArray asBytes = await TransactionsAsync(network, ledger, binary: true, cancellationToken);
        if (asJson.Count != asBytes.Count)
            throw new InvalidOperationException($"Ledger {ledger}: {asJson.Count} transactions as JSON, {asBytes.Count} as bytes.");

        HashSet<string> deleted = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < asJson.Count; i++)
        {
            JsonObject json = asJson[i]!.AsObject();
            JsonObject bytes = asBytes[i]!.AsObject();
            string hash = json["hash"]!.GetValue<string>();
            if (bytes["hash"]!.GetValue<string>() != hash)
                throw new InvalidOperationException($"Ledger {ledger}: position {i} holds two transactions.");

            JsonObject tx = json["tx_json"]!.AsObject();
            JsonObject meta = json["meta"]!.AsObject();
            string type = tx["TransactionType"]!.GetValue<string>();
            _transactions.Add(Read(network, type, ledger, hash, tx, bytes["tx_blob"]!.GetValue<string>()));
            _metadata.Add(Read(network, type, ledger, hash, meta, bytes["meta_blob"]!.GetValue<string>()));

            foreach (JsonNode? affected in meta["AffectedNodes"]!.AsArray())
                AddEntry(network, ledger, affected!.AsObject().Single(), deleted);
        }

        // Read at the same ledger, an object that a later transaction deleted is not there.
        foreach (string index in deleted)
            _entries.Remove((network, ledger, index));
    }

    internal IReadOnlyList<Vector> Transactions() => Pick("tx", _transactions);

    internal IReadOnlyList<Vector> Metadata() => Pick("meta", _metadata);

    /// <summary>Picks the ledger objects and reads only those, as JSON and as bytes.</summary>
    /// <exception cref="InvalidOperationException">
    /// The node does not have a chosen object. Leaving it out would give other vectors from the same ledger list.
    /// </exception>
    internal async Task<IReadOnlyList<Vector>> EntriesAsync(CancellationToken cancellationToken)
    {
        List<Vector> vectors = new List<Vector>();
        foreach (IGrouping<string, Candidate> type in _entries.Values.GroupBy(c => c.Type).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            HashSet<(string, string)> taken = new HashSet<(string, string)>();
            // One object in several ledgers is one object: another one is worth more than its second state.
            List<Candidate> ranked = VectorSelection.Rank(type).ToList();
            foreach (Candidate candidate in ranked.DistinctBy(c => (c.Network, c.Hash)).Concat(ranked))
            {
                if (taken.Count == VectorSelection.PerType)
                    break;
                if (taken.Contains((candidate.Network, candidate.Hash)))
                    continue;

                NodeClient node = _nodes[candidate.Network];
                JsonObject json = await node.CallAsync("ledger_entry", Entry(candidate, binary: false), cancellationToken)
                    ?? throw Missing(candidate);
                JsonObject bytes = await node.CallAsync("ledger_entry", Entry(candidate, binary: true), cancellationToken)
                    ?? throw Missing(candidate);

                taken.Add((candidate.Network, candidate.Hash));
                vectors.Add(new Vector(
                    "entry", type.Key, candidate.Network, candidate.Ledger, candidate.Hash,
                    bytes["node_binary"]!.GetValue<string>(), json["node"]!.DeepClone()));
            }
        }
        return Ordered(vectors);
    }

    private static InvalidOperationException Missing(Candidate candidate)
        => new InvalidOperationException(
            $"The {candidate.Type} {candidate.Hash} is not in ledger {candidate.Ledger} of {candidate.Network}.");

    private static JsonObject Entry(Candidate candidate, bool binary)
        => new JsonObject { ["index"] = candidate.Hash, ["ledger_index"] = candidate.Ledger, ["binary"] = binary };

    private async Task<JsonArray> TransactionsAsync(string network, uint ledger, bool binary, CancellationToken cancellationToken)
    {
        JsonObject result = await _nodes[network].CallAsync(
            "ledger",
            new JsonObject { ["ledger_index"] = ledger, ["transactions"] = true, ["expand"] = true, ["binary"] = binary },
            cancellationToken)
            ?? throw new InvalidOperationException($"Ledger {ledger} was not found on {network}.");
        return result["ledger"]!["transactions"]!.AsArray();
    }

    private void AddEntry(string network, uint ledger, KeyValuePair<string, JsonNode?> affected, HashSet<string> deleted)
    {
        JsonObject node = affected.Value!.AsObject();
        string index = node["LedgerIndex"]!.GetValue<string>();
        if (affected.Key == "DeletedNode")
        {
            deleted.Add(index);
            return;
        }

        // The metadata shows which fields the object has, well enough to choose which objects to read.
        HashSet<string> shape = new HashSet<string>(StringComparer.Ordinal);
        foreach (string part in new[] { "NewFields", "FinalFields", "PreviousFields" })
            Candidate.AddShape(node[part], "", shape);

        (string, uint, string) key = (network, ledger, index);
        if (_entries.TryGetValue(key, out Candidate? known))
            shape.UnionWith(known.Shape);
        _entries[key] = new Candidate(
            network, node["LedgerEntryType"]!.GetValue<string>(), ledger, index, shape, node.ToJsonString().Length);
    }

    private static Candidate Read(string network, string type, uint ledger, string hash, JsonObject json, string blob)
    {
        HashSet<string> shape = new HashSet<string>(StringComparer.Ordinal);
        Candidate.AddShape(json, "", shape);
        return new Candidate(network, type, ledger, hash, shape, blob.Length) { Json = json, Blob = blob };
    }

    private static IReadOnlyList<Vector> Pick(string kind, List<Candidate> candidates)
        => Ordered(candidates
            .GroupBy(c => c.Type)
            .SelectMany(type => VectorSelection.Rank(type).Take(VectorSelection.PerType))
            .Select(c => new Vector(kind, c.Type, c.Network, c.Ledger, c.Hash, c.Blob!, c.Json!.DeepClone())));

    private static List<Vector> Ordered(IEnumerable<Vector> vectors)
        => vectors
            .OrderBy(v => v.Type, StringComparer.Ordinal)
            .ThenBy(v => v.Network, StringComparer.Ordinal)
            .ThenBy(v => v.Ledger)
            .ThenBy(v => v.Hash, StringComparer.Ordinal)
            .ToList();
}
