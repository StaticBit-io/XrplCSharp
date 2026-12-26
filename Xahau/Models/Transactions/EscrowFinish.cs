using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>
/// Gives the money of an escrow to its destination. Anybody can send it, once the time of the escrow has come and with the
/// fulfillment of its condition. The sender of this transaction pays the fee; the money goes to the destination, whoever
/// sends it.
/// </summary>
/// <remarks>
/// <para>
/// <b>When.</b> After <see cref="EscrowCreate.FinishAfter"/>, and no later than <see cref="EscrowCreate.CancelAfter"/>, both
/// compared with the time at which the last ledger closed. Outside of that the result is <c>tecNO_PERMISSION</c>.
/// </para>
/// <para>
/// <b>Deposit authorization.</b> When the destination has it, only the destination itself and accounts that it authorized can
/// finish (<c>tecNO_PERMISSION</c>).
/// </para>
/// <para>
/// <b>A token.</b> Who is not the destination can finish only when the destination has a trust line for the token,
/// unless the destination is the issuer (<c>tecNO_LINE</c>), and stays within its limit (<c>tecPATH_DRY</c>). When the destination finishes itself, a missing line is
/// made, which adds to its reserve, and the limit does not count. A freeze of the issuer (<c>tecFROZEN</c>) or an approval that
/// it requires and has not given (<c>tecNO_AUTH</c>) stops both. When neither the sender of the escrow nor the
/// destination is the issuer, the transfer fee is taken out of the amount, so <b>less arrives than was locked</b>. The rate is
/// the one noted in the escrow, or the current one of the issuer if that is lower.
/// </para>
/// <para>
/// <b>Hooks.</b> Those of the creator of the escrow and those of the destination can reject it (<c>tecHOOK_REJECTED</c>), as
/// can those of the account that sends it.
/// </para>
/// <para>
/// <b>Fee.</b> A <see cref="Fulfillment"/> makes the transaction cost more, the more the longer it is.
/// <see cref="Client.XahauAutofill"/> asks the node for the fee with another fulfillment of the same length: yours leaves this
/// library only with <c>submit</c>.
/// </para>
/// <para>
/// <b>Do not give it to a node before you are ready to submit.</b> Who sees the fulfillment can finish the escrow, and use it
/// wherever else the same condition stands. A <c>simulate</c> or <c>fee</c> that you send yourself shows it to the node.
/// </para>
/// </remarks>
public sealed record EscrowFinish : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.EscrowFinish;

    /// <summary>
    /// The sender of the <see cref="EscrowCreate"/>. With <see cref="EscrowId"/> the node does not read it: the id alone says
    /// which escrow is finished.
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

    /// <summary>
    /// What fulfils the <see cref="Condition"/>, in hex. Everybody who sees the transaction learns it, also when it fails.
    /// </summary>
    public string? Fulfillment { get; init; }

    /// <summary>
    /// The condition of the escrow, in hex, byte for byte the one it was created with. Together with
    /// <see cref="Fulfillment"/>; neither for an escrow without a condition.
    /// </summary>
    public string? Condition { get; init; }
}
