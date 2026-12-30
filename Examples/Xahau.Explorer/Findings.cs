using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xahau.Examples.Explorer;

/// <summary>
/// What was wrong, counted by kind and path, with the first place it was met as an example. The indexes of a path are
/// left out, so that one missing member of a model is one line however often it occurs.
/// </summary>
internal sealed partial class Findings
{
    private const int LongestSample = 300;

    private readonly Dictionary<(string Kind, string Path), (long Count, string Example)> _found = new();

    internal bool Any => _found.Count > 0;

    internal void Add(string kind, string path, string example)
    {
        (string, string) key = (kind, Index().Replace(path, "[]"));
        _found[key] = _found.TryGetValue(key, out (long Count, string Example) known)
            ? (known.Count + 1, known.Example)
            : (1, example);
    }

    /// <summary>Takes over what strict mode reported while it read one answer.</summary>
    /// <param name="reports">
    /// A path of a member that no model has, such as <c>ledger.transactions[3].X</c>; the same with
    /// <c>TransactionType=Name</c> or <c>LedgerEntryType=Name</c> for a type without a class; or a path, a colon and why
    /// the value there could not be read.
    /// </param>
    /// <param name="place">What was read, such as the ledger.</param>
    /// <param name="answer">The answer itself, from which the examples are taken.</param>
    internal void AddStrict(IEnumerable<string> reports, string place, JsonElement answer)
    {
        foreach (string report in reports)
        {
            int reason = report.IndexOf(": ", StringComparison.Ordinal);
            string path = reason < 0 ? report : report[..reason];
            string kind = reason >= 0 ? "unreadable"
                : report.Contains("Type=", StringComparison.Ordinal) ? "unknown type"
                : "unknown member";
            string example = $"{place}, {path}{Sample(answer, path)}";
            Add(kind, path, reason < 0 ? example : $"{example}: {report[(reason + 2)..]}");
        }
    }

    internal void Print()
    {
        foreach (((string kind, string path), (long count, string example)) in _found.OrderBy(f => f.Key.Kind).ThenBy(f => f.Key.Path))
        {
            Console.WriteLine($"  {kind}: {path} ({count.ToString(CultureInfo.InvariantCulture)} times)");
            Console.WriteLine($"    first at {example}");
        }
    }

    /// <summary>
    /// The transaction and the value at a path, as far as the answer has them: a node wraps the fields of a transaction
    /// in <c>tx_json</c>, which the path does not name, and binary parts have no JSON to show.
    /// </summary>
    private static string Sample(JsonElement answer, string path)
    {
        JsonElement current = answer;
        string hash = "";
        foreach (string segment in path.Split('.'))
        {
            int bracket = segment.IndexOf('[', StringComparison.Ordinal);
            string name = bracket < 0 ? segment : segment[..bracket];
            if (!TryMember(current, name, out current))
                return hash;
            if (bracket < 0)
                continue;
            foreach (Match match in Index().Matches(segment))
            {
                int index = int.Parse(match.ValueSpan[1..^1], CultureInfo.InvariantCulture);
                if (current.ValueKind != JsonValueKind.Array || index >= current.GetArrayLength())
                    return hash;
                current = current[index];
                if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("hash", out JsonElement id))
                    hash = $" of transaction {id}";
            }
        }
        string text = current.GetRawText();
        return $"{hash} = {(text.Length > LongestSample ? text[..LongestSample] + "..." : text)}";
    }

    private static bool TryMember(JsonElement parent, string name, out JsonElement member)
    {
        member = default;
        if (parent.ValueKind != JsonValueKind.Object)
            return false;
        return parent.TryGetProperty(name, out member)
            || (parent.TryGetProperty("tx_json", out JsonElement fields) && TryMember(fields, name, out member));
    }

    [GeneratedRegex(@"\[\d+\]")]
    private static partial Regex Index();
}
