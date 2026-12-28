using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Amounts;
using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace Xahau.Engine.Tests;

/// <summary>
/// Balances that escrows and payment channels lock on a trust line: what <c>accountHolds</c> of <c>xahaud</c> gives of
/// such a line (xahaud: View.cpp:302-400), what a step from the issuer starts from (xahaud: DirectStep.cpp:474-487),
/// and the two checks of the node after the engine, which no quote may end against
/// (xahaud: InvariantCheck.cpp:700-958, InvariantCheck.cpp:1960-1996). Every expected number is worked out from those
/// functions, with the steps beside it.
/// </summary>
[TestClass]
public class TestULocks
{
    private const string Gateway = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

    // A holder on each side of the gateway in the order of the addresses: the line is stored with either account first.
    private const string Above = "rPT1Sjq2YGrBMTttX4GZHjKu9dyfzbpAYe";
    private const string Below = "rBKPS4oLSaV2KVVuHH8EpQqMGgGefGFQs7";

    private const string Taker = "rf1BiGeXwwQoi8Z2ueFYTEXSwuJYfV2Jpn";
    private const string Receiver = "rDsbeomae4FXwgQTJp9Rs64Qg9vDiTCdBv";

    private const string UsdCode = "0000000000000000000000005553440000000000";

    private static readonly IssuedCurrency Native = new IssuedCurrency { Currency = "XRP" };
    private static readonly IssuedCurrency Usd = new IssuedCurrency { Currency = UsdCode, Issuer = Gateway };

    /// <summary>USD of a second issuer.</summary>
    private static readonly IssuedCurrency OtherUsd = new IssuedCurrency { Currency = UsdCode, Issuer = Receiver };

    private static readonly LedgerRules Rules = TestULayeredDebits.XahauRules();

    // accountHolds of the holder: balance - lock, zero when below zero or above the balance.
    [TestMethod]
    [DataRow("100", "30", "70")]
    [DataRow("100", "100", "0")]
    [DataRow("100", "100.5", "0")]
    // The lock is aligned to the exponent 0 of the balance: 0.5 is cut to 0, 1.5 to 1.
    [DataRow("1000000000000000", "0.5", "1000000000000000")]
    [DataRow("1000000000000000", "1.5", "999999999999999")]
    // A difference of up to 10 units of the last digit is zero.
    [DataRow("1000000000000010", "1000000000000000", "0")]
    [DataRow("1000000000000011", "1000000000000000", "11")]
    public void TestUTheHolder_HasTheBalanceLessTheLock(string balance, string locked, string spendable)
    {
        foreach (string holder in new[] { Above, Below })
        {
            DexView view = new DexView(new DexWorld(Snapshot(Line(holder, balance), Locked(holder, locked))), Rules);

            Assert.AreEqual(Amount(spendable), view.Spendable(new HoldingKey(holder, UsdCode, Gateway)).WithAsset(Usd), holder);
        }
    }

    // For the issuer the balance is negative: -100 - (-30) = -70 is below zero, so the line gives zero. Without a lock
    // it gives -100. check reads the balance itself and sees all 100.
    [TestMethod]
    [DataRow(Above)]
    [DataRow(Below)]
    public void TestUTheIssuer_StartsFromZero(string holder)
    {
        DexView locked = new DexView(new DexWorld(Snapshot(Line(holder, "100"), Locked(holder, "30"))), Rules);
        DexView free = new DexView(new DexWorld(Snapshot(Line(holder, "100"))), Rules);
        HoldingKey issuer = new HoldingKey(Gateway, UsdCode, holder);

        Assert.AreEqual(Amount("0"), locked.Spendable(issuer).WithAsset(Usd));
        Assert.AreEqual(Amount("-100"), free.Spendable(issuer).WithAsset(Usd));
        Assert.AreEqual(Amount("-100"), locked.Read(issuer).Current.WithAsset(Usd));
    }

    // Once the issuer has paid, there is an entry of debits and balanceHook takes the smallest of the zero, the first
    // balance less the debits (-100 - 50) and the first balance (-100).
    [TestMethod]
    [DataRow(Above)]
    [DataRow(Below)]
    public void TestUTheIssuerAfterAPayment_SeesTheWholeBalance(string holder)
    {
        DexView view = new DexView(new DexWorld(Snapshot(Line(holder, "100"), Locked(holder, "30"))), Rules);
        view.Send(Gateway, holder, Amount("50"));

        Assert.AreEqual(Amount("-150"), view.Spendable(new HoldingKey(Gateway, UsdCode, holder)).WithAsset(Usd));

        // The holder: amount 150 - 30 = 120, first balance less debits 100 - 0, first balance 100.
        Assert.AreEqual(Amount("100"), view.Spendable(new HoldingKey(holder, UsdCode, Gateway)).WithAsset(Usd));
    }

    // The owner holds 20 and offers 10 for 10 XAH: what is free of the lock limits what is taken.
    [TestMethod]
    [DataRow("4", "10")]
    [DataRow("10", "10")]
    [DataRow("14", "6")]
    [DataRow("20", "0")]
    public void TestUAnOwnersOffer_GivesWhatIsFree(string locked, string bought)
    {
        foreach (string maker in new[] { Above, Below })
        {
            DexSnapshot snapshot = Snapshot(
                new[] { Line(maker, "20"), Line(Taker, "0") },
                new[] { Offer(maker, Native, "10000000", Usd, "10") },
                Locked(maker, locked));

            OfferCrossingResult result = OfferCreateCrossing.Run(snapshot, Buy("10", "10000000"), Rules);

            // With nothing free the offer is removed as unfunded and the immediate-or-cancel order finds nothing.
            Assert.AreEqual(bought == "0" ? "tecKILLED" : "tesSUCCESS", result.EngineResult, maker);
            Assert.AreEqual(Amount(bought), result.Received.WithAsset(Usd), maker);
            if (bought == "0")
                Assert.AreEqual(OfferRemovalReason.Unfunded, result.Offers.Single().Reason, maker);
        }
    }

    // The sender of an offer pays with what is free: 10 held, 4 locked, 6 sold; all locked is tecUNFUNDED_OFFER.
    [TestMethod]
    [DataRow("4", "tesSUCCESS", "6")]
    [DataRow("10", "tecUNFUNDED_OFFER", "0")]
    [DataRow("12", "tecUNFUNDED_OFFER", "0")]
    public void TestUASendersOffer_PaysWhatIsFree(string locked, string code, string paid)
    {
        foreach (string sender in new[] { Above, Below })
        {
            DexSnapshot snapshot = Snapshot(
                new[] { Line(sender, "10"), Line(Taker, "0") },
                new[] { Offer(Taker, Usd, "100", Native, "100000000") },
                Locked(sender, locked));
            OfferCreateCrossing.Order order = new OfferCreateCrossing.Order
            {
                Account = sender,
                TakerPays = XrplAmount.Parse(Native, "10000000"),
                TakerGets = Amount("10"),
                Flags = OfferOrderFlags.ImmediateOrCancel,
                Fee = 10,
                Sequence = 5,
            };

            OfferCrossingResult result = OfferCreateCrossing.Run(snapshot, order, Rules);

            Assert.AreEqual(code, result.EngineResult, sender);
            Assert.AreEqual(Amount(paid), result.Paid.WithAsset(Usd), sender);
        }
    }

    [TestMethod]
    [DataRow("30", false, "tecPATH_PARTIAL", null)]
    [DataRow("30", true, "tesSUCCESS", "70")]
    [DataRow("100", true, "tecPATH_DRY", null)]
    public void TestUASender_PaysWhatIsFree(string locked, bool partial, string code, string delivered)
    {
        foreach (string sender in new[] { Above, Below })
        {
            DexSnapshot snapshot = Snapshot(new[] { Line(sender, "100"), Line(Receiver, "0") }, null, Locked(sender, locked));

            PaymentFlowResult result = PaymentFlow.Run(snapshot, Pay(sender, Receiver, "100", partial), Rules);

            Assert.AreEqual(code, result.EngineResult, sender);
            Assert.AreEqual(delivered == null ? null : Amount(delivered), result.DeliveredAmount?.WithAsset(Usd), sender);
        }
    }

    // The holder trusts for 100. check reads the whole balance, so at 100 the step is dry; below it, maxPaymentFlow
    // is the limit plus what accountHolds gives the issuer, which is zero: 100, however much the holder has.
    [TestMethod]
    [DataRow("60", "30", "tesSUCCESS", "100")]
    [DataRow("60", null, "tesSUCCESS", "40")]
    [DataRow("100", "30", "tecPATH_DRY", null)]
    public void TestUAnIssuerPayingALockedLine(string balance, string locked, string code, string delivered)
    {
        foreach (string holder in new[] { Above, Below })
        {
            DexSnapshot snapshot = Snapshot(new[] { Line(holder, balance, limit: "100") }, null, locked == null ? null : Locked(holder, locked));

            PaymentFlowResult result = PaymentFlow.Run(snapshot, Pay(Gateway, holder, "100", partial: true), Rules);

            Assert.AreEqual(code, result.EngineResult, holder);
            Assert.AreEqual(delivered == null ? null : Amount(delivered), result.DeliveredAmount?.WithAsset(Usd), holder);
        }
    }

    // source -> middle -> destination: the middle account redeems 50 of the destination's tokens, less the lock.
    [TestMethod]
    [DataRow("30", "tesSUCCESS", "20")]
    [DataRow("50", "tecPATH_DRY", null)]
    public void TestUALockInTheMiddleOfAPath(string locked, string code, string delivered)
    {
        foreach (string middle in new[] { Above, Below })
        {
            IssuedCurrency ofSource = new IssuedCurrency { Currency = UsdCode, Issuer = Taker };
            IssuedCurrency ofDestination = new IssuedCurrency { Currency = UsdCode, Issuer = Receiver };
            DexSnapshot snapshot = new DexSnapshot(new Dictionary<LineKey, XrplAmount> { [LineKey.Of(middle, Receiver, UsdCode)] = Signed(middle, Receiver, ofDestination, locked) })
            {
                Accounts = new List<DexAccount> { Account(Taker), Account(middle), Account(Receiver) },
                TrustLines = new List<DexTrustLine>
                {
                    new DexTrustLine { Account = middle, Balance = XrplAmount.Zero(ofSource), Limit = XrplAmount.Parse(ofSource, "1000"), Reserve = true },
                    new DexTrustLine { Account = middle, Balance = XrplAmount.Parse(ofDestination, "50"), Limit = XrplAmount.Parse(ofDestination, "1000"), Reserve = true },
                },
            };
            PaymentFlow.PaymentOrder payment = new PaymentFlow.PaymentOrder
            {
                Account = Taker,
                Destination = Receiver,
                Amount = XrplAmount.Parse(ofDestination, "100"),
                SendMax = XrplAmount.Parse(ofSource, "100"),
                PartialPayment = true,
                DefaultPaths = false,
                Paths = new List<IReadOnlyList<PathElement>> { new[] { PathElement.OfAccount(middle) } },
                Fee = 10,
                Sequence = 5,
            };

            PaymentFlowResult result = PaymentFlow.Run(snapshot, payment, Rules);

            Assert.AreEqual(code, result.EngineResult, middle);
            Assert.AreEqual(delivered == null ? null : XrplAmount.Parse(ofDestination, delivered), result.DeliveredAmount?.WithAsset(ofDestination), middle);
        }
    }

    [TestMethod]
    public void TestUTheSecondQuote_SeesTheLock()
    {
        DexSnapshot snapshot = Snapshot(new[] { Line(Above, "100"), Line(Receiver, "0") }, null, Locked(Above, "30"));

        PaymentFlowResult first = PaymentFlow.Run(snapshot, Pay(Above, Receiver, "30", partial: false), Rules);
        PaymentFlowResult second = PaymentFlow.Run(first.SnapshotAfter, Pay(Above, Receiver, "100", partial: true, sequence: 6), Rules);

        // 70 held after the first, 30 locked.
        Assert.AreEqual("tesSUCCESS", second.EngineResult);
        Assert.AreEqual(Amount("40"), second.DeliveredAmount.Value.WithAsset(Usd));
    }

    // A line may not end with less than is locked on it (InvariantCheck.cpp:1981-1993); such a result is not quoted.
    [TestMethod]
    // The final balances: 0, below 0.5; 0, below 5; 33.3333333333333, below 33.33333333333333.
    [DataRow("1000000000000000", "0.5", "1000000000000000")]
    [DataRow("1000000000000020", "5", "1000000000000015")]
    [DataRow("100", "33.33333333333333", "66.6666666666667")]
    public void TestUAResultBelowALock_IsRefused(string balance, string locked, string amount)
    {
        foreach (string sender in new[] { Above, Below })
        {
            DexSnapshot snapshot = Snapshot(new[] { Line(sender, balance), Line(Receiver, "0") }, null, Locked(sender, locked));

            PaymentFlowResult result = PaymentFlow.Run(snapshot, Pay(sender, Receiver, amount, partial: false), Rules);

            Assert.AreEqual("tecINTERNAL", result.EngineResult, sender);
            Assert.AreEqual(0, result.TrustLines.Count, sender);
            Assert.IsFalse(result.BalanceChanges.Any(change => !change.Change.Asset.IsXrp()), sender);
        }
    }

    [TestMethod]
    public void TestUAnOfferThatLeavesAnOwnerBelowTheLock_IsRefused()
    {
        foreach (string maker in new[] { Above, Below })
        {
            DexSnapshot snapshot = Snapshot(
                new[] { Line(maker, "1000000000000000"), Line(Taker, "0") },
                new[] { Offer(maker, Native, "10000000", Usd, "1000000000000000") },
                Locked(maker, "0.5"));

            OfferCrossingResult result = OfferCreateCrossing.Run(snapshot, Buy("1000000000000000", "10000000"), Rules);

            Assert.AreEqual("tecINTERNAL", result.EngineResult, maker);
            Assert.AreEqual(0, result.Offers.Count, maker);
            Assert.AreEqual(Amount("0"), result.Received.WithAsset(Usd), maker);
        }
    }

    [TestMethod]
    public void TestUALockThatIsKept_IsNoReasonToRefuse()
    {
        DexSnapshot snapshot = Snapshot(new[] { Line(Above, "1000000000000000"), Line(Receiver, "0") }, null, Locked(Above, "0.5"));

        PaymentFlowResult result = PaymentFlow.Run(snapshot, Pay(Above, Receiver, "10", partial: false), Rules);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
    }

    // TransfersNotFrozen asks each account of a changed line as the issuer of the other one. A token of an issuer is
    // looked at only when its lines have both a sender and a receiver (InvariantCheck.cpp:892-906); then for each of them
    // the global freeze of the issuer and the flags that the ISSUER's side of the line has set are read: "high" is true
    // when the issuer is the low account, and it selects lsfLowFreeze (InvariantCheck.cpp:914-916, :937-938). The freeze
    // flag counts for a sender only, the deep freeze for both.

    // The holder froze its own side and pays another holder. For the gateway, which has a sender and a receiver, the
    // flags read are the gateway's: none. For the holder as issuer the only line is the one to the gateway: one side.
    // The receiver that the gateway froze receives, and a freeze flag does not count for a receiver.
    [TestMethod]
    [DataRow(true, false, false)]
    [DataRow(true, false, true)]
    [DataRow(false, true, false)]
    public void TestUFreezesThatStopNoPayment(bool senderFroze, bool issuerFrozeReceiver, bool toIssuer)
    {
        foreach (string sender in new[] { Above, Below })
        {
            DexSnapshot snapshot = Snapshot(
                new[] { Line(sender, "100", frozenByAccount: senderFroze), Line(Receiver, "0", frozenByIssuer: issuerFrozeReceiver) },
                null,
                null);

            PaymentFlowResult result = PaymentFlow.Run(snapshot, Pay(sender, toIssuer ? Gateway : Receiver, "10", partial: false), Rules);

            Assert.AreEqual("tesSUCCESS", result.EngineResult, sender);
        }
    }

    // The owner of an offer froze its own side and sells: the gateway's group reads the gateway's flags, and the owner
    // as issuer has one line.
    [TestMethod]
    public void TestUAnOfferOfAnOwnerThatFrozeItsLine_IsTaken()
    {
        DexSnapshot snapshot = Snapshot(
            new[] { Line(Above, "20", frozenByAccount: true), Line(Taker, "0") },
            new[] { Offer(Above, Native, "10000000", Usd, "10") },
            null);

        OfferCrossingResult result = OfferCreateCrossing.Run(snapshot, Buy("10", "10000000"), Rules);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(Amount("10"), result.Received.WithAsset(Usd));
    }

    // A market maker takes USD of the gateway and gives USD of a second issuer. As issuer of "USD" the market maker has
    // two lines: the gateway's balance on the one falls and the second issuer's on the other rises, a sender and a
    // receiver. So the flags that the market maker set and its global freeze are read on both, and the gateway, the
    // sender in that group, is stopped by a freeze of the market maker.

    // The gateway's ordinary freeze on the maker's line is the gateway's flag. In the gateway's group the maker only
    // receives; in the maker's group it is not read.
    [TestMethod]
    public void TestUAMakerThatTheIssuerFroze_ReceivesItsToken()
    {
        foreach (string maker in new[] { Above, Below })
        {
            OfferCrossingResult result = CrossBetweenIssuers(maker, frozenByGateway: true);

            Assert.AreEqual("tesSUCCESS", result.EngineResult, maker);
            Assert.AreEqual(XrplAmount.Parse(OtherUsd, "10"), result.Received.WithAsset(OtherUsd), maker);
        }
    }

    // The maker froze its own side of the line on which it receives: in its own group that is the issuer's flag and the
    // gateway sends.
    [TestMethod]
    public void TestUAMakerThatFrozeTheLineItReceivesOn_IsRefused()
    {
        foreach (string maker in new[] { Above, Below })
        {
            AssertOnlyTheFee(CrossBetweenIssuers(maker, frozenByMaker: true), maker);
        }
    }

    // The global freeze of the maker is that of the issuer of its group.
    [TestMethod]
    public void TestUAMakerUnderGlobalFreeze_BetweenTwoIssuers_IsRefused()
    {
        foreach (string maker in new[] { Above, Below })
        {
            AssertOnlyTheFee(CrossBetweenIssuers(maker, globalFreeze: true), maker);
        }
    }

    // The seller holds 10, 4 of them locked, and sells 10 for 10 XAH. After crossing 3 it still has 3 to give, so the
    // rest of the offer is placed, at its own price and not cut to the funds (CreateOffer.cpp:857-866, 915-924).
    [TestMethod]
    public void TestUALockedSeller_PlacesTheRest()
    {
        foreach (string sender in new[] { Above, Below })
        {
            OfferCrossingResult result = OfferCreateCrossing.Run(SellingTen(sender, "3", "3000000"), SellTen(sender), Rules);

            Assert.AreEqual("tesSUCCESS", result.EngineResult, sender);
            Assert.AreEqual(Amount("3"), result.Paid.WithAsset(Usd), sender);
            Assert.AreEqual(XrplAmount.Parse(Native, "7000000"), result.PlacedTakerPays, sender);
            Assert.AreEqual(Amount("7"), result.PlacedTakerGets.Value.WithAsset(Usd), sender);
        }
    }

    // The bid takes all 6 that are free: accountFunds after the crossing is zero and nothing is placed
    // (CreateOffer.cpp:857-866).
    [TestMethod]
    public void TestUALockedSeller_WithNothingLeftFree_PlacesNothing()
    {
        foreach (string sender in new[] { Above, Below })
        {
            OfferCrossingResult result = OfferCreateCrossing.Run(SellingTen(sender, "100", "100000000"), SellTen(sender), Rules);

            Assert.AreEqual("tesSUCCESS", result.EngineResult, sender);
            Assert.AreEqual(Amount("6"), result.Paid.WithAsset(Usd), sender);
            Assert.IsNull(result.PlacedTakerPays, sender);
            Assert.IsNull(result.PlacedTakerGets, sender);
        }
    }

    // An offer whose owner had nothing free before the transaction is removed also when the order is killed; one that
    // this transaction left without funds stays.
    [TestMethod]
    [DataRow("10", 2)]
    [DataRow("4", 0)]
    public void TestUAnOfferFoundUnfunded_AndOneThatBecameUnfunded(string locked, int removed)
    {
        foreach (string maker in new[] { Above, Below })
        {
            DexSnapshot snapshot = Snapshot(
                new[] { Line(maker, "10"), Line(Taker, "0") },
                new[] { Offer(maker, Native, "6000000", Usd, "6"), Offer(maker, Native, "5000000", Usd, "5", 'B') },
                Locked(maker, locked));
            OfferCreateCrossing.Order order = new OfferCreateCrossing.Order
            {
                Account = Taker,
                TakerPays = Amount("20"),
                TakerGets = XrplAmount.Parse(Native, "20000000"),
                Flags = OfferOrderFlags.FillOrKill,
                Fee = 10,
                Sequence = 5,
            };

            OfferCrossingResult result = OfferCreateCrossing.Run(snapshot, order, Rules);

            Assert.AreEqual("tecKILLED", result.EngineResult, maker);
            Assert.AreEqual(removed, result.Offers.Count(o => o.Reason == OfferRemovalReason.Unfunded), maker);
            Assert.AreEqual(removed, result.Offers.Count, maker);
        }
    }

    [TestMethod]
    public void TestUALock_IsCarriedThroughAChainOfSnapshots()
    {
        DexOffer unrelated = Offer(Taker, Native, "1000000", Usd, "1");
        DexSnapshot snapshot = Snapshot(new[] { Line(Above, "100"), Line(Receiver, "0") }, new[] { unrelated }, Locked(Above, "30"));

        DexSnapshot first = PaymentFlow.Run(snapshot, Pay(Above, Receiver, "10", partial: false), Rules).SnapshotAfter;
        DexSnapshot second = PaymentFlow.Run(first, Pay(Above, Receiver, "10", partial: false, sequence: 6), Rules).SnapshotAfter;
        PaymentFlowResult third = PaymentFlow.Run(second.WithoutOffer(unrelated.Index), Pay(Above, Receiver, "100", partial: true, sequence: 7), Rules);

        // 80 held after two payments, 30 locked.
        Assert.AreEqual(Amount("50"), third.DeliveredAmount.Value.WithAsset(Usd));
    }

    private static void AssertOnlyTheFee(OfferCrossingResult result, string maker)
    {
        Assert.AreEqual("tecINTERNAL", result.EngineResult, maker);
        Assert.AreEqual(0, result.Offers.Count, maker);
        Assert.AreEqual(0, result.TrustLines.Count, maker);
        Assert.AreEqual(Taker, result.BalanceChanges.Single().Account, maker);
        Assert.AreEqual(XrplAmount.Parse(Native, "10"), -result.BalanceChanges.Single().Change, maker);
    }

    /// <summary>
    /// The maker offers 10 USD of the second issuer (<see cref="Receiver"/>) for 10 USD of the gateway; the taker takes
    /// all of it.
    /// </summary>
    private static OfferCrossingResult CrossBetweenIssuers(string maker, bool frozenByGateway = false, bool frozenByMaker = false, bool globalFreeze = false)
    {
        DexSnapshot snapshot = new DexSnapshot
        {
            ParentCloseTime = 800_000_000,
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new List<DexAccount>
            {
                Account(Gateway),
                Account(Receiver),
                Account(Taker),
                new DexAccount { Address = maker, Balance = 1_000_000_000, OwnerCount = 2, Sequence = 5, GlobalFreeze = globalFreeze },
            },
            TrustLines = new List<DexTrustLine>
            {
                new DexTrustLine { Account = maker, Balance = Amount("0"), Limit = Amount("1000"), Frozen = frozenByGateway, FrozenByAccount = frozenByMaker, Reserve = true },
                new DexTrustLine { Account = maker, Balance = XrplAmount.Parse(OtherUsd, "20"), Limit = XrplAmount.Parse(OtherUsd, "1000"), Reserve = true },
                Line(Taker, "20"),
                new DexTrustLine { Account = Taker, Balance = XrplAmount.Zero(OtherUsd), Limit = XrplAmount.Parse(OtherUsd, "1000"), Reserve = true },
            },
            Offers = new List<DexOffer> { Offer(maker, Usd, "10", OtherUsd, "10") },
        };
        OfferCreateCrossing.Order order = new OfferCreateCrossing.Order
        {
            Account = Taker,
            TakerPays = XrplAmount.Parse(OtherUsd, "10"),
            TakerGets = Amount("10"),
            Flags = OfferOrderFlags.ImmediateOrCancel,
            Fee = 10,
            Sequence = 5,
        };
        return OfferCreateCrossing.Run(snapshot, order, Rules);
    }

    /// <summary>A seller with 10, 4 of them locked, and a bid of the taker at 1 XAH for a USD.</summary>
    private static DexSnapshot SellingTen(string seller, string bidUsd, string bidDrops) =>
        Snapshot(
            new[] { Line(seller, "10"), Line(Taker, "0") },
            new[] { Offer(Taker, Usd, bidUsd, Native, bidDrops) },
            Locked(seller, "4"));

    private static OfferCreateCrossing.Order SellTen(string seller) => new OfferCreateCrossing.Order
    {
        Account = seller,
        TakerPays = XrplAmount.Parse(Native, "10000000"),
        TakerGets = Amount("10"),
        Fee = 10,
        Sequence = 5,
    };

    private static XrplAmount Amount(string value) => XrplAmount.Parse(Usd, value);

    private static DexAccount Account(string address) =>
        new DexAccount { Address = address, Balance = 1_000_000_000, OwnerCount = 1, Sequence = 5 };

    private static DexTrustLine Line(string holder, string balance, string limit = "9000000000000000", bool frozenByAccount = false, bool frozenByIssuer = false) =>
        new DexTrustLine
        {
            Account = holder,
            Balance = Amount(balance),
            Limit = Amount(limit),
            FrozenByAccount = frozenByAccount,
            Frozen = frozenByIssuer,
            Reserve = true,
        };

    /// <summary>A lock on a holder's line, as the snapshot keeps it: seen from the first account of the line.</summary>
    private static Dictionary<LineKey, XrplAmount> Locked(string holder, string value) =>
        new Dictionary<LineKey, XrplAmount> { [LineKey.Of(holder, Gateway, UsdCode)] = Signed(holder, Gateway, Usd, value) };

    private static XrplAmount Signed(string holder, string peer, IssuedCurrency asset, string value) =>
        LineKey.Of(holder, peer, UsdCode).IsFirst(holder) ? XrplAmount.Parse(asset, value) : -XrplAmount.Parse(asset, value);

    private static DexSnapshot Snapshot(DexTrustLine line, Dictionary<LineKey, XrplAmount> locks = null) =>
        Snapshot(new[] { line }, null, locks);

    private static DexSnapshot Snapshot(DexTrustLine[] lines, DexOffer[] offers, Dictionary<LineKey, XrplAmount> locks) =>
        new DexSnapshot(locks)
        {
            ParentCloseTime = 800_000_000,
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new[] { Gateway, Taker, Receiver }.Concat(lines.Select(line => line.Account)).Concat(new[] { Above }).Distinct().Select(Account).ToList(),
            TrustLines = lines,
            Offers = offers,
        };

    private static DexOffer Offer(string owner, IssuedCurrency paysAsset, string pays, IssuedCurrency getsAsset, string gets, char id = 'A')
    {
        XrplAmount takerPays = XrplAmount.Parse(paysAsset, pays);
        XrplAmount takerGets = XrplAmount.Parse(getsAsset, gets);
        return new DexOffer
        {
            Index = new string(id, 64),
            Account = owner,
            TakerPays = takerPays,
            TakerGets = takerGets,
            Quality = XrplQuality.FromAmounts(takerPays, takerGets, Rules),
        };
    }

    private static OfferCreateCrossing.Order Buy(string usd, string drops) => new OfferCreateCrossing.Order
    {
        Account = Taker,
        TakerPays = Amount(usd),
        TakerGets = XrplAmount.Parse(Native, drops),
        Flags = OfferOrderFlags.ImmediateOrCancel,
        Fee = 10,
        Sequence = 5,
    };

    private static PaymentFlow.PaymentOrder Pay(string from, string to, string value, bool partial, uint sequence = 5) => new PaymentFlow.PaymentOrder
    {
        Account = from,
        Destination = to,
        Amount = Amount(value),
        PartialPayment = partial,
        Fee = 10,
        Sequence = sequence,
    };
}
