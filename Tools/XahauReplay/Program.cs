using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace XahauReplayTool;

internal static class Program
{
    private const string Usage = """
        Usage: XahauReplay crawl <node> <store> [--from <ledger>] [--account <address>]... [--pages <n>]
               XahauReplay pick <store> <plan.json> [--hashes <file>] [--count <n>] [--seed <n>]
               XahauReplay run <store> <plan.json> <report.md> [--node <url>] [--depth <offers>]
               XahauReplay quality <store> <count> [--node <url>]
               XahauReplay sample <store> <plan.json> <folder>
          The node is a JSON-RPC server over http or https; a store remembers it. It is only read.
          Exit codes: 0 done, 1 differences, 2 error, or stopped by the node or by Ctrl+C.
        """;

    private const string NodeFile = "node.txt";

    private static async Task<int> Main(string[] args)
    {
        using CancellationTokenSource stop = new();
        Console.CancelKeyPress += (_, pressed) =>
        {
            pressed.Cancel = true;
            stop.Cancel();
        };
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(90) };
        try
        {
            List<string> words = new();
            Dictionary<string, List<string>> options = new(StringComparer.Ordinal);
            for (int i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal))
                    words.Add(args[i]);
                else if (i + 1 < args.Length)
                    (options.TryGetValue(args[i], out List<string>? given) ? given : options[args[i]] = new()).Add(args[++i]);
                else
                    return Fail(Usage);
            }

            string? Option(string name) => options.TryGetValue(name, out List<string>? values) ? values[^1] : null;
            uint Number(string name, uint otherwise)
                => Option(name) is { } value ? uint.Parse(value, CultureInfo.InvariantCulture) : otherwise;

            AnswerStore Store(string folder, string? node)
            {
                Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, NodeFile);
                if (node is not null)
                    File.WriteAllText(file, node);
                string? known = File.Exists(file) ? File.ReadAllText(file).Trim() : null;
                return new AnswerStore(folder, known is null ? null : new HttpNode(http, new Uri(known)));
            }

            switch (words.FirstOrDefault())
            {
                case "crawl" when words.Count == 3:
                {
                    await Crawl.RunAsync(
                        Store(words[2], words[1]), Number("--from", Crawl.Start),
                        options.GetValueOrDefault("--account") ?? new List<string>(), (int)Number("--pages", 300),
                        Console.WriteLine, stop.Token);
                    return 0;
                }
                case "pick" when words.Count == 3:
                {
                    AnswerStore store = new(words[1], null);
                    IReadOnlyList<PlanCase> candidates = Pick.Candidates(store);
                    ReplayPlan plan = Option("--hashes") is { } hashes
                        ? Pick.Exactly(candidates, await File.ReadAllLinesAsync(hashes, stop.Token))
                        : Pick.Choose(candidates, (int)Number("--count", 3000), (int)Number("--seed", 26122026));
                    await File.WriteAllTextAsync(words[2], plan.ToJson(), stop.Token);
                    Console.WriteLine($"{plan.Cases.Count} cases of {candidates.Count} candidates");
                    foreach (IGrouping<string, string> group in plan.Cases.SelectMany(one => one.Classes)
                        .GroupBy(name => name).OrderByDescending(group => group.Count()))
                    {
                        Console.WriteLine($"  {group.Key}: {group.Count()}");
                    }
                    return 0;
                }
                case "run" when words.Count == 4:
                {
                    ReplayPlan plan = ReplayPlan.FromJson(await File.ReadAllTextAsync(words[2], stop.Token));
                    await Replay.RunAsync(
                        Store(words[1], Option("--node")), plan, words[3], stop.Token,
                        (int)Number("--depth", Replay.BookDepth));
                    IReadOnlyList<Outcome> outcomes = Replay.Outcomes(words[3]);
                    foreach (IGrouping<string, Outcome> group in outcomes.GroupBy(one => one.Kind))
                        Console.WriteLine($"{group.Key}: {group.Count()}");
                    if (outcomes.Any(one => one.Kind == Kinds.Failed))
                        return 2;
                    return outcomes.Any(one => one.Kind is Kinds.NotQuoted
                        || (one.Kind == Kinds.Differs && one.Reservations.Count == 0)) ? 1 : 0;
                }
                case "quality" when words.Count == 3:
                {
                    (int compared, IReadOnlyList<string> different) = await Replay.QualityAsync(
                        Store(words[1], Option("--node")), int.Parse(words[2], CultureInfo.InvariantCulture), stop.Token);
                    foreach (string line in different)
                        Console.WriteLine(line);
                    Console.WriteLine($"{compared} placed offers compared, {different.Count} different");
                    return different.Count == 0 ? 0 : 1;
                }
                case "sample" when words.Count == 4:
                {
                    ReplayPlan plan = ReplayPlan.FromJson(await File.ReadAllTextAsync(words[2], stop.Token));
                    await Replay.SampleAsync(new AnswerStore(words[1], null), plan, words[3], stop.Token);
                    return 0;
                }
                default:
                    return Fail(Usage);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return Fail("Stopped. The same command goes on from here.");
        }
        catch (Exception error)
        {
            return Fail($"failed: {error.Message}");
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }
}
