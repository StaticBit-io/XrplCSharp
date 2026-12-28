using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Transactions;

namespace Xahau.Quotes.Loading;

/// <summary>Whether a transaction comes to the account of a hook, or is one that it sends.</summary>
internal enum HookDirection
{
    Incoming,
    Outgoing,
}

internal static class HookListeners
{
    internal static bool Listens(
        InstalledHook hook, HookDefinitionEntry? definition, HookDirection direction, XahauTransactionType type) => false;

    internal static bool Collects(InstalledHook hook, HookDefinitionEntry? definition) => false;
}
