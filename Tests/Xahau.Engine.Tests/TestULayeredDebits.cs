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

    private const string UsdCode = "0000000000000000000000005553440000000000";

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
