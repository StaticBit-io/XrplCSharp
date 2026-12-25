using System;
using System.Collections.Generic;

using Xahau.Protocol;

namespace Xahau.Models.Methods;

/// <summary>
/// The names of ledger entry types in the <c>type</c> of a request. A node takes its own name with the case that it has, and
/// in most methods the name of the type in any case; the filter of the deletion blockers takes its own only.
/// </summary>
internal static class XahauTypeFilter
{
    private static readonly Lazy<Dictionary<string, string>> Names = new(() =>
    {
        Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (XahauLedgerEntryFormat type in XahauLedgerEntryTable.Current.Types)
        {
            names[type.Name] = type.RpcName;
            names[type.RpcName] = type.RpcName;
        }
        return names;
    });

    internal static bool IsKnown(string type) => Names.Value.ContainsKey(type);

    /// <summary>The name of the node for a known type; anything else as it is.</summary>
    internal static string? Sent(string? type)
        => type is not null && Names.Value.TryGetValue(type, out string? name) ? name : type;
}
