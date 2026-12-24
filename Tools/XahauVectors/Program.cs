using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace XahauVectorsTool;

internal static class Program
{
    private const string Usage = """
        Usage: XahauVectors [--mainnet <url>] [--testnet <url>] [--pause <ms>]
          Rewrites Tests/Xahau.Tests/Vectors/{tx,meta,entry}.json from the ledgers of Tools/XahauVectors/ledgers.txt.
          The node URLs are JSON-RPC over http or https; the pause follows every request. Exit codes: 0 done, 2 error.
        """;

    private static async Task<int> Main(string[] args)
    {
        try
        {
            Dictionary<string, Uri> urls = new Dictionary<string, Uri>(StringComparer.Ordinal)
            {
                ["mainnet"] = new Uri("https://xahau.network"),
                ["testnet"] = new Uri("https://xahau-test.net"),
            };
            TimeSpan pause = TimeSpan.FromMilliseconds(250);
            for (int i = 0; i < args.Length; i += 2)
            {
                if (i + 1 == args.Length)
                    return Fail(Usage);
                if (args[i] == "--pause")
                    pause = TimeSpan.FromMilliseconds(int.Parse(args[i + 1], CultureInfo.InvariantCulture));
                else if (args[i].StartsWith("--", StringComparison.Ordinal) && urls.ContainsKey(args[i][2..]))
                    urls[args[i][2..]] = new Uri(args[i + 1]);
                else
                    return Fail(Usage);
            }

            string root = RepositoryRoot();
            IReadOnlyList<(string Network, uint Ledger)> ledgers =
                LedgerList(await File.ReadAllLinesAsync(Path.Combine(root, "Tools", "XahauVectors", "ledgers.txt")));

            using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("xahau-vectors-tool");
            Collector collector = new Collector(
                urls.ToDictionary(u => u.Key, u => new NodeClient(http, u.Value, pause), StringComparer.Ordinal));

            foreach ((string network, uint ledger) in ledgers)
                await collector.ReadLedgerAsync(network, ledger, CancellationToken.None);

            string folder = Path.Combine(root, "Tests", "Xahau.Tests", "Vectors");
            Directory.CreateDirectory(folder);
            await WriteAsync(folder, "tx.json", collector.Transactions());
            await WriteAsync(folder, "meta.json", collector.Metadata());
            await WriteAsync(folder, "entry.json", await collector.EntriesAsync(CancellationToken.None));
            return 0;
        }
        catch (Exception e)
        {
            return Fail($"failed: {e.Message}");
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }

    /// <summary>Lines <c>network ledger</c>; what follows <c>#</c> is a comment.</summary>
    private static IReadOnlyList<(string, uint)> LedgerList(IEnumerable<string> lines)
        => lines
            .Select(line => line.Split('#')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(words => words.Length > 0)
            .Select(words => (words[0], uint.Parse(words[1], CultureInfo.InvariantCulture)))
            .ToList();

    private static async Task WriteAsync(string folder, string name, IReadOnlyList<Vector> vectors)
    {
        await File.WriteAllTextAsync(Path.Combine(folder, name), Vector.ToFile(vectors));
        Console.WriteLine($"{name}: {vectors.Count} vectors of {vectors.Select(v => v.Type).Distinct().Count()} types.");
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "XrplCSharp.sln")))
                return folder.FullName;
        }
        throw new InvalidOperationException("The tool has to be run from a build inside the repository.");
    }
}
