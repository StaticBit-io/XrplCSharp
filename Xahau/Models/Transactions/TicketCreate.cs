namespace Xahau.Models.Transactions;

/// <summary>Sets sequence numbers aside as tickets, for transactions that are sent later and in any order.</summary>
/// <remarks>
/// <para>
/// The first ticket has the number after the <see cref="XahauTransaction.Sequence"/> of this transaction, and the others follow
/// it. If the transaction uses a ticket itself, the first new one has the next sequence number of the account. The <c>Ticket</c>
/// objects in the metadata have the numbers in every case.
/// </para>
/// <para>
/// To use one, set <see cref="XahauTransaction.TicketSequence"/> of another transaction; autofill then sets its <c>Sequence</c> to
/// 0. Each ticket adds to the reserve until it is used.
/// </para>
/// </remarks>
public sealed record TicketCreate : XahauTransaction
{
    /// <summary>Creates the transaction.</summary>
    public TicketCreate()
        : base(XahauTransactionType.TicketCreate)
    {
    }

    /// <summary>How many tickets to create, 1 to 250. An account can have at most 250 at a time.</summary>
    public required uint TicketCount { get; init; }
}
