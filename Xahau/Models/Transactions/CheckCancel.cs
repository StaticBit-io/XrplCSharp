using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Removes a check without paying it, which frees the reserve of the account that wrote it.</summary>
/// <remarks>
/// The sender and the destination of the check can cancel it at any time, everybody else once it has expired
/// (<c>tecNO_PERMISSION</c> before that). The hooks of the sender of the check can reject a cancellation by another account
/// (<c>tecHOOK_REJECTED</c>).
/// </remarks>
public sealed record CheckCancel : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.CheckCancel;

    /// <summary>The id of the check in hex, see <see cref="Utils.LedgerIds.Check"/>.</summary>
    [JsonPropertyName("CheckID")]
    public required string CheckId { get; init; }
}
