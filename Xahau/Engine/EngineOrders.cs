using System;
using System.Collections.Generic;
using System.Linq;

using Xahau.Models.Common;
using Xahau.Models.Transactions;

using Xrpl.AddressCodec;
using Xrpl.Amounts;

namespace Xahau.Engine;

/// <summary>Offers and payments of Xahau as the engine takes them.</summary>
/// <remarks>
/// A missing <c>Fee</c> is none. A transaction with neither <c>Sequence</c> nor <c>TicketSequence</c> gets the number
/// given here. An X-address is the account, and for a destination the tag, that the wallet signs for it.
/// </remarks>
internal static class EngineOrders
{
    internal static OfferCreateCrossing.Order Of(OfferCreate offer, uint nextSequence, EngineCurrency currency) => new()
    {
        Account = Classic(offer.Account).Address,
        TakerPays = currency.In(offer.TakerPays),
        TakerGets = currency.In(offer.TakerGets),
        Fee = Drops(offer.Fee),
        // The flags of the engine have the values of the protocol.
        Flags = (OfferOrderFlags)(offer.Flags ?? 0),
        // Zero is no number, as on a ticket.
        Sequence = offer.Sequence ?? (offer.TicketSequence is null ? nextSequence : 0),
        OfferSequence = offer.OfferSequence,
        TicketSequence = offer.TicketSequence,
        Expiration = offer.Expiration,
        OfferId = offer.OfferId,
    };

    internal static PaymentFlow.PaymentOrder Of(Payment payment, uint nextSequence, EngineCurrency currency)
    {
        (string destination, uint? tag) = Classic(payment.Destination);
        PaymentFlags flags = payment.TypeFlags ?? PaymentFlags.None;
        return new PaymentFlow.PaymentOrder
        {
            Account = Classic(payment.Account).Address,
            Destination = destination,
            DestinationTag = payment.DestinationTag ?? tag,
            Amount = currency.In(payment.Amount),
            SendMax = payment.SendMax is null ? null : currency.In(payment.SendMax),
            DeliverMin = payment.DeliverMin is null ? null : currency.In(payment.DeliverMin),
            PartialPayment = flags.HasFlag(PaymentFlags.tfPartialPayment),
            LimitQuality = flags.HasFlag(PaymentFlags.tfLimitQuality),
            DefaultPaths = !flags.HasFlag(PaymentFlags.tfNoRippleDirect),
            Paths = payment.Paths?
                .Select(path => (IReadOnlyList<PathElement>)path.Select(currency.In).ToList())
                .ToList(),
            Fee = Drops(payment.Fee),
            Sequence = payment.Sequence ?? (payment.TicketSequence is null ? nextSequence : null),
            TicketSequence = payment.TicketSequence,
        };
    }

    // What is no X-address passes as it is: the rules of the wallet refuse what is no address at all.
    internal static (string Address, uint? Tag) Classic(string address)
    {
        // As TransactionShape.Account: a classic address begins with "r" and is taken without decoding.
        if (address.StartsWith('r'))
            return (address, null);

        try
        {
            XrplAddressCodec.CodecAddress extended = XrplAddressCodec.XAddressToClassicAddress(address);
            return (extended.ClassicAddress, extended.Tag);
        }
        catch (Exception e) when (e is AddressCodecException or FormatException)
        {
            return (address, null);
        }
    }

    private static ulong Drops(XahauAmount? fee)
    {
        if (fee is null)
            return 0;
        return fee.TryGetDrops(out long drops) && drops >= 0
            ? (ulong)drops
            : throw new ArgumentException("The Fee is an amount of XAH.", nameof(fee));
    }
}
