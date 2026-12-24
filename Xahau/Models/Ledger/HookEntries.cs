using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;
using Xahau.Models.Transactions;

namespace Xahau.Models.Ledger;

/// <summary>The hooks installed on an account.</summary>
public sealed class HookEntry : XahauThreadedEntry
{
    /// <summary>The account.</summary>
    public string? Account { get; init; }

    /// <summary>The page of the owner directory that lists the object.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }

    /// <summary>The hook positions in their order. A position can be empty, see <see cref="InstalledHook.IsEmpty"/>.</summary>
    [WrappedList("Hook")]
    public IReadOnlyList<InstalledHook>? Hooks { get; init; }
}

/// <summary>The code of a hook, shared by all accounts that installed it, with its defaults.</summary>
public sealed class HookDefinitionEntry : XahauThreadedEntry
{
    /// <summary>The hash of the code, 64 hex digits.</summary>
    public string? HookHash { get; init; }

    /// <summary>
    /// The transaction types the hook runs on: the raw 256-bit mask in hex. A 0 bit selects a type, except for the bit
    /// of <c>SetHook</c>, where 1 does.
    /// </summary>
    public string? HookOn { get; init; }

    /// <summary>The same mask for transactions that reach the account, when the two directions differ.</summary>
    public string? HookOnIncoming { get; init; }

    /// <summary>The same mask for transactions that the account sends, when the two directions differ.</summary>
    public string? HookOnOutgoing { get; init; }

    /// <summary>The transaction types the hook may emit, as a raw 256-bit mask in hex.</summary>
    public string? HookCanEmit { get; init; }

    /// <summary>The namespace of its state, 256 bits in hex.</summary>
    public string? HookNamespace { get; init; }

    /// <summary>The parameters an installation has unless it sets its own.</summary>
    [WrappedList("HookParameter")]
    public IReadOnlyList<HookParameter>? HookParameters { get; init; }

    /// <summary>The version of the interface between hook and node.</summary>
    public ushort? HookApiVersion { get; init; }

    /// <summary>The web assembly code in hex.</summary>
    public string? CreateCode { get; init; }

    /// <summary>The hash of the transaction that created the definition.</summary>
    [JsonPropertyName("HookSetTxnID")]
    public string? HookSetTxnId { get; init; }

    /// <summary>How many installations use the code.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? ReferenceCount { get; init; }

    /// <summary>The fee a run of the hook adds to a transaction, in drops of XAH.</summary>
    public XahauAmount? Fee { get; init; }

    /// <summary>The fee its callback adds, in drops of XAH.</summary>
    public XahauAmount? HookCallbackFee { get; init; }
}

/// <summary>A value that a hook stored.</summary>
/// <remarks>
/// The object does not say whose it is or in which namespace; <c>account_namespace</c> names both around its list.
/// </remarks>
public sealed class HookStateEntry : XahauThreadedEntry
{
    /// <summary>The page of the namespace directory that lists the entry.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }

    /// <summary>The key, 256 bits in hex.</summary>
    public string? HookStateKey { get; init; }

    /// <summary>The value, bytes in hex with a meaning the hook chose.</summary>
    public string? HookStateData { get; init; }
}

/// <summary>A transaction that a hook emitted and that waits to enter a ledger.</summary>
public sealed class EmittedTxnEntry : XahauLedgerEntry
{
    /// <summary>The transaction. Its <c>EmitDetails</c> say which hook emitted it.</summary>
    public XahauTransactionResponse? EmittedTxn { get; init; }

    /// <summary>The page of the directory of emitted transactions that lists it.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }
}
