using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Utils;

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
    /// The transaction types the hook runs on: the raw 256-bit mask in hex, bit 0 the lowest, one bit for each type
    /// number. A 0 bit means that it runs on the type, except for bit 22, <c>SetHook</c>, where a 1 bit means so.
    /// </summary>
    public string? HookOn { get; init; }

    /// <summary>The mask like <see cref="HookOn"/> for transactions that reach the account, when the directions differ.</summary>
    public string? HookOnIncoming { get; init; }

    /// <summary>The mask like <see cref="HookOn"/> for transactions that the account sends, when the directions differ.</summary>
    public string? HookOnOutgoing { get; init; }

    /// <summary>
    /// The transaction types the hook may emit, as a raw 256-bit mask in hex: a 0 bit means that it may emit the type,
    /// except for bit 22, <c>SetHook</c>, where a 1 bit means so.
    /// </summary>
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

    /// <summary>The 32 bytes of <see cref="HookStateKey"/>; <c>null</c> when it is missing or not hex.</summary>
    [JsonIgnore]
    public byte[]? Key => HookStateKey is null ? null : HexText.Bytes(HookStateKey);

    /// <summary>The bytes of <see cref="HookStateData"/>; <c>null</c> when it is missing or not hex.</summary>
    [JsonIgnore]
    public byte[]? Data => HookStateData is null ? null : HexText.Bytes(HookStateData);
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
