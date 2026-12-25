using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Takes the money of a check. Only the destination of the check can send it.</summary>
/// <remarks>
/// <para>
/// <b>A check is cashed once.</b> A successful cashing removes the check, also when it took less than its
/// <see cref="CheckCreate.SendMax"/>; the rest cannot be taken. To get all that is there, give a <see cref="DeliverMin"/>;
/// with an <see cref="Amount"/> you get that much and no more.
/// </para>
/// <para>
/// <b>Either <see cref="Amount"/> or <see cref="DeliverMin"/></b>, in the currency and of the issuer of the check's
/// <see cref="CheckCreate.SendMax"/>; another one gives <c>temMALFORMED</c>.
/// </para>
/// <para>
/// <b>It can fail</b> although the check is there, because a check locks nothing: the sender may no longer have the money
/// (<c>tecPATH_PARTIAL</c>). The check stays then and can be cashed later. It cannot be cashed once it has expired
/// (<c>tecEXPIRED</c>). The hooks of the sender of the check can reject the cashing (<c>tecHOOK_REJECTED</c>).
/// </para>
/// <para>
/// <b>A token.</b> A trust line that the destination does not have yet is made, which adds to its reserve
/// (<c>tecNO_LINE_INSUF_RESERVE</c>); an issuer that requires approval has to have given it before (<c>tecNO_AUTH</c>). The
/// limit of the line does not count: the destination can end up with more than it says.
/// </para>
/// </remarks>
public sealed record CheckCash : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.CheckCash;

    /// <summary>The id of the check in hex, see <see cref="Utils.LedgerIds.Check"/>.</summary>
    [JsonPropertyName("CheckID")]
    public required string CheckId { get; init; }

    /// <summary>
    /// Exactly this much has to arrive. The sender of the check pays the transfer fee of a token on top, and both together
    /// must not be more than its <c>SendMax</c>, or nothing arrives (<c>tecPATH_PARTIAL</c>).
    /// </summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>
    /// As much as the check and the money of its sender give, and at least this. What arrived is
    /// <see cref="XahauTransactionResponse.DeliveredAmount"/>.
    /// </summary>
    public XahauAmount? DeliverMin { get; init; }
}
