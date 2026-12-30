using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Xahau.Engine;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Utils;

using static Xahau.Engine.Tests.TraceWorld;

namespace Xahau.Engine.Tests;

/// <summary>Markets of a scripted ledger and what the tests of quotes say about them.</summary>
internal static class QuoteWorld
{
    internal const uint ForLedger = ScriptedLedger.Index + 1;

    internal static XahauAmount Drops(long drops) => XahauAmount.Native(drops);

    internal static XahauAmount InUsd(string value, string issuer = Gateway) => XahauAmount.Issued("USD", issuer, value);

    internal static XahauAmount InEur(string value, string issuer = Gateway) => XahauAmount.Issued("EUR", issuer, value);

    internal static XahauIssue UsdIssue => XahauIssue.Issued("USD", Gateway);

    internal static XahauIssue EurIssue => XahauIssue.Issued("EUR", Gateway);

    /// <summary>A ledger with the arithmetic of mainnet: without fixUniversalNumber.</summary>
    internal static ScriptedLedger Ledger()
    {
        ScriptedLedger ledger = new();
        ledger.Enabled.Remove(AmendmentClasses.Named("fixUniversalNumber").Id);
        return ledger;
    }

    /// <summary>A taker with XAH and a maker who sells USD for XAH, one for one.</summary>
    internal static ScriptedLedger Market(int offers = 1, long takerDrops = 100_000_000)
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker, takerDrops);
        ledger.Account(Maker, owners: (uint)offers + 1);
        ledger.Line(Maker, Gateway, "1000");
        for (uint i = 0; i < offers; i++)
            ledger.Offer(Maker, 100 + i, Drops(1_000_000), InUsd("1"));
        return ledger;
    }

    internal static OfferCreate Offer(
        XahauAmount pays, XahauAmount gets, string account = Taker, uint sequence = 5, OfferCreateFlags flags = OfferCreateFlags.None,
        long fee = 10)
        => new()
        {
            Account = account,
            TakerPays = pays,
            TakerGets = gets,
            Sequence = sequence,
            Fee = Drops(fee),
            TypeFlags = flags,
        };

    /// <summary>A taker who buys <paramref name="usd"/> with XAH, one for one.</summary>
    internal static OfferCreate Buy(string usd = "1", long drops = 0, OfferCreateFlags flags = OfferCreateFlags.None, uint sequence = 5)
        => Offer(InUsd(usd), Drops(drops != 0 ? drops : (long)(decimal.Parse(usd, System.Globalization.CultureInfo.InvariantCulture) * 1_000_000)), flags: flags, sequence: sequence);

    internal static Payment Pay(
        XahauAmount amount, XahauAmount sendMax = null, string destination = Other, string account = Taker, uint sequence = 5,
        PaymentFlags flags = PaymentFlags.None, XahauAmount deliverMin = null, long fee = 10,
        params IReadOnlyList<XahauPathStep>[] paths)
        => new()
        {
            Account = account,
            Destination = destination,
            Amount = amount,
            SendMax = sendMax,
            DeliverMin = deliverMin,
            Paths = paths.Length == 0 ? null : paths,
            Sequence = sequence,
            Fee = Drops(fee),
            TypeFlags = flags,
        };

    internal static Task<XahauMarket> LoadAsync(ScriptedLedger ledger, params XahauTransaction[] transactions)
        => XahauMarket.LoadAsync(ledger.Client(), transactions);

    /// <summary>Loads for the transaction and quotes it.</summary>
    internal static async Task<XahauOfferQuote> QuoteAsync(ScriptedLedger ledger, OfferCreate offer)
        => (await LoadAsync(ledger, offer)).Quote(offer);

    internal static async Task<XahauPaymentQuote> QuoteAsync(ScriptedLedger ledger, Payment payment)
        => (await LoadAsync(ledger, payment)).Quote(payment);

    internal static XahauQuotedAccount AccountOf(XahauQuote quote, string account) => quote.Accounts.Single(one => one.Account == account);

    internal static XahauQuotedLine LineOf(XahauQuote quote, string account, string peer = Gateway, string currency = "USD")
        => quote.Lines.Single(line => (line.Account == account && line.Peer == peer || line.Account == peer && line.Peer == account)
            && line.Currency == currency).SeenBy(account);

    /// <summary>Everything a quote says, one thing to a line.</summary>
    internal static string Text(XahauQuote quote)
    {
        List<string> lines = new()
        {
            $"result {quote.EngineResult} spent {quote.Spent} received {quote.Received}",
        };
        lines.AddRange(quote.Offers.Select(offer =>
            $"offer {offer.OfferId} {offer.Owner} {offer.Change} {offer.TakerPays} | {offer.TakerGets} | {offer.Received} | {offer.Paid}"));
        lines.AddRange(quote.Accounts.Select(account =>
            $"account {account.Account} {account.IsNew} {account.BalanceBefore.Value}>{account.Balance.Value} {account.OwnerCount} {account.Sequence}"));
        lines.AddRange(quote.Lines.Select(line => $"line {line.Account} {line.Peer} {line.Currency} {line.BalanceBefore?.Value}>{line.Balance?.Value}"));
        if (quote is XahauOfferQuote offerQuote)
        {
            lines.Add($"forecast {offerQuote.ForecastTotal} filled {offerQuote.IsFilled}");
            if (offerQuote.Placed is { } placed)
                lines.Add($"placed {placed.OfferId} {placed.TakerPays} | {placed.TakerGets} | {placed.Quality.Value:X16}");
        }
        else
        {
            lines.Add($"full {((XahauPaymentQuote)quote).IsDeliveredInFull}");
        }
        lines.AddRange(quote.Reservations.Select(reservation => $"reservation {reservation.Kind} {string.Join(',', reservation.Accounts)}"));
        return string.Join('\n', lines);
    }
}
