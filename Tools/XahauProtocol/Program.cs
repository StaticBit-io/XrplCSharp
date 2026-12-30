using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Protocol;

using Xrpl.BinaryCodec;

namespace XahauProtocolTool;

internal static class Program
{
    private const string Usage = """
        Usage:
          update <node-url> <release> [--timeout <sec>]   rewrite Xahau/Protocol/definitions.json, source.json,
                                                          the four tables and the sources in xahaud/ from a
                                                          node that runs <release>
          diff <node-url> [--timeout <sec>]               compare definitions.json and source.json with a node
          table [--timeout <sec>]                         rewrite the four tables from the sources in xahaud/;
                                                          amendments.json also reads the pinned commit
          table --check [--timeout <sec>]                 compare them and the copies with the pinned commit
        The node URL is JSON-RPC over http or https. Exit codes: 0 done or no difference, 1 difference, 2 error.
        """;

    private static async Task<int> Main(string[] args)
    {
        using SocketsHttpHandler handler = new SocketsHttpHandler();
        return await RunAsync(args, handler);
    }

    /// <summary>One run of the tool.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="handler">What sends the requests.</param>
    /// <param name="protocolFolder">Folder of the files; by default that of the repository the tool was built in.</param>
    internal static async Task<int> RunAsync(string[] args, HttpMessageHandler handler, string? protocolFolder = null)
    {
        try
        {
            List<string> positional = new List<string>();
            TimeSpan timeout = TimeSpan.FromSeconds(60);
            bool check = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--timeout" && i + 1 < args.Length)
                    timeout = TimeSpan.FromSeconds(int.Parse(args[++i]));
                else if (args[i] == "--check" && args[0] == "table")
                    check = true;
                else if (args[i].StartsWith('-'))
                    return Fail($"Unknown or incomplete option '{args[i]}'.");
                else
                    positional.Add(args[i]);
            }

            using HttpClient http = new HttpClient(handler, disposeHandler: false) { Timeout = timeout };
            // A generic name: GitHub refuses requests without one.
            http.DefaultRequestHeaders.UserAgent.ParseAdd("xahau-protocol-tool");

            if (positional is ["update", string updateUrl, string release])
                return await UpdateAsync(http, new Uri(updateUrl), release, protocolFolder ?? ProtocolFolder(), CancellationToken.None);
            if (positional is ["diff", string diffUrl])
                return await DiffAsync(http, new Uri(diffUrl), protocolFolder ?? ProtocolFolder(), CancellationToken.None);
            if (positional is ["table"])
                return await TableAsync(http, check, protocolFolder ?? ProtocolFolder(), CancellationToken.None);

            return Fail(Usage);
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

    private static async Task<int> UpdateAsync(
        HttpClient http, Uri url, string release, string folder, CancellationToken cancellationToken)
    {
        List<string> warnings = new List<string>();

        // Before anything else: the files would name one release and hold the protocol of another.
        NodeClient node = new NodeClient(http, url);
        string build = await node.BuildVersionAsync(cancellationToken);
        if (build != release)
            throw new InvalidOperationException($"The node runs {build}, not {release}; nothing is written.");

        ReleaseClient github = new ReleaseClient(http);
        string commit = await github.CommitAsync(release, cancellationToken);
        string binarySha256 = await github.BinarySha256Async(release, cancellationToken);
        ProtocolSources sources = await ProtocolSources.DownloadAsync(github, commit, cancellationToken);
        string amendments = AmendmentTable.Generate(
            sources.FeaturesMacro, await AmendmentTable.DownloadSourcesAsync(github, commit, cancellationToken));

        JsonObject answer = await node.DefinitionsAsync(cancellationToken);
        (IReadOnlyList<string> inLedger, uint ledgerIndex) = await node.AmendmentsAsync(cancellationToken);

        JsonObject sections = ProtocolSnapshot.StaticSections(answer, warnings);
        string definitions = XahauSource.Sorted(sections)!.ToJsonString(ProtocolSnapshot.FileOptions) + "\n";

        // A file the library cannot read must not be written.
        ProtocolDefinitions.Parse(definitions, XahauProtocol.Rules);
        XahauTransactionTable table = TransactionTable.Generate(sources, sections);
        XahauLedgerEntryTable entries = LedgerEntryTable.Generate(sources, sections);
        XahauInnerObjectTable inner = InnerObjectTable.Generate(sources, sections);

        XahauSource source = new XahauSource(
            release,
            commit,
            binarySha256,
            XahauSource.HashDefinitions(definitions),
            answer["hash"]!.GetValue<string>(),
            ledgerIndex,
            ProtocolSnapshot.Amendments(answer["features"]!.AsObject(), inLedger, sources.FeaturesMacro, warnings));

        // Ahead of the writes, so that a failed write does not take them with it.
        foreach (string warning in warnings)
            Console.Error.WriteLine($"warning: {warning}");

        (string Name, string Text)[] files = new[]
        {
            ("definitions.json", definitions),
            ("source.json", source.ToJson()),
            ("transactions.json", table.ToJson()),
            ("ledger-entries.json", entries.ToJson()),
            ("inner-objects.json", inner.ToJson()),
            ("amendments.json", amendments),
        }.Concat(sources.Files()).ToArray();
        await ReplaceTogetherAsync(folder, cancellationToken, files);
        Console.WriteLine($"Written for {release} ({commit}), ledger {ledgerIndex}, {source.Amendments.Count} amendments, "
            + $"{table.Types.Count} transaction types, {entries.Types.Count} ledger entry types, "
            + $"{inner.Objects.Count} inner objects.");
        return 0;
    }

    private static async Task<int> TableAsync(HttpClient http, bool check, string folder, CancellationToken cancellationToken)
    {
        JsonObject definitions = JsonNode.Parse(
            await File.ReadAllTextAsync(Path.Combine(folder, "definitions.json"), cancellationToken))!.AsObject();
        ProtocolSources copies = await ProtocolSources.ReadAsync(folder, cancellationToken);
        XahauSource source = XahauSource.FromJson(
            await File.ReadAllTextAsync(Path.Combine(folder, "source.json"), cancellationToken));
        ReleaseClient github = new ReleaseClient(http);
        // The searched files are not copied: they are many, and only the list of who asks for what is made of them.
        IReadOnlyList<(string Path, string Text)> searched =
            await AmendmentTable.DownloadSourcesAsync(github, source.Commit, cancellationToken);
        (string Name, string Text)[] tables =
        {
            ("transactions.json", TransactionTable.Generate(copies, definitions).ToJson()),
            ("ledger-entries.json", LedgerEntryTable.Generate(copies, definitions).ToJson()),
            ("inner-objects.json", InnerObjectTable.Generate(copies, definitions).ToJson()),
            ("amendments.json", AmendmentTable.Generate(copies.FeaturesMacro, searched)),
        };

        if (!check)
        {
            await ReplaceTogetherAsync(folder, cancellationToken, tables);
            Console.WriteLine($"{string.Join(", ", tables.Select(table => table.Name))} written.");
            return 0;
        }

        ProtocolSources pinned = await ProtocolSources.DownloadAsync(github, source.Commit, cancellationToken);

        List<string> differences = copies.Files().Zip(pinned.Files())
            .Where(pair => pair.First.Text != pair.Second.Text)
            .Select(pair => $"{pair.First.Name} is not the file of commit {source.Commit}.")
            .ToList();
        foreach ((string name, string text) in tables)
        {
            string committed = await File.ReadAllTextAsync(Path.Combine(folder, name), cancellationToken);
            if (committed.Replace("\r\n", "\n") != text)
                differences.Add($"{name} is not what the sources give.");
        }

        foreach (string line in differences)
            Console.WriteLine(line);
        if (differences.Count == 0)
            Console.WriteLine($"The tables fit the sources of {source.Release}.");
        return differences.Count > 0 ? 1 : 0;
    }

    private static async Task<int> DiffAsync(HttpClient http, Uri url, string folder, CancellationToken cancellationToken)
    {
        List<string> warnings = new List<string>();

        JsonObject local = JsonNode.Parse(
            await File.ReadAllTextAsync(Path.Combine(folder, "definitions.json"), cancellationToken))!.AsObject();
        XahauSource source = XahauSource.FromJson(
            await File.ReadAllTextAsync(Path.Combine(folder, "source.json"), cancellationToken));

        JsonObject answer = await new NodeClient(http, url).DefinitionsAsync(cancellationToken);
        IReadOnlyList<string> differences = ProtocolDiff.Compare(
            local,
            ProtocolSnapshot.StaticSections(answer, warnings),
            source.Amendments,
            answer["features"]!.AsObject());

        foreach (string line in warnings)
            Console.WriteLine(line);
        foreach (string line in differences)
            Console.WriteLine(line);
        // A section the tool does not know is a difference too: the file would miss it.
        bool different = differences.Count > 0 || warnings.Count > 0;
        if (!different)
            Console.WriteLine($"No difference from {source.Release}.");
        return different ? 1 : 0;
    }

    /// <summary>
    /// Replaces files that describe each other: all of them, or none. They are written beside their targets first. Each
    /// target is then renamed before its place is taken, so that a rename that fails can be undone for those before it.
    /// </summary>
    /// <exception cref="AggregateException">A file failed, and the old files could not all be put back.</exception>
    private static async Task ReplaceTogetherAsync(
        string folder, CancellationToken cancellationToken, params (string Name, string Text)[] files)
    {
        string Target(string name) => Path.Combine(folder, name);
        string Temporary(string name) => Target(name) + ".tmp";
        string Previous(string name) => Target(name) + ".old";
        List<(string Name, bool Existed)> replaced = new List<(string Name, bool Existed)>();

        try
        {
            foreach ((string name, string text) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Target(name))!);
                await File.WriteAllTextAsync(Temporary(name), text, cancellationToken);
            }
            try
            {
                foreach ((string name, _) in files)
                {
                    bool exists = File.Exists(Target(name));
                    if (exists)
                        File.Move(Target(name), Previous(name), overwrite: true);
                    replaced.Add((name, exists));
                    File.Move(Temporary(name), Target(name));
                }
            }
            catch (Exception failure)
            {
                PutBack(failure);
                throw;
            }
            foreach ((string name, bool existed) in replaced)
            {
                if (existed)
                    File.Delete(Previous(name));
            }
        }
        finally
        {
            foreach ((string name, _) in files)
            {
                if (File.Exists(Temporary(name)))
                    File.Delete(Temporary(name));
            }
        }

        void PutBack(Exception failure)
        {
            List<Exception> failures = new List<Exception> { failure };
            foreach ((string name, bool existed) in replaced)
            {
                try
                {
                    if (existed)
                        File.Move(Previous(name), Target(name), overwrite: true);
                    else if (File.Exists(Target(name)))
                        File.Delete(Target(name));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    failures.Add(e);
                }
            }
            if (failures.Count > 1)
                throw new AggregateException("The old files are in part still under their names with .old.", failures);
        }
    }

    private static string ProtocolFolder()
    {
        for (DirectoryInfo? folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "XrplCSharp.sln")))
                return Path.Combine(folder.FullName, "Xahau", "Protocol");
        }
        throw new InvalidOperationException("The tool has to be run from a build inside the repository.");
    }
}
