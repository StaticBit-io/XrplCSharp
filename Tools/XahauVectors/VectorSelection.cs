using System;
using System.Collections.Generic;
using System.Linq;

namespace XahauVectorsTool;

/// <summary>Which candidates of one type become vectors.</summary>
internal static class VectorSelection
{
    internal const int PerType = 20;

    /// <summary>
    /// Orders candidates of one type, best first: those that add members nobody before them had, then those whose set
    /// of members is new, then the rest, shortest first. The same candidates always give the same order.
    /// </summary>
    /// <remarks>Mainnet wins: the testnet is used only for a type that mainnet gave no candidate of.</remarks>
    internal static IEnumerable<Candidate> Rank(IEnumerable<Candidate> candidates)
    {
        List<Candidate> left = candidates
            .OrderBy(c => c.Size)
            .ThenBy(c => c.Ledger)
            .ThenBy(c => c.Hash, StringComparer.Ordinal)
            .ToList();
        if (left.Any(c => c.Network == "mainnet"))
            left.RemoveAll(c => c.Network != "mainnet");

        HashSet<string> covered = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> signatures = new HashSet<string>(StringComparer.Ordinal);
        while (left.Count > 0)
        {
            Candidate? best = null;
            int added = 0;
            foreach (Candidate candidate in left)
            {
                int count = candidate.Shape.Count(path => !covered.Contains(path));
                if (count > added)
                    (best, added) = (candidate, count);
            }
            best ??= left.FirstOrDefault(c => !signatures.Contains(Signature(c))) ?? left[0];

            left.Remove(best);
            covered.UnionWith(best.Shape);
            signatures.Add(Signature(best));
            yield return best;
        }
    }

    private static string Signature(Candidate candidate)
        => string.Join(",", candidate.Shape.Order(StringComparer.Ordinal));
}
