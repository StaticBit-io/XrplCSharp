using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

using Xahau.Protocol;

namespace XahauProtocolTool;

/// <summary>What a node has that differs from the files of the library, one line for each difference.</summary>
internal static class ProtocolDiff
{
    internal static IReadOnlyList<string> Compare(
        JsonObject local, JsonObject node, IReadOnlyList<XahauAmendment> recorded, JsonObject features)
    {
        List<string> differences = new List<string>();

        foreach (string section in local.Select(p => p.Key).Union(node.Select(p => p.Key)))
        {
            Dictionary<string, JsonNode?> ours = Entries(section, local[section]);
            Dictionary<string, JsonNode?> theirs = Entries(section, node[section]);
            int before = differences.Count;

            foreach (string name in ours.Keys.Union(theirs.Keys).Order(StringComparer.Ordinal))
            {
                if (!ours.ContainsKey(name))
                    differences.Add($"{section}: the node has {name}");
                else if (!theirs.ContainsKey(name))
                    differences.Add($"{section}: the node lacks {name}");
                else if (!JsonNode.DeepEquals(ours[name], theirs[name]))
                    differences.Add($"{section}: {name} differs");
            }

            // The same entries in another order still give another hash.
            if (differences.Count == before
                && XahauSource.Canonical(local[section]?.ToJsonString() ?? "null")
                    != XahauSource.Canonical(node[section]?.ToJsonString() ?? "null"))
            {
                differences.Add($"{section}: the order differs");
            }
        }

        foreach (XahauAmendment amendment in recorded)
        {
            JsonNode? entry = features[amendment.Id];
            if (entry is null)
            {
                differences.Add($"amendment {amendment.Name}: the node does not list it");
                continue;
            }

            if (entry["enabled"]!.GetValue<bool>() != amendment.Enabled)
                differences.Add($"amendment {amendment.Name}: enabled on the node = {!amendment.Enabled}");
            // The genesis file of the stand is made from the ledger state, so it can go stale on its own.
            if (entry["ledger_enabled"]!.GetValue<bool>() != amendment.EnabledInLedger)
                differences.Add($"amendment {amendment.Name}: enabled in the ledger of the node = {!amendment.EnabledInLedger}");
        }

        HashSet<string> known = recorded.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        foreach ((string id, JsonNode? entry) in features)
        {
            if (!known.Contains(id)
                && (entry!["enabled"]!.GetValue<bool>() || entry["ledger_enabled"]!.GetValue<bool>()))
                differences.Add($"amendment {entry!["name"]?.GetValue<string>() ?? id}: enabled on the node and not recorded");
        }

        return differences;
    }

    /// <summary>A section by the names of its entries: <c>FIELDS</c> is a list of pairs, the others are objects.</summary>
    private static Dictionary<string, JsonNode?> Entries(string section, JsonNode? value) => value switch
    {
        JsonArray pairs => pairs.ToDictionary(p => p![0]!.GetValue<string>(), p => p![1], StringComparer.Ordinal),
        JsonObject members => members.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
        null => new Dictionary<string, JsonNode?>(),
        _ => new Dictionary<string, JsonNode?> { [section] = value },
    };
}
