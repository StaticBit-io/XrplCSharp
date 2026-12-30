using System;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;

namespace Xahau.Models.Common;

/// <summary>
/// The <c>delivered_amount</c> that a node adds to the metadata of a payment: an amount, or the string
/// <c>"unavailable"</c> when the node cannot tell it. Immutable.
/// </summary>
[JsonConverter(typeof(XahauDeliveredAmountConverter))]
public sealed class XahauDeliveredAmount : IEquatable<XahauDeliveredAmount>
{
    internal const string UnavailableText = "unavailable";

    private XahauDeliveredAmount(XahauAmount? amount) => Amount = amount;

    /// <summary>The node cannot tell what was delivered.</summary>
    public static XahauDeliveredAmount Unavailable { get; } = new(null);

    /// <summary>Whether the delivered amount is known.</summary>
    public bool IsAvailable => Amount is not null;

    /// <summary>What was delivered; <c>null</c> when that is not known.</summary>
    public XahauAmount? Amount { get; }

    /// <summary>A known delivered amount.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="amount"/> is <c>null</c>.</exception>
    public static XahauDeliveredAmount Of(XahauAmount amount)
        => new(amount ?? throw new ArgumentNullException(nameof(amount)));

    /// <inheritdoc />
    public bool Equals(XahauDeliveredAmount? other) => other is not null && Equals(Amount, other.Amount);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as XahauDeliveredAmount);

    /// <inheritdoc />
    public override int GetHashCode() => Amount?.GetHashCode() ?? 0;

    /// <summary>Whether two delivered amounts are equal.</summary>
    public static bool operator ==(XahauDeliveredAmount? left, XahauDeliveredAmount? right) => Equals(left, right);

    /// <summary>Whether two delivered amounts differ.</summary>
    public static bool operator !=(XahauDeliveredAmount? left, XahauDeliveredAmount? right) => !Equals(left, right);

    /// <summary>The amount, or <c>unavailable</c>.</summary>
    public override string ToString() => Amount?.ToString() ?? UnavailableText;
}
