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
    /// <summary>
    /// How many compared cases the run is for; 5 % of it is the most of one account. 0 for no such share.
    /// </summary>
    public int Keep { get; init; }

    /// <summary>The cases were given by their hashes: no gates for classes and shares.</summary>
    public bool ByHashes { get; init; }

    /// <summary>The cases that were asked of <c>pick</c>, with those that a run will leave out.</summary>
    public int Count { get; init; }

    /// <summary>By how many percent a class was chosen above its share, for those that are left out.</summary>
    public int Margin { get; init; }

    /// <summary>The candidates that the histories gave, and the ledgers that they span.</summary>
    public int Candidates { get; init; }

    public uint FirstLedger { get; init; }

    public uint LastLedger { get; init; }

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

    /// <summary>
    /// Every offer and payment of the histories that has a class, once, in the order of the hashes. Those that a hook
    /// emitted are not among them: a run would leave them out.
    /// </summary>
    internal static IReadOnlyList<PlanCase> Candidates(AnswerStore store)
    {
        SortedDictionary<string, PlanCase> found = new(StringComparer.Ordinal);
        foreach (string scope in store.Scopes(History))
        {
            foreach (XahauTransactionResponse transaction in store.Read(scope).SelectMany(one => Transactions(one.Answer)))
            {
                if (transaction.Hash is not { } hash || transaction.LedgerIndex is not { } ledger
                    || transaction.IsEmitted)
                {
                    continue;
                }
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
    /// At most <paramref name="count"/> of the candidates, for a run that keeps <paramref name="keep"/>: first, for
    /// each class that a run needs, a thirtieth of <paramref name="keep"/> and <paramref name="margin"/> percent more,
    /// a fifth of that for each code of <c>tec</c>; then any others. No account has more than 5 % of
    /// <paramref name="keep"/>.
    /// </summary>
    internal static ReplayPlan Choose(IReadOnlyList<PlanCase> candidates, int keep, int count, int margin, int seed)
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
        int cap = Cap(keep);
        int share = Math.Max(1, (int)((keep * (100L + margin) + 2999) / 3000));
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

        static bool IsTec(string name) => name.StartsWith(Classes.Tec, StringComparison.Ordinal);
        List<(string Name, int Most)> wanted = Replay.RequiredClasses.Select(name => (name, share))
            .Concat(order.SelectMany(one => one.Classes).Where(IsTec).Distinct()
                .Select(name => (name, (share + Replay.TecCodes - 1) / Replay.TecCodes)))
            .ToList();
        // The rarest first: what a common class takes may be the last of a rare one.
        foreach ((string name, int most) in wanted
            .OrderBy(one => order.Count(candidate => candidate.Classes.Contains(one.Name)))
            .ThenBy(one => one.Name, StringComparer.Ordinal))
        {
            Take(one => one.Classes.Contains(name), most);
        }
        Take(one => one.Classes.Any(IsTec), share);
        Take(_ => true, count);
        return new ReplayPlan(seed, chosen)
        {
            Keep = keep,
            Count = count,
            Margin = margin,
            Candidates = candidates.Count,
            FirstLedger = candidates.Where(one => one.Ledger != 0).Select(one => one.Ledger).DefaultIfEmpty().Min(),
            LastLedger = candidates.Select(one => one.Ledger).DefaultIfEmpty().Max(),
        };
    }

    /// <summary>Every class that a run needs with its count, and what of it is short or above.</summary>
    internal static IReadOnlyList<string> Describe(ReplayPlan plan)
        => Shares(
            plan.Cases.Select(one => (one.Account, one.Classes)).ToList(),
            (Replay.ClassShare * (100 + plan.Margin) + 99) / 100);

    internal static IReadOnlyList<string> Shares(
        IReadOnlyList<(string Account, IReadOnlyList<string> Classes)> cases, int share)
    {
        static bool IsTec(string name) => name.StartsWith(Classes.Tec, StringComparison.Ordinal);
        string Counted(string name, int count, int least) => $"{name}: {count}{(count < least ? " SHORT" : "")}";

        List<string> said = Replay.RequiredClasses
            .Select(name => Counted(name, cases.Count(one => one.Classes.Contains(name)), share))
            .ToList();
        said.Add(Counted("failed with a tec", cases.Count(one => one.Classes.Any(IsTec)), share));
        said.Add(Counted(
            "codes of tec", cases.SelectMany(one => one.Classes).Where(IsTec).Distinct().Count(), Replay.TecCodes));
        int busiest = cases.GroupBy(one => one.Account).Select(group => group.Count()).DefaultIfEmpty(0).Max();
        said.Add($"the account with the most cases: {busiest} of {cases.Count}"
            + (busiest * 20 > cases.Count ? " ABOVE 5 %" : ""));
        return said;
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
        return new ReplayPlan(0, cases) { Keep = cases.Count, ByHashes = true };
    }

    /// <summary>The most cases of one account in a run of <paramref name="count"/>: 5 %, and one at least.</summary>
    internal static int Cap(int count) => Math.Max(1, count / 20);
}
