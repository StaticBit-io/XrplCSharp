using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;
using Xahau.Utils;

namespace Xahau.Models.Transactions;

/// <summary>Creates, installs, changes or removes the hooks of the sender.</summary>
public sealed class SetHookResponse : XahauTransactionResponse
{
    /// <summary>
    /// What to do with each hook position of the account. The place of an element is the position; an empty element
    /// leaves its position as it is, see <see cref="SetHookEntry.IsEmpty"/>.
    /// </summary>
    [WrappedList("Hook")]
    public IReadOnlyList<SetHookEntry>? Hooks { get; init; }
}

/// <summary>What a <c>SetHook</c> does with one hook position.</summary>
public sealed class SetHookEntry
{
    /// <summary>The hash of code that is already on the ledger, to install it.</summary>
    public string? HookHash { get; init; }

    /// <summary>
    /// New code, WebAssembly in hex, which can be long; <see cref="GetCreateCode"/> gives the bytes. Empty to
    /// delete the hook of the position.
    /// </summary>
    public string? CreateCode { get; init; }

    /// <summary>Who else may change the state of this hook.</summary>
    [WrappedList("HookGrant")]
    public IReadOnlyList<HookGrant>? HookGrants { get; init; }

    /// <summary>The namespace of the state, 256 bits in hex.</summary>
    public string? HookNamespace { get; init; }

    /// <summary>The parameters for this account.</summary>
    [WrappedList("HookParameter")]
    public IReadOnlyList<HookParameter>? HookParameters { get; init; }

    /// <summary>The transaction types the hook runs on: the raw 256-bit mask in hex.</summary>
    public string? HookOn { get; init; }

    /// <summary>The mask for transactions that reach the account, in hex.</summary>
    public string? HookOnIncoming { get; init; }

    /// <summary>The mask for transactions that the account sends, in hex.</summary>
    public string? HookOnOutgoing { get; init; }

    /// <summary>The transaction types the hook may emit, as a mask in hex.</summary>
    public string? HookCanEmit { get; init; }

    /// <summary>The version of the interface between hook and node.</summary>
    public ushort? HookApiVersion { get; init; }

    /// <summary>The name of the hook, in hex. Not in use on mainnet yet.</summary>
    public string? HookName { get; init; }

    /// <summary>The flags of the operation as a number.</summary>
    public uint? Flags { get; init; }

    /// <summary><see cref="Flags"/> by name; bits without a name are kept.</summary>
    [JsonIgnore]
    public HookSetFlags? EntryFlags => (HookSetFlags?)Flags;

    /// <summary>Whether the element has no member, so that it leaves its position as it is.</summary>
    [JsonIgnore]
    public bool IsEmpty => HookHash is null && CreateCode is null && HookGrants is null && HookNamespace is null
        && HookParameters is null && HookOn is null && HookOnIncoming is null && HookOnOutgoing is null
        && HookCanEmit is null && HookApiVersion is null && HookName is null && Flags is null;

    /// <summary>
    /// The bytes of <see cref="CreateCode"/>, decoded at every call; <c>null</c> without code or when it is not hex.
    /// </summary>
    public byte[]? GetCreateCode() => CreateCode is null ? null : HexText.Bytes(CreateCode);
}

/// <summary>The flags of one element of a <c>SetHook</c> (<c>HookSetFlags</c> in the node).</summary>
[Flags]
public enum HookSetFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>Allows to replace or delete the hook that the position has.</summary>
    hsfOVERRIDE = 0x00000001,

    /// <summary>Deletes the state in the namespace of the hook.</summary>
    hsfNSDELETE = 0x00000002,

    /// <summary>Lets the hook run for transactions that only touch the account, which pay for it.</summary>
    hsfCOLLECT = 0x00000004,
}
