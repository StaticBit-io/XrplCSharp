using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;
using Xahau.Quotes;

using Xrpl.Amounts;
using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace Xahau.Engine.Tests;

/// <summary>
/// What an account can still spend of a trust line inside a payment, as <c>PaymentSandbox::balanceHook</c> of
/// <c>xahaud</c> works it out (xahaud: PaymentSandbox.cpp:45-223). Every expected number is worked out from that
/// function and the token arithmetic without <c>fixUniversalNumber</c> (xahaud: STAmount.cpp:376-425), with the steps
/// beside it: a sum is aligned to the larger exponent, which cuts the digits of the other operand toward zero.
/// </summary>
[TestClass]
public class TestULayeredDebits
{
    private const string Gateway = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

    // One holder on each side of the gateway in the order of the addresses, since a line is kept as its first account sees it.
    private const string Above = "rPT1Sjq2YGrBMTttX4GZHjKu9dyfzbpAYe";
    private const string Below = "rBKPS4oLSaV2KVVuHH8EpQqMGgGefGFQs7";

    private const string Sender = "rf1BiGeXwwQoi8Z2ueFYTEXSwuJYfV2Jpn";
    private const string Destination = "rDsbeomae4FXwgQTJp9Rs64Qg9vDiTCdBv";

    private const string UsdCode = "0000000000000000000000005553440000000000";

    private static readonly IssuedCurrency Native = new IssuedCurrency { Currency = "XRP" };
    private static readonly IssuedCurrency Usd = new IssuedCurrency { Currency = UsdCode, Issuer = Gateway };

    private static readonly LedgerRules Rules = XahauRules();

    [TestMethod]
    [DataRow(Above)]
    [DataRow(Below)]
    public void TestUOneLayer_AddsItsDebitsInTheirOrder(string holder)
    {
        DexView view = View(holder, "9000000000000000");
        view.Send(holder, Gateway, Amount("1000000000000000"));
        view.Send(holder, Gateway, Amount("0.6"));
        view.Send(holder, Gateway, Amount("0.6"));

        // Balance: 9e15 - 1e15 = 8e15, and 0.6 aligned to exponent 0 is 0, twice.
        // Debits: 1e15 + 0.6 = 1e15, + 0.6 = 1e15. First balance 9e15, less the debits: 8e15.
        Assert.AreEqual(Amount("8000000000000000"), Spendable(view, holder));
    }

    [TestMethod]
    [DataRow(Above)]
    [DataRow(Below)]
    public void TestUTwoLayers_AddTheSumOfTheInnerOneFirst(string holder)
    {
        DexView outer = View(holder, "9000000000000000");
        outer.Send(holder, Gateway, Amount("1000000000000000"));
        DexView inner = new DexView(outer);
        inner.Send(holder, Gateway, Amount("0.6"));
        inner.Send(holder, Gateway, Amount("0.6"));

        // delta = 0 + (0.6 + 0.6) of the inner layer = 1.2, then + 1e15 = 1000000000000001 (1.2 is cut to 1).
        // First balance 9e15 - delta = 7999999999999999; the balance now is 8e15 and the inner first balance 8e15.
        Assert.AreEqual(Amount("7999999999999999"), Spendable(inner, holder));

        // The outer layer does not see what is in the inner one: 9e15 - 1e15.
        Assert.AreEqual(Amount("8000000000000000"), Spendable(outer, holder));
    }

    [TestMethod]
    [DataRow(Above)]
    [DataRow(Below)]
    public void TestUThreeLayers_AreAddedFromTheInnerOneOutward(string holder)
    {
        DexView outer = View(holder, "9000000000000000");
        outer.Send(holder, Gateway, Amount("1000000000000000"));
        DexView middle = new DexView(outer);
        middle.Send(holder, Gateway, Amount("0.6"));
        DexView inner = new DexView(middle);
        inner.Send(holder, Gateway, Amount("0.6"));

        // delta = 0 + 0.6 + 0.6 = 1.2, + 1e15 = 1000000000000001. In the order of the payments, outer first, it
        // would be 1e15 and the answer 8e15.
        Assert.AreEqual(Amount("7999999999999999"), Spendable(inner, holder));

        // delta = 0 + 0.6, + 1e15 = 1e15.
        Assert.AreEqual(Amount("8000000000000000"), Spendable(middle, holder));
    }

    [TestMethod]
    [DataRow(Above)]
    [DataRow(Below)]
    public void TestUAnAppliedLayer_IsAddedIntoTheOneBelow(string holder)
    {
        DexView outer = View(holder, "9000000000000000");
        outer.Send(holder, Gateway, Amount("1000000000000000"));
        DexView applied = new DexView(outer);
        applied.Send(holder, Gateway, Amount("0.6"));
        applied.ApplyTo(outer);
        DexView inner = new DexView(outer);
        inner.Send(holder, Gateway, Amount("0.6"));

        // apply: 1e15 + 0.6 = 1e15 in the outer layer. delta = 0 + 0.6, + 1e15 = 1e15.
        Assert.AreEqual(Amount("8000000000000000"), Spendable(inner, holder));
    }

    [TestMethod]
    [DataRow(Above)]
    [DataRow(Below)]
    public void TestUAnAppliedLayer_GoesInAsOneSum(string holder)
    {
        DexView outer = View(holder, "9000000000000000");
        outer.Send(holder, Gateway, Amount("1000000000000000"));
        DexView applied = new DexView(outer);
        applied.Send(holder, Gateway, Amount("0.6"));
        applied.Send(holder, Gateway, Amount("0.6"));
        applied.ApplyTo(outer);

        // apply: 1e15 + (0.6 + 0.6) = 1e15 + 1.2 = 1000000000000001. 9e15 less that is 7999999999999999.
        Assert.AreEqual(Amount("7999999999999999"), Spendable(outer, holder));
    }

    [TestMethod]
    [DataRow(Above)]
    [DataRow(Below)]
    public void TestUALayerThrownAway_TakesItsDebitsWithIt(string holder)
    {
        DexView root = View(holder, "9000000000000000");
        DexView dropped = new DexView(root);
        dropped.Send(holder, Gateway, Amount("1000000000000000"));
        DexView other = new DexView(root);
        other.Send(holder, Gateway, Amount("0.6"));
        other.Send(holder, Gateway, Amount("0.6"));

        // The balance stays 9e15 (0.6 is cut), the debits are 1.2: 9e15 - 1.2 = 8999999999999999. Nothing of 1e15.
        Assert.AreEqual(Amount("8999999999999999"), Spendable(other, holder));
        Assert.AreEqual(Amount("9000000000000000"), Spendable(root, holder));
    }

    [TestMethod]
    [DataRow(Above)]
    [DataRow(Below)]
    public void TestUEveryFirstBalanceOnTheWay_IsALimit(string holder)
    {
        DexView outer = View(holder, "10000000000000000");
        outer.Send(holder, Gateway, Amount("9000000000000000"));
        outer.Send(holder, Gateway, Amount("5"));
        DexView inner = new DexView(outer);
        inner.Send(Gateway, holder, Amount("100"));

        // Balance: 1e16 - 9e15 = 1e15; - 5 = 999999999999995; + 100 in the inner layer = 1000000000000095.
        // Debits of the holder: none inner, 9e15 + 5 = 9000000000000005 outer.
        // Outer first balance less the debits: 1000000000000000e1 - 9000000000000005e0, which is aligned to
        // 900000000000000e1: 1e15. The first balance of the inner layer, 999999999999995, is the smallest.
        Assert.AreEqual(Amount("999999999999995"), Spendable(inner, holder));
    }

    [TestMethod]
    [DataRow(Above)]
    [DataRow(Below)]
    public void TestUALineCreditedAndDebitedInTurn(string holder)
    {
        DexView root = View(holder, "100");
        root.Send(Gateway, holder, Amount("50"));
        DexView child = new DexView(root);
        child.Send(holder, Gateway, Amount("30"));
        DexView grandchild = new DexView(child);
        grandchild.Send(Gateway, holder, Amount("20"));
        grandchild.Send(holder, Gateway, Amount("5"));

        // Balance 100 + 50 - 30 + 20 - 5 = 135. Debits 5 + 30 + 0 = 35. First balances 100, 150 and 120:
        // 100 - 35 = 65 is below all of them: what was received inside the payment cannot be spent in it.
        Assert.AreEqual(Amount("65"), Spendable(grandchild, holder));
    }

    [TestMethod]
    [DataRow(Above)]
    [DataRow(Below)]
    public void TestUTheIssuersSide_IsAddedTheSameWay(string holder)
    {
        DexView outer = View(holder, "0");
        outer.Send(Gateway, holder, Amount("1000000000000000"));
        DexView middle = new DexView(outer);
        middle.Send(Gateway, holder, Amount("0.6"));
        DexView inner = new DexView(middle);
        inner.Send(Gateway, holder, Amount("0.6"));

        // The gateway sees -1e15 (each 0.6 is cut from the balance). Its debits: 0.6 + 0.6 = 1.2, + 1e15 =
        // 1000000000000001. First balance 0 - delta = -1000000000000001, below -1e15.
        Assert.AreEqual(
            Amount("-1000000000000001"),
            inner.Spendable(new HoldingKey(Gateway, UsdCode, holder)).WithAsset(Usd));
    }

    // A line made by a payment has had nothing before it (trustCreate records a balance of zero), so what arrived on it
    // cannot be spent in the same payment.
    [TestMethod]
    [DataRow(Above)]
    [DataRow(Below)]
    public void TestUALineMadeInThePayment_HasNothingToSpend(string holder)
    {
        DexSnapshot empty = new DexSnapshot
        {
            Accounts = new List<DexAccount>
            {
                new DexAccount { Address = Gateway, Balance = 1_000_000_000 },
                new DexAccount { Address = holder, Balance = 1_000_000_000 },
            },
        };
        DexView view = new DexView(new DexWorld(empty), Rules);

        view.Send(Gateway, holder, Amount("50"));

        Assert.IsTrue(view.LineExists(holder, Gateway, UsdCode));
        Assert.AreEqual(Amount("0"), Spendable(view, holder));
    }

    // The entry of debits is of the two accounts and the currency and stays when the line is deleted: the line that is
    // made again keeps the first balance, 100, and the 100 that were sent.
    [TestMethod]
    [DataRow(Above)]
    [DataRow(Below)]
    public void TestUALineDeletedAndMadeAgain_KeepsItsDebits(string holder)
    {
        DexSnapshot snapshot = new DexSnapshot
        {
            Accounts = new List<DexAccount>
            {
                new DexAccount { Address = Gateway, Balance = 1_000_000_000 },
                new DexAccount { Address = holder, Balance = 1_000_000_000, OwnerCount = 1 },
            },
            TrustLines = new List<DexTrustLine> { new DexTrustLine { Account = holder, Balance = Amount("100"), NoRipple = true, Reserve = true } },
        };
        DexView view = new DexView(new DexWorld(snapshot), Rules);

        view.Send(holder, Gateway, Amount("100"));
        Assert.IsFalse(view.LineExists(holder, Gateway, UsdCode));
        view.Send(Gateway, holder, Amount("50"));

        // amount 50, first balance less debits 100 - 100, first balance 100.
        Assert.AreEqual(Amount("0"), Spendable(view, holder));
    }

    // The maker gives 1e15, then two offers of 0.6 at a second price, then what is left. Each price is a pass of its own.
    // The second pass sends 0.6 + 0.6 = 1.2 in its view, which is applied as 1e15 + 1.2 = 1000000000000001; one running
    // sum would be 1e15. The balance stays 8e15 (each 0.6 is cut). The third pass therefore has
    // 9e15 - 1000000000000001 = 7999999999999999 to give.
    [TestMethod]
    public void TestUThePassesOfAFlow_AreAddedPassByPass()
    {
        DexSnapshot snapshot = Flow(
            "9000000000000000",
            ("A", "10000000000000", "1000000000000000"),
            ("B", "1", "0.6"),
            ("C", "1", "0.6"),
            ("D", "90000000000000000", "9000000000000000"));
        PaymentFlow.PaymentOrder payment = new PaymentFlow.PaymentOrder
        {
            Account = Sender,
            Destination = Destination,
            Amount = Amount("90000000000000000"),
            SendMax = XrplAmount.Parse(Native, "99000000000000000"),
            PartialPayment = true,
            Fee = 10,
            Sequence = 5,
        };

        PaymentFlowResult result = PaymentFlow.Run(snapshot, payment, Rules);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(Amount("7999999999999999"), result.Offers.Single(o => o.Index == new string('D', 64)).FilledTakerGets.WithAsset(Usd));
    }

    // Views that are applied or thrown away leave no entry: what stays is one for each line that the flow moved.
    [TestMethod]
    public void TestUDebitsOfViewsThatAreDone_AreRemoved()
    {
        (string, string, string)[] offers = Enumerable.Range(1, 30)
            .Select(i => (((char)('0' + i)).ToString(), $"{i}000000", "1"))
            .ToArray();
        DexWorld world = new DexWorld(Flow("29.5", offers));
        DexView view = new DexView(world, Rules);

        RippleCalc.Output result = RippleCalc.Calculate(
            view,
            XrplAmount.Parse(Native, "90000000000"),
            Amount("100"),
            Destination,
            Sender,
            Array.Empty<IReadOnlyList<PathElement>>(),
            domainId: null,
            defaultPaths: true,
            partialPayment: true);

        Assert.AreEqual("tesSUCCESS", result.Result);
        Assert.AreEqual(Amount("29.5"), result.ActualOut.WithAsset(Usd));

        // The maker's line and the destination's.
        Assert.AreEqual(2, world.Debits.Count);

        LedgerChanges.Collect(world, view);
        Assert.IsNull(world.Debits);
    }

    /// <summary>A maker that offers its USD for XAH, a sender with XAH and a destination that trusts for much.</summary>
    private static DexSnapshot Flow(string makerHolds, params (string Id, string Drops, string Usd)[] offers)
    {
        LedgerRules rules = Rules;
        return new DexSnapshot
        {
            ParentCloseTime = 800_000_000,
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new List<DexAccount>
            {
                new DexAccount { Address = Gateway, Balance = 1_000_000_000 },
                new DexAccount { Address = Above, Balance = 1_000_000_000, OwnerCount = 40, Sequence = 5 },
                new DexAccount { Address = Sender, Balance = 100_000_000_000_000_000, Sequence = 5 },
                new DexAccount { Address = Destination, Balance = 1_000_000_000, OwnerCount = 1 },
            },
            TrustLines = new List<DexTrustLine>
            {
                new DexTrustLine { Account = Above, Balance = Amount(makerHolds), Limit = Amount("90000000000000000"), Reserve = true },
                new DexTrustLine { Account = Destination, Balance = Amount("0"), Limit = Amount("90000000000000000"), Reserve = true },
            },
            Offers = offers.Select(offer =>
            {
                XrplAmount pays = XrplAmount.Parse(Native, offer.Drops);
                XrplAmount gets = Amount(offer.Usd);
                return new DexOffer
                {
                    Index = new string(offer.Id[0], 64),
                    Account = Above,
                    TakerPays = pays,
                    TakerGets = gets,
                    Quality = XrplQuality.FromAmounts(pays, gets, rules),
                };
            }).ToList(),
        };
    }

    /// <summary>The rules of the amendments that the pinned release finds enabled on mainnet.</summary>
    internal static LedgerRules XahauRules() =>
        EngineRules.From(XahauSource.Current.Amendments.Where(a => a.EnabledInLedger).Select(a => a.Id).ToList(), Array.Empty<string>()).Rules;

    private static XrplAmount Amount(string value) => XrplAmount.Parse(Usd, value);

    private static XrplAmount Spendable(DexView view, string holder) =>
        view.Spendable(new HoldingKey(holder, UsdCode, Gateway)).WithAsset(Usd);

    private static DexView View(string holder, string balance)
    {
        DexSnapshot snapshot = new DexSnapshot
        {
            Accounts = new List<DexAccount>
            {
                new DexAccount { Address = Gateway, Balance = 1_000_000_000 },
                new DexAccount { Address = holder, Balance = 1_000_000_000, OwnerCount = 1 },
            },
            TrustLines = new List<DexTrustLine>
            {
                new DexTrustLine { Account = holder, Balance = Amount(balance), Limit = Amount("90000000000000000"), Reserve = true },
            },
        };
        return new DexView(new DexWorld(snapshot), Rules);
    }
}
