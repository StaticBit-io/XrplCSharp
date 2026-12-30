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
        Usage: XahauReplay crawl <node> <store> [--from <ledger>] [--account <address>]... [--pages <n>] [--each <n>]
               XahauReplay pick <store> <plan.json> [--hashes <file>] [--keep <n>] [--count <n>] [--margin <%>] [--seed <n>]
               XahauReplay run <store> <plan.json> <report.md> [--node <url>] [--depth <offers>]
               XahauReplay quality <store> <count> [--node <url>]
               XahauReplay sample <store> <plan.json> <folder>
          The node is a JSON-RPC server over http or https; a store remembers it. It is only read.
          Exit codes: 0 done, 1 a gate not met or differences, 2 error, or stopped by the node or by Ctrl+C.
        """;

    private const string NodeFile = "node.txt";

    private static Task<int> Main(string[] args) => RunAsync(args);

    internal static async Task<int> RunAsync(string[] args)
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

            // An option that is not known would be passed over in silence, and the run would be another one.
            string[] known = words.FirstOrDefault() switch
            {
                "crawl" => new[] { "--from", "--account", "--pages", "--each" },
                "pick" => new[] { "--hashes", "--keep", "--count", "--margin", "--seed" },
                "run" => new[] { "--node", "--depth" },
                "quality" => new[] { "--node" },
                _ => Array.Empty<string>(),
            };
            if (options.Keys.Any(name => !known.Contains(name)))
                return Fail(Usage);

            switch (words.FirstOrDefault())
            {
                case "crawl" when words.Count == 3:
                {
                    await Crawl.RunAsync(
                        Store(words[2], words[1]), Number("--from", Crawl.Start),
                        options.GetValueOrDefault("--account") ?? new List<string>(), (int)Number("--pages", 300),
                        Console.WriteLine, stop.Token, (int)Number("--each", 0));
                    return 0;
                }
                case "pick" when words.Count == 3:
                {
                    AnswerStore store = new(words[1], null);
                    IReadOnlyList<PlanCase> candidates = Pick.Candidates(store);
                    int keep = (int)Number("--keep", 3000);
                    ReplayPlan plan = Option("--hashes") is { } hashes
                        ? Pick.Exactly(candidates, await File.ReadAllLinesAsync(hashes, stop.Token))
                        : Pick.Choose(
                            candidates, keep, (int)Number("--count", (uint)(keep * 3 / 2)), (int)Number("--margin", 70),
                            (int)Number("--seed", 26122026));
                    await File.WriteAllTextAsync(words[2], plan.ToJson(), stop.Token);
                    Console.WriteLine($"{plan.Cases.Count} cases of {candidates.Count} candidates");
                    if (!plan.ByHashes)
                    {
                        foreach (string line in Pick.Describe(plan))
                            Console.WriteLine($"  {line}");
                    }
                    return 0;
                }
                case "run" when words.Count == 4:
                {
                    ReplayPlan plan = ReplayPlan.FromJson(await File.ReadAllTextAsync(words[2], stop.Token));
                    await Replay.RunAsync(
                        Store(words[1], Option("--node")), plan, words[3], stop.Token,
                        (int)Number("--depth", Replay.BookDepth));
                    IReadOnlyList<Outcome> outcomes = Replay.OutcomesOf(words[3], plan);
                    foreach (IGrouping<string, Outcome> group in outcomes.GroupBy(one => one.Kind))
                        Console.WriteLine($"{group.Key}: {group.Count()}");
                    foreach ((string name, bool met) in Replay.Gates(outcomes, plan))
                        Console.WriteLine($"{(met ? "met    " : "NOT MET")} {name}");
                    return Replay.ExitCode(outcomes, plan);
                }
                case "quality" when words.Count == 3:
                {
                    int count = int.Parse(words[2], CultureInfo.InvariantCulture);
                    (int compared, IReadOnlyList<string> different, IReadOnlyList<string> skipped) =
                        await Replay.QualityAsync(Store(words[1], Option("--node")), count, stop.Token);
                    foreach (string line in skipped)
                        Console.WriteLine($"skipped {line}");
                    foreach (string line in different)
                        Console.WriteLine(line);
                    Console.WriteLine(
                        $"{compared} of {count} placed offers compared, {different.Count} different, {skipped.Count} skipped");
                    return different.Count == 0 && compared >= count ? 0 : 1;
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
