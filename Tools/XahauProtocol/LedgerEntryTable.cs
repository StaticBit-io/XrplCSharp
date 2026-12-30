using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Xahau.Protocol;

namespace XahauProtocolTool;

/// <summary>
/// Makes <c>ledger-entries.json</c> from the sources of a release and checks it against the definitions of a node of
/// that release, as <see cref="TransactionTable"/> does for the transactions.
/// </summary>
internal static partial class LedgerEntryTable
{
    private const string Macro = "ledger_entries.macro";
    private const string Formats = "LedgerFormats.cpp";
    private const string Header = "LedgerFormats.h";

    private sealed record Declared(string Name, int Code, string RpcName, IReadOnlyList<XahauField> Fields);

    /// <param name="sources">The files of the release.</param>
    /// <param name="definitions">The <c>server_definitions</c> of a node of the release.</param>
    internal static XahauLedgerEntryTable Generate(ProtocolSources sources, JsonObject definitions)
    {
        IReadOnlyList<XahauField> common =
            TransactionTable.CommonFields(sources.LedgerCommonFields, Formats, Macro, MacroAddition());
        IReadOnlyList<Declared> declared = Declarations(sources.LedgerEntriesMacro);
        IReadOnlyDictionary<string, uint> flags = Flags(sources.LedgerFormats);

        CheckTypes(declared, definitions);
        CheckFields(common, declared, definitions);
        CheckCategories(declared, sources.TransactionsMacro, flags);

        List<XahauLedgerEntryFormat> types = declared
            .OrderBy(type => type.Code)
            .Select(type => new XahauLedgerEntryFormat(
                type.Name,
                type.Code,
                type.RpcName,
                LedgerEntryCategories.Amendments.GetValueOrDefault(type.Name),
                type.Fields,
                Values(LedgerEntryCategories.Flags.GetValueOrDefault(type.Name) ?? Array.Empty<string>(), flags)))
            .ToList();
        return new XahauLedgerEntryTable(common, Values(LedgerEntryCategories.RemarkFlags, flags), types);
    }

    private static IReadOnlyDictionary<string, uint> Values(
        IEnumerable<string> names, IReadOnlyDictionary<string, uint> flags)
        => names
            .Select(name => flags.TryGetValue(name, out uint value)
                ? (Name: name, Value: value)
                : throw new InvalidOperationException($"{Header} has no {name}."))
            .OrderBy(flag => flag.Value)
            .ThenBy(flag => flag.Name, StringComparer.Ordinal)
            .ToDictionary(flag => flag.Name, flag => flag.Value, StringComparer.Ordinal);

    /// <summary>The members of <c>enum LedgerSpecificFlags</c>.</summary>
    internal static IReadOnlyDictionary<string, uint> Flags(string source)
    {
        MatchCollection blocks = FlagBlock().Matches(CppReader.WithoutComments(source));
        if (blocks.Count != 1)
            throw new InvalidOperationException($"{Header} has {blocks.Count} enums LedgerSpecificFlags, not one.");

        CppReader reader = CppReader.Open(Header, blocks[0].Groups["body"].Value, out var directives);
        if (directives.Count > 0)
            throw new InvalidOperationException($"{Header}: a preprocessor line inside the flags is not understood.");

        Dictionary<string, uint> flags = new(StringComparer.Ordinal);
        while (!reader.AtEnd)
        {
            string name = reader.Identifier("lsf");
            reader.Expect("=");
            if (!CppReader.TryNumber(reader.Peek(), out uint value))
                throw reader.Error($"a value expected, not '{reader.Peek()}'.");
            reader.Next();
            if (!flags.TryAdd(name, value))
                throw reader.Error($"{name} is declared twice.");
            if (!reader.Skip(","))
                break;
        }
        if (!reader.AtEnd)
            throw reader.Error($"',' expected, not '{reader.Peek()}'.");
        return flags;
    }

    /// <summary>The <c>LEDGER_ENTRY</c> entries of <c>ledger_entries.macro</c>.</summary>
    private static IReadOnlyList<Declared> Declarations(string source)
    {
        CppReader reader = CppReader.Open(Macro, CppReader.WithoutComments(source), out var directives);

        // The lines the file has define the macros and hold no entry; any other could leave one out.
        string? open = null;
        int openedAt = 0;
        foreach ((string text, int line) in directives)
        {
            bool understood = open switch
            {
                null => text is "if !defined(LEDGER_ENTRY)" or "ifndef LEDGER_ENTRY_DUPLICATE"
                    or "undef LEDGER_ENTRY_EXPAND" or "undef LEDGER_ENTRY_DUPLICATE",
                "if !defined(LEDGER_ENTRY)" => text == "endif" || text.StartsWith("error ", StringComparison.Ordinal),
                _ => text == "endif" || text.StartsWith("define LEDGER_ENTRY_", StringComparison.Ordinal),
            };
            if (!understood)
                throw new InvalidOperationException($"{Macro}:{line}: the preprocessor line '#{text}' is not understood.");
            if (open is null)
            {
                if (text.StartsWith("undef ", StringComparison.Ordinal))
                    continue;
                openedAt = line;
                open = text;
            }
            else if (text == "endif")
            {
                if (reader.HasTextBetween(openedAt, line))
                    throw new InvalidOperationException($"{Macro}:{openedAt}: text inside '#{open}' is not understood.");
                open = null;
            }
        }
        if (open != null)
            throw new InvalidOperationException($"{Macro}: '#{open}' is not closed.");

        List<Declared> result = new List<Declared>();
        while (!reader.AtEnd)
        {
            if (!reader.Skip("LEDGER_ENTRY_DUPLICATE"))
                reader.Expect("LEDGER_ENTRY");
            reader.Expect("(");
            reader.Identifier("lt");
            reader.Expect(",");
            int code = Code(reader);
            reader.Expect(",");
            string name = reader.Identifier();
            reader.Expect(",");
            string rpcName = reader.Identifier();
            reader.Expect(",", "(", "{");

            List<XahauField> fields = new List<XahauField>();
            while (!reader.Skip("}"))
            {
                fields.Add(TransactionTable.Field(reader));
                if (!reader.Skip(","))
                {
                    reader.Expect("}");
                    break;
                }
            }
            reader.Expect(")", ")");
            result.Add(new Declared(name, code, rpcName, fields));
        }
        return result;
    }

    /// <summary>A number, or a character in quotes, which stands for its number.</summary>
    private static int Code(CppReader reader)
    {
        if (reader.Skip("'"))
        {
            string character = reader.Next();
            if (character.Length != 1)
                throw reader.Error($"one character expected, not '{character}'.");
            reader.Expect("'");
            return character[0];
        }
        if (!CppReader.TryNumber(reader.Peek(), out uint code))
            throw reader.Error($"a type code expected, not '{reader.Peek()}'.");
        reader.Next();
        return checked((int)code);
    }

    private static void CheckTypes(IReadOnlyList<Declared> declared, JsonObject definitions)
    {
        Dictionary<string, int> theirs = definitions["LEDGER_ENTRY_TYPES"]!.AsObject()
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
            .Where(field => field![1]!["isSerialized"]!.GetValue<bool>())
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

    private static void CheckCategories(
        IReadOnlyList<Declared> declared, string transactionsMacro, IReadOnlyDictionary<string, uint> flags)
    {
        HashSet<string> names = declared.Select(type => type.Name).ToHashSet(StringComparer.Ordinal);
        string[] stale = LedgerEntryCategories.Amendments.Keys
            .Concat(LedgerEntryCategories.Flags.Keys)
            .Where(name => !names.Contains(name))
            .Distinct()
            .ToArray();
        if (stale.Length > 0)
            throw new InvalidOperationException($"LedgerEntryCategories.cs names {string.Join(", ", stale)}, which {Macro} has not.");

        // An amendment that is misspelt would count as one that is not enabled.
        string[] unheard = LedgerEntryCategories.Amendments.Values
            .Distinct()
            .Where(amendment => !Regex.IsMatch(transactionsMacro, $@"\bfeature{amendment}\b"))
            .ToArray();
        if (unheard.Length > 0)
            throw new InvalidOperationException($"No transaction names the amendment {string.Join(", ", unheard)}.");

        HashSet<string> placed = LedgerEntryCategories.Flags.Values
            .SelectMany(listed => listed)
            .Concat(LedgerEntryCategories.RemarkFlags)
            .ToHashSet(StringComparer.Ordinal);
        string[] missing = flags.Keys.Where(name => !placed.Contains(name)).Order(StringComparer.Ordinal).ToArray();
        if (missing.Length > 0)
            throw new InvalidOperationException($"LedgerEntryCategories.cs gives no type to {string.Join(", ", missing)} of {Header}.");
    }

    [GeneratedRegex(@"\benum\s+LedgerSpecificFlags\s*\{(?<body>[^}]*)\}\s*;")]
    private static partial Regex FlagBlock();

    [GeneratedRegex(@"#define LEDGER_ENTRY\(tag, value, name, rpcName, fields\)\s*\\\s*add\(jss::name, tag, UNWRAP fields, commonFields\);")]
    private static partial Regex MacroAddition();
}
