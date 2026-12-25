using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

using Xahau.Client;

namespace Xahau.Wallet;

// Only so that the tests compile; the next commit has the rules.
internal static class SigningRules
{
    internal static JsonObject Check(object transaction, XahauNetwork network) => throw new NotImplementedException();

    internal static JsonObject CheckDecoded(JsonObject transaction) => throw new NotImplementedException();

    internal static void RequireSame(JsonObject transaction, string fields) => throw new NotImplementedException();

    internal static void RequireSize(string blob) => throw new NotImplementedException();
}

internal static class TypeRules
{
    internal static IEnumerable<string> Types => Array.Empty<string>();
}

internal static class TransactionShape
{
    internal static IReadOnlyDictionary<string, string> Elements { get; } = new Dictionary<string, string>();

    internal static IReadOnlyDictionary<string, string> Refused { get; } = new Dictionary<string, string>();

    internal static IReadOnlyList<string> AwaitedAmendments { get; } = Array.Empty<string>();
}
