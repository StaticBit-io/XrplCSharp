using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Adds, changes or removes remarks, which are named notes on a ledger object. Everybody can read them.</summary>
/// <remarks>
/// <para><b>Who may set them</b> depends on the object:</para>
/// <list type="table">
/// <item><term>account</term><description>the account itself</description></item>
/// <item><term>offer, escrow, ticket, payment channel, check, deposit preauthorization</term><description>the account that made
/// it</description></item>
/// <item><term>oracle, offer for a non-fungible token</term><description>its <c>Owner</c></description></item>
/// <item><term>URI token</term><description>the issuer of the token, also after somebody else owns it; the owner
/// cannot</description></item>
/// <item><term>trust line</term><description>the side that the node takes for the issuer: the one that owes the balance; at a
/// balance of zero, the one for which the line does not count towards the reserve. When it counts for both or for neither,
/// nobody. So it can change from one side to the other with the balance.</description></item>
/// </list>
/// <para>
/// Another account and an object of another kind give <c>tecNO_PERMISSION</c>, an id without an object <c>tecNO_TARGET</c>.
/// </para>
/// <para>
/// <b>An immutable remark can never be changed or removed</b> (<c>tecIMMUTABLE</c>, and nothing of the transaction is done). It
/// does not hold the object: that can still be deleted, burned or closed as before, and the remarks go with it. An object made
/// again, for example a URI token minted again with the same URI, which has the same id, starts without remarks.
/// </para>
/// <para>
/// <b>Cost.</b> One drop for each byte of the names and values, those of removals too, on top of the base fee. Remarks add nothing
/// to the reserve. An object has at most 32 (<c>tecTOO_MANY_REMARKS</c>).
/// </para>
/// </remarks>
public sealed record SetRemarks : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.SetRemarks;

    /// <summary>The id of the object, 256 bits in hex. <see cref="Utils.LedgerIds"/> works it out.</summary>
    [JsonPropertyName("ObjectID")]
    public required string ObjectId { get; init; }

    /// <summary>
    /// The changes, 1 to 32, each with another name; <see cref="Remark.FromText"/> makes one. The names are at most 256 bytes and
    /// so are the values. One without a value removes the remark of that name. The object keeps the others, in the order of the
    /// bytes of their names.
    /// </summary>
    /// <remarks>
    /// A removal of a name that the object does not have, and the value that a remark has already, succeed, take the fee and
    /// change nothing; the same value with <see cref="RemarkFlags.Immutable"/> makes a remark immutable.
    /// </remarks>
    [WrappedList("Remark")]
    public required IReadOnlyList<Remark> Remarks { get; init; }
}
