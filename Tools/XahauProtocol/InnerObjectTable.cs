using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Xahau.Protocol;

namespace XahauProtocolTool;

/// <summary>
/// Makes <c>inner-objects.json</c> from <c>InnerObjectFormats.cpp</c> of a release and checks it against the
/// definitions of a node of that release, as <see cref="TransactionTable"/> does for the transactions.
/// </summary>
internal static partial class InnerObjectTable
{
    private const string File = "InnerObjectFormats.cpp";

    /// <param name="sources">The files of the release.</param>
    /// <param name="definitions">The <c>server_definitions</c> of a node of the release.</param>
    internal static XahauInnerObjectTable Generate(ProtocolSources sources, JsonObject definitions)
    {
        IReadOnlyList<XahauInnerObjectFormat> objects = Formats(sources.InnerObjectFormats);
        Check(objects, definitions);
        return new XahauInnerObjectTable(objects);
    }

    /// <summary>The <c>add</c> calls of the constructor.</summary>
    private static IReadOnlyList<XahauInnerObjectFormat> Formats(string source)
    {
        string text = CppReader.WithoutComments(source);
        MatchCollection constructors = Constructor().Matches(text);
        if (constructors.Count != 1)
            throw new InvalidOperationException($"{File} has {constructors.Count} constructors, not one.");
        string body = constructors[0].Groups["body"].Value;
        // A format added elsewhere would not be seen.
        if (Addition().Count(text) != Addition().Count(body))
            throw new InvalidOperationException($"{File} adds formats outside its constructor.");

        CppReader reader = CppReader.Open(File, body, out var directives);
        if (directives.Count > 0)
            throw new InvalidOperationException($"{File}: a preprocessor line in the constructor is not understood.");

        List<XahauInnerObjectFormat> result = new List<XahauInnerObjectFormat>();
        while (!reader.AtEnd)
        {
            reader.Expect("add", "(");
            string name = reader.Identifier("sf");
            reader.Expect(".", "jsonName", ",", name, ".", "getCode", "(", ")", ",", "{");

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
            reader.Expect(")", ";");
            result.Add(new XahauInnerObjectFormat(name["sf".Length..], fields));
        }
        if (result.Count == 0)
            throw new InvalidOperationException($"{File} adds no format.");
        return result;
    }

    private static void Check(IReadOnlyList<XahauInnerObjectFormat> objects, JsonObject definitions)
    {
        Dictionary<string, string> types = definitions["FIELDS"]!.AsArray()
            .Where(field => field![1]!["isSerialized"]!.GetValue<bool>())
            .ToDictionary(
                field => field![0]!.GetValue<string>(),
                field => field![1]!["type"]!.GetValue<string>(),
                StringComparer.Ordinal);

        HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
        foreach (XahauInnerObjectFormat format in objects)
        {
            if (!types.TryGetValue(format.Name, out string? type) || type != "STObject")
                throw new InvalidOperationException($"The definitions have no object field {format.Name}.");
            if (!names.Add(format.Name))
                throw new InvalidOperationException($"{File} has {format.Name} twice.");

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (XahauField field in format.Fields)
            {
                if (!types.ContainsKey(field.Name))
                    throw new InvalidOperationException($"The definitions have no field {field.Name} of {format.Name}.");
                if (!seen.Add(field.Name))
                    throw new InvalidOperationException($"{format.Name} has the field {field.Name} twice.");
            }
        }
    }

    [GeneratedRegex(@"InnerObjectFormats::InnerObjectFormats\(\)\s*\{(?<body>.*?)\n\}", RegexOptions.Singleline)]
    private static partial Regex Constructor();

    [GeneratedRegex(@"\badd\w*\s*\(")]
    private static partial Regex Addition();
}
