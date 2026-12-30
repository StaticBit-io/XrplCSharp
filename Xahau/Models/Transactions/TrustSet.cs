using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>
/// Creates or changes the sender's side of a trust line. A holder needs one to receive a token; an issuer uses it to approve
/// or freeze a holder.
/// </summary>
/// <remarks>An approval, <see cref="TrustSetFlags.tfSetfAuth"/>, cannot be taken back.</remarks>
public sealed record TrustSet : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.TrustSet;

    /// <summary>
    /// The token, and the most of it that others can pay to the sender. It does not bind his own offers, which can take him beyond
    /// it. <b>It always replaces the old limit</b>, also when only flags or qualities are to change: then give the one there is.
    /// <see cref="XahauAmount.Issuer"/> is the other side of the
    /// line: for an issuer that approves or freezes, it is the holder, and the value is usually 0. A line with nothing but
    /// defaults on both sides and no balance is removed.
    /// </summary>
    public required XahauAmount LimitAmount { get; init; }

    /// <summary>How incoming balances of the line are valued, as billionths; 0 or 1,000,000,000 means face value.</summary>
    public uint? QualityIn { get; init; }

    /// <summary>How outgoing balances of the line are valued, as billionths; 0 or 1,000,000,000 means face value.</summary>
    public uint? QualityOut { get; init; }

    /// <summary><see cref="XahauTransaction.Flags"/> by name.</summary>
    [JsonIgnore]
    public TrustSetFlags? TypeFlags
    {
        get => (TrustSetFlags?)Flags;
        init => Flags = (uint?)value;
    }
}
