using System;

using Xahau.Hooks;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Transactions;

namespace Xahau.Quotes.Loading;

/// <summary>Whether a transaction comes to the account of a hook, or is one that it sends.</summary>
internal enum HookDirection
{
    /// <summary>A transaction of another account that the account of the hook takes part in.</summary>
    Incoming,

    /// <summary>A transaction that the account of the hook sends.</summary>
    Outgoing,
}

/// <summary>Which hooks a node runs for a transaction, as far as the ledger says.</summary>
internal static class HookListeners
{
    /// <summary>The bit of a hook's flags that lets it run after a transaction of another account and be paid for it
    /// (<c>Enum.h:47</c>, <c>hsfCOLLECT</c>).</summary>
    private const uint Collect = 0x00000004;

    /// <summary>
    /// Whether the node would run this position for a transaction of the type (<c>applyHook.cpp:852-868</c>,
    /// <c>Transactor.cpp:1597-1636</c>).
    /// </summary>
    /// <remarks>
    /// The mask of the direction on the installation decides, then its <c>HookOn</c>, then those two of the definition,
    /// and without any the hook runs on every type but <c>SetHook</c>. A name of the hook is not looked at, which counts
    /// it as listening where the node would ask the transaction for the name. A position without code, and one whose
    /// definition the ledger does not have, is skipped by the node.
    /// </remarks>
    internal static bool Listens(
        InstalledHook hook, HookDefinitionEntry? definition, HookDirection direction, XahauTransactionType type)
    {
        if (hook.HookHash is null || definition is null)
            return false;

        bool incoming = direction == HookDirection.Incoming;
        string? mask = (incoming ? hook.HookOnIncoming : hook.HookOnOutgoing)
            ?? hook.HookOn
            ?? (incoming ? definition.HookOnIncoming : definition.HookOnOutgoing)
            ?? definition.HookOn;
        return HookMask.Parse(mask ?? new string('0', 64)).Triggers(type);
    }

    /// <summary>
    /// Whether the position collects: the flags of the installation, else those of the definition
    /// (<c>Transactor.cpp:372-386</c>).
    /// </summary>
    internal static bool Collects(InstalledHook hook, HookDefinitionEntry? definition)
        => hook.HookHash is not null && definition is not null && ((hook.Flags ?? definition.Flags ?? 0) & Collect) != 0;
}
