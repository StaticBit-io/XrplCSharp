using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Adds, changes or removes the remarks of a ledger object.</summary>
public sealed class SetRemarksResponse : XahauTransactionResponse
{
    /// <summary>
    /// The id of the object, 256 bits in hex. Only the account that the node takes for its issuer may set them.
    /// </summary>
    [JsonPropertyName("ObjectID")]
    public string? ObjectId { get; init; }

    /// <summary>The remarks to set, 1 to 32; one without a value removes the remark of that name.</summary>
    [WrappedList("Remark")]
    public IReadOnlyList<Remark>? Remarks { get; init; }
}
