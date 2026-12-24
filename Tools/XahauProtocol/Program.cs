using System;
using System.Collections.Generic;
using System.IO;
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
          update <node-url> <release> [--timeout <sec>]   rewrite Xahau/Protocol/definitions.json and source.json
                                                          from a node that runs <release>
          diff <node-url> [--timeout <sec>]               compare them with a node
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
    /// <param name="protocolFolder">Folder of the two files; by default that of the repository the tool was built in.</param>
    internal static async Task<int> RunAsync(string[] args, HttpMessageHandler handler, string? protocolFolder = null)
    {
        try
        {
            List<string> positional = new List<string>();
            TimeSpan timeout = TimeSpan.FromSeconds(60);
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--timeout" && i + 1 < args.Length)
                    timeout = TimeSpan.FromSeconds(int.Parse(args[++i]));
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

        // Before anything else: the two files would name one release and hold the protocol of another.
        NodeClient node = new NodeClient(http, url);
        string build = await node.BuildVersionAsync(cancellationToken);
        if (build != release)
            throw new InvalidOperationException($"The node runs {build}, not {release}; nothing is written.");

        ReleaseClient github = new ReleaseClient(http);
        string commit = await github.CommitAsync(release, cancellationToken);
        string binarySha256 = await github.BinarySha256Async(release, cancellationToken);
        string macro = await github.FeaturesMacroAsync(commit, cancellationToken);

        JsonObject answer = await node.DefinitionsAsync(cancellationToken);
        (IReadOnlyList<string> inLedger, uint ledgerIndex) = await node.AmendmentsAsync(cancellationToken);

        JsonObject sections = ProtocolSnapshot.StaticSections(answer, warnings);
        string definitions = XahauSource.Sorted(sections)!.ToJsonString(ProtocolSnapshot.FileOptions) + "\n";

        // A file the library cannot read must not be written.
        ProtocolDefinitions.Parse(definitions, XahauProtocol.Rules);

        XahauSource source = new XahauSource(
            release,
            commit,
            binarySha256,
            XahauSource.HashDefinitions(definitions),
            answer["hash"]!.GetValue<string>(),
            ledgerIndex,
            ProtocolSnapshot.Amendments(answer["features"]!.AsObject(), inLedger, macro, warnings));

        // Ahead of the writes, so that a failed write does not take them with it.
        foreach (string warning in warnings)
            Console.Error.WriteLine($"warning: {warning}");

        await ReplaceTogetherAsync(
            folder, cancellationToken, ("definitions.json", definitions), ("source.json", source.ToJson()));
        Console.WriteLine($"Written for {release} ({commit}), ledger {ledgerIndex}, {source.Amendments.Count} amendments.");
        return 0;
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
    /// Replaces files that describe each other. All are written beside their targets first, so that a write that fails
    /// leaves the old set.
    /// </summary>
    private static async Task ReplaceTogetherAsync(
        string folder, CancellationToken cancellationToken, params (string Name, string Text)[] files)
    {
        string Target(string name) => Path.Combine(folder, name);
        string Temporary(string name) => Target(name) + ".tmp";

        try
        {
            foreach ((string name, string text) in files)
                await File.WriteAllTextAsync(Temporary(name), text, cancellationToken);
            foreach ((string name, _) in files)
                File.Move(Temporary(name), Target(name), overwrite: true);
        }
        finally
        {
            foreach ((string name, _) in files)
            {
                if (File.Exists(Temporary(name)))
                    File.Delete(Temporary(name));
            }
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
