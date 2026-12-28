using System;
using System.Collections.Generic;
using System.Linq;

using Xahau.Engine;
using Xahau.Models.Ledger;
using Xahau.Models.Transactions;

using Xrpl.Amounts;

namespace Xahau.Quotes.Loading;

/// <summary>What hooks have left in doubt after the transactions of a plan.</summary>
/// <param name="Uncertain">Accounts whose XAH and owner count can end differently, in the order of their text.</param>
/// <param name="Hooked">
/// The accounts of the hook reservations of the quotes so far. Not empty: an earlier quote had one, and what follows is
/// not exact.
/// </param>
internal sealed record PlanDoubt(IReadOnlyList<string> Uncertain, IReadOnlyList<string> Hooked)
{
    internal static PlanDoubt None { get; } = new([], []);

    internal bool IsSame(PlanDoubt other)
        => Uncertain.SequenceEqual(other.Uncertain, StringComparer.Ordinal)
            && Hooked.SequenceEqual(other.Hooked, StringComparer.Ordinal);
}

/// <summary>Why the ledger may differ from a quote whose result is known, and who is uncertain afterwards.</summary>
internal static class Reservations
{
    private const string Refuse =
        "A hook of the sender or of the destination listens to this transaction and can refuse it.";

    private const string Reserve =
        "A hook can change the reserve of its account before the transaction is carried out, and what it does rests on "
        + "the XAH or the owner count of that account.";

    private const string State =
        "The quote follows transactions that a hook can refuse or change, or rests on an account that a hook may have "
        + "changed.";

    /// <summary>The reservations of a quote, and what the quotes after it have to reckon with.</summary>
    /// <param name="state">The state before the transaction.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="hooksRun">
    /// Whether the node gets to the hooks: not when a check, <c>preclaim</c> or <c>preflight</c> refuses
    /// (<c>Transactor.cpp:2285-2316</c>).
    /// </param>
    /// <param name="trace">Whose XAH and owner count decided something.</param>
    /// <param name="written">
    /// The accounts of the lines that the transaction writes, when a ledger takes it; empty when none does.
    /// </param>
    /// <param name="before">What the plan has in doubt already.</param>
    internal static (IReadOnlyList<XahauReservation> Reservations, PlanDoubt After) Of(
        MarketState state, XahauTransaction transaction, bool hooksRun, DexTrace trace, IEnumerable<string> written,
        PlanDoubt before)
    {
        string sender = EngineOrders.Classic(transaction.Account).Address;
        List<string> refusing = hooksRun ? Listening(state, transaction, sender) : [];
        List<string> changing = refusing.Where(account => trace.NativeReads.Contains((account, DexStage.Apply))).ToList();

        // A quote of a plan rests on what the hooks of the earlier ones did. Every quote compares fee and balance, so one
        // of an uncertain account rests on it in any case.
        HashSet<string> read = trace.NativeReads.Select(one => one.Account).ToHashSet(StringComparer.Ordinal);
        List<string> doubted = Sorted(before.Hooked.Concat(before.Uncertain.Where(read.Contains)));

        List<XahauReservation> reservations = [];
        if (refusing.Count > 0)
            reservations.Add(new XahauReservation(XahauReservationKind.HookCanRefuse, refusing, Refuse));
        if (changing.Count > 0)
            reservations.Add(new XahauReservation(XahauReservationKind.HookCanChangeReserve, changing, Reserve));
        if (doubted.Count > 0)
            reservations.Add(new XahauReservation(XahauReservationKind.StateNotExact, doubted, State));

        PlanDoubt next = new(
            Sorted(before.Uncertain.Concat(refusing).Concat(Collectors(state, transaction, sender, written))),
            Sorted(before.Hooked.Concat(refusing).Concat(doubted)));
        return (reservations, next);
    }

    // A transaction of offers and payments comes to the hooks of its sender, and a payment to those of its destination,
    // both before the engine and able to refuse (applyHook.cpp:316-343, Transactor.cpp:2295-2316).
    private static List<string> Listening(MarketState state, XahauTransaction transaction, string sender)
    {
        List<string> accounts = [];
        if (Any(state, sender, HookDirection.Outgoing, transaction.TransactionType, collecting: false))
            accounts.Add(sender);
        if (transaction is Payment payment)
        {
            string destination = EngineOrders.Classic(payment.Destination).Address;
            if (destination != sender
                && Any(state, destination, HookDirection.Incoming, transaction.TransactionType, collecting: false))
            {
                accounts.Add(destination);
            }
        }

        return Sorted(accounts);
    }

    // After the engine the node runs the collecting hooks of the accounts whose lines it made or changed and takes their
    // fee from their own XAH (Transactor.cpp:1915-1940, 2043-2083). It names both ends of each such line
    // (ApplyViewBase.cpp:283-296) and neither of a deleted one. The sender runs no such hook
    // (Transactor.cpp:2003-2010).
    private static IEnumerable<string> Collectors(
        MarketState state, XahauTransaction transaction, string sender, IEnumerable<string> written)
        => written.Where(account => account != sender
            && state.Find<AccountRootEntry>(MarketNeed.Account(account)).Value?.EntryFlags is { } flags
            && flags.HasFlag(AccountRootFlags.TshCollect)
            && Any(state, account, HookDirection.Incoming, transaction.TransactionType, collecting: true));

    // The hooks and their definitions have been asked for: a quote whose result is known has them.
    private static bool Any(
        MarketState state, string account, HookDirection direction, XahauTransactionType type, bool collecting)
        => (state.Find<HookEntry>(MarketNeed.Hook(account)).Value?.Hooks ?? []).Any(hook =>
        {
            if (hook.HookHash is null)
                return false;
            HookDefinitionEntry? definition =
                state.Find<HookDefinitionEntry>(MarketNeed.HookDefinition(hook.HookHash)).Value;
            return HookListeners.Listens(hook, definition, direction, type)
                && (!collecting || HookListeners.Collects(hook, definition));
        });

    private static List<string> Sorted(IEnumerable<string> accounts)
        => accounts.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
}
