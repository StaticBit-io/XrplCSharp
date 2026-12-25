using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json;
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
/// <remarks>
/// To send one, make it with <see cref="Xahau.Hooks.HookOperation"/>, which writes the fields that each operation takes.
/// </remarks>
[InnerObject("Hook")]
public sealed class SetHookEntry
{
    /// <summary>The hash of code that is already on the ledger, to install it.</summary>
    public string? HookHash { get; init; }

    /// <summary>
    /// New code, WebAssembly in hex, which can be long; <see cref="GetCreateCode"/> gives the bytes. An empty text
    /// deletes the hook of the position, which needs <see cref="HookSetFlags.hsfOVERRIDE"/>.
    /// </summary>
    public string? CreateCode { get; init; }

    /// <summary>Which hooks of other accounts may change the state of this one.</summary>
    [WrappedList("HookGrant")]
    public IReadOnlyList<HookGrant>? HookGrants { get; init; }

    /// <summary>The namespace of the state, 256 bits in hex; new code needs one.</summary>
    public string? HookNamespace { get; init; }

    /// <summary>The parameters of the hook.</summary>
    [WrappedList("HookParameter")]
    public IReadOnlyList<HookParameter>? HookParameters { get; init; }

    /// <summary>
    /// The transaction types the hook runs on: the raw 256-bit mask in hex, where bit N stands for type N. A zero
    /// bit means that it runs; bit 22, <c>SetHook</c>, is the other way round.
    /// </summary>
    public string? HookOn { get; init; }

    /// <summary>
    /// Such a mask for transactions that reach the account. It comes with <see cref="HookOnOutgoing"/>, differs from
    /// it, and the two stand in place of <see cref="HookOn"/>.
    /// </summary>
    public string? HookOnIncoming { get; init; }

    /// <summary>Such a mask for transactions that the account sends.</summary>
    public string? HookOnOutgoing { get; init; }

    /// <summary>
    /// The transaction types the hook may emit, a mask like <see cref="HookOn"/>: a zero bit means that it may, and
    /// bit 22, <c>SetHook</c>, is the other way round.
    /// </summary>
    public string? HookCanEmit { get; init; }

    /// <summary>The version of the interface between hook and node. New code needs it, and only 0 is taken.</summary>
    public ushort? HookApiVersion { get; init; }

    /// <summary>
    /// The name of the hook, 4 to 16 bytes of UTF-8 in hex. A hook with a name runs only for a transaction that has
    /// the same <c>HookName</c>. An empty text in an update removes the name. It waits for the amendment
    /// <c>NamedHooks</c> on the main network, where the wallet refuses it.
    /// </summary>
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

    /// <summary>
    /// Lets the hook run also where its account is only a weak stakeholder of a transaction. The account of the hook
    /// pays for these runs, and it has to have set <c>asfTshCollect</c> too.
    /// </summary>
    hsfCOLLECT = 0x00000004,
}
