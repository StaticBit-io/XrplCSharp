using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Xahau.Protocol;

namespace XahauProtocolTool;

/// <summary>
/// Makes <c>transactions.json</c> from the sources of a release and checks it against the definitions of a node of
/// that release. Every disagreement is an error: a table that is wrong would be believed by models, by the checks
/// before signing and by the tests alike.
/// </summary>
internal static partial class TransactionTable
{
    private const string Macro = "transactions.macro";
    private const string Formats = "TxFormats.cpp";

    private sealed record Declared(string Name, int Code, string? Amendment, IReadOnlyList<XahauField> Fields);

    /// <param name="sources">The files of the release.</param>
    /// <param name="definitions">The <c>server_definitions</c> of a node of the release.</param>
    internal static XahauTransactionTable Generate(ProtocolSources sources, JsonObject definitions)
    {
        IReadOnlyList<XahauField> common = CommonFields(sources.TxFormats, Formats, Macro, MacroAddition());
        IReadOnlyList<Declared> declared = Declarations(sources.TransactionsMacro);
        TxFlagsFile flags = TxFlagsFile.Parse(sources.TxFlags, sources.LedgerFormats);

        CheckTypes(declared, definitions);
        CheckFields(common, declared, definitions);
        CheckCategories(declared);

        IReadOnlyCollection<string> universal = flags.Allowed("tfUniversalMask");
        List<XahauTransactionFormat> types = declared
            .OrderBy(type => type.Code)
            .Select(type => new XahauTransactionFormat(
                type.Name,
                type.Code,
                TransactionCategories.Categories[type.Name],
                type.Amendment,
                type.Fields,
                TypeFlags(type.Name, flags, universal),
                TransactionCategories.SetFlagValues.TryGetValue(type.Name, out string? enumeration)
                    ? Values(flags.Members(enumeration), flags)
                    : Values(Array.Empty<string>(), flags)))
            .ToList();

        XahauTransactionTable table = new XahauTransactionTable(common, Values(universal, flags), types);
        CheckFlagsAreAllPlaced(table, flags, declared);
        CheckAgainstNode(table, definitions);
        return table;
    }

    private static IReadOnlyDictionary<string, uint> Values(IEnumerable<string> names, TxFlagsFile flags)
        => names
            .OrderBy(flags.Value)
            .ThenBy(name => name, StringComparer.Ordinal)
            .ToDictionary(name => name, flags.Value, StringComparer.Ordinal);

    private static IReadOnlyDictionary<string, uint> TypeFlags(
        string type, TxFlagsFile flags, IReadOnlyCollection<string> universal)
    {
        string[] declarations = TransactionCategories.Flags.TryGetValue(type, out string[]? listed)
            ? listed
            : Array.Empty<string>();
        // By name: tfTestSuite of EnableAmendment has the bit of the universal flag and is one of its own.
        return Values(declarations.SelectMany(flags.Allowed).Distinct().Except(universal), flags);
    }

    /// <summary>The fields of <c>commonFields</c>, which a file of formats gives to every type of its macro file.</summary>
    internal static IReadOnlyList<XahauField> CommonFields(string source, string file, string macro, Regex macroAddition)
    {
        string text = CppReader.WithoutComments(source);
        MatchCollection blocks = CommonBlock().Matches(text);
        if (blocks.Count != 1)
            throw new InvalidOperationException($"{file} has {blocks.Count} blocks of commonFields, not one.");
        // Another way to add a type or a field would not be seen by reading the block and the macro file.
        if (Addition().Matches(text).Count != 1 || !macroAddition.IsMatch(text))
            throw new InvalidOperationException($"{file} adds formats in another way than from {macro}.");

        CppReader reader = CppReader.Open(Formats, blocks[0].Groups["body"].Value, out var directives);
        if (directives.Count > 0)
            throw new InvalidOperationException($"{file}: a preprocessor line inside commonFields is not understood.");

        List<XahauField> fields = new List<XahauField>();
        while (!reader.AtEnd)
        {
            fields.Add(Field(reader));
            if (!reader.Skip(","))
                break;
        }
        if (!reader.AtEnd)
            throw reader.Error($"',' expected, not '{reader.Peek()}'.");
        if (fields.Count == 0)
            throw new InvalidOperationException($"{file} has no common fields.");
        return fields;
    }

    /// <summary>The <c>TRANSACTION</c> entries of <c>transactions.macro</c>.</summary>
    private static IReadOnlyList<Declared> Declarations(string source)
    {
        CppReader reader = CppReader.Open(Macro, CppReader.WithoutComments(source), out var directives);

        // The two conditions the file has hold no entries; any other could.
        string? open = null;
        int openedAt = 0;
        foreach ((string text, int line) in directives)
        {
            bool understood = open switch
            {
                null => text is "if !defined(TRANSACTION)" or "if TRANSACTION_INCLUDE",
                "if !defined(TRANSACTION)" => text == "endif" || text.StartsWith("error ", StringComparison.Ordinal),
                _ => text == "endif" || text.StartsWith("include ", StringComparison.Ordinal),
            };
            if (!understood)
                throw new InvalidOperationException($"{Macro}:{line}: the preprocessor line '#{text}' is not understood.");
            if (open is null)
                openedAt = line;
            else if (text == "endif" && reader.HasTextBetween(openedAt, line))
                throw new InvalidOperationException($"{Macro}:{openedAt}: text inside '#{open}' is not understood.");
            open = text == "endif" ? null : open ?? text;
        }
        if (open != null)
            throw new InvalidOperationException($"{Macro}: '#{open}' is not closed.");

        List<Declared> result = new List<Declared>();
        while (!reader.AtEnd)
        {
            reader.Expect("TRANSACTION", "(");
            reader.Identifier("tt");
            reader.Expect(",");
            if (!CppReader.TryNumber(reader.Peek(), out uint code))
                throw reader.Error($"a type code expected, not '{reader.Peek()}'.");
            reader.Next();
            reader.Expect(",");
            string name = reader.Identifier();
            reader.Expect(",");
            string? amendment = Amendment(reader);
            reader.Expect(",", "(", "{");

            List<XahauField> fields = new List<XahauField>();
            while (!reader.Skip("}"))
            {
                fields.Add(Field(reader));
                if (!reader.Skip(","))
                {
                    reader.Expect("}");
                    break;
                }
            }
            reader.Expect(")", ")");
            result.Add(new Declared(name, checked((int)code), amendment, fields));
        }
        return result;
    }

    private static string? Amendment(CppReader reader)
    {
        if (reader.Skip("uint256"))
        {
            reader.Expect("{", "}");
            return null;
        }

        // featureX names the amendment X; fixX names the amendment fixX.
        string name = reader.Identifier();
        if (name.StartsWith("feature", StringComparison.Ordinal))
            return name["feature".Length..];
        if (name.StartsWith("fix", StringComparison.Ordinal))
            return name;
        throw reader.Error($"an amendment expected, not '{name}'.");
    }

    internal static XahauField Field(CppReader reader)
    {
        reader.Expect("{");
        string name = reader.Identifier("sf")["sf".Length..];
        reader.Expect(",");
        XahauPresence presence = reader.Next() switch
        {
            "soeREQUIRED" => XahauPresence.Required,
            "soeOPTIONAL" => XahauPresence.Optional,
            "soeDEFAULT" => XahauPresence.Default,
            string other => throw reader.Error($"'{other}' is no known requirement of a field."),
        };
        bool mpt = false;
        if (reader.Skip(","))
        {
            mpt = reader.Next() switch
            {
                "soeMPTSupported" => true,
                "soeMPTNotSupported" or "soeMPTNone" => false,
                string other => throw reader.Error($"'{other}' is no known MPT marker."),
            };
        }
        reader.Expect("}");
        return new XahauField(name, presence, mpt);
    }

    private static void CheckTypes(IReadOnlyList<Declared> declared, JsonObject definitions)
    {
        Dictionary<string, int> theirs = definitions["TRANSACTION_TYPES"]!.AsObject()
            .Where(type => type.Key != "Invalid")
            .ToDictionary(type => type.Key, type => type.Value!.GetValue<int>(), StringComparer.Ordinal);

        foreach (Declared type in declared)
        {
            if (!theirs.Remove(type.Name, out int code) || code != type.Code)
                throw new InvalidOperationException($"{Macro} has {type.Name} = {type.Code}, the definitions do not.");
        }
        if (theirs.Count > 0)
            throw new InvalidOperationException($"{Macro} has no {string.Join(", ", theirs.Keys)} of the definitions.");
    }

    private static void CheckFields(
        IReadOnlyList<XahauField> common, IReadOnlyList<Declared> declared, JsonObject definitions)
    {
        HashSet<string> serialized = definitions["FIELDS"]!.AsArray()
            .Where(field => field![1]!["isSerialized"]!.GetValue<bool>() && field[1]!["type"]!.GetValue<string>() != "Unknown")
            .Select(field => field![0]!.GetValue<string>())
            .ToHashSet(StringComparer.Ordinal);

        foreach ((string owner, IReadOnlyList<XahauField> fields) in
            declared.Select(type => (type.Name, type.Fields)).Prepend(("every type", common)))
        {
            HashSet<string> seen = owner == "every type"
                ? new HashSet<string>(StringComparer.Ordinal)
                : common.Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
            foreach (XahauField field in fields)
            {
                if (!serialized.Contains(field.Name))
                    throw new InvalidOperationException($"The definitions have no field {field.Name} of {owner}.");
                if (!seen.Add(field.Name))
                    throw new InvalidOperationException($"{owner} has the field {field.Name} twice.");
            }
        }
    }

    private static void CheckCategories(IReadOnlyList<Declared> declared)
    {
        HashSet<string> names = declared.Select(type => type.Name).ToHashSet(StringComparer.Ordinal);

        string[] missing = names.Where(name => !TransactionCategories.Categories.ContainsKey(name)).ToArray();
        if (missing.Length > 0)
            throw new InvalidOperationException($"TransactionCategories.cs gives no category to {string.Join(", ", missing)}.");

        string[] stale = TransactionCategories.Categories.Keys
            .Concat(TransactionCategories.Flags.Keys)
            .Concat(TransactionCategories.SetFlagValues.Keys)
            .Where(name => !names.Contains(name))
            .Distinct()
            .ToArray();
        if (stale.Length > 0)
            throw new InvalidOperationException($"TransactionCategories.cs names {string.Join(", ", stale)}, which {Macro} has not.");
    }

    private static void CheckFlagsAreAllPlaced(
        XahauTransactionTable table, TxFlagsFile flags, IReadOnlyList<Declared> declared)
    {
        HashSet<string> placed = table.Types
            .SelectMany(type => type.Flags.Keys.Concat(type.SetFlagValues.Keys))
            .Concat(table.UniversalFlags.Keys)
            .Concat(TransactionCategories.NotTransactionFlags)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<string> masks = TransactionCategories.Flags.Values
            .SelectMany(names => names)
            .Append("tfUniversalMask")
            .ToHashSet(StringComparer.Ordinal);

        // A mask that only refuses the universal flags places no flag, so masks are counted on their own.
        string[] missing = flags.Names
            .Where(name => name.EndsWith("Mask", StringComparison.Ordinal)
                ? !masks.Contains(name)
                : flags.IsFlag(name) && !placed.Contains(name))
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (missing.Length > 0)
            throw new InvalidOperationException($"TransactionCategories.cs gives no type to {string.Join(", ", missing)} of TxFlags.h.");
    }

    /// <summary>The node lists the flags from its own build, so it tells whether they were read right.</summary>
    private static void CheckAgainstNode(XahauTransactionTable table, JsonObject definitions)
    {
        Dictionary<string, IReadOnlyDictionary<string, uint>> bits = table.Types
            .Where(type => type.Flags.Count > 0 && !TransactionCategories.OmittedByNode.Contains(type.Name))
            .ToDictionary(type => type.Name, type => type.Flags, StringComparer.Ordinal);
        bits.Add("Universal", table.UniversalFlags);
        Compare("TRANSACTION_FLAGS", bits, definitions);

        Compare(
            "TRANSACTION_FLAGS_INDICES",
            table.Types.Where(type => type.SetFlagValues.Count > 0)
                .ToDictionary(type => type.Name, type => type.SetFlagValues, StringComparer.Ordinal),
            definitions);
    }

    private static void Compare(
        string section, Dictionary<string, IReadOnlyDictionary<string, uint>> ours, JsonObject definitions)
    {
        JsonObject theirs = definitions[section]!.AsObject();
        foreach (string type in ours.Keys.Union(theirs.Select(member => member.Key)).Order(StringComparer.Ordinal))
        {
            string expected = ours.TryGetValue(type, out IReadOnlyDictionary<string, uint>? flags)
                ? Text(flags.Select(flag => (flag.Key, flag.Value)))
                : "nothing";
            string actual = theirs[type] is JsonObject listed
                ? Text(listed.Select(flag => (flag.Key, flag.Value!.GetValue<uint>())))
                : "nothing";
            if (expected != actual)
                throw new InvalidOperationException($"{section} of {type}: TxFlags.h gives {expected}, the node {actual}.");
        }

        static string Text(IEnumerable<(string Name, uint Value)> flags)
            => string.Join(", ", flags.OrderBy(flag => flag.Name, StringComparer.Ordinal).Select(flag => $"{flag.Name}={flag.Value}"));
    }

    [GeneratedRegex(@"\bcommonFields\s*\{(?<body>.*?)\}\s*;", RegexOptions.Singleline)]
    private static partial Regex CommonBlock();

    [GeneratedRegex(@"\badd\s*\(")]
    private static partial Regex Addition();

    [GeneratedRegex(@"#define TRANSACTION\(tag, value, name, amendment, fields\)\s*\\\s*add\(jss::name, tag, UNWRAP fields, commonFields\);")]
    private static partial Regex MacroAddition();
}
