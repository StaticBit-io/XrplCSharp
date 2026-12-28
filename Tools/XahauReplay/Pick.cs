using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

using Xahau.Json;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;

namespace XahauReplayTool;

/// <summary>A transaction to replay: its hash and ledger. The ledger is 0 when it is not known yet.</summary>
internal sealed record PlanCase(string Hash, uint Ledger, string Account, IReadOnlyList<string> Classes);

/// <summary>What a run replays, in this order.</summary>
internal sealed record ReplayPlan(int Seed, IReadOnlyList<PlanCase> Cases)
{
    private static readonly JsonSerializerOptions Written = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    internal string ToJson() => JsonSerializer.Serialize(this, Written);

    internal static ReplayPlan FromJson(string json) => JsonSerializer.Deserialize<ReplayPlan>(json, Written)!;
}

/// <summary>Chooses transactions from the history that <c>crawl</c> kept.</summary>
internal static class Pick
{
    /// <summary>The scopes of the histories that <c>crawl</c> keeps.</summary>
    internal const string History = "history-";

    /// <summary>The classes of which a run has to have a share of its own, the codes of <c>tec</c> apart.</summary>
    private static readonly string[] Required =
    {
        Classes.Several, Classes.TokenForToken, Classes.Removed, Classes.PaymentThroughBook, Classes.XrpToken, Classes.Placed,
    };

    /// <summary>Every offer and payment of the histories that has a class, once, in the order of the hashes.</summary>
    internal static IReadOnlyList<PlanCase> Candidates(AnswerStore store)
    {
        SortedDictionary<string, PlanCase> found = new(StringComparer.Ordinal);
        foreach (string scope in store.Scopes(History))
        {
            foreach (XahauTransactionResponse transaction in store.Read(scope).SelectMany(one => Transactions(one.Answer)))
            {
                if (transaction.Hash is not { } hash || transaction.LedgerIndex is not { } ledger)
                    continue;
                IReadOnlyList<string> classes = Classes.Of(transaction);
                if (classes.Count > 0)
                    found[hash] = new PlanCase(hash, ledger, transaction.Account!, classes);
            }
        }
        return found.Values.ToList();
    }

    /// <summary>The transactions of an answer to <c>account_tx</c>.</summary>
    internal static IReadOnlyList<XahauTransactionResponse> Transactions(System.Text.Json.Nodes.JsonObject answer)
        => JsonSerializer.Deserialize<AccountTransactionsResponse>(answer.ToJsonString(), XahauJsonOptions.Default)!.Transactions
            ?? [];

    /// <summary>
    /// At most <paramref name="count"/> of the candidates: first a thirtieth of them for each class that a run needs and
    /// for each of the codes of <c>tec</c>, then any others; no account with more than 5 %.
    /// </summary>
    internal static ReplayPlan Choose(IReadOnlyList<PlanCase> candidates, int count, int seed)
    {
        // Sorted first, so that the order in which the candidates come says nothing.
        List<PlanCase> order = candidates.OrderBy(one => one.Hash, StringComparer.Ordinal).ToList();
        Random random = new(seed);
        for (int i = order.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }

        List<PlanCase> chosen = new();
        HashSet<string> taken = new(StringComparer.Ordinal);
        Dictionary<string, int> accounts = new(StringComparer.Ordinal);
        int cap = Cap(count);
        int share = Math.Max(1, count / 30);
        void Take(Func<PlanCase, bool> wanted, int most)
        {
            int have = chosen.Count(wanted);
            foreach (PlanCase one in order.Where(wanted))
            {
                if (have >= most || chosen.Count >= count)
                    return;
                if (accounts.GetValueOrDefault(one.Account) >= cap || !taken.Add(one.Hash))
                    continue;
                chosen.Add(one);
                accounts[one.Account] = accounts.GetValueOrDefault(one.Account) + 1;
                have++;
            }
        }

        // The rarest first: what a common class takes may be the last of a rare one.
        IEnumerable<string> classes = Required.Concat(order.SelectMany(one => one.Classes)
                .Where(name => name.StartsWith(Classes.Tec, StringComparison.Ordinal)))
            .Distinct()
            .OrderBy(name => order.Count(one => one.Classes.Contains(name)))
            .ThenBy(name => name, StringComparer.Ordinal);
        foreach (string name in classes.ToList())
            Take(one => one.Classes.Contains(name), share);
        Take(_ => true, count);
        return new ReplayPlan(seed, chosen);
    }

    /// <summary>
    /// The transactions of the lines, each a hash and, when it is known, its ledger; <c>#</c> begins a comment. What
    /// the histories know of one is taken from them.
    /// </summary>
    internal static ReplayPlan Exactly(IReadOnlyList<PlanCase> candidates, IEnumerable<string> lines)
    {
        Dictionary<string, PlanCase> known = candidates.ToDictionary(one => one.Hash, StringComparer.OrdinalIgnoreCase);
        List<PlanCase> cases = lines
            .Select(line => line.Split('#')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(words => words.Length > 0)
            .Select(words => known.TryGetValue(words[0], out PlanCase? found)
                ? found
                : new PlanCase(
                    words[0].ToUpperInvariant(),
                    words.Length > 1 ? uint.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture) : 0,
                    "",
                    []))
            .ToList();
        return new ReplayPlan(0, cases);
    }

    /// <summary>The most cases of one account in a run of <paramref name="count"/>: 5 %, and one at least.</summary>
    internal static int Cap(int count) => Math.Max(1, count / 20);
}
