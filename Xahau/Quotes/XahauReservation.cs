using System.Collections.Generic;

namespace Xahau.Quotes;

/// <summary>Why the ledger may differ from a quote.</summary>
public enum XahauReservationKind
{
    /// <summary>
    /// Something that the transaction needs is neither loaded nor proven absent. The result can be anything, also another
    /// code. It cannot be accepted.
    /// </summary>
    NotEnoughLoaded,

    /// <summary>A hook of the sender or the destination listens to this transaction and can refuse it.</summary>
    HookCanRefuse,

    /// <summary>
    /// A hook can change the reserve of its account, and a decision or an amount rests on the XAH or the owner count of
    /// that account. Amounts and result can differ.
    /// </summary>
    HookCanChangeReserve,

    /// <summary>
    /// The quote follows another one that a hook could refuse or change, or rests on an account that was uncertain
    /// there. It cannot be accepted.
    /// </summary>
    StateNotExact,
}

/// <summary>One reason why the ledger may differ from a quote.</summary>
/// <param name="Kind">The kind of the reason.</param>
/// <param name="Accounts">Accounts: whose hook, or whose state.</param>
/// <param name="Detail">A sentence for a log.</param>
public sealed record XahauReservation(XahauReservationKind Kind, IReadOnlyList<string> Accounts, string Detail);
