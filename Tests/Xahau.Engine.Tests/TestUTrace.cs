using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Amounts;

using static Xahau.Engine.Tests.TraceWorld;

namespace Xahau.Engine.Tests;

/// <summary>What a result rested on: what was asked for and not known, and whose XAH or owner count decided something.</summary>
[TestClass]
public class TestUTrace
{
    [TestMethod]
    public void TestUWithoutARecorder_NoBalancesAndNoCounts()
    {
        OfferCrossingResult offer = OfferCreateCrossing.Run(Market(), BuyUsd(), Rules);
        PaymentFlowResult payment = PaymentFlow.Run(Market(), Payment(Taker, Maker, Xah(5_000_000)), Rules);

        Assert.IsNull(offer.FinalBalances);
        Assert.IsNull(offer.Touched);
        Assert.IsNull(payment.FinalBalances);
        Assert.IsNull(payment.Touched);
    }

    // The sender's USD of the gateway becomes USD of the maker in the hands of a third account.
    [TestMethod]
    public void TestUAnUnknownMiddleLine_IsNamed_AndProvenAbsentIsTheNodesCode()
    {
        DexSnapshot known = ThreeHops(middle: true, new DexKnowledge());
        DexSnapshot unknown = ThreeHops(middle: false, new DexKnowledge());
        DexSnapshot absent = ThreeHops(middle: false, new DexKnowledge(absentLines: new[] { LineKey.Of(Gateway, Maker, UsdCode) }));

        DexTrace whole = new DexTrace();
        Assert.AreEqual("tesSUCCESS", Run(known, whole).EngineResult);
        CollectionAssert.AreEqual(Array.Empty<string>(), Needs(whole));

        DexTrace missing = new DexTrace();
        Assert.AreEqual("tecPATH_DRY", Run(unknown, missing).EngineResult);
        CollectionAssert.AreEqual(new[] { LineNeed(Gateway, Maker, UsdCode) }, Needs(missing));

        DexTrace proven = new DexTrace();
        Assert.AreEqual("tecPATH_DRY", Run(absent, proven).EngineResult);
        CollectionAssert.AreEqual(Array.Empty<string>(), Needs(proven));
    }

    [TestMethod]
    public void TestUAnUnknownIssuer_InPreclaim()
    {
        OfferCreateCrossing.Order order = Order(Taker, Amount(Usd(Fourth), "10"), Xah(10_000_000));

        DexTrace missing = new DexTrace();
        Assert.AreEqual("tecNO_ISSUER", OfferCreateCrossing.Run(Market(), order, Rules, missing).EngineResult);
        CollectionAssert.AreEqual(new[] { "account " + Fourth }, Needs(missing));
        Assert.IsTrue(missing.RefusedInPreclaim);

        DexTrace proven = new DexTrace();
        DexSnapshot absent = Market(new DexKnowledge(absentAccounts: new[] { Fourth }));
        Assert.AreEqual("tecNO_ISSUER", OfferCreateCrossing.Run(absent, order, Rules, proven).EngineResult);
        CollectionAssert.AreEqual(Array.Empty<string>(), Needs(proven));
    }

    [TestMethod]
    [DataRow(5_000_000L, "tesSUCCESS")]
    [DataRow(500L, "tecNO_DST_INSUF_XRP")]
    public void TestUAnUnknownDestination(long drops, string expected)
    {
        PaymentFlow.PaymentOrder payment = Payment(Taker, Fourth, Xah(drops));

        DexTrace missing = new DexTrace();
        Assert.AreEqual(expected, PaymentFlow.Run(Market(), payment, Rules, missing).EngineResult);
        CollectionAssert.AreEqual(new[] { "account " + Fourth }, Needs(missing));

        DexTrace proven = new DexTrace();
        DexSnapshot absent = Market(new DexKnowledge(absentAccounts: new[] { Fourth }));
        Assert.AreEqual(expected, PaymentFlow.Run(absent, payment, Rules, proven).EngineResult);
        CollectionAssert.AreEqual(Array.Empty<string>(), Needs(proven));
    }

    [TestMethod]
    public void TestUAnUnknownBook_AndTheEndOfAPartOne()
    {
        DexOffer offer = MakersUsd();

        DexTrace never = new DexTrace();
        DexSnapshot unread = Market(books: Array.Empty<DexBook>(), offers: Array.Empty<DexOffer>());
        OfferCreateCrossing.Run(unread, BuyUsd(), Rules, never);
        CollectionAssert.AreEqual(new[] { $"Book XRP/ {UsdCode}/{Gateway}" }, Needs(never));

        DexTrace past = new DexTrace();
        DexSnapshot part = Market(offers: new[] { offer }, partial: new[] { Book(Native, Usd()) });
        OfferCreateCrossing.Run(part, Order(Taker, Amount(Usd(), "20"), Xah(20_000_000)), Rules, past);
        CollectionAssert.AreEqual(new[] { $"EndOfBook XRP/ {UsdCode}/{Gateway}" }, Needs(past));

        DexTrace whole = new DexTrace();
        OfferCreateCrossing.Run(Market(offers: new[] { offer }), Order(Taker, Amount(Usd(), "20"), Xah(20_000_000)), Rules, whole);
        CollectionAssert.AreEqual(Array.Empty<string>(), Needs(whole));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TestUTheOfferToCancel(bool byId)
    {
        string own = Xahau.Utils.LedgerIds.Offer(Taker, 3);
        OfferCreateCrossing.Order order = Order(
            Taker,
            Amount(Usd(), "1"),
            Xah(100),
            offerSequence: byId ? null : 3,
            offerId: byId ? own.ToLowerInvariant() : null);

        DexTrace missing = new DexTrace();
        OfferCreateCrossing.Run(Market(), order, Rules, missing);
        CollectionAssert.AreEqual(new[] { "offer " + own }, Needs(missing));

        DexTrace proven = new DexTrace();
        OfferCreateCrossing.Run(Market(new DexKnowledge(absentOffers: new[] { own })), order, Rules, proven);
        CollectionAssert.AreEqual(Array.Empty<string>(), Needs(proven));

        DexTrace loaded = new DexTrace();
        DexOffer resting = TraceWorld.Offer(Taker, 3, Amount(Usd(), "100"), Xah(1_000_000));
        OfferCreateCrossing.Run(Market(offers: new[] { MakersUsd(), resting }), order, Rules, loaded);
        CollectionAssert.AreEqual(Array.Empty<string>(), Needs(loaded));
    }

    // The id is looked up in preclaim, which may refuse for another reason afterwards: nothing runs then, and only
    // that lookup can say the id was not known.
    [TestMethod]
    public void TestUTheOfferIdOfPreclaim_IsAskedForByPreclaimItself()
    {
        string own = Xahau.Utils.LedgerIds.Offer(Taker, 3);
        OfferCreateCrossing.Order order = new OfferCreateCrossing.Order
        {
            Account = Taker,
            TakerPays = Amount(Usd(), "1"),
            TakerGets = Xah(100),
            Fee = 10,
            Sequence = 5,
            OfferId = own,
            Expiration = 1,
        };
        DexTrace trace = new DexTrace();

        Assert.AreEqual("tecEXPIRED", OfferCreateCrossing.Run(Market(), order, Rules, trace).EngineResult);
        Assert.IsTrue(trace.RefusedInPreclaim);
        CollectionAssert.AreEqual(new[] { "offer " + own }, Needs(trace));

        // Something that is no offer is there, and nothing is asked.
        order.OfferIdIsForeign = true;
        DexTrace foreign = new DexTrace();
        Assert.AreEqual("tecNO_PERMISSION", OfferCreateCrossing.Run(Market(), order, Rules, foreign).EngineResult);
        CollectionAssert.AreEqual(Array.Empty<string>(), Needs(foreign));
    }

    // The sender sells XAH and places the rest: preclaim asks what he has, the engine again after the fee.
    [TestMethod]
    public void TestUNativeReads_OfASellerOfXah()
    {
        DexTrace trace = new DexTrace();
        OfferCrossingResult result = OfferCreateCrossing.Run(Market(), Order(Taker, Amount(Usd(), "20"), Xah(20_000_000)), Rules, trace);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.IsNotNull(result.PlacedTakerGets);
        Assert.AreEqual("Preclaim,Apply", Reads(trace, Taker));
        // The maker is paid XAH and sells a token: nothing of hers in XAH decides anything.
        Assert.AreEqual(string.Empty, Reads(trace, Maker));
    }

    // Only the reserve for the rest asks for the sender's XAH.
    [TestMethod]
    public void TestUNativeReads_OfASellerOfATokenWhoPlacesTheRest()
    {
        DexTrace trace = new DexTrace();
        OfferCrossingResult result = OfferCreateCrossing.Run(Market(), SellUsd(), Rules, trace);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.IsNotNull(result.PlacedTakerGets);
        Assert.AreEqual("Apply", Reads(trace, Taker));
        Assert.AreEqual("Apply", Reads(trace, Other));
    }

    [TestMethod]
    public void TestUNativeReads_OfASellerOfATokenImmediateOrCancel()
    {
        DexTrace trace = new DexTrace();
        OfferCrossingResult result = OfferCreateCrossing.Run(Market(), SellUsd(OfferOrderFlags.ImmediateOrCancel), Rules, trace);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(string.Empty, Reads(trace, Taker));
        Assert.AreEqual("Apply", Reads(trace, Other));
    }

    [TestMethod]
    public void TestUNativeReads_OfAPaymentOfXah()
    {
        DexTrace trace = new DexTrace();

        Assert.AreEqual("tesSUCCESS", PaymentFlow.Run(Market(), Payment(Taker, Maker, Xah(5_000_000)), Rules, trace).EngineResult);
        Assert.AreEqual("Apply", Reads(trace, Taker));
        Assert.AreEqual(string.Empty, Reads(trace, Maker));
    }

    // The exception of the deposit authorization: a small payment to a poor account passes it.
    [TestMethod]
    [DataRow(500_000UL, 500_000L, true, "tesSUCCESS", "Apply")]
    [DataRow(500_000UL, 500_000L, true, "tesSUCCESS", "", Taker)]
    [DataRow(5_000_000UL, 500_000L, true, "tecNO_PERMISSION", "Apply")]
    [DataRow(500_000UL, 2_000_000L, true, "tecNO_PERMISSION", "")]
    [DataRow(500_000UL, 500_000L, false, "tesSUCCESS", "")]
    public void TestUNativeReads_OfAPoorDestination(ulong balance, long drops, bool depositAuth, string expected, string reads, string preauthorized = null)
    {
        DexSnapshot snapshot = Snapshot(new[] { Account(Taker), Account(Fourth, balance, depositAuth: depositAuth, preauthorized: preauthorized) });
        DexTrace trace = new DexTrace();

        Assert.AreEqual(expected, PaymentFlow.Run(snapshot, Payment(Taker, Fourth, Xah(drops)), Rules, trace).EngineResult);
        Assert.AreEqual("Apply", Reads(trace, Taker));
        Assert.AreEqual(reads, Reads(trace, Fourth));
        Assert.IsFalse(trace.RefusedInPreclaim);
    }

    // The reserve of one object is 1.2 XAH: five millionths above it, less than the fee of ten.
    [TestMethod]
    public void TestUUnfundedInPreclaim_AndInTheCrossing()
    {
        DexTrace preclaim = new DexTrace();
        OfferCreateCrossing.Order eur = Order(Taker, Amount(Usd(), "10"), Amount(Eur(), "10"));
        Assert.AreEqual("tecUNFUNDED_OFFER", OfferCreateCrossing.Run(Market(), eur, Rules, preclaim).EngineResult);
        Assert.IsTrue(preclaim.RefusedInPreclaim);

        DexTrace crossing = new DexTrace();
        DexSnapshot poor = Snapshot(new[] { Account(Gateway), Account(Taker, 1_200_005) });
        OfferCreateCrossing.Order xah = Order(Taker, Amount(Usd(), "10"), Xah(10_000_000));
        Assert.AreEqual("tecUNFUNDED_OFFER", OfferCreateCrossing.Run(poor, xah, Rules, crossing).EngineResult);
        Assert.IsFalse(crossing.RefusedInPreclaim);
        Assert.AreEqual("Preclaim,Apply", Reads(crossing, Taker));
    }

    [TestMethod]
    public void TestUNoPermissionInPreclaim_AndFromTheDepositAuthorization()
    {
        DexTrace preclaim = new DexTrace();
        OfferCreateCrossing.Order others = Order(Taker, Amount(Usd(), "1"), Xah(100), offerId: MakersUsd().Index);
        Assert.AreEqual("tecNO_PERMISSION", OfferCreateCrossing.Run(Market(), others, Rules, preclaim).EngineResult);
        Assert.IsTrue(preclaim.RefusedInPreclaim);

        DexTrace engine = new DexTrace();
        DexSnapshot closed = Snapshot(new[] { Account(Taker), Account(Fourth, depositAuth: true) });
        Assert.AreEqual("tecNO_PERMISSION", PaymentFlow.Run(closed, Payment(Taker, Fourth, Xah(5_000_000)), Rules, engine).EngineResult);
        Assert.IsFalse(engine.RefusedInPreclaim);
    }

    // One recorder for one quote: an evaluation says what it was, whatever the one before it was.
    [TestMethod]
    public void TestURefusedInPreclaim_IsOfTheLastEvaluation()
    {
        DexTrace trace = new DexTrace();

        PaymentFlow.Run(Market(), Payment(Taker, Fourth, Amount(Usd(), "1")), Rules, trace);
        Assert.IsTrue(trace.RefusedInPreclaim);

        PaymentFlow.Run(Market(), Payment(Taker, Maker, Xah(5_000_000)), Rules, trace);
        Assert.IsFalse(trace.RefusedInPreclaim);

        OfferCreateCrossing.Run(Market(), Order(Taker, Amount(Usd(), "10"), Amount(Eur(), "10")), Rules, trace);
        Assert.IsTrue(trace.RefusedInPreclaim);

        OfferCreateCrossing.Run(Market(), Order(Taker, Xah(1), Xah(1)), Rules, trace);
        Assert.IsFalse(trace.RefusedInPreclaim);
    }

    // An account that was not loaded is not taken for one without a global freeze without saying so: the issuer of a
    // token of which one holder sends and another receives. A holder issues nothing that moved.
    [TestMethod]
    [DataRow(Gateway, true)]
    [DataRow(Maker, false)]
    public void TestUTheFrozenFundsCheck_AsksForAnIssuerItDoesNotHave(string unknown, bool asked)
    {
        DexSnapshot snapshot = Snapshot(
            new[] { Account(Gateway), Account(Taker), Account(Maker) }.Where(a => a.Address != unknown).ToArray(),
            new[] { Line(Taker, Usd(), "10"), Line(Maker, Usd(), "10") });
        DexTrace trace = new DexTrace();
        DexView view = new DexView(new DexWorld(snapshot) { Trace = trace }, Rules);
        view.Send(Taker, Gateway, Amount(Usd(), "1"));
        view.Send(Gateway, Maker, Amount(Usd(), "1"));
        CollectionAssert.AreEqual(Array.Empty<string>(), Needs(trace));

        view.EndsAgainstLedgerChecks();

        CollectionAssert.AreEqual(asked ? new[] { "account " + Gateway } : Array.Empty<string>(), Needs(trace));
    }

    // Without knowledge nothing is proven: whatever is not there is asked for.
    [TestMethod]
    public void TestUASnapshotWithoutKnowledge_ProvesNothing()
    {
        DexSnapshot snapshot = new DexSnapshot
        {
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new[] { Account(Taker), Account(Gateway) },
        };

        DexTrace account = new DexTrace();
        PaymentFlow.Run(snapshot, Payment(Taker, Fourth, Xah(5_000_000)), Rules, account);
        CollectionAssert.AreEqual(new[] { "account " + Fourth }, Needs(account));

        DexTrace line = new DexTrace();
        OfferCreateCrossing.Run(snapshot, Order(Taker, Xah(10), Amount(Usd(), "1")), Rules, line);
        CollectionAssert.AreEqual(new[] { LineNeed(Taker, Gateway, UsdCode) }, Needs(line));

        DexTrace offer = new DexTrace();
        string own = Xahau.Utils.LedgerIds.Offer(Taker, 3);
        OfferCreateCrossing.Run(snapshot, Order(Taker, Amount(Usd(), "1"), Xah(100), offerSequence: 3), Rules, offer);
        CollectionAssert.Contains(Needs(offer), "offer " + own);
    }

    // What a step both takes away and makes is there.
    [TestMethod]
    public void TestUWhatIsRemovedAndMadeInOneStep_IsNotProvenAbsent()
    {
        string index = new string('C', 64);
        LineKey line = LineKey.Of(Taker, Gateway, UsdCode);

        DexKnowledge after = new DexKnowledge().With(new[] { line }, new[] { line }, new[] { index }, index, Array.Empty<string>());

        Assert.IsFalse(after.IsAbsentOffer(index));
        Assert.IsFalse(after.IsAbsent(line));
    }

    [TestMethod]
    public void TestUFinalBalances_AndCounts_OfANewLine()
    {
        DexSnapshot snapshot = Snapshot(
            new[] { Account(Gateway), Account(Maker, owners: 2), Account(Taker) },
            new[] { Line(Maker, Usd(), "100") },
            new[] { MakersUsd() });

        OfferCrossingResult result = OfferCreateCrossing.Run(snapshot, BuyUsd(), Rules, new DexTrace());

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(Xah(100_000_000), Balance(result.FinalBalances, Taker, Native).Before);
        Assert.AreEqual(Xah(89_999_990), Balance(result.FinalBalances, Taker, Native).After);
        Assert.IsNull(Balance(result.FinalBalances, Taker, Usd()).Before);
        Assert.AreEqual("10", Balance(result.FinalBalances, Taker, Usd()).After.ToString().Split(' ').Last());
        Assert.AreEqual(Amount(Usd(), "100"), Balance(result.FinalBalances, Maker, Usd()).Before);
        Assert.AreEqual(Amount(Usd(), "90"), Balance(result.FinalBalances, Maker, Usd()).After);
        Assert.AreEqual(new TouchedCount(Offers: 1, Accounts: 2, LinesChanged: 1, LinesMadeOrDeleted: 1), result.Touched);
    }

    // The sender sells all he holds on a line he set no limit on: the line goes.
    [TestMethod]
    public void TestUADeletedLine_HasNoFinalBalance_AndIsProvenAbsentAfterwards()
    {
        OfferCreateCrossing.Order order = Order(Taker, Xah(10_000_000), Amount(Usd(), "10"));
        DexSnapshot snapshot = Deleting();

        OfferCrossingResult result = OfferCreateCrossing.Run(snapshot, order, Rules, new DexTrace());

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.IsNotNull(Balance(result.FinalBalances, Taker, Usd()).Before);
        Assert.IsNull(Balance(result.FinalBalances, Taker, Usd()).After);
        Assert.AreEqual(1, result.Touched.LinesMadeOrDeleted);

        DexSnapshot after = result.SnapshotAfter;
        Assert.IsTrue(after.Knowledge.IsAbsent(Taker, Gateway, UsdCode));
        Assert.IsTrue(after.Knowledge.IsAbsentOffer(Xahau.Utils.LedgerIds.Offer(Other, 4)));
        Assert.IsFalse(snapshot.Knowledge.IsAbsent(Taker, Gateway, UsdCode), "The knowledge before the transaction is another one.");

        DexTrace second = new DexTrace();
        Assert.AreEqual("tecUNFUNDED_OFFER", OfferCreateCrossing.Run(after, order, Rules, second).EngineResult);
        CollectionAssert.AreEqual(Array.Empty<string>(), Needs(second));
    }

    [TestMethod]
    public void TestUAnOfferTakenOut_IsProvenAbsent()
    {
        DexSnapshot after = Market().WithoutOffer(MakersUsd().Index);

        Assert.IsTrue(after.Knowledge.IsAbsentOffer(MakersUsd().Index));
    }

    // An account that a payment makes is no longer proven absent, whatever was proven before.
    [TestMethod]
    public void TestUAMadeAccount_IsNoLongerAbsent()
    {
        DexSnapshot snapshot = Market(new DexKnowledge(absentAccounts: new[] { Fourth }));

        PaymentFlowResult result = PaymentFlow.Run(snapshot, Payment(Taker, Fourth, Xah(5_000_000)), Rules, new DexTrace());

        Assert.IsFalse(result.SnapshotAfter.Knowledge.IsAbsent(Fourth));
        Assert.IsNull(Balance(result.FinalBalances, Fourth, Native).Before);
        Assert.AreEqual(Xah(5_000_000), Balance(result.FinalBalances, Fourth, Native).After);
    }

    [TestMethod]
    public void TestUARefusedTransaction_HasEmptyBalancesAndCounts()
    {
        OfferCrossingResult offer = OfferCreateCrossing.Run(Market(), Order(Taker, Xah(1), Xah(1)), Rules, new DexTrace());
        PaymentFlowResult payment = PaymentFlow.Run(Market(), Payment(Taker, Maker, Xah(0)), Rules, new DexTrace());

        Assert.AreEqual(0, offer.FinalBalances.Count);
        Assert.AreEqual(new TouchedCount(0, 0, 0, 0), offer.Touched);
        Assert.AreEqual(0, payment.FinalBalances.Count);
        Assert.AreEqual(new TouchedCount(0, 0, 0, 0), payment.Touched);
    }

    private static FinalBalance Balance(IReadOnlyList<FinalBalance> balances, string account, Xrpl.Models.Common.Common.IssuedCurrency asset) =>
        balances.Single(b => b.Account == account && (b.Before ?? b.After).Value.Asset.Currency == asset.Currency);

    /// <summary>The maker sells 10 USD for 10 XAH.</summary>
    internal static DexOffer MakersUsd() => TraceWorld.Offer(Maker, 3, Xah(10_000_000), Amount(Usd(), "10"));

    /// <summary>Another sells 10 XAH for 10 USD.</summary>
    internal static DexOffer OthersXah() => TraceWorld.Offer(Other, 4, Amount(Usd(), "10"), Xah(10_000_000));

    internal static OfferCreateCrossing.Order BuyUsd() => Order(Taker, Amount(Usd(), "10"), Xah(10_000_000));

    /// <summary>The taker sells 20 USD at the price of the other's offer, which takes 10 of them.</summary>
    internal static OfferCreateCrossing.Order SellUsd(OfferOrderFlags flags = 0) => Order(Taker, Xah(20_000_000), Amount(Usd(), "20"), flags);

    /// <summary>The maker holds 100 USD, the other XAH; the taker holds 30 USD in the market that sells them.</summary>
    internal static DexSnapshot Market(
        DexKnowledge knowledge = null,
        IReadOnlyList<DexOffer> offers = null,
        IReadOnlyList<DexBook> books = null,
        IReadOnlyList<DexBook> partial = null)
    {
        offers ??= new[] { MakersUsd(), OthersXah() };
        List<DexTrustLine> lines = new List<DexTrustLine> { Line(Maker, Usd(), "100"), Line(Other, Usd(), "0") };
        lines.Add(Line(Taker, Usd(), "30"));
        return Snapshot(
            new[] { Account(Gateway), Account(Maker, owners: 3), Account(Taker, owners: 3), Account(Other, owners: 3) },
            lines,
            offers,
            books,
            knowledge,
            partial);
    }

    /// <summary>The taker holds exactly the 10 USD that the other's offer takes, on a line with no limit.</summary>
    private static DexSnapshot Deleting() => Snapshot(
        new[] { Account(Gateway), Account(Taker, owners: 3), Account(Other, owners: 3) },
        new[] { Line(Taker, Usd(), "10", "0"), Line(Other, Usd(), "0") },
        new[] { OthersXah() });

    private static DexSnapshot ThreeHops(bool middle, DexKnowledge knowledge)
    {
        List<DexTrustLine> lines = new List<DexTrustLine> { Line(Taker, Usd(), "10"), Line(Other, Usd(Maker), "0") };
        if (middle)
            lines.Add(Line(Maker, Usd(), "0"));

        return Snapshot(
            new[] { Account(Gateway), Account(Maker), Account(Taker), Account(Other) },
            lines,
            knowledge: knowledge);
    }

    private static PaymentFlowResult Run(DexSnapshot snapshot, DexTrace trace) => PaymentFlow.Run(
        snapshot,
        Payment(Taker, Other, Amount(Usd(Maker), "1"), Amount(Usd(), "2"), new IReadOnlyList<PathElement>[] { new[] { PathElement.OfAccount(Maker) } }),
        Rules,
        trace);
}
