using System.Collections.Generic;
using System.Linq;

namespace Xahau.Quotes;

/// <summary>Why the ledger may differ from a quote.</summary>
/// <remarks>
/// A later version can have more values. Do not ignore one that you do not know: it is a reason like the others, and
/// <see cref="XahauQuote.RequireExact"/> does not accept it.
/// </remarks>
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
public sealed record XahauReservation
{
    internal XahauReservation(XahauReservationKind kind, IReadOnlyList<string> accounts, string detail)
    {
        Kind = kind;
        Accounts = accounts.ToList().AsReadOnly();
        Detail = detail;
    }

    /// <summary>The kind of the reason.</summary>
    public XahauReservationKind Kind { get; }

    /// <summary>Accounts: whose hook, or whose state.</summary>
    public IReadOnlyList<string> Accounts { get; }

    /// <summary>A sentence for a log. It names no account: those are in <see cref="Accounts"/>.</summary>
    public string Detail { get; }
}
