using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace XahauProtocolTool;

/// <summary>The constants of <c>TxFlags.h</c>, evaluated.</summary>
internal sealed class TxFlagsFile
{
    private const string File = "TxFlags.h";

    /// <summary>A constant: its value, and the constants of the file it is made of. One made of none is a flag.</summary>
    private sealed record Constant(uint Value, IReadOnlyList<string> Parts);

    private readonly Dictionary<string, Constant> _constants = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _enumerations = new(StringComparer.Ordinal);
    private readonly string _ledgerFormats;

    private TxFlagsFile(string ledgerFormats) => _ledgerFormats = ledgerFormats;

    /// <param name="txFlags">The text of <c>TxFlags.h</c>.</param>
    /// <param name="ledgerFormats">The text of <c>LedgerFormats.h</c>, whose <c>lsf</c> values some flags take.</param>
    internal static TxFlagsFile Parse(string txFlags, string ledgerFormats)
    {
        TxFlagsFile result = new TxFlagsFile(CppReader.WithoutComments(ledgerFormats));
        CppReader reader = CppReader.Open(File, CppReader.WithoutComments(txFlags), out var directives);

        // Only the include guard: a condition around a flag would make this reader take it regardless.
        string[] forms = directives.Select(d => d.Text.Split(' ')[0]).ToArray();
        if (forms.Length < 3 || forms[0] != "ifndef" || forms[1] != "define" || forms[^1] != "endif"
            || forms[2..^1].Any(f => f != "include"))
        {
            throw new InvalidOperationException($"{File}: preprocessor lines beyond the include guard are not understood.");
        }

        reader.Expect("namespace", "ripple", "{");
        while (!reader.Skip("}"))
        {
            if (reader.Skip("enum"))
                result.ReadEnumeration(reader);
            else
                result.ReadConstant(reader);
        }
        if (!reader.AtEnd)
            throw reader.Error("nothing is expected after the namespace.");
        return result;
    }

    internal IEnumerable<string> Names => _constants.Keys;

    internal uint Value(string name)
        => _constants.TryGetValue(name, out Constant? constant)
            ? constant.Value
            : throw new InvalidOperationException($"{File} has no {name}.");

    internal bool IsFlag(string name) => _constants[name].Parts.Count == 0;

    internal IReadOnlyList<string> Members(string enumeration)
        => _enumerations.TryGetValue(enumeration, out List<string>? members)
            ? members
            : throw new InvalidOperationException($"{File} has no enumeration {enumeration}.");

    /// <summary>
    /// The flags a declaration allows. An enumeration allows its members; a mask, which is written as the
    /// complement of what is allowed, allows the flags it is made of.
    /// </summary>
    internal IReadOnlyCollection<string> Allowed(string declaration)
    {
        if (_enumerations.TryGetValue(declaration, out List<string>? members))
            return members;

        uint refused = Value(declaration);
        HashSet<string> flags = new HashSet<string>(StringComparer.Ordinal);
        Collect(declaration, flags);

        // A mask that is not the complement of its parts would mean something else than this reader takes it to.
        uint bits = flags.Aggregate(0u, (all, flag) => all | _constants[flag].Value);
        if (bits != ~refused)
            throw new InvalidOperationException($"{File}: {declaration} refuses 0x{refused:X8}, its flags are 0x{bits:X8}.");
        return flags;
    }

    private void Collect(string name, HashSet<string> flags)
    {
        Constant constant = _constants[name];
        if (constant.Parts.Count == 0)
            flags.Add(name);
        foreach (string part in constant.Parts)
            Collect(part, flags);
    }

    private void ReadEnumeration(CppReader reader)
    {
        string name = reader.Identifier();
        reader.Expect(":", "uint32_t", "{");
        List<string> members = new List<string>();
        while (!reader.Skip("}"))
        {
            string member = reader.Identifier();
            reader.Expect("=");
            Define(reader, member, ReadExpression(reader));
            members.Add(member);
            if (!reader.Skip(","))
            {
                reader.Expect("}");
                break;
            }
        }
        reader.Expect(";");
        if (!_enumerations.TryAdd(name, members))
            throw reader.Error($"{name} is declared twice.");
    }

    private void ReadConstant(CppReader reader)
    {
        reader.Expect("constexpr", "std", "::", "uint32_t");
        reader.Skip("const");
        string name = reader.Identifier();
        reader.Expect("=");
        Define(reader, name, ReadExpression(reader));
        reader.Expect(";");
    }

    private void Define(CppReader reader, string name, Constant constant)
    {
        if (!_constants.TryAdd(name, constant))
            throw reader.Error($"{name} is declared twice.");
    }

    /// <summary>Terms joined by <c>|</c>. No other operator occurs.</summary>
    private Constant ReadExpression(CppReader reader)
    {
        Constant result = ReadTerm(reader);
        while (reader.Skip("|"))
        {
            Constant next = ReadTerm(reader);
            result = new Constant(result.Value | next.Value, result.Parts.Concat(next.Parts).ToArray());
        }
        return result;
    }

    private Constant ReadTerm(CppReader reader)
    {
        if (reader.Skip("~"))
        {
            Constant inner = ReadTerm(reader);
            return inner with { Value = ~inner.Value };
        }
        if (reader.Skip("("))
        {
            Constant inner = ReadExpression(reader);
            reader.Expect(")");
            return inner;
        }

        string token = reader.Peek();
        if (CppReader.TryNumber(token, out uint number))
        {
            reader.Next();
            return new Constant(number, Array.Empty<string>());
        }

        string name = reader.Identifier();
        if (_constants.TryGetValue(name, out Constant? known))
            return new Constant(known.Value, new[] { name });
        return new Constant(LedgerFlag(reader, name), Array.Empty<string>());
    }

    private uint LedgerFlag(CppReader reader, string name)
    {
        MatchCollection matches = Regex.Matches(_ledgerFormats, $@"\b{name}\s*=\s*(\w+)");
        if (matches.Count != 1 || !CppReader.TryNumber(matches[0].Groups[1].Value, out uint value))
            throw reader.Error($"{name} is neither declared before nor a value of LedgerFormats.h.");
        return value;
    }
}
