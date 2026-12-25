using System;
using System.Collections.Generic;
using System.Linq;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;

namespace Xahau.Hooks;

/// <summary>
/// What a <see cref="SetHook"/> does with one hook position. Each method writes exactly the fields that the node wants for
/// that operation.
/// </summary>
/// <remarks>
/// <para>
/// <b>State is not part of a hook.</b> It belongs to the account and a namespace. Replacing or deleting a hook leaves it
/// on the ledger, where it keeps counting against the reserve, and a later hook of the account with the same namespace reads
/// and changes it. It is deleted only when <c>hsfNSDELETE</c> is asked for, and then all of the namespace is, also what
/// another hook of the account keeps there. Deleted state cannot be brought back.
/// </para>
/// <para>
/// <b>One transaction deletes at most 256 entries</b> of a namespace. With more, the result is <c>tesPARTIAL</c>
/// (<see cref="SubmitOutcome.AppliedPartially"/>): what else the transaction did is done, and the rest of the state is
/// still there. Finish with <see cref="ClearNamespace"/> of that namespace, in new transactions, until the result is
/// <c>tesSUCCESS</c>, and with nothing else. Sending a delete again reports success and deletes nothing: the position is
/// empty then. Sending a replacement again deletes the state of the new hook.
/// </para>
/// <para>
/// <b>One namespace in a transaction.</b> The node answers for the last namespace only that it deletes, so the wallet
/// refuses a <see cref="SetHook"/> that deletes state at more than one position, unless each of them is a
/// <see cref="ClearNamespace"/> of the same namespace. Send one transaction for each.
/// </para>
/// </remarks>
public static class HookOperation
{
    private const int Positions = 10;

    /// <summary>
    /// Creates a hook from code, or installs it when the ledger has that code already. For code that the node does not know
    /// yet it makes a <c>HookDefinition</c>, whose <c>HookOn</c>, namespace, parameters and <c>HookCanEmit</c> are the
    /// defaults for everybody who installs the code.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Check the code first</b> with <see cref="HookValidation.ValidateHookAsync"/>. The wallet checks its size and that it
    /// is WebAssembly, and nothing more.
    /// </para>
    /// <para>
    /// <b>Cost.</b> The fee of the transaction has 500 drops for every byte of code and one for every byte of the
    /// parameters, also when the code is on the ledger already. Each transaction that the hook runs on then pays for running
    /// it. The position, each parameter set for the account and each grant count against the reserve, and each state entry
    /// counts <c>HookStateScale</c> times. The fee is not given back.
    /// </para>
    /// <para>
    /// <b>Code that exists</b> (somebody else's too) is installed: what is not given here comes from its definition, among it
    /// the parameters and <c>HookCanEmit</c>. The flags are always written, so <paramref name="collect"/> holds there too.
    /// </para>
    /// <para>
    /// <b>The code is public</b> and anybody can install it by its hash. It stays on the ledger for as long as anybody has it.
    /// </para>
    /// </remarks>
    /// <param name="code">The WebAssembly module, at most 65535 bytes.</param>
    /// <param name="hookNamespace">The namespace of its state.</param>
    /// <param name="triggers">When it runs.</param>
    /// <param name="parameters">
    /// At most 16, or <c>null</c>. For code that exists they go over those of the definition, see <see cref="Install"/>.
    /// </param>
    /// <param name="grants">At most 8, or <c>null</c>: who may change the state of this hook, see <see cref="HookGrant"/>.</param>
    /// <param name="canEmit">
    /// What it may emit, or <c>null</c> for every type, <c>SetHook</c> included: such a hook may change the hooks of the
    /// account. For code that exists, <c>null</c> is what its definition says.
    /// </param>
    /// <param name="collect">Whether it also runs where the account is only a weak stakeholder, at the account's cost.</param>
    /// <param name="replaceExisting">
    /// <c>hsfOVERRIDE</c>: without it the node refuses a position that has a hook (<c>tecREQUIRES_FLAG</c>).
    /// </param>
    /// <param name="deleteReplacedState">
    /// <c>hsfNSDELETE</c>: deletes the state in the namespace of the hook that is replaced, also when the new hook uses the
    /// same namespace, so that it starts with none. It cannot be undone. After <c>tesPARTIAL</c> send
    /// <see cref="ClearNamespace"/> with the old namespace only: this operation sent again deletes the state of the new hook.
    /// </param>
    /// <returns>The element of <see cref="SetHook.Hooks"/>.</returns>
    /// <exception cref="ArgumentNullException">The code, the namespace or the triggers are <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// The code is empty, which would delete a hook, or state is to be deleted without replacing.
    /// </exception>
    public static SetHookEntry Create(
        byte[] code,
        HookNamespace hookNamespace,
        HookTriggers triggers,
        IReadOnlyList<HookParameter>? parameters = null,
        IReadOnlyList<HookGrant>? grants = null,
        HookMask? canEmit = null,
        bool collect = false,
        bool replaceExisting = false,
        bool deleteReplacedState = false)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(hookNamespace);
        ArgumentNullException.ThrowIfNull(triggers);
        if (code.Length == 0)
            throw new ArgumentException("Empty code deletes a hook; use Delete.", nameof(code));
        HookSetFlags flags = Replacing(replaceExisting, deleteReplacedState)
            | (collect ? HookSetFlags.hsfCOLLECT : HookSetFlags.None);

        return new SetHookEntry
        {
            CreateCode = Convert.ToHexString(code),
            HookNamespace = hookNamespace.ToString(),
            HookApiVersion = 0,
            HookOn = triggers.On?.ToString(),
            HookOnIncoming = triggers.Incoming?.ToString(),
            HookOnOutgoing = triggers.Outgoing?.ToString(),
            HookCanEmit = canEmit?.ToString(),
            HookParameters = parameters,
            HookGrants = grants,
            // Written when there is none too: code that the ledger has would be installed with the flags of its definition.
            Flags = (uint)flags,
        };
    }

    /// <summary>
    /// Installs code that the ledger has, by its hash, see <see cref="HookHashes.OfCode"/>. What is not given comes from the
    /// definition that the first creator made: <b>look at it</b> (<c>ledger_entry</c>, <see cref="Utils.LedgerIds.HookDefinition"/>)
    /// before you install code that is not yours.
    /// </summary>
    /// <remarks>
    /// A hash that the ledger does not have gives <c>terNO_HOOK</c>, which the node tries again for a few ledgers. Each
    /// transaction that the hook runs on pays for running it. The position, each parameter and grant count against the
    /// reserve, and each state entry counts <c>HookStateScale</c> times.
    /// </remarks>
    /// <param name="hookHash">The hash of the code, 64 hex digits.</param>
    /// <param name="triggers">When it runs, or <c>null</c> for those of the definition.</param>
    /// <param name="hookNamespace">The namespace of its state, or <c>null</c> for that of the definition.</param>
    /// <param name="parameters">
    /// Parameters of this account over those of the definition. A <c>null</c> value leaves the definition's; an empty one,
    /// <c>""</c>, blanks it. With those of the definition there may be 16, else the result is <c>tecINTERNAL</c> and the
    /// fee is taken.
    /// </param>
    /// <param name="grants">At most 8, or <c>null</c>.</param>
    /// <param name="canEmit">
    /// What it may emit, or <c>null</c> for what the definition says, which without a mask is every type, <c>SetHook</c>
    /// included: such a hook may change the hooks of the account.
    /// </param>
    /// <param name="collect">
    /// <c>hsfCOLLECT</c> set or not; <c>null</c> leaves it as the definition has it. With <paramref name="replaceExisting"/>
    /// and <c>null</c> the flags written are those of the replacement only, without <c>hsfCOLLECT</c>.
    /// </param>
    /// <param name="replaceExisting"><c>hsfOVERRIDE</c>: needed for a position that has a hook.</param>
    /// <param name="deleteReplacedState">
    /// <c>hsfNSDELETE</c>: deletes the state in the namespace of the replaced hook, also when the new one uses the same
    /// namespace. It cannot be undone. After <c>tesPARTIAL</c> send <see cref="ClearNamespace"/> with the old namespace
    /// only: this operation sent again deletes the state of the new hook.
    /// </param>
    /// <returns>The element of <see cref="SetHook.Hooks"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="hookHash"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">State is to be deleted without replacing.</exception>
    public static SetHookEntry Install(
        string hookHash,
        HookTriggers? triggers = null,
        HookNamespace? hookNamespace = null,
        IReadOnlyList<HookParameter>? parameters = null,
        IReadOnlyList<HookGrant>? grants = null,
        HookMask? canEmit = null,
        bool? collect = null,
        bool replaceExisting = false,
        bool deleteReplacedState = false)
    {
        ArgumentNullException.ThrowIfNull(hookHash);
        HookSetFlags flags = Replacing(replaceExisting, deleteReplacedState)
            | (collect == true ? HookSetFlags.hsfCOLLECT : HookSetFlags.None);

        return new SetHookEntry
        {
            HookHash = hookHash,
            HookNamespace = hookNamespace?.ToString(),
            HookOn = triggers?.On?.ToString(),
            HookOnIncoming = triggers?.Incoming?.ToString(),
            HookOnOutgoing = triggers?.Outgoing?.ToString(),
            HookCanEmit = canEmit?.ToString(),
            HookParameters = parameters,
            HookGrants = grants,
            Flags = flags == HookSetFlags.None && collect is null ? null : (uint)flags,
        };
    }

    /// <summary>
    /// Changes the hook of a position and keeps its code. What is <c>null</c> stays as it is. The flags are written from
    /// <paramref name="collect"/>, because the node does not keep them. A position without a hook gives <c>tecNO_ENTRY</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A new namespace</b> does not move or delete the state: the hook no longer sees what is in the old one, which stays
    /// and keeps counting against the reserve until <see cref="ClearNamespace"/> deletes it.
    /// </para>
    /// </remarks>
    /// <param name="collect">Whether it has <c>hsfCOLLECT</c> from now on; say what it has to have, also to keep it.</param>
    /// <param name="triggers">When it runs.</param>
    /// <param name="hookNamespace">The namespace of its state.</param>
    /// <param name="parameters">
    /// Changes of single parameters: what is not named stays. A <c>null</c> value removes the account's own value, so that of
    /// the definition applies again; an empty one, <c>""</c>, blanks that of the definition. With those of the definition
    /// there may be 16, else the result is <c>tecINTERNAL</c> and the fee is taken.
    /// <b>An empty list removes all of the account's own parameters.</b>
    /// </param>
    /// <param name="grants">The new list, which replaces the old one; <b>an empty list removes all grants.</b></param>
    /// <param name="canEmit">What it may emit.</param>
    /// <returns>The element of <see cref="SetHook.Hooks"/>.</returns>
    public static SetHookEntry Update(
        bool collect,
        HookTriggers? triggers = null,
        HookNamespace? hookNamespace = null,
        IReadOnlyList<HookParameter>? parameters = null,
        IReadOnlyList<HookGrant>? grants = null,
        HookMask? canEmit = null)
    {
        return new SetHookEntry
        {
            HookNamespace = hookNamespace?.ToString(),
            HookOn = triggers?.On?.ToString(),
            HookOnIncoming = triggers?.Incoming?.ToString(),
            HookOnOutgoing = triggers?.Outgoing?.ToString(),
            HookCanEmit = canEmit?.ToString(),
            HookParameters = parameters,
            HookGrants = grants,
            Flags = collect ? (uint)HookSetFlags.hsfCOLLECT : 0,
        };
    }

    /// <summary>
    /// Removes the hook of a position (<c>CreateCode</c> empty, <c>hsfOVERRIDE</c>). The other positions keep their places.
    /// The fee that creating it cost is not given back. A position without a hook stays empty.
    /// </summary>
    /// <param name="deleteState">
    /// <c>hsfNSDELETE</c>: also deletes the state in the hook's namespace, for every hook of the account that uses it. It
    /// cannot be undone. Without it the state stays.
    /// </param>
    /// <returns>The element of <see cref="SetHook.Hooks"/>.</returns>
    public static SetHookEntry Delete(bool deleteState = false) => new()
    {
        CreateCode = string.Empty,
        Flags = (uint)(HookSetFlags.hsfOVERRIDE | (deleteState ? HookSetFlags.hsfNSDELETE : HookSetFlags.None)),
    };

    /// <summary>
    /// Deletes the state of a namespace of the account (<c>hsfNSDELETE</c> alone), and leaves every hook installed. It does
    /// not matter at which position it stands. <b>It cannot be undone.</b> With more than 256 entries the result is
    /// <c>tesPARTIAL</c>: send it again until <c>tesSUCCESS</c>. A namespace without state is no error. One namespace in a
    /// transaction: the wallet refuses a second one.
    /// </summary>
    /// <param name="hookNamespace">The namespace.</param>
    /// <returns>The element of <see cref="SetHook.Hooks"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="hookNamespace"/> is <c>null</c>.</exception>
    public static SetHookEntry ClearNamespace(HookNamespace hookNamespace)
    {
        ArgumentNullException.ThrowIfNull(hookNamespace);
        return new SetHookEntry { HookNamespace = hookNamespace.ToString(), Flags = (uint)HookSetFlags.hsfNSDELETE };
    }

    /// <summary>Leaves a position as it is: an empty object.</summary>
    /// <returns>The element of <see cref="SetHook.Hooks"/>.</returns>
    public static SetHookEntry Keep() => new();

    /// <summary>
    /// The list for <see cref="SetHook.Hooks"/> with operations at named positions and every other position left as it is.
    /// The positions after the last one named are not part of the list and are left as they are too.
    /// </summary>
    /// <param name="operations">Positions from 0 to 9, each once, and what to do there.</param>
    /// <returns>The list.</returns>
    /// <exception cref="ArgumentNullException">An argument is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Nothing is named, a position is out of range or named twice.</exception>
    public static IReadOnlyList<SetHookEntry> AtPositions(params (int Position, SetHookEntry Operation)[] operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        if (operations.Length == 0)
            throw new ArgumentException("No position is named.", nameof(operations));

        SetHookEntry?[] entries = new SetHookEntry?[Positions];
        foreach ((int position, SetHookEntry operation) in operations)
        {
            ArgumentNullException.ThrowIfNull(operation, nameof(operations));
            if (position is < 0 or >= Positions)
                throw new ArgumentException($"A position is from 0 to {Positions - 1}.", nameof(operations));
            if (entries[position] is not null)
                throw new ArgumentException($"Position {position} is named twice.", nameof(operations));
            entries[position] = operation;
        }

        int count = operations.Max(operation => operation.Position) + 1;
        return entries.Take(count).Select(entry => entry ?? Keep()).ToArray();
    }

    private static HookSetFlags Replacing(bool replaceExisting, bool deleteReplacedState)
    {
        // Without hsfOVERRIDE there is nothing that is replaced, and the node would drop the request without a word.
        if (deleteReplacedState && !replaceExisting)
            throw new ArgumentException("State of a replaced hook needs replaceExisting.", nameof(deleteReplacedState));

        return (replaceExisting ? HookSetFlags.hsfOVERRIDE : HookSetFlags.None)
            | (deleteReplacedState ? HookSetFlags.hsfNSDELETE : HookSetFlags.None);
    }
}
