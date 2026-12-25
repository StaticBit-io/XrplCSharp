using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Xahau.Protocol;

/// <summary>
/// Makes the collections of the shared tables unchangeable. The serializer fills them with lists and dictionaries, which a
/// cast makes writable again, and the rules before signing are read from them.
/// </summary>
internal static class ReadOnlyTables
{
    internal static IReadOnlyList<T> Frozen<T>(this IEnumerable<T> items) => Array.AsReadOnly(items.ToArray());

    /// <summary>The members keep their order, in which they are written to the file.</summary>
    internal static IReadOnlyDictionary<string, uint> Frozen(this IReadOnlyDictionary<string, uint> values)
        => new ReadOnlyDictionary<string, uint>(new Dictionary<string, uint>(values, StringComparer.Ordinal));

    internal static IReadOnlyDictionary<string, T> ByName<T>(this IEnumerable<T> items, Func<T, string> name)
        => new ReadOnlyDictionary<string, T>(items.ToDictionary(name, StringComparer.Ordinal));
}
