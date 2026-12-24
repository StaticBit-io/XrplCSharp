using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace XahauProtocolTool;

/// <summary>
/// Reads the few C++ forms the table is made from. Everything has to be expected by the caller: what is not is an
/// error that names the file and the line, so that a new form of the source cannot be skipped unnoticed.
/// </summary>
internal sealed partial class CppReader
{
    private readonly string _file;
    private readonly IReadOnlyList<(string Text, int Line)> _tokens;
    private int _position;

    private CppReader(string file, IReadOnlyList<(string Text, int Line)> tokens)
    {
        _file = file;
        _tokens = tokens;
    }

    internal bool AtEnd => _position == _tokens.Count;

    /// <summary>Whether something other than preprocessor lines stands between two lines.</summary>
    internal bool HasTextBetween(int first, int last) => _tokens.Any(token => token.Line > first && token.Line < last);

    /// <summary>The source without comments, with the lines kept where they were.</summary>
    internal static string WithoutComments(string source)
        => Comment().Replace(source.Replace("\r\n", "\n"), m => new string('\n', m.Value.Count(c => c == '\n')));

    /// <summary>
    /// Splits the preprocessor lines from the rest. The caller checks them: what a condition leaves out must not be
    /// read as if it were there.
    /// </summary>
    /// <param name="file">For messages.</param>
    /// <param name="source">The text, comments removed.</param>
    /// <param name="directives">Each preprocessor line without <c>#</c> and with single spaces, and its line number.</param>
    internal static CppReader Open(string file, string source, out IReadOnlyList<(string Text, int Line)> directives)
    {
        List<(string, int)> found = new List<(string, int)>();
        List<(string, int)> tokens = new List<(string, int)>();
        string[] lines = source.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.StartsWith('#'))
            {
                if (line.EndsWith('\\'))
                    throw new InvalidOperationException($"{file}:{i + 1}: a preprocessor line that goes on is not understood.");
                found.Add((Spaces().Replace(line[1..].Trim(), " "), i + 1));
                continue;
            }

            foreach (Match match in Token().Matches(line))
                tokens.Add((match.Value, i + 1));
        }

        directives = found;
        return new CppReader(file, tokens);
    }

    internal InvalidOperationException Error(string message)
    {
        int line = _tokens.Count == 0 ? 0 : _tokens[Math.Min(_position, _tokens.Count - 1)].Line;
        return new InvalidOperationException($"{_file}:{line}: {message}");
    }

    internal string Peek() => AtEnd ? throw Error("the text ends too early.") : _tokens[_position].Text;

    internal string Next()
    {
        string token = Peek();
        _position++;
        return token;
    }

    internal bool Skip(string token)
    {
        if (AtEnd || _tokens[_position].Text != token)
            return false;
        _position++;
        return true;
    }

    internal void Expect(params string[] tokens)
    {
        foreach (string token in tokens)
        {
            if (!Skip(token))
                throw Error(AtEnd ? $"'{token}' expected at the end." : $"'{token}' expected, not '{Peek()}'.");
        }
    }

    internal string Identifier(string prefix = "")
    {
        string token = Peek();
        if (!(char.IsAsciiLetter(token[0]) || token[0] == '_') || !token.StartsWith(prefix, StringComparison.Ordinal))
            throw Error($"a name starting with '{prefix}' expected, not '{token}'.");
        _position++;
        return token;
    }

    internal static bool TryNumber(string token, out uint value)
    {
        string digits = token.TrimEnd('u', 'U');
        return digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.TryParse(digits.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value)
            : uint.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\w+|::|\S")]
    private static partial Regex Token();
}
