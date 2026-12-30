using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Engine;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Utils;

using static Xahau.Engine.Tests.QuoteWorld;
using static Xahau.Engine.Tests.TraceWorld;

namespace Xahau.Engine.Tests;

/// <summary>What a payment would do.</summary>
[TestClass]
public class TestUPaymentQuote
{
    private const uint RequireDestTag = 0x00020000;
    private const uint DepositAuth = 0x01000000;
    private const uint DefaultRipple = 0x00800000;

    [TestMethod]
    public async Task TestUXahToAnAccount()
    {
        XahauPaymentQuote quote = await QuoteAsync(Accounts(), Pay(Drops(3_000_000)));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(Drops(3_000_000), quote.Spent);
        Assert.AreEqual(Drops(3_000_000), quote.Received);
        Assert.AreEqual(true, quote.IsDeliveredInFull);
        Assert.AreEqual(Drops(96_999_990), AccountOf(quote, Taker).Balance);
        Assert.AreEqual(Drops(103_000_000), AccountOf(quote, Other).Balance);
        Assert.AreEqual(5u, AccountOf(quote, Other).Sequence);
        Assert.AreEqual(0, quote.Lines.Count);
        Assert.AreEqual(0, quote.Offers.Count);
    }

    [TestMethod]
    public async Task TestUXahThatMakesAnAccount()
    {
        ScriptedLedger ledger = Accounts(destination: false);
        ledger.Enabled.Add(AmendmentClasses.Named("XahauGenesis").Id);

        XahauPaymentQuote quote = await QuoteAsync(ledger, Pay(Drops(1_000_000)));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        XahauQuotedAccount made = AccountOf(quote, Other);
        Assert.IsTrue(made.IsNew);
        Assert.AreEqual(Drops(0), made.BalanceBefore);
        Assert.AreEqual(Drops(1_000_000), made.Balance);
        Assert.AreEqual(ScriptedLedger.CloseTime, made.Sequence);
        Assert.AreEqual(0u, made.OwnerCount);
    }

    [TestMethod]
    public async Task TestUOneDropBelowTheReserveMakesNoAccount()
    {
        XahauPaymentQuote quote = await QuoteAsync(Accounts(destination: false), Pay(Drops(999_999)));

        Assert.AreEqual("tecNO_DST_INSUF_NATIVE", quote.EngineResult);
        Assert.AreEqual(Taker, quote.Accounts.Single().Account);
    }

    // The balance before the fee has to be the amount and the larger of the reserve and the fee (Payment.cpp:556-575).
    [TestMethod]
    [DataRow(98_800_000L, 10L, "tesSUCCESS")]
    [DataRow(98_800_001L, 10L, "tecUNFUNDED_PAYMENT")]
    [DataRow(98_000_000L, 2_000_000L, "tesSUCCESS")]
    [DataRow(98_000_001L, 2_000_000L, "tecUNFUNDED_PAYMENT")]
    public async Task TestUTheEdgeOfAnUnfundedPayment(long drops, long fee, string code)
        => Assert.AreEqual(code, (await QuoteAsync(Accounts(), Pay(Drops(drops), fee: fee))).EngineResult);

    [TestMethod]
    public async Task TestUATokenToAnAccountThatIsNotThere()
    {
        ScriptedLedger ledger = Tokens();
        ledger.Remove(LedgerIds.AccountRoot(Other));

        Assert.AreEqual("tecNO_DST", (await QuoteAsync(ledger, Pay(InUsd("1")))).EngineResult);
    }

    [TestMethod]
    public async Task TestUADestinationThatRequiresATag()
    {
        ScriptedLedger ledger = Accounts();
        ledger.Account(Other, flags: RequireDestTag);

        Assert.AreEqual("tecDST_TAG_NEEDED", (await QuoteAsync(ledger, Pay(Drops(1)))).EngineResult);
        Assert.AreEqual(
            "tesSUCCESS", (await QuoteAsync(ledger, Pay(Drops(1)) with { DestinationTag = 7 })).EngineResult);
    }

    [TestMethod]
    public async Task TestUDepositAuthorization()
    {
        ScriptedLedger ledger = Accounts();
        ledger.Account(Other, flags: DepositAuth);
        Assert.AreEqual("tecNO_PERMISSION", (await QuoteAsync(ledger, Pay(Drops(1_000_000)))).EngineResult);

        ledger.Preauth(Other, Taker);
        Assert.AreEqual("tesSUCCESS", (await QuoteAsync(ledger, Pay(Drops(1_000_000)))).EngineResult);

        // The exception for a destination that has no more than the base reserve.
        ScriptedLedger poor = Accounts();
        poor.Account(Other, drops: 1_000_000, flags: DepositAuth);
        Assert.AreEqual("tesSUCCESS", (await QuoteAsync(poor, Pay(Drops(1_000_000)))).EngineResult);
    }

    [TestMethod]
    public async Task TestUATokenThroughItsIssuerWithAFee()
    {
        XahauPaymentQuote quote = await QuoteAsync(Tokens(1_010_000_000), Pay(InUsd("100"), InUsd("101")));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(InUsd("101"), quote.Spent);
        Assert.AreEqual(InUsd("100"), quote.Received);
        Assert.AreEqual(true, quote.IsDeliveredInFull);
        Assert.AreEqual(InUsd("99"), LineOf(quote, Taker).Balance);
        Assert.AreEqual(InUsd("100"), LineOf(quote, Other).Balance);
    }

    [TestMethod]
    public async Task TestUASendMaxOneUnitTooSmall()
    {
        XahauPaymentQuote quote = await QuoteAsync(Tokens(1_010_000_000), Pay(InUsd("100"), InUsd("100.9999999999999")));

        Assert.AreEqual("tecPATH_PARTIAL", quote.EngineResult);
        Assert.IsNull(quote.Spent);
        Assert.IsNull(quote.IsDeliveredInFull);
        Assert.AreEqual(0, quote.Lines.Count);
    }

    [TestMethod]
    public async Task TestUAPaymentThroughABook()
    {
        ScriptedLedger ledger = Market(offers: 2);
        ledger.Account(Other);
        ledger.Line(Other, Gateway);

        XahauPaymentQuote quote = await QuoteAsync(ledger, Pay(InUsd("2"), Drops(2_000_000)));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(Drops(2_000_000), quote.Spent);
        Assert.AreEqual(InUsd("2"), quote.Received);
        Assert.AreEqual(2, quote.Offers.Count);
        Assert.IsTrue(quote.Offers.All(offer => offer.Change == XahauOfferChange.Taken));
    }

    [TestMethod]
    [DataRow("1", "tesSUCCESS")]
    [DataRow("1.5", "tecPATH_PARTIAL")]
    public async Task TestUDeliverMin(string least, string code)
    {
        ScriptedLedger ledger = Market(offers: 1);
        ledger.Account(Other);
        ledger.Line(Other, Gateway);

        XahauPaymentQuote quote = await QuoteAsync(
            ledger, Pay(InUsd("2"), Drops(9_000_000), flags: PaymentFlags.tfPartialPayment, deliverMin: InUsd(least)));

        Assert.AreEqual(code, quote.EngineResult);
        if (code == "tesSUCCESS")
            Assert.AreEqual(false, quote.IsDeliveredInFull);
    }

    [TestMethod]
    public async Task TestUAPartialPaymentThatDeliversAHundredth()
    {
        ScriptedLedger ledger = Tokens();
        ledger.Account(Maker, owners: 2);
        ledger.Line(Maker, Gateway, "1000");
        ledger.Offer(Maker, 100, Drops(10_000), InUsd("0.01"));

        XahauPaymentQuote quote = await QuoteAsync(
            ledger, Pay(InUsd("1"), Drops(1_000_000), flags: PaymentFlags.tfPartialPayment));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(InUsd("0.01"), quote.Received);
        Assert.AreEqual(Drops(10_000), quote.Spent);
        Assert.AreEqual(false, quote.IsDeliveredInFull);
        _ = quote.RequireSuccess();
    }

    [TestMethod]
    public async Task TestULimitQualityLeavesOffersThatAreTooDear()
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Account(Other);
        ledger.Line(Other, Gateway);
        ledger.Account(Maker, owners: 3);
        ledger.Line(Maker, Gateway, "1000");
        ledger.Offer(Maker, 100, Drops(1_000_000), InUsd("1"));
        ledger.Offer(Maker, 101, Drops(3_000_000), InUsd("1"));

        XahauPaymentQuote quote = await QuoteAsync(
            ledger,
            Pay(InUsd("2"), Drops(4_000_000), flags: PaymentFlags.tfPartialPayment | PaymentFlags.tfLimitQuality));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(InUsd("1"), quote.Received);
        Assert.AreEqual(Drops(1_000_000), quote.Spent);
    }

    [TestMethod]
    public async Task TestUNoRippleDirectWithoutAPathIsNotApplied()
    {
        XahauPaymentQuote quote = await QuoteAsync(
            Tokens(), Pay(InUsd("1"), InUsd("1"), flags: PaymentFlags.tfNoRippleDirect));

        Assert.AreEqual("temRIPPLE_EMPTY", quote.EngineResult);
        Assert.AreEqual(false, quote.IsApplied);
        Assert.AreEqual(0, quote.Accounts.Count);
    }

    [TestMethod]
    public async Task TestUSixPathsOfEightSteps()
    {
        ScriptedLedger ledger = Accounts();
        List<IReadOnlyList<XahauPathStep>> paths = new();
        for (byte path = 0; path < 6; path++)
        {
            string before = Taker;
            List<XahauPathStep> steps = new();
            for (byte step = 0; step < 8; step++)
            {
                byte[] id = new byte[20];
                id[0] = (byte)(path + 1);
                id[19] = (byte)(step + 1);
                string hop = Xrpl.AddressCodec.XrplCodec.EncodeAccountID(id);
                ledger.Account(hop);
                ledger.Line(hop, before);
                steps.Add(XahauPathStep.Create(hop, null, null));
                before = hop;
            }
            ledger.Line(Other, before, holderLimit: "1");
            paths.Add(steps);
        }

        XahauPaymentQuote quote = await QuoteAsync(
            ledger, Pay(InUsd("6", Other), InUsd("6", Taker), paths: paths.ToArray()));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(54, quote.Lines.Count);
        // What left the sender is the sum over the six lines to the first steps.
        Assert.AreEqual(InUsd("6", Taker), quote.Spent);
        Assert.AreEqual(InUsd("6", Other), quote.Received);
    }

    // Two lines of the sender change, by 1e15 and by 0.9 of its own USD: the sum has 17 digits and is cut to 16, not
    // rounded.
    [TestMethod]
    public async Task TestUWhatIsSpentOverSeveralLinesIsSummedExactlyAndCutOnce()
    {
        ScriptedLedger ledger = Accounts();
        List<IReadOnlyList<XahauPathStep>> paths = new();
        foreach ((string hop, string limit) in new[] { (Maker, "1000000000000000"), (Fourth, "0.9") })
        {
            ledger.Account(hop);
            ledger.Line(hop, Taker, holderLimit: "9000000000000000");
            ledger.Line(Other, hop, holderLimit: limit);
            paths.Add(new[] { XahauPathStep.Create(hop, null, null) });
        }

        XahauPaymentQuote quote = await QuoteAsync(
            ledger,
            Pay(
                InUsd("2000000000000000", Other), InUsd("3000000000000000", Taker), flags: PaymentFlags.tfPartialPayment,
                paths: paths.ToArray()));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(InUsd("-0.9", Fourth), LineOf(quote, Taker, Fourth).Balance);
        Assert.AreEqual(InUsd("1000000000000000", Taker), quote.Spent);
    }

    // A payment to oneself through the issuer: one line goes out and comes back, whichever of the two the Amount names.
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TestUAPaymentToOneselfThroughTheIssuerSpendsWhatItPays(bool ofOwnIssue)
    {
        ScriptedLedger ledger = Accounts();
        ledger.Line(Taker, Gateway, "100");

        XahauPaymentQuote quote = await QuoteAsync(
            ledger,
            Pay(
                InUsd("100", ofOwnIssue ? Taker : Gateway), InUsd("100"), destination: Taker,
                paths: new[] { XahauPathStep.Create(Gateway, null, null) }));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(InUsd("100"), quote.Spent);
        Assert.AreEqual(InUsd("100", ofOwnIssue ? Taker : Gateway), quote.Received);
    }

    // The sender's own offer is the best of the book: the exchange is what is spent and received, not what is left of it
    // in the balances.
    [TestMethod]
    public async Task TestUAPaymentThatTakesTheSendersOwnOfferSpendsWhatItExchanges()
    {
        ScriptedLedger ledger = Accounts();
        ledger.Account(Taker, owners: 4);
        ledger.Line(Taker, Gateway, "100");
        ledger.Line(Taker, Gateway, "100", "EUR");
        ledger.Line(Other, Gateway, currency: "EUR");
        string own = ledger.Offer(Taker, 3, InUsd("100"), InEur("100"));

        XahauPaymentQuote quote = await QuoteAsync(ledger, Pay(InEur("50"), InUsd("50")));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(InUsd("50"), quote.Spent);
        Assert.AreEqual(InEur("50"), quote.Received);
        XahauQuotedOffer taken = quote.Offers.Single(offer => offer.OfferId == own);
        Assert.AreEqual(InUsd("50"), taken.Received);
        Assert.AreEqual(InEur("50"), taken.Paid);
        // The balances show the net.
        Assert.AreEqual(0, quote.Lines.Count(line => line.Account == Taker && line.Currency == "USD" || line.Peer == Taker && line.Currency == "USD"));
        Assert.AreEqual(InEur("50"), LineOf(quote, Taker, currency: "EUR").Balance);
    }

    [TestMethod]
    public async Task TestUALineThatGoesBackToNothingIsDeleted()
    {
        ScriptedLedger ledger = Accounts();
        ledger.Account(Taker, flags: DefaultRipple);
        ledger.Account(Gateway, flags: DefaultRipple);
        string index = ledger.Line(Taker, Gateway, "10", holderLimit: "0");
        Payment payment = Pay(InUsd("10"), destination: Gateway);

        XahauPaymentQuote quote = (await LoadAsync(ledger, payment)).Quote(payment);

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        XahauQuotedLine line = LineOf(quote, Taker);
        Assert.AreEqual(InUsd("10"), line.BalanceBefore);
        Assert.IsNull(line.Balance);
        Assert.AreEqual(0u, AccountOf(quote, Taker).OwnerCount);
        Assert.AreEqual(InUsd("0"), quote.After.BalanceOf(Taker, UsdIssue));
        Assert.IsFalse(quote.After.State.Snapshot.TrustLines.Any(), index);
    }

    [TestMethod]
    public async Task TestUTheTokenXrpAsAStep()
    {
        XahauAmount xrp = XahauAmount.Issued("XRP", Gateway, "10");
        ScriptedLedger ledger = Tokens();
        ledger.Line(Other, Gateway, currency: "EUR");
        ledger.Account(Maker, owners: 3);
        ledger.Line(Maker, Gateway, "100", "XRP");
        ledger.Line(Maker, Gateway, "0");
        ledger.Offer(Maker, 100, InUsd("10"), xrp);
        ledger.Account(Fourth, owners: 3);
        ledger.Line(Fourth, Gateway, "100", "EUR");
        ledger.Line(Fourth, Gateway, "0", "XRP");
        ledger.Offer(Fourth, 100, xrp, InEur("10"));

        XahauPaymentQuote quote = await QuoteAsync(
            ledger,
            Pay(InEur("10"), InUsd("10"), paths: new[] { XahauPathStep.Create(null, "XRP", Gateway) }));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(InUsd("10"), quote.Spent);
        Assert.AreEqual(InEur("10"), quote.Received);
        Assert.AreEqual(2, quote.Offers.Count);
    }

    [TestMethod]
    public async Task TestUAPaymentToOneselfInTwoAssets()
    {
        ScriptedLedger ledger = Market(offers: 2);
        ledger.Line(Taker, Gateway);

        XahauPaymentQuote quote = await QuoteAsync(ledger, Pay(InUsd("2"), Drops(2_000_000), destination: Taker));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(Drops(2_000_000), quote.Spent);
        Assert.AreEqual(InUsd("2"), quote.Received);
    }

    // Paid with any of its own USD for USD of one issuer: the balances of the sender in USD show the difference of what
    // left and what came in, so Spent is the engine's total.
    [TestMethod]
    public async Task TestUAPaymentToOneselfInOneAsset()
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Fourth);
        ledger.Account(Taker);
        ledger.Line(Taker, Fourth, "100");
        ledger.Line(Taker, Gateway);
        ledger.Account(Maker, owners: 2);
        ledger.Line(Maker, Fourth);
        // Buys the USD of the fourth at 2 XAH each.
        ledger.Offer(Maker, 100, InUsd("10", Fourth), Drops(20_000_000));
        ledger.Account(Other, owners: 2);
        ledger.Line(Other, Gateway, "100");
        // Sells USD of the gateway at 1 XAH each.
        ledger.Offer(Other, 100, Drops(20_000_000), InUsd("20"));

        XahauPaymentQuote quote = await QuoteAsync(
            ledger,
            Pay(
                InUsd("10"), InUsd("5", Taker), destination: Taker,
                paths: new[]
                {
                    XahauPathStep.Create(Fourth, null, null), XahauPathStep.Create(null, "XAH", null),
                    XahauPathStep.Create(null, "USD", Gateway),
                }));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(InUsd("5", Taker), quote.Spent);
        Assert.AreEqual(InUsd("10"), quote.Received);
        Assert.AreEqual(InUsd("10"), LineOf(quote, Taker).Balance);
        Assert.AreEqual(InUsd("95", Fourth), LineOf(quote, Taker, Fourth).Balance);
    }

    // ----- what was not loaded is not answered -----

    [TestMethod]
    public async Task TestUAnUnknownPreauthorizationIsNotAnswered()
    {
        ScriptedLedger ledger = Accounts();
        ledger.Account(Other, flags: DepositAuth);
        ledger.Account(Fourth);
        Payment quoted = Pay(Drops(2_000_000), account: Fourth);
        XahauMarket market = await LoadAsync(ledger, Pay(Drops(1)), Pay(Drops(1), account: Fourth, destination: Gateway));

        XahauPaymentQuote quote = market.Quote(quoted);

        Assert.IsNull(quote.EngineResult);
        Assert.AreEqual(XahauReservationKind.NotEnoughLoaded, quote.Reservations.Single().Kind);
    }

    [TestMethod]
    public async Task TestUAnUnknownHookOfTheDestinationIsNotAnswered()
    {
        ScriptedLedger ledger = Market();
        XahauMarket market = await LoadAsync(ledger, Buy());

        XahauPaymentQuote quote = market.Quote(Pay(Drops(1), destination: Maker));

        Assert.IsNull(quote.EngineResult);
    }

    /// <summary>The sender and, unless it is not to be there, the destination, with 100 XAH each.</summary>
    private static ScriptedLedger Accounts(bool destination = true)
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker);
        if (destination)
            ledger.Account(Other);
        return ledger;
    }

    /// <summary>A sender with 200 USD and a destination with a line for them.</summary>
    private static ScriptedLedger Tokens(uint transferRate = 0)
    {
        ScriptedLedger ledger = Accounts();
        ledger.Account(Gateway, transferRate: transferRate);
        ledger.Line(Taker, Gateway, "200");
        ledger.Line(Other, Gateway);
        return ledger;
    }
}
