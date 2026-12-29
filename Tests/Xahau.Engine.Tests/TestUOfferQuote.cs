using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Engine;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Protocol;
using Xahau.Quotes;
using Xahau.Quotes.Loading;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Amounts;
using Xrpl.Sugar;

using static Xahau.Engine.Tests.QuoteWorld;
using static Xahau.Engine.Tests.TraceWorld;

namespace Xahau.Engine.Tests;

/// <summary>What an offer would do: the checks of the node before the engine, and what a quote says about the result.</summary>
[TestClass]
public class TestUOfferQuote
{
    // ----- the order of the checks of the node -----

    [TestMethod]
    public async Task TestUAccountThatIsNotThereIsTerNoAccount()
    {
        ScriptedLedger ledger = Market();
        ledger.Remove(LedgerIds.AccountRoot(Taker));

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy());

        AssertRefused(quote, "terNO_ACCOUNT");
    }

    [TestMethod]
    [DataRow(4u, "tefPAST_SEQ")]
    [DataRow(6u, "terPRE_SEQ")]
    public async Task TestUAWrongNumberGivesTheCodeOfTheNode(uint sequence, string code)
        => AssertRefused(await QuoteAsync(Market(), Buy(sequence: sequence)), code);

    [TestMethod]
    public async Task TestUATicketNotBelowTheNumberOfTheAccountIsTerPreTicket()
        => AssertRefused(await QuoteAsync(Market(), Buy() with { Sequence = null, TicketSequence = 5 }), "terPRE_TICKET");

    [TestMethod]
    public async Task TestUATicketThatIsNotThereIsTefNoTicket()
        => AssertRefused(await QuoteAsync(Market(), Buy() with { Sequence = null, TicketSequence = 3 }), "tefNO_TICKET");

    [TestMethod]
    public async Task TestUATicketThatIsThereIsUsed()
    {
        ScriptedLedger ledger = Market();
        ledger.Ticket(Taker, 3);

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy() with { Sequence = null, TicketSequence = 3 });

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(5u, AccountOf(quote, Taker).Sequence, "A ticket does not move the number on.");
        // The ticket's reserve is let go and that of the new line is taken.
        Assert.AreEqual(1u, AccountOf(quote, Taker).OwnerCount);
    }

    [TestMethod]
    public async Task TestUATicketThatWasNotLoadedIsNotAnswered()
    {
        ScriptedLedger ledger = Market();
        XahauMarket market = await LoadAsync(ledger, Buy());

        AssertNotLoaded(market.Quote(Buy() with { Sequence = null, TicketSequence = 3 }));
    }

    [TestMethod]
    [DataRow(ScriptedLedger.Index, "tefMAX_LEDGER")]
    [DataRow(ForLedger, "tesSUCCESS")]
    public async Task TestUALastLedgerBeforeTheOneOfTheQuoteIsTefMaxLedger(uint last, string code)
        => Assert.AreEqual(code, (await QuoteAsync(Market(), Buy() with { LastLedgerSequence = last })).EngineResult);

    [TestMethod]
    public async Task TestUTheNumberIsLookedAtBeforeTheLastLedger()
        => AssertRefused(await QuoteAsync(Market(), Buy(sequence: 4) with { LastLedgerSequence = ScriptedLedger.Index }), "tefPAST_SEQ");

    [TestMethod]
    public async Task TestUTheLastLedgerIsLookedAtBeforeTheFee()
        => AssertRefused(
            await QuoteAsync(Market(takerDrops: 9), Buy() with { LastLedgerSequence = ScriptedLedger.Index }), "tefMAX_LEDGER");

    [TestMethod]
    public async Task TestUAFeeAboveTheBalanceIsTerInsufFeeB()
    {
        AssertRefused(await QuoteAsync(Market(takerDrops: 9), Buy()), "terINSUF_FEE_B");
        // One drop more pays the fee, and then the offer is refused by the engine.
        Assert.AreEqual("tecUNFUNDED_OFFER", (await QuoteAsync(Market(takerDrops: 10), Buy())).EngineResult);
    }

    [TestMethod]
    public async Task TestUTheFeeCheckIsAReadOfXahByTheChecks()
    {
        ScriptedLedger ledger = Market(takerDrops: 9);
        XahauMarket market = await LoadAsync(ledger, Buy());
        DexTrace trace = new();
        List<MarketNeed> needs = new();

        Assert.AreEqual("terINSUF_FEE_B", TransactionChecks.Refusal(Buy(), market.State, trace, needs));

        Assert.AreEqual(0, needs.Count);
        CollectionAssert.Contains(trace.NativeReads.ToList(), (Taker, DexStage.Checks));
    }

    [TestMethod]
    public async Task TestUAMalformedOfferIsRefusedBeforeAnythingOfTheLedger()
    {
        ScriptedLedger ledger = Market();
        ledger.Remove(LedgerIds.AccountRoot(Taker));
        // A code that looks like XAH.
        OfferCreate offer = Offer(XahauAmount.ReadToken("xah", Gateway, "1"), Drops(1_000_000));
        XahauMarket market = await LoadAsync(ledger, Buy());

        // The rules of the wallet come before the ledger, as preflight does in the node.
        Assert.ThrowsExactly<XahauTransactionException>(() => market.Quote(offer));
    }

    [TestMethod]
    public async Task TestUAnAccountTxnIdIsNotQuoted()
    {
        ScriptedLedger ledger = Market();
        XahauMarket market = await LoadAsync(ledger, Buy());

        Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => market.Quote(Buy() with { AccountTxnId = new string('1', 64) }));
    }

    [TestMethod]
    public async Task TestUAFeeAndANumberAreNeededToQuote()
    {
        XahauMarket market = await LoadAsync(Market(), Buy());

        Assert.AreEqual("Fee", Assert.ThrowsExactly<ArgumentException>(() => market.Quote(Buy() with { Fee = null })).ParamName);
        Assert.AreEqual(
            "Sequence", Assert.ThrowsExactly<ArgumentException>(() => market.Quote(Buy() with { Sequence = null })).ParamName);
        Assert.ThrowsExactly<ArgumentNullException>(() => market.Quote((OfferCreate)null));
        Assert.ThrowsExactly<ArgumentNullException>(() => market.Quote((XahauTransaction)null));
        Assert.ThrowsExactly<XahauTransactionException>(() => market.Quote(Buy() with { NetworkId = 1 }));
    }

    [TestMethod]
    public async Task TestUOnlyOffersAndPaymentsAreQuoted()
    {
        XahauMarket market = await LoadAsync(Market(), Buy());

        Assert.ThrowsExactly<ArgumentException>(() => market.Quote(
            (XahauTransaction)new OfferCancel { Account = Taker, OfferSequence = 1, Sequence = 5, Fee = Drops(10) }));
        Assert.IsInstanceOfType<XahauOfferQuote>(market.Quote((XahauTransaction)Buy()));
    }

    // ----- what an offer does -----

    [TestMethod]
    public async Task TestUAnOfferThatIsTakenWholeSaysWhatIsPaidAndReceived()
    {
        ScriptedLedger ledger = Market(offers: 2);
        OfferCreate offer = Buy("2");

        XahauMarket market = await LoadAsync(ledger, offer);
        XahauOfferQuote quote = market.Quote(offer);

        Assert.AreSame(offer, quote.Transaction);
        Assert.AreEqual(ForLedger, quote.ForLedger);
        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(true, quote.IsApplied);
        Assert.AreEqual(true, quote.IsFilled);
        Assert.AreEqual(Drops(2_000_000), quote.Spent);
        Assert.AreEqual(InUsd("2"), quote.Received);
        Assert.AreEqual(Drops(2_000_000), quote.ForecastTotal);
        Assert.IsNull(quote.Placed);
        Assert.AreEqual(0, quote.Reservations.Count);
        Assert.AreEqual(0, quote.RestsOn.Count);

        Assert.AreEqual(2, quote.Offers.Count);
        CollectionAssert.AreEqual(
            quote.Offers.Select(one => one.OfferId).Order(StringComparer.Ordinal).ToArray(),
            quote.Offers.Select(one => one.OfferId).ToArray());
        foreach (XahauQuotedOffer taken in quote.Offers)
        {
            Assert.AreEqual(XahauOfferChange.Taken, taken.Change);
            Assert.IsNull(taken.TakerPays);
            Assert.IsNull(taken.TakerGets);
            Assert.AreEqual(Drops(1_000_000), taken.Received);
            Assert.AreEqual(InUsd("1"), taken.Paid);
            Assert.AreEqual(Maker, taken.Owner);
        }

        XahauQuotedAccount taker = AccountOf(quote, Taker);
        Assert.AreEqual(Drops(100_000_000), taker.BalanceBefore);
        Assert.AreEqual(Drops(100_000_000 - 2_000_000 - 10), taker.Balance);
        Assert.AreEqual(6u, taker.Sequence);
        Assert.IsFalse(taker.IsNew);
        Assert.AreEqual(2u, taker.OwnerCount, "The new line counts.");

        XahauQuotedLine line = LineOf(quote, Taker);
        Assert.IsNull(line.BalanceBefore);
        Assert.AreEqual(InUsd("2"), line.Balance);
        XahauQuotedLine maker = LineOf(quote, Maker);
        Assert.AreEqual(InUsd("1000"), maker.BalanceBefore);
        Assert.AreEqual(InUsd("998"), maker.Balance);
        foreach (XahauQuotedLine one in quote.Lines)
        {
            Assert.IsTrue(
                Xrpl.AddressCodec.XrplCodec.DecodeAccountID(one.Account).AsSpan()
                    .SequenceCompareTo(Xrpl.AddressCodec.XrplCodec.DecodeAccountID(one.Peer)) < 0,
                "Account is the low account of the ledger object, by the bytes of the ids.");
        }
    }

    [TestMethod]
    public async Task TestUAnOfferTakenInPartSaysWhatIsLeft()
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker);
        ledger.Account(Maker, owners: 2);
        ledger.Line(Maker, Gateway, "1000");
        string id = ledger.Offer(Maker, 100, Drops(10_000_000), InUsd("10"));

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy("4"));

        XahauQuotedOffer offer = quote.Offers.Single();
        Assert.AreEqual(id, offer.OfferId);
        Assert.AreEqual(XahauOfferChange.TakenInPart, offer.Change);
        Assert.AreEqual(Drops(6_000_000), offer.TakerPays);
        Assert.AreEqual(InUsd("6"), offer.TakerGets);
        Assert.AreEqual(Drops(4_000_000), offer.Received);
        Assert.AreEqual(InUsd("4"), offer.Paid);
    }

    [TestMethod]
    public async Task TestUAnOfferThatCrossesNothingIsPlacedAsItWas()
    {
        ScriptedLedger ledger = Market(offers: 0);
        OfferCreate offer = Buy("2", 4_000_000);
        XahauMarket market = await LoadAsync(ledger, offer);

        XahauOfferQuote quote = market.Quote(offer);

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(Drops(0), quote.Spent);
        Assert.AreEqual(InUsd("0"), quote.Received);
        Assert.AreEqual(false, quote.IsFilled);
        Assert.AreEqual(LedgerIds.Offer(Taker, 5), quote.Placed.OfferId);
        Assert.AreEqual(InUsd("2"), quote.Placed.TakerPays);
        Assert.AreEqual(Drops(4_000_000), quote.Placed.TakerGets);
        Assert.AreEqual(market.QualityOf(offer), quote.Placed.Quality);
        Assert.AreEqual(Drops(4_000_000), quote.ForecastTotal);
    }

    [TestMethod]
    public async Task TestUTheRestIsPlacedAtThePriceTheOfferHadBeforeItCrossed()
    {
        ScriptedLedger ledger = Market(offers: 1);
        OfferCreate offer = Buy("2", 4_000_000);
        XahauMarket market = await LoadAsync(ledger, offer);

        XahauOfferQuote quote = market.Quote(offer);

        Assert.AreEqual(InUsd("1"), quote.Placed.TakerPays);
        Assert.AreEqual(Drops(2_000_000), quote.Placed.TakerGets);
        Assert.AreEqual(market.QualityOf(offer), quote.Placed.Quality);
        Assert.AreEqual(Drops(1_000_000), quote.Spent);
        Assert.AreEqual(Drops(3_000_000), quote.ForecastTotal);
        Assert.AreEqual(false, quote.IsFilled);
        Assert.AreEqual(3u, AccountOf(quote, Taker).OwnerCount, "The line and the offer count.");
    }

    [TestMethod]
    public async Task TestUAKilledOfferRemovesWhatWasFoundUnfunded()
    {
        ScriptedLedger ledger = Market(offers: 1);
        ledger.Account(Fourth, owners: 2);
        // Better than the maker's and with nothing to give.
        string unfunded = ledger.Offer(Fourth, 7, Drops(900_000), InUsd("1"));

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy("5", flags: OfferCreateFlags.tfFillOrKill));

        Assert.AreEqual("tecKILLED", quote.EngineResult);
        Assert.IsNull(quote.Spent);
        Assert.IsNull(quote.Received);
        Assert.IsNull(quote.IsFilled);
        Assert.IsNull(quote.ForecastTotal);
        Assert.IsNull(quote.Placed);
        XahauQuotedOffer removed = quote.Offers.Single();
        Assert.AreEqual(unfunded, removed.OfferId);
        Assert.AreEqual(XahauOfferChange.Unfunded, removed.Change);
        Assert.AreEqual(Drops(0), removed.Received);
        Assert.AreEqual(InUsd("0"), removed.Paid);
        Assert.AreEqual(1u, AccountOf(quote, Fourth).OwnerCount);
        Assert.AreEqual(Drops(99_999_990), AccountOf(quote, Taker).Balance);
        Assert.AreEqual(6u, AccountOf(quote, Taker).Sequence);
        Assert.AreEqual(0, quote.Lines.Count);
    }

    // The crossing takes what is too little to change the offer, so that it ends tecKILLED: the node removes what it found
    // unfunded only after a crossing that failed (Flow.cpp, finishFlow).
    [TestMethod]
    public async Task TestUAKilledOfferAfterACrossingThatSucceededKeepsTheUnfundedOffer()
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker);
        ledger.Line(Taker, Gateway, "2000000", currency: "EUR", holderLimit: "10000000");
        ledger.Account(Maker, owners: 3);
        ledger.Line(Maker, Gateway, "1000");
        ledger.Account(Fourth, owners: 2);
        // Better than the maker's and with nothing to give.
        ledger.Offer(Fourth, 7, InEur("0.9"), InUsd("1"));
        ledger.Offer(Maker, 100, InEur("0.00000000001"), InUsd("0.00000000001"));

        XahauOfferQuote quote = await QuoteAsync(
            ledger, Offer(InUsd("1000000"), InEur("1000000"), flags: OfferCreateFlags.tfImmediateOrCancel));

        Assert.AreEqual("tecKILLED", quote.EngineResult);
        Assert.AreEqual(0, quote.Offers.Count);
        Assert.IsFalse(quote.Accounts.Any(account => account.Account == Fourth));
    }

    [TestMethod]
    public async Task TestUAQuoteNamesTheAmendmentsThatWereAccepted()
    {
        ScriptedLedger ledger = Market();
        string unknown = new('D', 64);
        ledger.Enabled.Add(unknown);
        OfferCreate offer = Buy();
        XahauMarket market = await XahauMarket.LoadAsync(
            ledger.Client(), new[] { offer }, new XahauMarketOptions { AcceptedAmendments = [unknown] });

        XahauOfferQuote quote = market.Quote(offer);

        CollectionAssert.AreEqual(new[] { unknown }, quote.AcceptedAmendments.ToArray());
    }

    // Without the amendment the node takes the accounts whose hooks run before the result is known (Payment.cpp:448,
    // CreateOffer.cpp:1333), which a quote does not follow.
    [TestMethod]
    public async Task TestUALedgerWithoutIouIssuerWeakTshIsRefused()
    {
        ScriptedLedger ledger = Market();
        ledger.Enabled.Remove(AmendmentClasses.Named("IOUIssuerWeakTSH").Id);

        XahauQuoteUnsupportedException error = await Assert.ThrowsExactlyAsync<XahauQuoteUnsupportedException>(
            () => LoadAsync(ledger, Buy()));

        Assert.AreEqual("IOUIssuerWeakTSH", error.Amendments.Single().Name);
    }

    // The new offer would get the number of one that is there, which the engine cannot write.
    [TestMethod]
    public async Task TestUTheFaultOfTheEngineGoesAlongWithTheRefusal()
    {
        ScriptedLedger ledger = Market();
        ledger.Line(Taker, Gateway, "100");
        ledger.Offer(Taker, 5, InUsd("1"), Drops(100_000));
        OfferCreate again = Offer(InUsd("1"), Drops(100_000));
        // The first one has the book read in which the offer of that number is.
        XahauMarket market = await LoadAsync(ledger, Offer(Drops(200_000), InUsd("1")), again);

        XahauQuoteUnsupportedException error = Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => market.Quote(again));

        Assert.IsNotNull(error.InnerException);
    }

    [TestMethod]
    public async Task TestUAKilledOfferWithNothingUnfundedChangesTheSenderOnly()
    {
        XahauOfferQuote quote = await QuoteAsync(Market(offers: 1), Buy("5", flags: OfferCreateFlags.tfFillOrKill));

        Assert.AreEqual("tecKILLED", quote.EngineResult);
        Assert.AreEqual(0, quote.Offers.Count);
        Assert.AreEqual(Taker, quote.Accounts.Single().Account);
    }

    [TestMethod]
    public async Task TestUNoReserveForAnOfferThatCrossesNothing()
    {
        // Two objects need 1,400,000 drops.
        XahauOfferQuote quote = await QuoteAsync(Market(offers: 0, takerDrops: 1_300_000), Buy("1", 500_000));

        Assert.AreEqual("tecINSUF_RESERVE_OFFER", quote.EngineResult);
        Assert.IsNull(quote.Placed);
    }

    [TestMethod]
    public async Task TestUIsFilledIsFalseWhenTheFundsRanOut()
    {
        // 2,500,000 less the reserve of one object leaves 1,300,000 to spend.
        XahauOfferQuote quote = await QuoteAsync(Market(offers: 3, takerDrops: 2_500_000), Buy("2"));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.IsNull(quote.Placed);
        Assert.AreEqual(false, quote.IsFilled);
        Assert.IsTrue(quote.Spent < Drops(2_000_000));
    }

    [TestMethod]
    public async Task TestUIsFilledIsFalseWhenTheTickSizeRoundsTheRestAway()
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Entry(LedgerIds.AccountRoot(Gateway))["TickSize"] = 3;
        OfferCreate offer = Offer(InUsd("1.2345678"), Drops(1));

        XahauOfferQuote quote = await QuoteAsync(ledger, offer);

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.IsNull(quote.Placed);
        Assert.AreEqual(false, quote.IsFilled);
        Assert.AreEqual(Drops(0), quote.Spent);
    }

    [TestMethod]
    public async Task TestUIsFilledIsFalseWhenTheRestHasNoReserve()
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        // Below the reserve of the line and an offer.
        ledger.Account(Taker, 1_300_000);
        ledger.Line(Taker, Gateway, "10");
        ledger.Account(Maker, owners: 2);
        ledger.Line(Maker, Gateway, "0");
        ledger.Offer(Maker, 100, InUsd("1"), Drops(1_000_000));

        XahauOfferQuote quote = await QuoteAsync(ledger, Offer(Drops(2_000_000), InUsd("2")));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.IsNull(quote.Placed);
        Assert.AreEqual(false, quote.IsFilled);
        Assert.AreEqual(InUsd("1"), quote.Spent);
    }

    [TestMethod]
    public async Task TestUAnImmediateOrCancelTakenForAHundredthIsNotFilled()
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker);
        ledger.Account(Maker, owners: 2);
        ledger.Line(Maker, Gateway, "1000");
        ledger.Offer(Maker, 100, Drops(10_000), InUsd("0.01"));

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy("1", flags: OfferCreateFlags.tfImmediateOrCancel));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(false, quote.IsFilled);
        Assert.AreEqual(InUsd("0.01"), quote.Received);
        Assert.AreEqual(Drops(10_000), quote.Spent);
        Assert.IsNull(quote.Placed);
        // A partial success passes: the caller asks IsFilled.
        _ = quote.RequireSuccess();
    }

    [TestMethod]
    [DataRow(-1, "tecEXPIRED")]
    [DataRow(0, "tecEXPIRED")]
    [DataRow(1, "tesSUCCESS")]
    public async Task TestUAnOfferWithAnExpirationNotAfterTheCloseOfTheParentIsExpired(int offset, string code)
    {
        XahauOfferQuote quote = await QuoteAsync(
            Market(), Buy() with { Expiration = (uint)(ScriptedLedger.CloseTime + offset) });

        Assert.AreEqual(code, quote.EngineResult);
    }

    [TestMethod]
    [DataRow(-1, true)]
    [DataRow(0, true)]
    [DataRow(1, false)]
    public async Task TestUAnExpiredOfferOfTheBookIsRemovedAndNotTaken(int offset, bool expired)
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Account(Maker, owners: 2);
        ledger.Line(Maker, Gateway, "1000");
        ledger.Offer(Maker, 100, Drops(1_000_000), InUsd("1"), (uint)(ScriptedLedger.CloseTime + offset));

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy());

        XahauQuotedOffer offer = quote.Offers.Single();
        Assert.AreEqual(expired ? XahauOfferChange.Expired : XahauOfferChange.Taken, offer.Change);
        Assert.AreEqual(expired, quote.Placed is not null);
    }

    [TestMethod]
    public async Task TestUTheOfferNamedByOfferSequenceIsCancelled()
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Account(Taker, owners: 2);
        string old = ledger.Offer(Taker, 3, Drops(1_000_000), InEur("1"));

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy() with { OfferSequence = 3 });

        XahauQuotedOffer cancelled = quote.Offers.Single(one => one.OfferId == old);
        Assert.AreEqual(XahauOfferChange.Cancelled, cancelled.Change);
        Assert.AreEqual(Drops(0), cancelled.Received);
    }

    // The offer of the recorder's own example: what the metadata show is the difference of the recorded amounts.
    [TestMethod]
    public async Task TestUWhatAnOwnerPaidIsTheDifferenceOfTheRecordedAmounts()
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker);
        ledger.Line(Taker, Gateway, "1000", "EUR");
        ledger.Account(Maker, owners: 3);
        ledger.Line(Maker, Gateway, "1000");
        ledger.Offer(Maker, 100, InEur("100"), InUsd("100"));

        XahauOfferQuote quote = await QuoteAsync(
            ledger, Offer(InUsd("9999999999999999e-15"), InEur("9999999999999999e-15")));

        XahauQuotedOffer offer = quote.Offers.Single();
        Assert.AreEqual(InUsd("9.9999999999999"), offer.Paid);
        Assert.AreEqual(InEur("9.9999999999999"), offer.Received);
        Assert.AreEqual(InUsd("90.0000000000001"), offer.TakerGets);
        Assert.AreEqual(InUsd("9.999999999999999"), quote.Received, "The line of the taker was not there.");
    }

    // The same of an offer that leaves the book: the node takes the part off and then removes what is left.
    [TestMethod]
    public async Task TestUWhatARemovedOfferPaidIsTheDifferenceOfWhatItSaidWhenItLeft()
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker);
        ledger.Line(Taker, Gateway, "1000", "EUR");
        ledger.Account(Maker, owners: 3);
        ledger.Line(Maker, Gateway, "9999999999999999e-15");
        ledger.Offer(Maker, 100, InEur("100"), InUsd("100"));

        XahauOfferQuote quote = await QuoteAsync(ledger, Offer(InUsd("100"), InEur("100")));

        XahauQuotedOffer offer = quote.Offers.Single();
        Assert.AreEqual(XahauOfferChange.Unfunded, offer.Change);
        Assert.AreEqual(InUsd("9.9999999999999"), offer.Paid);
        Assert.AreEqual(InEur("9.9999999999999"), offer.Received);
    }

    [TestMethod]
    public async Task TestUTheForecastAddsTheTransferFeeOfTheRestThatIsPlaced()
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway, transferRate: 1_002_000_000);
        ledger.Account(Taker);
        ledger.Line(Taker, Gateway, "1000");
        ledger.Account(Maker, owners: 2);
        ledger.Line(Maker, Gateway, "0");
        ledger.Offer(Maker, 100, InUsd("1"), Drops(1_000_000));

        XahauOfferQuote quote = await QuoteAsync(ledger, Offer(Drops(3_000_000), InUsd("3")));

        Assert.AreEqual(InUsd("1.002"), quote.Spent);
        Assert.AreEqual(InUsd("2"), quote.Placed.TakerGets);
        Assert.AreEqual(InUsd("3.006"), quote.ForecastTotal);
    }

    [TestMethod]
    public async Task TestUTheIssuerPaysNoTransferFeeInTheForecast()
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway, transferRate: 1_002_000_000);
        ledger.Account(Maker, owners: 2);
        ledger.Line(Maker, Gateway, "0");

        XahauOfferQuote quote = await QuoteAsync(ledger, Offer(Drops(3_000_000), InUsd("3"), account: Gateway));

        Assert.AreEqual(InUsd("3"), quote.ForecastTotal);
    }

    // ----- the price of an offer and the largest one -----

    [TestMethod]
    public async Task TestUTheQualityOfAnOfferHasTheTickSizeOfTheIssuers()
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Entry(LedgerIds.AccountRoot(Gateway))["TickSize"] = 5;
        OfferCreate offer = Offer(InUsd("3"), Drops(7_000_000));
        XahauMarket market = await LoadAsync(ledger, offer);

        XahauOfferQuote quote = market.Quote(offer);
        XahauQuality quality = market.QualityOf(offer);

        Assert.AreEqual(quote.Placed.Quality, quality);
        Assert.AreEqual(UsdIssue, quality.TakerPays);
        Assert.AreEqual(XahauIssue.Native, quality.TakerGets);
        ledger.Entry(LedgerIds.AccountRoot(Gateway)).Remove("TickSize");
        Assert.AreNotEqual(quality, (await LoadAsync(ledger, offer)).QualityOf(offer));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TestUSidesTooFarApartHaveNoPrice(bool sell)
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Entry(LedgerIds.AccountRoot(Gateway))["TickSize"] = 5;
        XahauMarket market = await LoadAsync(ledger, Buy());
        OfferCreate offer = Offer(InUsd("1e-80"), InEur("1e80"), flags: sell ? OfferCreateFlags.tfSell : 0);

        Assert.ThrowsExactly<InvalidOperationException>(() => market.QualityOf(offer));
    }

    [TestMethod]
    public async Task TestUTheQualityNeedsTheTickSizeOfEveryIssuer()
    {
        XahauMarket market = await LoadAsync(Market(), Buy());

        Assert.ThrowsExactly<InvalidOperationException>(() => market.QualityOf(Offer(InUsd("1", Fourth), Drops(1))));
    }

    [TestMethod]
    public async Task TestUTheLargestTakerGetsOfXahIsTheTotal()
    {
        XahauMarket market = await LoadAsync(Market(), Buy());

        Assert.AreEqual(Drops(12), market.LargestTakerGets(Drops(12)));
        Assert.ThrowsExactly<ArgumentNullException>(() => market.LargestTakerGets(null));
        Assert.ThrowsExactly<ArgumentException>(() => market.LargestTakerGets(Drops(-1)));
        Assert.ThrowsExactly<ArgumentException>(() => market.LargestTakerGets(InUsd("-1")));
        Assert.ThrowsExactly<InvalidOperationException>(() => market.LargestTakerGets(InUsd("1", Fourth)));
        Assert.AreEqual(InUsd("0"), market.LargestTakerGets(InUsd("0")));
    }

    // The offer is taken in parts, each debited as the node debits an owner: the part grossed up by the rate, rounded up,
    // and taken off the line with the arithmetic of the ledger. The line holds the total or more. Without
    // fixUniversalNumber the balance is cut, so that it falls by no more than the parts; with it the balance is rounded
    // to nearest, and each part can cost a unit of the balance's last digit on top.
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TestUTheLargestTakerGetsNeverCostsMoreThanTheTotal(bool universal)
    {
        LedgerRules rules = EngineRules.From(
            XahauSource.Current.Amendments.Where(a => a.EnabledInLedger).Select(a => a.Id)
                .Concat(universal ? new[] { AmendmentClasses.Named("fixUniversalNumber").Id } : Array.Empty<string>())
                .ToList(),
            Array.Empty<string>()).Rules;
        uint[] rates = { 0, 1_000_000_001, 1_001_000_000, 1_002_500_000, 1_100_000_000, 1_333_333_333, 2_000_000_000 };
        Dictionary<uint, XahauMarket> markets = new();
        foreach (uint rate in rates)
        {
            ScriptedLedger ledger = Ledger();
            ledger.Account(Gateway, transferRate: rate);
            ledger.Account(Taker);
            markets.Add(rate, await LoadAsync(ledger, Buy()));
        }

        Random random = new(20261226);
        for (int number = 0; number < 10_000; number++)
        {
            uint rate = rates[random.Next(rates.Length)];
            long mantissa = 1 + random.NextInt64(9_999_999_999_999_999);
            string text = mantissa.ToString(CultureInfo.InvariantCulture) + "e" + random.Next(-20, 10);
            XahauAmount total = XahauAmount.ReadToken("USD", Gateway, text);
            XahauAmount largest = markets[rate].LargestTakerGets(total);

            XrplAmount allowed = Amount(Usd(), total.Value);
            XrplAmount left = Amount(Usd(), largest.Value);
            // As much as the total, or up to a million times as much.
            XrplAmount start = random.Next(2) == 0
                ? allowed
                : XrplAmountMath.Multiply(
                    allowed, Amount(Usd(), (1 + random.Next(1_000_000)).ToString(CultureInfo.InvariantCulture)), Usd(), rules);
            bool feeAlways = random.Next(2) == 0;
            int parts = random.Next(1, 201);
            XrplAmount balance = start;
            int debits = 0;
            for (int part = 1; part <= parts && !left.IsZero; part++)
            {
                XrplAmount taken = part == parts
                    ? left
                    : XrplAmountMath.Multiply(left, Amount(Usd(), "0." + random.Next(1, 999).ToString("000", CultureInfo.InvariantCulture)), Usd(), rules);
                if (taken.IsZero || taken > left)
                    taken = left;
                bool byIssuer = !feeAlways && random.Next(3) == 0;
                XrplAmount debit = byIssuer || rate == 0
                    ? taken
                    : OfferCrossing.MulRatio(taken, rate, OfferCrossing.QualityOne, roundUp: true, rules);
                balance = StepMath.Subtract(balance, debit, rules);
                left = StepMath.Subtract(left, taken, rules);
                debits++;
            }

            // In units of the last digit of what the line held.
            int exponent = start.StExponent;
            BigInteger cost = Units(start, exponent) - Units(balance, exponent);
            BigInteger bound = Units(allowed, exponent);
            string said = $"case {number}: rate {rate}, total {text}, start {start}, {debits} parts, left {balance}";
            Assert.IsTrue(cost <= bound + (universal ? debits : 0) + 1, said);
            if (feeAlways)
            {
                // What is left of the total: at most three parts in 10^12 of it, and a unit of the balance for each part.
                Assert.IsTrue(bound - cost <= (bound * 3 / 1_000_000_000_000) + debits + 1, said);
            }
        }

        static BigInteger Units(XrplAmount amount, int exponent)
        {
            BigInteger units = amount.StMantissa;
            return amount.StExponent >= exponent
                ? units * BigInteger.Pow(10, amount.StExponent - exponent)
                : units / BigInteger.Pow(10, exponent - amount.StExponent);
        }
    }

    // ----- what the market says of itself -----

    [TestMethod]
    public async Task TestUTheNextSequenceIsThatOfALoadedAccount()
    {
        XahauMarket market = await LoadAsync(Market(), Buy());

        Assert.AreEqual(5u, market.NextSequence(Taker));
        Assert.AreEqual(5u, market.NextSequence(Xrpl.AddressCodec.XrplAddressCodec.ClassicAddressToXAddress(Taker, 1, true)));
        Assert.ThrowsExactly<ArgumentException>(() => market.NextSequence(Fourth));
        Assert.ThrowsExactly<ArgumentNullException>(() => market.NextSequence(null));
    }

    // ----- too large for the ledger -----

    [TestMethod]
    [DataRow(5_199, false)]
    [DataRow(5_200, false)]
    [DataRow(5_201, true)]
    public void TestUABoundAbove5200IsTooLarge(int bound, bool tooLarge)
    {
        // 11 for each offer and each line made or deleted, 1 for each line changed and account, 20 for the transaction.
        TouchedCount count = new(Offers: 400, Accounts: bound - 20 - 11 * 400 - 11 * 60 - 100, LinesChanged: 100, LinesMadeOrDeleted: 60);

        Assert.AreEqual(bound, QuoteMapping.SizeBound(count));
        Assert.AreEqual(tooLarge, QuoteMapping.IsTooLarge(count));
    }

    [TestMethod]
    public async Task TestUAnOfferThatTakesTooManyOffersIsNotQuoted()
    {
        XahauMarketOptions options = new() { BookDepth = 400 };
        ScriptedLedger small = Market(offers: 400, takerDrops: 1_000_000_000);
        OfferCreate offer = Buy("400");
        XahauMarket deep = await XahauMarket.LoadAsync(small.Client(), new[] { offer }, options);
        Assert.AreEqual("tesSUCCESS", deep.Quote(offer).EngineResult);

        ScriptedLedger large = Bridge(250);
        OfferCreate bridged = Offer(InUsd("250"), InEur("250"));
        XahauMarket market = await XahauMarket.LoadAsync(large.Client(), new[] { bridged }, options);

        Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => market.Quote(bridged));
    }

    [TestMethod]
    public async Task TestUTheSecondOfAPlanCanBeTooLarge()
    {
        ScriptedLedger ledger = Bridge(250);
        OfferCreate first = Offer(InUsd("1"), InEur("1"));
        OfferCreate second = Offer(InUsd("249"), InEur("249"), sequence: 6);
        XahauMarket market = await XahauMarket.LoadAsync(
            ledger.Client(), new[] { first, second }, new XahauMarketOptions { BookDepth = 400 });

        XahauMarket after = market.Quote(first).After;

        Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => after.Quote(second));
    }

    [TestMethod]
    public async Task TestUAnOfferWhoseOwnerRunsOutSaysWhatItGave()
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker);
        ledger.Account(Maker, owners: 2);
        ledger.Line(Maker, Gateway, "0.4");
        ledger.Offer(Maker, 100, Drops(1_000_000), InUsd("1"));

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy("1"));

        XahauQuotedOffer offer = quote.Offers.Single();
        Assert.AreEqual(XahauOfferChange.Unfunded, offer.Change);
        Assert.IsNull(offer.TakerPays);
        Assert.AreEqual(InUsd("0.4"), offer.Paid);
        Assert.AreEqual(Drops(400_000), offer.Received);
    }

    [TestMethod]
    public async Task TestUAnUnknownHookOfAnAccountThatCollectsIsNotAnswered()
    {
        ScriptedLedger ledger = Market();
        // The issuer collects (lsfTshCollect), so its hooks run when a line of its token changes.
        ledger.Account(Gateway, flags: 0x02000000);
        XahauMarket market = await LoadAsync(ledger, Buy());
        Assert.AreEqual("tesSUCCESS", market.Quote(Buy()).EngineResult);

        Dictionary<MarketNeed, Models.Ledger.XahauLedgerEntry> entries = market.State.Entries
            .Where(pair => pair.Key != MarketNeed.Hook(Gateway))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        MarketState without = new(market.State.Context, entries, market.State.Books, Array.Empty<MarketNeed>());
        XahauMarket partial = new(market.Base, market.Rules, Array.Empty<XahauTransaction>(), Client.XahauNetwork.Testnet, without);

        AssertNotLoaded(partial.Quote(Buy()));
    }

    // ----- the sender's own offers, and tokens of one code -----

    [TestMethod]
    public async Task TestUAnOfferThatTakesTheSendersOwnOfferOnTheBridgeReceivesWhatItExchanges()
    {
        // The offer from XAH to USD is the sender's own.
        ScriptedLedger ledger = OwnOnTheBridge(ownIsSecond: true, out string own);

        XahauOfferQuote quote = await QuoteAsync(ledger, Offer(InUsd("50"), InEur("50")));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(true, quote.IsFilled);
        Assert.AreEqual(InEur("50"), quote.Spent);
        Assert.AreEqual(InUsd("50"), quote.Received);
        Assert.AreEqual(InEur("50"), quote.ForecastTotal);
        Assert.IsTrue(quote.Offers.Any(offer => offer.OfferId == own));
    }

    [TestMethod]
    public async Task TestUAnOfferThatTakesTheSendersOwnOfferInTheFirstBookSpendsWhatItExchanges()
    {
        // The offer from EUR to XAH is the sender's own.
        ScriptedLedger ledger = OwnOnTheBridge(ownIsSecond: false, out string own);

        XahauOfferQuote quote = await QuoteAsync(ledger, Offer(InUsd("50"), InEur("50")));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(InEur("50"), quote.Spent);
        Assert.AreEqual(InUsd("50"), quote.Received);
        Assert.AreEqual(InEur("50"), quote.ForecastTotal);
        Assert.IsTrue(quote.Offers.Any(offer => offer.OfferId == own));
    }

    // The two assets have one code and one of them is the sender's own token: a line of his can carry both.
    [TestMethod]
    public async Task TestUAnOfferOfOnesOwnTokenForAnotherOfTheSameCode()
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker);
        ledger.Line(Taker, Gateway, "0");
        ledger.Account(Maker, owners: 3);
        ledger.Line(Maker, Gateway, "10");
        ledger.Line(Maker, Taker, "0");
        ledger.Offer(Maker, 100, InUsd("1", Taker), InUsd("1"));

        XahauOfferQuote quote = await QuoteAsync(ledger, Offer(InUsd("1"), InUsd("1", Taker)));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(InUsd("1", Taker), quote.Spent);
        Assert.AreEqual(InUsd("1"), quote.Received);
    }

    [TestMethod]
    public async Task TestUTheIssuerWhoseOfferIsTakenSpendsItsOwnToken()
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Maker, owners: 2);
        ledger.Line(Maker, Gateway, "0");
        ledger.Offer(Maker, 100, InUsd("2"), Drops(2_000_000));

        XahauOfferQuote quote = await QuoteAsync(ledger, Offer(Drops(2_000_000), InUsd("2"), account: Gateway));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(InUsd("2"), quote.Spent);
        Assert.AreEqual(Drops(2_000_000), quote.Received);
    }

    [TestMethod]
    public async Task TestUATicketThatATecUsedIsGone()
    {
        ScriptedLedger ledger = Market(offers: 0, takerDrops: 1_300_000);
        ledger.Account(Taker, 1_300_000, owners: 1);
        ledger.Ticket(Taker, 3);
        OfferCreate offer = Buy("1", 500_000, flags: OfferCreateFlags.tfFillOrKill) with { Sequence = null, TicketSequence = 3 };

        XahauOfferQuote quote = await QuoteAsync(ledger, offer);

        Assert.AreEqual("tecKILLED", quote.EngineResult);
        Assert.AreEqual(0u, AccountOf(quote, Taker).OwnerCount);
        Assert.AreEqual(5u, AccountOf(quote, Taker).Sequence);
        AssertRefused(quote.After.Quote(offer), "tefNO_TICKET");
    }

    // Engine totals and the balances say the same when the sender has no offer in the way. What differs is the last
    // digits of the balances, which the ledger rounds at every write.
    [TestMethod]
    public async Task TestUTheTotalsOfTheEngineAgreeWithTheBalancesWithoutOwnOffers()
    {
        uint[] rates = { 0, 1_000_000_001, 1_002_500_000, 1_333_333_333 };
        Random random = new(20261228);
        double worst = 0;
        int taken = 0;
        for (int number = 0; number < 300; number++)
        {
            bool sell = random.Next(2) == 0;
            bool bridge = random.Next(2) == 0;
            uint rate = rates[random.Next(rates.Length)];
            string start = (1 + random.NextInt64(1_000_000_000)).ToString(CultureInfo.InvariantCulture) + ".1234567";
            ScriptedLedger ledger = Ledger();
            ledger.Account(Gateway, transferRate: rate);
            ledger.Account(Taker);
            ledger.Line(Taker, Gateway, start, "EUR", holderLimit: "9000000000000000");
            ledger.Line(Taker, Gateway, start, holderLimit: "9000000000000000");
            ledger.Account(Maker, 1_000_000_000, owners: 20);
            ledger.Line(Maker, Gateway, "1000000", holderLimit: "9000000000000000");
            ledger.Line(Maker, Gateway, "0", "EUR", holderLimit: "9000000000000000");
            int offers = random.Next(1, 8);
            for (uint i = 0; i < offers; i++)
            {
                string usd = "0." + random.Next(1, 999_999_999).ToString("000000000", CultureInfo.InvariantCulture) + "1";
                long drops = 1 + random.Next(2_000_000);
                if (bridge)
                {
                    ledger.Offer(Maker, 100 + i, InEur(usd), Drops(drops));
                    ledger.Offer(Maker, 200 + i, Drops(drops), InUsd(usd));
                }
                else
                {
                    ledger.Offer(Maker, 100 + i, InEur(usd), InUsd("0." + random.Next(1, 999_999).ToString("000000", CultureInfo.InvariantCulture)));
                }
            }

            OfferCreate offer = Offer(
                InUsd("5"), InEur("5.000000000000001"),
                flags: (sell ? OfferCreateFlags.tfSell : 0) | OfferCreateFlags.tfImmediateOrCancel);
            XahauMarket market = await LoadAsync(ledger, offer);
            XahauOfferQuote quote = market.Quote(offer);
            if (quote.EngineResult != "tesSUCCESS")
                continue;

            EngineCurrency currency = new();
            OfferCrossingResult totals = OfferCreateCrossing.Run(
                market.State.Snapshot, EngineOrders.Of(offer, 0, currency), market.State.Context.Rules.Rules);
            taken += quote.Offers.Count;
            foreach ((XahauAmount shown, XrplAmount total) in new[] { (quote.Spent, totals.Paid), (quote.Received, totals.Received) })
            {
                // Units of the sixteenth digit of the larger of the two balances of the line.
                double unit = Math.Pow(10, Math.Floor(Math.Log10(double.Parse(start, CultureInfo.InvariantCulture) + 10)) - 15);
                double difference = Math.Abs(
                    double.Parse(shown.Value, NumberStyles.Float, CultureInfo.InvariantCulture)
                    - double.Parse(total.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture)) / unit;
                worst = Math.Max(worst, difference / Math.Max(1, quote.Offers.Count));
            }
        }

        Assert.IsTrue(taken > 300, "The cases take offers.");
        Assert.IsTrue(worst <= 1, $"The most is {worst} units for each offer taken, of {taken}.");
    }

    // ----- a failure that the node may find too large -----

    [TestMethod]
    [DataRow("tecUNFUNDED_PAYMENT")]
    [DataRow("tecPATH_PARTIAL")]
    public async Task TestUAFailureThatChangesLittleIsAnsweredOverManyLoadedOffers(string code)
    {
        ScriptedLedger ledger = Bridge(300);
        ledger.Account(Other);
        ledger.Line(Other, Gateway);
        Payment through = Through("1", "1000");
        Payment failing = code == "tecUNFUNDED_PAYMENT" ? Pay(Drops(200_000_000)) : Through("300", "0.5");
        XahauMarket market = await XahauMarket.LoadAsync(
            ledger.Client(), new XahauTransaction[] { through, failing }, new XahauMarketOptions { BookDepth = 400 });
        Assert.AreEqual(600, market.State.Snapshot.Offers.Count);

        XahauPaymentQuote quote = market.Quote(failing);

        Assert.AreEqual(code, quote.EngineResult);
        Assert.AreEqual(1, quote.After.Applied.Count);
    }

    // The node has removed what it found unfunded before it looks at the reserve, which the quote does not see.
    [TestMethod]
    public async Task TestUNoReserveOverManyLoadedOffersIsNotQuoted()
    {
        ScriptedLedger ledger = Bridge(300);
        ledger.Account(Other, 1_000_001, owners: 2);
        ledger.Line(Other, Gateway, "10");
        OfferCreate loads = Offer(InUsd("1"), InEur("1"));
        OfferCreate refused = Offer(InEur("1"), InUsd("1"), account: Other);
        XahauMarket market = await XahauMarket.LoadAsync(
            ledger.Client(), new[] { loads, refused }, new XahauMarketOptions { BookDepth = 400 });
        Assert.AreEqual(600, market.State.Snapshot.Offers.Count);

        Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => market.Quote(refused));
    }

    // Less than DeliverMin: the node has made the whole run before it says so, and counts it.
    [TestMethod]
    [DataRow(200, false)]
    [DataRow(250, true)]
    public async Task TestUADeliveryBelowTheMinimumCountsItsRun(int offers, bool tooLarge)
    {
        ScriptedLedger ledger = Bridge(offers);
        ledger.Account(Other);
        ledger.Line(Other, Gateway);
        Payment payment = Through((offers + 1).ToString(CultureInfo.InvariantCulture), "1000") with
        {
            DeliverMin = InUsd((offers + 1).ToString(CultureInfo.InvariantCulture)),
            TypeFlags = PaymentFlags.tfPartialPayment,
        };
        XahauMarket market = await XahauMarket.LoadAsync(
            ledger.Client(), new[] { payment }, new XahauMarketOptions { BookDepth = 400 });

        if (tooLarge)
            Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => market.Quote(payment));
        else
            Assert.AreEqual("tecPATH_PARTIAL", market.Quote(payment).EngineResult);
    }

    // ----- the bytes of the metadata -----

    // Notes on an object are written with it: up to 32 of 512 bytes each.
    [TestMethod]
    public async Task TestURemarksOfTheOffersAndLinesCountTowardsTheBytes()
    {
        ScriptedLedger ledger = Market(offers: 60, takerDrops: 1_000_000_000);
        OfferCreate offer = Buy("60");
        XahauMarketOptions options = new() { BookDepth = 100 };
        Assert.AreEqual(
            "tesSUCCESS", (await XahauMarket.LoadAsync(ledger.Client(), new[] { offer }, options)).Quote(offer).EngineResult);

        JsonArray remarks = new(Enumerable.Range(0, 32).Select(number => (JsonNode)new JsonObject
        {
            ["Remark"] = new JsonObject
            {
                ["RemarkName"] = number.ToString("X2", CultureInfo.InvariantCulture) + new string('A', 510),
                ["RemarkValue"] = new string('B', 512),
            },
        }).ToArray());
        foreach (JsonObject entry in ledger.Book(XahauIssue.Native, UsdIssue))
            entry["Remarks"] = remarks.DeepClone();
        XahauMarket market = await XahauMarket.LoadAsync(ledger.Client(), new[] { offer }, options);

        Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => market.Quote(offer));
    }

    [TestMethod]
    public void TestUTheBytesOfARunAreBounded()
    {
        TouchedCount count = new(Offers: 2, Accounts: 3, LinesChanged: 4, LinesMadeOrDeleted: 5);

        Assert.AreEqual(2 * 2_130L + 5 * 2_100L + 4 * 500L + 12_000 + 777, QuoteMapping.ByteBound(count, read: 777));
        Assert.IsFalse(QuoteMapping.HasTooManyBytes(918_744));
        Assert.IsTrue(QuoteMapping.HasTooManyBytes(918_745));
    }

    // Offers of many owners: below the bound on objects, and too many bytes with a page of a directory for each.
    [TestMethod]
    [DataRow(200, false)]
    [DataRow(320, true)]
    public async Task TestUTheBytesOfManyOwnersAreTooLargeBeforeTheirObjects(int owners, bool tooLarge)
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker, 1_000_000_000);
        for (int i = 0; i < owners; i++)
        {
            byte[] id = new byte[20];
            id[0] = 9;
            id[18] = (byte)(i >> 8);
            id[19] = (byte)i;
            string owner = Xrpl.AddressCodec.XrplCodec.EncodeAccountID(id);
            ledger.Account(owner, owners: 2);
            ledger.Line(owner, Gateway, "10");
            ledger.Offer(owner, 100, Drops(1_000_000), InUsd("1"));
        }
        OfferCreate offer = Buy(owners.ToString(CultureInfo.InvariantCulture));
        XahauMarket market = await XahauMarket.LoadAsync(
            ledger.Client(), new[] { offer }, new XahauMarketOptions { BookDepth = 400 });

        if (tooLarge)
            Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => market.Quote(offer));
        else
            Assert.AreEqual("tesSUCCESS", market.Quote(offer).EngineResult);
    }

    // ----- what was not loaded is not answered -----

    [TestMethod]
    public async Task TestUAnOfferOfABookThatWasNotLoadedIsNotAnswered()
    {
        XahauMarket market = await LoadAsync(Market(), Buy());

        XahauOfferQuote quote = market.Quote(Offer(InEur("1"), Drops(1_000_000)));

        AssertNotLoaded(quote);
    }

    [TestMethod]
    public async Task TestUWhatTheRequestsDidNotReachIsNotAnswered()
    {
        ScriptedLedger ledger = Market();
        XahauMarket market = await XahauMarket.LoadAsync(
            ledger.Client(), new[] { Buy() }, new XahauMarketOptions { MaxRequests = 5 });

        AssertNotLoaded(market.Quote(Buy()));
    }

    [TestMethod]
    public async Task TestUAnOfferOfASenderWhoseHooksWereNotLoadedIsNotAnswered()
    {
        ScriptedLedger ledger = Market();
        ledger.Account(Fourth);
        XahauMarket market = await LoadAsync(ledger, Buy());

        AssertNotLoaded(market.Quote(Offer(InUsd("1"), Drops(1_000_000), account: Fourth)));
    }

    [TestMethod]
    public async Task TestUAnUnknownDefinitionOfAHookIsNotAnswered()
    {
        ScriptedLedger ledger = Market();
        string hash = new('B', 64);
        ledger.Hook(Taker, hash);
        XahauMarket market = await LoadAsync(ledger, Buy());
        Assert.AreEqual("tesSUCCESS", market.Quote(Buy()).EngineResult);

        // The same market as if the definition had not been read.
        Dictionary<MarketNeed, Models.Ledger.XahauLedgerEntry> entries = market.State.Entries
            .Where(pair => pair.Key != MarketNeed.HookDefinition(hash))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        MarketState without = new(market.State.Context, entries, market.State.Books, Array.Empty<MarketNeed>());
        XahauMarket partial = new(market.Base, market.Rules, Array.Empty<XahauTransaction>(), Client.XahauNetwork.Testnet, without);

        AssertNotLoaded(partial.Quote(Buy()));
    }

    [TestMethod]
    public async Task TestUAStateTheEngineCannotCarryOnIsNotQuoted()
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Account(Taker, owners: 2);
        // An offer that has the number that the new one would take.
        ledger.Offer(Taker, 5, Drops(1_000_000), InEur("1"));
        OfferCreate offer = Buy("1", 500_000);
        XahauMarket held = await XahauMarket.LoadAsync(
            ledger.Client(), new XahauTransaction[] { Offer(InEur("1"), Drops(1)), offer });

        Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => held.Quote(offer));
    }

    [TestMethod]
    public void TestUACodeThatIsNoForecastIsRefused()
    {
        foreach (string code in new[] { "tecINTERNAL", "tefEXCEPTION", "tefINTERNAL", "telFAILED_PROCESSING" })
            Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => EngineCodes.Of(code), code);
    }

    /// <summary>A taker with EUR, and USD and EUR against XAH: <paramref name="offers"/> offers in each of the two books.</summary>
    private static ScriptedLedger Bridge(int offers)
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker);
        ledger.Line(Taker, Gateway, "1000", "EUR");
        ledger.Account(Maker, owners: (uint)offers + 1);
        ledger.Line(Maker, Gateway, "1000");
        ledger.Account(Fourth, 1_000_000_000, owners: (uint)offers + 1);
        ledger.Line(Fourth, Gateway, "0", "EUR");
        for (uint i = 0; i < offers; i++)
        {
            ledger.Offer(Maker, 100 + i, Drops(1_000_000), InUsd("1"));
            ledger.Offer(Fourth, 100 + i, InEur("1"), Drops(1_000_000));
        }
        return ledger;
    }

    /// <summary>EUR to USD through the bridge of <see cref="Bridge"/>, to another account.</summary>
    private static Payment Through(string usd, string eur)
        => Pay(InUsd(usd), InEur(eur), paths: new[] { XahauPathStep.Create(null, "XAH", null) });

    /// <summary>EUR against XAH against USD, with one of the two offers the sender's own.</summary>
    private static ScriptedLedger OwnOnTheBridge(bool ownIsSecond, out string own)
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker, owners: 4);
        ledger.Line(Taker, Gateway, "100", "EUR");
        ledger.Line(Taker, Gateway, "100");
        ledger.Account(Maker, 1_000_000_000, owners: 4);
        ledger.Line(Maker, Gateway, "1000");
        ledger.Line(Maker, Gateway, "0", "EUR");
        string first = ledger.Offer(ownIsSecond ? Maker : Taker, 3, InEur("100"), Drops(100_000_000));
        string second = ledger.Offer(ownIsSecond ? Taker : Maker, 4, Drops(100_000_000), InUsd("100"));
        own = ownIsSecond ? second : first;
        return ledger;
    }

    private static void AssertRefused(XahauQuote quote, string code)
    {
        Assert.AreEqual(code, quote.EngineResult);
        Assert.AreEqual(false, quote.IsApplied);
        Assert.IsNull(quote.Spent);
        Assert.IsNull(quote.Received);
        Assert.AreEqual(0, quote.Offers.Count);
        Assert.AreEqual(0, quote.Accounts.Count);
        Assert.AreEqual(0, quote.Lines.Count);
        Assert.AreEqual(0, quote.Reservations.Count);
    }

    private static void AssertNotLoaded(XahauQuote quote)
    {
        Assert.IsNull(quote.EngineResult);
        Assert.IsNull(quote.IsApplied);
        Assert.IsNull(quote.Spent);
        Assert.AreEqual(XahauReservationKind.NotEnoughLoaded, quote.Reservations.Single().Kind);
        Assert.AreEqual(0, quote.Offers.Count);
        Assert.AreEqual(0, quote.Accounts.Count);
        Assert.AreEqual(0, quote.Lines.Count);
        Assert.ThrowsExactly<XahauQuoteNotExactException>(() => quote.RequireExact());
        Assert.ThrowsExactly<InvalidOperationException>(() => quote.After);
    }
}
