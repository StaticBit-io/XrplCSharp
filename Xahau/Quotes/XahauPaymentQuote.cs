using Xahau.Models.Transactions;

namespace Xahau.Quotes;

/// <summary>What a payment would do.</summary>
public sealed class XahauPaymentQuote : XahauQuote
{
    internal XahauPaymentQuote(Payment transaction, QuoteValues values, bool? isDeliveredInFull = null)
        : base(values)
    {
        Require(
            IsSuccess == (isDeliveredInFull is not null),
            "A success says whether it delivers in full, and nothing else does.");
        Transaction = transaction;
        IsDeliveredInFull = isDeliveredInFull;
    }

    /// <inheritdoc />
    public override Payment Transaction { get; }

    /// <summary>
    /// Whether <c>Amount</c> arrives whole; false for a partial payment that delivers less; null unless
    /// <c>tesSUCCESS</c>.
    /// </summary>
    public bool? IsDeliveredInFull { get; }

    /// <inheritdoc />
    public override XahauPaymentQuote RequireExact(params XahauAccepted[] accepted)
    {
        CheckExact(accepted);
        return this;
    }

    /// <inheritdoc />
    public override XahauPaymentQuote RequireSuccess(params XahauAccepted[] accepted)
    {
        CheckSuccess(accepted);
        return this;
    }
}
