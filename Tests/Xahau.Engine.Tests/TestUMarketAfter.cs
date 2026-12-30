using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Utils;

using static Xahau.Engine.Tests.QuoteWorld;
using static Xahau.Engine.Tests.TraceWorld;

namespace Xahau.Engine.Tests;

/// <summary>The market for the next transaction of the same ledger.</summary>
[TestClass]
public class TestUMarketAfter
{
    [TestMethod]
    public async Task TestUASuccessChangesEverythingTheTransactionDid()
    {
        ScriptedLedger ledger = Market(offers: 2);
        OfferCreate first = Buy("1");
        XahauMarket market = await LoadAsync(ledger, first);
        XahauOfferQuote quote = market.Quote(first);

        XahauMarket after = quote.After;

        CollectionAssert.AreEqual(new XahauTransaction[] { first }, after.Applied.ToArray());
        Assert.AreEqual(Drops(98_999_990), after.BalanceOf(Taker, XahauIssue.Native));
        Assert.AreEqual(InUsd("1"), after.BalanceOf(Taker, UsdIssue));
        Assert.AreEqual(InUsd("999"), after.BalanceOf(Maker, UsdIssue));
        Assert.AreEqual(6u, after.NextSequence(Taker));
        Assert.AreEqual(2u, after.State.Snapshot.Accounts.Single(one => one.Address == Taker).OwnerCount);
        Assert.AreEqual(1, after.State.Snapshot.Offers.Count);
        Assert.AreSame(market.Base, after.Base);
        Assert.AreEqual(market.ForLedger, after.ForLedger);
        Assert.AreSame(market.Rules, after.Rules);
        Assert.AreEqual(market.State.Snapshot.ParentCloseTime, after.State.Snapshot.ParentCloseTime);
        // The market that was loaded is as it was.
        Assert.AreEqual(Drops(100_000_000), market.BalanceOf(Taker, XahauIssue.Native));
        Assert.AreEqual(2, market.State.Snapshot.Offers.Count);
        Assert.AreEqual(0, market.Applied.Count);

        XahauOfferQuote next = after.Quote(Buy("1", sequence: 6));
        CollectionAssert.AreEqual(new XahauTransaction[] { first }, next.RestsOn.ToArray());
        Assert.AreEqual(2, next.After.Applied.Count);
        Assert.AreEqual(Drops(97_999_980), next.After.BalanceOf(Taker, XahauIssue.Native));
        AssertRefused(after.Quote(Buy("1", sequence: 5)), "tefPAST_SEQ");
    }

    [TestMethod]
    public async Task TestUAKilledOfferUsesTheFeeAndTheNumberAndRemovesWhatWasUnfunded()
    {
        ScriptedLedger ledger = Market(offers: 1);
        ledger.Account(Fourth, owners: 2);
        ledger.Offer(Fourth, 7, Drops(900_000), InUsd("1"));
        OfferCreate killed = Buy("5", flags: OfferCreateFlags.tfFillOrKill);

        XahauMarket after = (await LoadAsync(ledger, killed)).Quote(killed).After;

        Assert.AreEqual(Drops(99_999_990), after.BalanceOf(Taker, XahauIssue.Native));
        Assert.AreEqual(6u, after.NextSequence(Taker));
        Assert.AreEqual(1, after.State.Snapshot.Offers.Count);
        Assert.AreEqual(1u, after.State.Snapshot.Accounts.Single(one => one.Address == Fourth).OwnerCount);
        Assert.AreEqual(1, after.Applied.Count);
    }

    [TestMethod]
    public async Task TestUAnyOtherTecUsesTheFeeAndTheNumberAlone()
    {
        // Two objects need 1,400,000 drops, which the taker does not have to place an offer of USD for XAH.
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker, 1_300_000, owners: 2);
        ledger.Line(Taker, Gateway, "10");
        string old = ledger.Offer(Taker, 3, Drops(1_000_000), InEur("1"));
        ledger.Account(Fourth, 1_000_000, owners: 2);
        // Better than the price of the new offer, and its owner has no XAH to give.
        ledger.Offer(Fourth, 7, InUsd("1"), Drops(2_000_000));
        OfferCreate refused = Offer(Drops(1_000_000), InUsd("1")) with { OfferSequence = 3 };
        XahauOfferQuote quote = (await LoadAsync(ledger, refused)).Quote(refused);
        Assert.AreEqual("tecINSUF_RESERVE_OFFER", quote.EngineResult);
        Assert.AreEqual(0, quote.Offers.Count);

        XahauMarket after = quote.After;

        Assert.AreEqual(Drops(1_299_990), after.BalanceOf(Taker, XahauIssue.Native));
        Assert.AreEqual(6u, after.NextSequence(Taker));
        Assert.AreEqual(2, after.State.Snapshot.Offers.Count, "The unfunded offer and the one to cancel stay.");
        Assert.IsTrue(after.State.Snapshot.Offers.Any(offer => offer.Index == old));
        Assert.AreEqual(2u, after.State.Snapshot.Accounts.Single(one => one.Address == Taker).OwnerCount);
        Assert.AreEqual(1, after.Applied.Count);
    }

    [TestMethod]
    public async Task TestUAPaymentThatEndsWithATecLeavesTheUnfundedOffer()
    {
        ScriptedLedger ledger = Market(offers: 1);
        ledger.Account(Other, owners: 1);
        ledger.Line(Other, Gateway, "0");
        // Better than the price of the maker, and its owner has no USD to give.
        ledger.Account(Fourth, owners: 2);
        ledger.Offer(Fourth, 7, Drops(900_000), InUsd("1"));
        // More than the books have, and no partial payment.
        Payment refused = Pay(InUsd("5"), Drops(10_000_000));
        XahauPaymentQuote quote = (await LoadAsync(ledger, refused)).Quote(refused);
        Assert.AreEqual("tecPATH_PARTIAL", quote.EngineResult);
        Assert.AreEqual(0, quote.Offers.Count);

        XahauMarket after = quote.After;

        Assert.AreEqual(Drops(99_999_990), after.BalanceOf(Taker, XahauIssue.Native));
        Assert.AreEqual(6u, after.NextSequence(Taker));
        Assert.AreEqual(2, after.State.Snapshot.Offers.Count, "The unfunded offer stays.");
        Assert.AreEqual(2u, after.State.Snapshot.Accounts.Single(one => one.Address == Fourth).OwnerCount);
    }

    [TestMethod]
    [DataRow("tem")]
    [DataRow("tef")]
    [DataRow("ter")]
    [DataRow("tel")]
    public async Task TestUWhatNoLedgerTakesLeavesTheStateAsItWas(string code)
    {
        ScriptedLedger ledger = Market(offers: 1);
        ledger.Account(Other, owners: 0);
        ledger.Line(Taker, Gateway, "1");
        XahauTransaction transaction = code switch
        {
            "tem" => Pay(InUsd("1"), InUsd("1"), flags: PaymentFlags.tfNoRippleDirect),
            "tef" => Buy(sequence: 4),
            "ter" => Buy(sequence: 6),
            // A partial payment cannot make an account.
            _ => Pay(Drops(2_000_000), InUsd("1"), destination: Fourth, flags: PaymentFlags.tfPartialPayment),
        };
        XahauMarket market = await LoadAsync(ledger, transaction);

        XahauQuote quote = market.Quote(transaction);

        Assert.AreEqual(false, quote.IsApplied, quote.EngineResult);
        StringAssert.StartsWith(quote.EngineResult, code);
        Assert.AreSame(market, quote.After);
        Assert.AreEqual(0, quote.After.Applied.Count);
    }

    [TestMethod]
    public async Task TestUAUsedTicketIsGone()
    {
        ScriptedLedger ledger = Market(offers: 2);
        ledger.Account(Taker, owners: 2);
        ledger.Ticket(Taker, 3);
        OfferCreate first = Buy() with { Sequence = null, TicketSequence = 3 };

        XahauMarket after = (await LoadAsync(ledger, first)).Quote(first).After;

        Assert.AreEqual(5u, after.NextSequence(Taker));
        // The ticket is let go and the line is made.
        Assert.AreEqual(2u, after.State.Snapshot.Accounts.Single(one => one.Address == Taker).OwnerCount);
        AssertRefused(after.Quote(first), "tefNO_TICKET");
    }

    [TestMethod]
    public async Task TestUAPlacedOfferIsCrossedAfterThoseOfItsPrice()
    {
        ScriptedLedger ledger = Market(offers: 1);
        ledger.Account(Other, owners: 1);
        ledger.Line(Other, Gateway, "10");
        ledger.Account(Fourth);
        OfferCreate place = Offer(Drops(1_000_000), InUsd("1"), account: Other);
        OfferCreate first = Buy("1");
        OfferCreate second = Buy("1", sequence: 6);
        XahauMarket market = await LoadAsync(ledger, place, first, second);
        string old = market.State.Snapshot.Offers.Single().Index;

        XahauOfferQuote placed = market.Quote(place);
        XahauOfferQuote taken = placed.After.Quote(first);
        XahauOfferQuote next = taken.After.Quote(second);

        Assert.AreEqual(old, taken.Offers.Single().OfferId);
        Assert.AreEqual(placed.Placed.OfferId, next.Offers.Single().OfferId);
        Assert.AreEqual(XahauOfferChange.Taken, next.Offers.Single().Change);
    }

    [TestMethod]
    public async Task TestUAnOfferThatThePlanPlacedCanBeCancelledByItsNext()
    {
        ScriptedLedger ledger = Market(offers: 0);
        OfferCreate place = Buy("1", 500_000);
        OfferCreate replace = Buy("1", 400_000, sequence: 6) with { OfferSequence = 5 };
        XahauMarket market = await LoadAsync(ledger, place, replace);
        XahauOfferQuote placed = market.Quote(place);

        XahauOfferQuote replaced = placed.After.Quote(replace);

        XahauQuotedOffer cancelled = replaced.Offers.Single();
        Assert.AreEqual(placed.Placed.OfferId, cancelled.OfferId);
        Assert.AreEqual(XahauOfferChange.Cancelled, cancelled.Change);
        Assert.AreEqual(replaced.Placed.OfferId, replaced.After.State.Snapshot.Offers.Single().Index);
        Assert.AreEqual(1u, AccountOf(placed, Taker).OwnerCount - 1);
        Assert.AreEqual(2u, replaced.After.State.Snapshot.Accounts.Single(one => one.Address == Taker).OwnerCount);
    }

    // The plan places an offer into a book of which nothing was read. A transaction that was not loaded for must not take
    // that offer for all there is: a better one stands in the ledger.
    [TestMethod]
    public async Task TestUAnOfferPlacedIntoABookThatWasNotReadDoesNotStandForTheBook()
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Account(Maker, owners: 2);
        ledger.Line(Maker, Gateway, "0");
        // Asks for USD and gives XAH, at a better price than the offer that the plan places.
        ledger.Offer(Maker, 100, InUsd("1"), Drops(2_000_000));
        ledger.Account(Other, owners: 1);
        ledger.Line(Other, Gateway, "10");
        OfferCreate place = Buy("1");
        OfferCreate take = Offer(Drops(1_000_000), InUsd("1"), account: Other);
        XahauMarket market = await LoadAsync(ledger, place, Offer(InEur("1"), Drops(1), account: Other));

        XahauOfferQuote placed = market.Quote(place);
        Assert.IsNotNull(placed.Placed);
        XahauOfferQuote taken = placed.After.Quote(take);

        Assert.IsNull(taken.EngineResult, Text(taken));
        Assert.AreEqual(XahauReservationKind.NotEnoughLoaded, taken.Reservations.Single().Kind);
    }

    [TestMethod]
    public async Task TestUAPlanOfTenIsWhatTheSameTenGiveOnTheLedgerTheyWouldLeave()
    {
        ScriptedLedger Start()
        {
            ScriptedLedger ledger = Market(offers: 6);
            ledger.Account(Other, owners: 1);
            ledger.Line(Other, Gateway, "50");
            ledger.Account(Fourth);
            return ledger;
        }

        XahauTransaction[] plan =
        {
            Buy("1.5"),
            Offer(Drops(2_000_000), InUsd("2"), account: Other),
            Pay(Drops(3_000_000), account: Other, destination: Fourth, sequence: 6),
            Buy("2", sequence: 6),
            Pay(InUsd("1"), InUsd("1"), destination: Other, sequence: 7),
            Offer(InUsd("5"), Drops(2_000_000), sequence: 8),
            Offer(Drops(1_000_000), InUsd("1"), sequence: 9),
            Buy("20", sequence: 10, flags: OfferCreateFlags.tfImmediateOrCancel),
            Buy("20", sequence: 11, flags: OfferCreateFlags.tfFillOrKill),
            Offer(Drops(500_000), InUsd("0.5"), account: Other, sequence: 7),
        };

        XahauMarket market = await LoadAsync(Start(), plan);
        List<(XahauTransaction Transaction, XahauQuote Quote)> done = new();

        for (int step = 0; step < plan.Length; step++)
        {
            XahauQuote quote = market.Quote(plan[step]);
            ScriptedLedger kept = Start();
            foreach ((XahauTransaction transaction, XahauQuote before) in done)
                Apply(kept, transaction, before);
            XahauQuote alone = (await LoadAsync(kept, plan[step])).Quote(plan[step]);

            Assert.AreEqual(Text(alone), Text(quote), $"step {step}");
            CollectionAssert.AreEqual(market.Applied.ToArray(), quote.RestsOn.ToArray());
            done.Add((plan[step], quote));
            market = quote.After;
        }
    }

    // An account that was not read is not one that collects nothing.
    [TestMethod]
    public async Task TestUAnUnknownAccountOfAChangedLineIsAskedFor()
    {
        ScriptedLedger ledger = Market();
        XahauMarket market = await LoadAsync(ledger, Buy());
        var after = market.Quote(Buy()).After.State.Snapshot;
        var entries = market.State.Entries
            .Where(pair => pair.Key != Quotes.Loading.MarketNeed.Account(Maker))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        Quotes.Loading.MarketState without = new(
            market.State.Context, entries, market.State.Books, Array.Empty<Quotes.Loading.MarketNeed>());
        List<Quotes.Loading.MarketNeed> needs = new();

        Quotes.Loading.QuoteMapping.Collectors(without, after, needs);

        CollectionAssert.Contains(needs, Quotes.Loading.MarketNeed.Account(Maker));
    }

    [TestMethod]
    public async Task TestUQuotesOnOneMarketRunSideBySide()
    {
        ScriptedLedger ledger = Market(offers: 20);
        ledger.Account(Other);
        ledger.Line(Other, Gateway);
        XahauTransaction[] different = Enumerable.Range(0, 100)
            .Select(number => number % 2 == 0
                ? (XahauTransaction)Buy((0.25m * (number + 1)).ToString(CultureInfo.InvariantCulture))
                : Pay(InUsd((0.1m * number).ToString(CultureInfo.InvariantCulture)), Drops(30_000_000)))
            .ToArray();
        XahauMarket market = await LoadAsync(ledger, different[0], different[1], different[98], different[99]);
        string[] alone = different.Select(one => Text(market.Quote(one))).ToArray();

        for (int round = 0; round < 3; round++)
        {
            string[] together = new string[different.Length];
            Parallel.For(
                0, different.Length, new ParallelOptions { MaxDegreeOfParallelism = 16 },
                number => together[number] = Text(market.Quote(different[number])));

            CollectionAssert.AreEqual(alone, together);
        }
    }

    // The ledger as a quote leaves it, written the way the node writes it.
    private static void Apply(ScriptedLedger ledger, XahauTransaction transaction, XahauQuote quote)
    {
        foreach (XahauQuotedAccount account in quote.Accounts)
        {
            JsonObject root = ledger.Entry(LedgerIds.AccountRoot(account.Account));
            root["Balance"] = account.Balance.Value;
            root["OwnerCount"] = account.OwnerCount;
            root["Sequence"] = account.Sequence;
        }

        foreach (XahauQuotedLine line in quote.Lines)
        {
            string index = LedgerIds.RippleState(line.Account, line.Peer, line.Currency);
            if (line.Balance is null)
            {
                ledger.Remove(index);
            }
            else if (line.BalanceBefore is null)
            {
                // A line made by a crossing: held by who is paid, with no limit.
                bool accountHolds = !line.Balance!.Value.StartsWith('-');
                ledger.Line(
                    accountHolds ? line.Account : line.Peer, accountHolds ? line.Peer : line.Account,
                    line.Balance.Value.TrimStart('-'), line.Currency, holderLimit: "0");
            }
            else
            {
                ledger.Entry(index)["Balance"]!["value"] = line.Balance!.Value;
            }
        }

        foreach (XahauQuotedOffer offer in quote.Offers)
        {
            if (offer.TakerPays is null)
            {
                ledger.Cancel(offer.OfferId);
                continue;
            }
            JsonObject entry = ledger.Entry(offer.OfferId);
            entry["TakerPays"] = ScriptedLedger.Json(offer.TakerPays);
            entry["TakerGets"] = ScriptedLedger.Json(offer.TakerGets!);
        }

        if (quote is XahauOfferQuote { Placed: { } placed })
        {
            ledger.Offer(
                transaction.Account, transaction.Sequence!.Value, placed.TakerPays, placed.TakerGets, price: placed.Quality.Value);
        }
    }

    private static void AssertRefused(XahauQuote quote, string code)
    {
        Assert.AreEqual(code, quote.EngineResult);
        Assert.AreEqual(0, quote.Accounts.Count);
    }
}
