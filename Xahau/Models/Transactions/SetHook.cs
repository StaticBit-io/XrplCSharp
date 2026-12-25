using System.Collections.Generic;

using Xahau.Json.Converters;

namespace Xahau.Models.Transactions;

/// <summary>
/// Creates, installs, changes or removes the hooks of the sender. A hook runs on transactions of the account and can refuse
/// them, so read the remarks before you send one.
/// </summary>
/// <remarks>
/// <para>
/// <b>Positions.</b> An account has ten, 0 to 9, and the hooks run in their order. The place of an element of
/// <see cref="Hooks"/> is its position; an empty element (<see cref="Xahau.Hooks.HookOperation.Keep"/>) and the positions after the end
/// of the list stay as they are. <see cref="Xahau.Hooks.HookOperation.AtPositions"/> makes such a list. Make every element with
/// <see cref="Xahau.Hooks.HookOperation"/>.
/// </para>
/// <para>
/// <b>A hook can lock the account.</b> One that refuses payments blocks them, and one that runs on <c>SetHook</c> and refuses
/// it can never be removed. Check the code (<see cref="Xahau.Hooks.HookValidation.ValidateHookAsync"/>) and try it on the test
/// network first.
/// </para>
/// <para>
/// <b>Cost.</b> 500 drops of fee for every byte of new code, the reserve for each position, parameter, grant and state entry,
/// and from then on the fee of each run in every transaction that the hook runs on. <see cref="Client.XahauAutofill"/> takes
/// all of it into the fee, and its limit for this type grows with the code.
/// </para>
/// <para>
/// <b>Result.</b> <c>tesPARTIAL</c> means that the transaction was applied and state is left to delete, see
/// <see cref="Xahau.Hooks.HookOperation.ClearNamespace"/>.
/// </para>
/// </remarks>
public sealed record SetHook : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.SetHook;

    /// <summary>What to do with each position, at most ten.</summary>
    [WrappedList("Hook")]
    public required IReadOnlyList<SetHookEntry> Hooks { get; init; }
}
