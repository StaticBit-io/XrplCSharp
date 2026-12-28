using System;
using System.Collections.Generic;

using Xahau.Engine;
using Xahau.Models.Ledger;
using Xahau.Models.Transactions;

using Xrpl.Amounts;

namespace Xahau.Quotes.Loading;

/// <summary>
/// What the node looks at before the <c>preclaim</c> of the transaction type, in its order
/// (<c>applySteps.cpp:141-176</c>): the number or the ticket (<c>Transactor.cpp:710-816</c>), the last ledger
/// (<c>Transactor.cpp:845-847</c>) and the fee (<c>Transactor.cpp:650-681</c>). The signature and whether the fee is high
/// enough are not looked at: the first is not there yet, and the second depends on the load of a node.
/// </summary>
internal static class TransactionChecks
{
    /// <summary>The code with which a node refuses the transaction before its type has a say; null when it passes.</summary>
    /// <param name="transaction">With <c>Fee</c> and a number or a ticket.</param>
    /// <param name="state">The state before it.</param>
    /// <param name="trace">Told whose XAH decided something, at <see cref="DexStage.Checks"/>.</param>
    /// <param name="needs">Told what would have decided and is not known; the result is then null.</param>
    internal static string? Refusal(
        XahauTransaction transaction, MarketState state, DexTrace trace, ICollection<MarketNeed> needs)
    {
        trace.Stage = DexStage.Checks;
        string sender = EngineOrders.Classic(transaction.Account).Address;
        if (state.Account(sender) is not { } account)
        {
            if (state.Snapshot.Knowledge.IsAbsent(sender))
                return "terNO_ACCOUNT";
            needs.Add(MarketNeed.Account(sender));
            return null;
        }

        if (transaction.TicketSequence is { } ticket)
        {
            if (account.Sequence <= ticket)
                return "terPRE_TICKET";
            MarketNeed need = MarketNeed.Ticket(sender, ticket);
            if (state.IsUsedTicket(need))
                return "tefNO_TICKET";
            Loaded<TicketEntry> entry = state.Find<TicketEntry>(need);
            if (!entry.IsKnown)
            {
                needs.Add(need);
                return null;
            }
            if (entry.Value is null)
                return "tefNO_TICKET";
        }
        else if (transaction.Sequence!.Value != account.Sequence)
        {
            return account.Sequence < transaction.Sequence.Value ? "terPRE_SEQ" : "tefPAST_SEQ";
        }

        if (transaction.LastLedgerSequence is { } last && last < state.Context.Ledger.Index + 1)
            return "tefMAX_LEDGER";

        // A closed ledger would take what there is (tecINSUFF_FEE), but no such transaction gets past the open one.
        trace.NativeRead(sender);
        transaction.Fee!.TryGetDrops(out long fee);
        return checked((ulong)fee) > account.Balance ? "terINSUF_FEE_B" : null;
    }
}
