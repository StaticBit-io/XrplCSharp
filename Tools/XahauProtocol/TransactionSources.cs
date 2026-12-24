using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace XahauProtocolTool;

/// <summary>
/// The files of <c>xahaud</c> the table is made from. A copy of them at the pinned commit is kept beside the
/// table, so that a test can tell without the network whether the table is what they give.
/// </summary>
internal sealed record TransactionSources(
    string TransactionsMacro, string TxFormats, string TxFlags, string LedgerFormats, string License)
{
    /// <summary>Folder of the copies, below <c>Xahau/Protocol</c>.</summary>
    internal const string Folder = "xahaud";

    private static readonly string[] Paths =
    {
        "include/xrpl/protocol/detail/transactions.macro",
        "src/libxrpl/protocol/TxFormats.cpp",
        "include/xrpl/protocol/TxFlags.h",
        "include/xrpl/protocol/LedgerFormats.h",
        // The terms under which the other four are copied.
        "LICENSE.md",
    };

    /// <summary>The copies by their names below <c>Xahau/Protocol</c>.</summary>
    internal IEnumerable<(string Name, string Text)> Files()
        => Paths.Zip(
            new[] { TransactionsMacro, TxFormats, TxFlags, LedgerFormats, License },
            (path, text) => (Name(path), text));

    /// <param name="protocolFolder">The folder that holds <see cref="Folder"/>.</param>
    internal static Task<TransactionSources> ReadAsync(string protocolFolder, CancellationToken cancellationToken)
        => LoadAsync(path => File.ReadAllTextAsync(Path.Combine(protocolFolder, Name(path)), cancellationToken));

    internal static Task<TransactionSources> DownloadAsync(
        ReleaseClient github, string commit, CancellationToken cancellationToken)
        => LoadAsync(path => github.SourceAsync(commit, path, cancellationToken));

    private static string Name(string path) => $"{Folder}/{path[(path.LastIndexOf('/') + 1)..]}";

    private static async Task<TransactionSources> LoadAsync(Func<string, Task<string>> load)
    {
        string[] texts = new string[Paths.Length];
        for (int i = 0; i < Paths.Length; i++)
            texts[i] = (await load(Paths[i])).Replace("\r\n", "\n");
        return new TransactionSources(texts[0], texts[1], texts[2], texts[3], texts[4]);
    }
}
