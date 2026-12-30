using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace XahauProtocolTool;

/// <summary>
/// The files of <c>xahaud</c> the tables are made from. A copy of them at the pinned commit is kept beside the
/// tables, so that a test can tell without the network whether the tables are what they give.
/// </summary>
internal sealed record ProtocolSources(
    string TransactionsMacro, string TxFormats, string TxFlags, string LedgerFormats, string LedgerEntriesMacro,
    string LedgerCommonFields, string InnerObjectFormats, string License, string FeaturesMacro)
{
    /// <summary>Folder of the copies, below <c>Xahau/Protocol</c>.</summary>
    internal const string Folder = "xahaud";

    private static readonly string[] Paths =
    {
        "include/xrpl/protocol/detail/transactions.macro",
        "src/libxrpl/protocol/TxFormats.cpp",
        "include/xrpl/protocol/TxFlags.h",
        "include/xrpl/protocol/LedgerFormats.h",
        "include/xrpl/protocol/detail/ledger_entries.macro",
        "src/libxrpl/protocol/LedgerFormats.cpp",
        "src/libxrpl/protocol/InnerObjectFormats.cpp",
        // The terms under which the others are copied.
        "LICENSE.md",
        "include/xrpl/protocol/detail/features.macro",
    };

    /// <summary>The copies by their names below <c>Xahau/Protocol</c>.</summary>
    internal IEnumerable<(string Name, string Text)> Files()
        => Paths.Zip(
            new[]
            {
                TransactionsMacro, TxFormats, TxFlags, LedgerFormats, LedgerEntriesMacro, LedgerCommonFields,
                InnerObjectFormats, License, FeaturesMacro,
            },
            (path, text) => (Name(path), text));

    /// <param name="protocolFolder">The folder that holds <see cref="Folder"/>.</param>
    internal static Task<ProtocolSources> ReadAsync(string protocolFolder, CancellationToken cancellationToken)
        => LoadAsync(path => File.ReadAllTextAsync(Path.Combine(protocolFolder, Name(path)), cancellationToken));

    internal static Task<ProtocolSources> DownloadAsync(
        ReleaseClient github, string commit, CancellationToken cancellationToken)
        => LoadAsync(path => github.SourceAsync(commit, path, cancellationToken));

    private static string Name(string path) => $"{Folder}/{path[(path.LastIndexOf('/') + 1)..]}";

    private static async Task<ProtocolSources> LoadAsync(Func<string, Task<string>> load)
    {
        string[] texts = new string[Paths.Length];
        for (int i = 0; i < Paths.Length; i++)
            texts[i] = (await load(Paths[i])).Replace("\r\n", "\n");
        return new ProtocolSources(texts[0], texts[1], texts[2], texts[3], texts[4], texts[5], texts[6], texts[7], texts[8]);
    }
}
