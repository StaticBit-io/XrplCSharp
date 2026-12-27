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
            DexSnapshot snapshot = new DexSnapshot
            {
                Accounts = new List<DexAccount> { Account(Taker), Account(middle), Account(Receiver) },
                TrustLines = new List<DexTrustLine>
                {
                    new DexTrustLine { Account = middle, Balance = XrplAmount.Zero(ofSource), Limit = XrplAmount.Parse(ofSource, "1000"), Reserve = true },
                    new DexTrustLine { Account = middle, Balance = XrplAmount.Parse(ofDestination, "50"), Limit = XrplAmount.Parse(ofDestination, "1000"), Reserve = true },
                },
                Locks = new Dictionary<LineKey, XrplAmount> { [LineKey.Of(middle, Receiver, UsdCode)] = Signed(middle, Receiver, ofDestination, locked) },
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

    // The node compares the final balance of a line with its lock. accountHolds cuts the lock away when the balance is
    // far larger, or takes a remainder of up to 10 units for zero: the engine then ends below the lock, the node
    // refuses the transaction, and the engine answers tecINTERNAL, for which there is no quote.
    [TestMethod]
    // 1e15 - 0.5 is 1e15, all of which is sent: nothing is left for a lock of 0.5.
    [DataRow("1000000000000000", "0.5", "1000000000000000")]
    // 1000000000000020 - 5 = 1000000000000015 is sent; what is left, 5 units, is taken for zero.
    [DataRow("1000000000000020", "5", "1000000000000015")]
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

    // A holder that froze its own side of a line can send as far as the steps go, and the node then refuses the
    // transaction when the token passes through the issuer to someone else. Returning it to the issuer is allowed, and
    // so is receiving on a line that the issuer froze.
    [TestMethod]
    [DataRow(true, false, false, "tecINTERNAL")]
    [DataRow(true, false, true, "tesSUCCESS")]
    [DataRow(false, true, false, "tesSUCCESS")]
    public void TestUFrozenFunds_AreNotMovedInAQuote(bool senderFroze, bool issuerFrozeReceiver, bool toIssuer, string code)
    {
        foreach (string sender in new[] { Above, Below })
        {
            DexSnapshot snapshot = Snapshot(
                new[] { Line(sender, "100", frozenByAccount: senderFroze), Line(Receiver, "0", frozenByIssuer: issuerFrozeReceiver) },
                null,
                null);

            PaymentFlowResult result = PaymentFlow.Run(snapshot, Pay(sender, toIssuer ? Gateway : Receiver, "10", partial: false), Rules);

            Assert.AreEqual(code, result.EngineResult, sender);
        }
    }

    [TestMethod]
    public void TestUAnOfferOfAnOwnerThatFrozeItsLine_IsRefused()
    {
        DexSnapshot snapshot = Snapshot(
            new[] { Line(Above, "20", frozenByAccount: true), Line(Taker, "0") },
            new[] { Offer(Above, Native, "10000000", Usd, "10") },
            null);

        OfferCrossingResult result = OfferCreateCrossing.Run(snapshot, Buy("10", "10000000"), Rules);

        Assert.AreEqual("tecINTERNAL", result.EngineResult);
    }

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
        new DexSnapshot
        {
            ParentCloseTime = 800_000_000,
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new[] { Gateway, Taker, Receiver }.Concat(lines.Select(line => line.Account)).Concat(new[] { Above }).Distinct().Select(Account).ToList(),
            TrustLines = lines,
            Offers = offers,
            Locks = locks,
        };

    private static DexOffer Offer(string owner, IssuedCurrency paysAsset, string pays, IssuedCurrency getsAsset, string gets)
    {
        XrplAmount takerPays = XrplAmount.Parse(paysAsset, pays);
        XrplAmount takerGets = XrplAmount.Parse(getsAsset, gets);
        return new DexOffer
        {
            Index = new string('A', 64),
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
