namespace Xahau.Models.Transactions;

/// <summary>Sets aside sequence numbers that transactions can use later, in any order.</summary>
public sealed class TicketCreateResponse : XahauTransactionResponse
{
    /// <summary>How many tickets to create.</summary>
    public uint? TicketCount { get; init; }
}
