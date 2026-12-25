using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Removes an escrow without finishing it: the money goes back to the account that created it.</summary>
/// <remarks>
/// <para>
/// <b>Who and when.</b> Anybody, once <see cref="EscrowCreate.CancelAfter"/> has passed. The destination of the escrow, at any
/// time, unless it is also its creator. Nobody else, and nobody but the destination for an escrow without
/// <c>CancelAfter</c> (<c>tecNO_PERMISSION</c>).
/// </para>
/// <para>
/// <b>Hooks</b> of the creator of the escrow can reject a cancellation (<c>tecHOOK_REJECTED</c>), but not one by the
/// destination.
/// </para>
/// <para>A token cannot go back while the issuer freezes it (<c>tecFROZEN</c>).</para>
/// </remarks>
public sealed record EscrowCancel : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.EscrowCancel;

    /// <summary>
    /// The sender of the <see cref="EscrowCreate"/>. With <see cref="EscrowId"/> the node does not read it: the id alone says
    /// which escrow is cancelled.
    /// </summary>
    public required string Owner { get; init; }

    /// <summary>
    /// The <c>Sequence</c> of the <see cref="EscrowCreate"/>, or its <c>TicketSequence</c> if it used a ticket. Either this or
    /// <see cref="EscrowId"/>.
    /// </summary>
    public uint? OfferSequence { get; init; }

    /// <summary>
    /// The id of the escrow object in hex, see <see cref="Utils.LedgerIds.Escrow"/>. Either this or
    /// <see cref="OfferSequence"/>. An escrow that a hook created has no other name.
    /// </summary>
    [JsonPropertyName("EscrowID")]
    public string? EscrowId { get; init; }
}
