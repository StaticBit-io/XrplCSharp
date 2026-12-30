using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace XahauProtocolTool;

/// <summary>One amendment as <c>features.macro</c> declares it.</summary>
internal sealed record DeclaredAmendment(string Name, bool Supported, bool Retired)
{
    /// <summary>The name by which the code of the node asks for one that is not retired.</summary>
    internal string CppName => Name.StartsWith("fix", StringComparison.Ordinal) ? Name : "feature" + Name;

    /// <summary>The id in a ledger: SHA-512Half of the name.</summary>
    internal string Id => Convert.ToHexString(SHA512.HashData(Encoding.UTF8.GetBytes(Name)), 0, 32);
}

/// <summary>
/// Makes <c>amendments.json</c>: every amendment of <c>features.macro</c>, and the files on the way of offers and
/// payments that ask for it. What an amendment means for a quote is a judgement, and is written by hand in the library.
/// </summary>
internal static partial class AmendmentTable
{
    /// <summary>Folders of the node of which every source file is searched.</summary>
    internal static readonly string[] SearchedFolders =
    {
        "src/xrpld/app/paths/", "src/xrpld/ledger/", "src/libxrpl/protocol/",
    };

    /// <summary>Single files that are searched.</summary>
    internal static readonly string[] SearchedFiles =
    {
        "src/xrpld/app/tx/detail/Transactor.cpp", "src/xrpld/app/tx/detail/Payment.cpp",
        "src/xrpld/app/tx/detail/CreateOffer.cpp", "src/xrpld/app/tx/detail/OfferStream.cpp",
        "src/xrpld/app/tx/detail/Offer.h", "src/xrpld/app/tx/detail/apply.cpp",
        "src/xrpld/app/tx/detail/applySteps.cpp", "src/xrpld/app/tx/detail/InvariantCheck.cpp",
        "src/xrpld/app/hook/detail/applyHook.cpp", "src/xrpld/app/hook/detail/HookAPI.cpp",
        "src/xrpld/app/ledger/Ledger.cpp", "src/xrpld/app/misc/detail/TxQ.cpp", "src/xrpld/app/tx/detail/Transactor.h",
    };

    /// <summary>The searched files of the source at a commit, by their paths.</summary>
    internal static async Task<IReadOnlyList<(string Path, string Text)>> DownloadSourcesAsync(
        ReleaseClient github, string commit, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> tree = await github.TreeAsync(commit, cancellationToken);

        // A file that moved would leave its amendments looking as if nobody asked for them.
        string[] gone = SearchedFiles.Where(file => !tree.Contains(file))
            .Concat(SearchedFolders.Where(folder => !tree.Any(path => path.StartsWith(folder, StringComparison.Ordinal))))
            .ToArray();
        if (gone.Length > 0)
            throw new InvalidOperationException($"Commit {commit} has no {string.Join(", ", gone)}.");

        List<(string Path, string Text)> sources = new List<(string Path, string Text)>();
        foreach (string path in tree.Where(IsSearched).Order(StringComparer.Ordinal))
            sources.Add((path, await github.SourceAsync(commit, path, cancellationToken)));
        return sources;
    }

    private static bool IsSearched(string path)
        => SearchedFiles.Contains(path)
            || (SearchedFolders.Any(folder => path.StartsWith(folder, StringComparison.Ordinal))
                && (path.EndsWith(".cpp", StringComparison.Ordinal) || path.EndsWith(".h", StringComparison.Ordinal)
                    || path.EndsWith(".ipp", StringComparison.Ordinal)));

    /// <summary>The amendments of <c>features.macro</c>, by name.</summary>
    /// <exception cref="InvalidOperationException">A declaration has a form that is not understood.</exception>
    internal static IReadOnlyList<DeclaredAmendment> Declarations(string featuresMacro)
    {
        List<DeclaredAmendment> result = new List<DeclaredAmendment>();
        foreach (string line in featuresMacro.Split('\n'))
        {
            // Every macro of the list begins its line; one of a new kind must not be passed over.
            if (!line.StartsWith("XRPL_", StringComparison.Ordinal))
                continue;

            Match declared = Declaration().Match(line);
            if (declared.Success)
            {
                string prefix = declared.Groups["kind"].Value == "FIX" ? "fix" : "";
                result.Add(new DeclaredAmendment(
                    prefix + declared.Groups["name"].Value, declared.Groups["supported"].Value == "yes", false));
                continue;
            }

            Match retired = Retirement().Match(line);
            if (!retired.Success)
                throw new InvalidOperationException($"features.macro has a line that is not understood: {line.Trim()}");
            // The node registers a retired amendment as supported.
            result.Add(new DeclaredAmendment(retired.Groups["name"].Value, true, true));
        }

        if (result.Count == 0)
            throw new InvalidOperationException("features.macro has no amendments in the expected form.");
        return result.OrderBy(a => a.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>The text of <c>amendments.json</c>.</summary>
    /// <param name="featuresMacro">The text of <c>features.macro</c>.</param>
    /// <param name="sources">The searched files.</param>
    internal static string Generate(string featuresMacro, IReadOnlyList<(string Path, string Text)> sources)
    {
        IReadOnlyList<DeclaredAmendment> declared = Declarations(featuresMacro);
        List<(string Path, HashSet<string> Names)> asked = sources
            .OrderBy(source => source.Path, StringComparer.Ordinal)
            .Select(source => (source.Path, Asked(source.Text, declared)))
            .ToList();

        JsonArray amendments = new JsonArray();
        foreach (DeclaredAmendment amendment in declared)
        {
            amendments.Add(new JsonObject
            {
                ["name"] = amendment.Name,
                ["id"] = amendment.Id,
                ["supported"] = amendment.Supported,
                ["retired"] = amendment.Retired,
                ["askedIn"] = new JsonArray(asked.Where(file => file.Names.Contains(amendment.Name))
                    .Select(file => (JsonNode?)JsonValue.Create(file.Path))
                    .ToArray()),
            });
        }

        return new JsonObject { ["amendments"] = amendments }.ToJsonString(ProtocolSnapshot.FileOptions) + "\n";
    }

    /// <summary>
    /// The amendments whose C++ name is a word of a file, comments aside: they are asked for in more forms than
    /// <c>enabled(...)</c>. A retired amendment has no such name.
    /// </summary>
    internal static HashSet<string> Asked(string source, IReadOnlyList<DeclaredAmendment> declared)
    {
        HashSet<string> words = Word().Matches(Comment().Replace(source, " "))
            .Select(match => match.Value)
            .ToHashSet(StringComparer.Ordinal);
        return declared
            .Where(a => !a.Retired && words.Contains(a.CppName))
            .Select(a => a.Name)
            .ToHashSet(StringComparer.Ordinal);
    }

    [GeneratedRegex(@"^XRPL_(?<kind>FEATURE|FIX)\s*\(\s*(?<name>\w+)\s*,\s*Supported::(?<supported>yes|no)\b")]
    private static partial Regex Declaration();

    [GeneratedRegex(@"^XRPL_RETIRE\s*\(\s*(?<name>\w+)\s*\)")]
    private static partial Regex Retirement();

    [GeneratedRegex(@"\w+")]
    private static partial Regex Word();

    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();
}
