using System;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Models.Common;
using Xahau.Models.Transactions;

using Xrpl.Amounts;
using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace Xahau.Engine.Tests;

/// <summary>
/// Amounts, issues and path steps of Xahau as the engine takes them, and back. The engine knows the native currency by
/// the text <c>XRP</c>; on Xahau it is XAH and <c>XRP</c> is a token like any other.
/// </summary>
[TestClass]
public class TestUEngineCurrency
{
    private const string Gateway = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
    private const string Maker = "rPT1Sjq2YGrBMTttX4GZHjKu9dyfzbpAYe";
    private const string Taker = "rf1BiGeXwwQoi8Z2ueFYTEXSwuJYfV2Jpn";
    private const string Receiver = "rDsbeomae4FXwgQTJp9Rs64Qg9vDiTCdBv";

    private const string UsdCode = "0000000000000000000000005553440000000000";
    private const string XrpCode = "0000000000000000000000005852500000000000";

    private static readonly LedgerRules Rules = TestULayeredDebits.XahauRules();

    [TestMethod]
    public void TestUXah_IsTheNativeAssetOfTheEngine()
    {
        EngineCurrency currency = new EngineCurrency();

        XrplAmount amount = currency.In(XahauAmount.Native(1_000_000));

        Assert.AreEqual(AmountKind.Xrp, amount.Kind);
        Assert.AreEqual("XRP", amount.Asset.Currency);
        Assert.IsNull(amount.Asset.Issuer);
        Assert.AreEqual("1000000", amount.ToString());
        Assert.AreEqual(XahauAmount.Native(1_000_000), currency.Out(amount));
        Assert.AreEqual("XRP", currency.In(XahauIssue.Native).Currency);
        Assert.IsNull(currency.In(XahauIssue.Native).Issuer);
    }

    [TestMethod]
    public void TestUTheTokenXrp_IsAnOrdinaryToken()
    {
        EngineCurrency currency = new EngineCurrency();

        XrplAmount amount = currency.In(XahauAmount.Issued("XRP", Gateway, "5"));
        IssuedCurrency issue = currency.In(XahauIssue.Issued("XRP", Gateway));
        PathElement bare = currency.In(XahauPathStep.Create(null, "XRP", null));
        PathElement issued = currency.In(XahauPathStep.Create(null, "XRP", Gateway));

        Assert.AreEqual(AmountKind.Iou, amount.Kind);
        Assert.AreEqual(XrpCode, amount.Asset.Currency);
        Assert.AreEqual(Gateway, amount.Asset.Issuer);
        Assert.AreEqual(XrpCode, issue.Currency);
        Assert.IsFalse(issue.IsXrp());
        Assert.AreEqual(XrpCode, bare.Currency);
        Assert.IsNull(bare.Issuer);
        Assert.AreEqual(XrpCode, issued.Currency);
        Assert.AreEqual(Gateway, issued.Issuer);

        XahauAmount back = currency.Out(amount);
        Assert.IsFalse(back.IsNative);
        Assert.AreEqual("XRP", back.Currency);
        Assert.AreEqual(XahauAmount.Issued("XRP", Gateway, "5"), back);
    }

    [TestMethod]
    public void TestUAStepOfXah_IsTheNativeStepOfTheEngine()
    {
        EngineCurrency currency = new EngineCurrency();

        PathElement native = currency.In(XahauPathStep.Create(null, "XAH", null));
        PathElement through = currency.In(XahauPathStep.Create(Maker, null, null));
        PathElement issuer = currency.In(XahauPathStep.Create(null, null, Gateway));

        Assert.AreEqual("XRP", native.Currency);
        Assert.IsNull(native.Account);
        Assert.IsNull(native.Issuer);
        Assert.AreEqual(Maker, through.Account);
        Assert.IsNull(through.Currency);
        Assert.IsNull(through.Issuer);
        Assert.AreEqual(Gateway, issuer.Issuer);
        Assert.IsNull(issuer.Currency);
    }

    /// <summary>The book of a token named <c>XRP</c> against XAH: both sides are what their form says.</summary>
    [TestMethod]
    public void TestUABookOfTheTokenXrp_Crosses()
    {
        EngineCurrency currency = new EngineCurrency();
        XrplAmount gets = currency.In(XahauAmount.Issued("XRP", Gateway, "10"));
        XrplAmount pays = currency.In(XahauAmount.Native(10_000_000));
        DexSnapshot snapshot = Snapshot(Line(Maker, gets), Offer(Maker, pays, gets));

        OfferCrossingResult result = OfferCreateCrossing.Run(snapshot, Order(gets, pays), Rules);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.IsNull(result.PlacedTakerGets);
        Assert.AreEqual(XahauAmount.Issued("XRP", Gateway, "10"), currency.Out(result.Received));
        Assert.AreEqual(XahauAmount.Native(10_000_000), currency.Out(result.Paid));
    }

    // A payment for the token XRP with no way but the path: a step that were taken for XAH would lead nowhere. A step
    // without an issuer keeps the one before it, so that the sender pays with another token of the same gateway there.
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TestUAPathThroughTheTokenXrp_DeliversIt(bool withIssuer)
    {
        EngineCurrency currency = new EngineCurrency();
        Payment payment = new Payment
        {
            Account = Taker,
            Destination = Receiver,
            Amount = XahauAmount.Issued("XRP", Gateway, "10"),
            SendMax = withIssuer ? XahauAmount.Native(10_000_000) : XahauAmount.Issued("EUR", Gateway, "10"),
            Fee = XahauAmount.Native(10),
            TypeFlags = PaymentFlags.tfNoRippleDirect,
            Paths = new[] { new[] { XahauPathStep.Create(null, "XRP", withIssuer ? Gateway : null) } },
        };
        PaymentFlow.PaymentOrder order = EngineOrders.Of(payment, 5, currency);
        XrplAmount gets = order.Amount;
        XrplAmount pays = order.SendMax.Value;
        DexSnapshot snapshot = new DexSnapshot
        {
            ParentCloseTime = 800_000_000,
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new[] { Gateway, Maker, Taker, Receiver }
                .Select(a => new DexAccount { Address = a, Balance = 100_000_000, Sequence = 5, DefaultRipple = a == Gateway })
                .ToList(),
            TrustLines = new[] { Line(Maker, gets), Line(Receiver, XrplAmount.Zero(gets.Asset)) }
                .Concat(withIssuer
                    ? Array.Empty<DexTrustLine>()
                    : new[] { Line(Taker, pays), Line(Maker, XrplAmount.Zero(pays.Asset)) })
                .ToList(),
            Offers = new[] { Offer(Maker, pays, gets) },
        };

        PaymentFlowResult result = PaymentFlow.Run(snapshot, order, Rules);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(XahauAmount.Issued("XRP", Gateway, "10"), currency.Out(result.DeliveredAmount.Value));
        Assert.AreEqual(payment.SendMax, currency.Out(result.Paid.Value));
    }

    [TestMethod]
    public void TestUOneAssetSpelledTwoWaysInATransaction_IsOneAsset()
    {
        EngineCurrency currency = new EngineCurrency();
        Payment payment = new Payment
        {
            Account = Taker,
            Destination = Maker,
            Amount = XahauAmount.Issued("USD", Gateway, "2"),
            DeliverMin = XahauAmount.Issued(UsdCode, Gateway, "1"),
            TypeFlags = PaymentFlags.tfPartialPayment,
        };

        PaymentFlow.PaymentOrder order = EngineOrders.Of(payment, 5, currency);

        Assert.IsTrue(XrplAmount.SameAsset(order.Amount.Asset, order.DeliverMin.Value.Asset));
        Assert.AreEqual("USD", currency.Out(order.DeliverMin.Value).Currency);
    }

    // Two faults at once: the one that the node looks at first is named (xahaud: Payment.cpp:124-165,
    // CreateOffer.cpp:66-122).
    [TestMethod]
    public void TestUOfTwoFaults_TheFirstOfTheNodeIsNamed()
    {
        EngineCurrency currency = new EngineCurrency();
        XrplAmount bad = currency.In(XahauAmount.ReadToken("xah", Gateway, "1"));
        XrplAmount nothing = currency.In(XahauAmount.ReadToken("xah", Gateway, "0"));
        XrplAmount native = currency.In(XahauAmount.Native(1_000_000));

        // A bad currency before a payment to oneself; an amount that is not positive before a bad currency.
        Assert.AreEqual("temBAD_CURRENCY", PaymentFlow.Run(Snapshot(), ToSelf(bad), Rules).EngineResult);
        Assert.AreEqual("temBAD_AMOUNT", PaymentFlow.Run(Snapshot(), ToSelf(nothing), Rules).EngineResult);
        Assert.AreEqual("temBAD_OFFER", OfferCreateCrossing.Run(Snapshot(), Order(nothing, native), Rules).EngineResult);

        // Both fields that name an offer to cancel before XAH on both sides.
        OfferCreate offer = new OfferCreate
        {
            Account = Taker,
            TakerPays = XahauAmount.Native(1),
            TakerGets = XahauAmount.Native(1),
            OfferSequence = 3,
            OfferId = new string('A', 64),
        };
        Assert.AreEqual("temBAD_SEQUENCE", OfferCreateCrossing.Run(Snapshot(), EngineOrders.Of(offer, 5, currency), Rules).EngineResult);

        static PaymentFlow.PaymentOrder ToSelf(XrplAmount amount) =>
            new PaymentFlow.PaymentOrder { Account = Taker, Destination = Taker, Amount = amount, Fee = 10, Sequence = 5 };
    }

    [TestMethod]
    public void TestUTwoSpellingsOfACode_AreOneAsset()
    {
        EngineCurrency currency = new EngineCurrency();
        XrplAmount pays = currency.In(XahauAmount.Issued("USD", Gateway, "1"));
        XrplAmount gets = currency.In(XahauAmount.Issued(UsdCode, Gateway, "2"));

        OfferCrossingResult result = OfferCreateCrossing.Run(Snapshot(), Order(pays, gets), Rules);

        Assert.AreEqual("temREDUNDANT", result.EngineResult);
    }

    [TestMethod]
    [DataRow("USD", UsdCode)]
    [DataRow(UsdCode, "USD")]
    public void TestUAResult_IsInTheSpellingOfTheTransaction(string inTransaction, string inLedger)
    {
        EngineCurrency currency = new EngineCurrency();
        XrplAmount ofTransaction = currency.In(XahauAmount.Issued(inTransaction, Gateway, "1"));
        XrplAmount ofLedger = currency.In(XahauAmount.Issued(inLedger, Gateway, "7"));

        Assert.AreEqual(inTransaction, currency.Out(ofLedger).Currency);
        Assert.AreEqual(inTransaction, currency.Out(ofTransaction).Currency);
    }

    /// <summary>What no transaction has named is spelled as the node prints it (<c>UintTypes.h</c>, <c>to_string</c>).</summary>
    [TestMethod]
    [DataRow(UsdCode, "USD")]
    [DataRow("0000000000000000000000007861680000000000", "xah")]
    [DataRow("0000000000000000000000005841480000000000", "0000000000000000000000005841480000000000")]
    [DataRow("0000000000000000000000000000000000000001", "1")]
    [DataRow("000000000000000000000000555344000000000A", "000000000000000000000000555344000000000A")]
    [DataRow("0000000000000000000000005553200000000000", "0000000000000000000000005553200000000000")]
    public void TestUACodeOfTheLedger_IsSpelledAsTheNodePrintsIt(string code, string printed)
    {
        XrplAmount amount = XrplAmount.Parse(new IssuedCurrency { Currency = code, Issuer = Gateway }, "1");

        Assert.AreEqual(printed, new EngineCurrency().Out(amount).Currency);
    }

    [TestMethod]
    public void TestUDigitsInLowerCase_AreTheSameAsset_AndLettersAreNot()
    {
        EngineCurrency currency = new EngineCurrency();
        const string Code = "015841551A748AD2C1F76FF6ECB0CCCD00000000";

        Assert.AreEqual(Code, currency.In(XahauIssue.Issued(Code.ToLowerInvariant(), Gateway)).Currency);
        Assert.AreNotEqual(
            currency.In(XahauIssue.Issued("usd", Gateway)).Currency,
            currency.In(XahauIssue.Issued("USD", Gateway)).Currency);
    }

    /// <summary>
    /// A code whose three letters are XAH in any case, found by the bytes as <c>isBadCurrency</c> does
    /// (xahaud: UintTypes.h:99-158). Only a ledger or JSON can give such a value.
    /// </summary>
    [TestMethod]
    [DataRow("xah")]
    [DataRow("Xah")]
    [DataRow("xaH")]
    [DataRow("0000000000000000000000005841480000000000")]
    [DataRow("0000000000000000000000007861680000000000")]
    public void TestUACodeThatLooksLikeXah_IsABadCurrency(string code)
    {
        Assert.ThrowsExactly<ArgumentException>(() => XahauAmount.Issued(code, Gateway, "1"));
        EngineCurrency currency = new EngineCurrency();
        XrplAmount bad = currency.In(XahauAmount.ReadToken(code, Gateway, "1"));
        XrplAmount other = currency.In(XahauAmount.ReadToken("XaH", Gateway, "1"));
        XrplAmount native = currency.In(XahauAmount.Native(1_000_000));

        Assert.AreEqual("temBAD_CURRENCY", Offer(bad, native));
        Assert.AreEqual("temBAD_CURRENCY", Offer(native, bad));
        Assert.AreEqual("temBAD_CURRENCY", Payment(bad, null));
        Assert.AreEqual("temBAD_CURRENCY", Payment(native, bad));
        // Two such codes are two currencies, as their bytes are: not one redundant offer.
        if (bad.Asset.Currency != other.Asset.Currency)
            Assert.AreEqual("temBAD_CURRENCY", Offer(bad, other));

        string Offer(XrplAmount pays, XrplAmount gets) =>
            OfferCreateCrossing.Run(Snapshot(), Order(pays, gets), Rules).EngineResult;

        string Payment(XrplAmount amount, XrplAmount? sendMax) => PaymentFlow.Run(
            Snapshot(),
            new PaymentFlow.PaymentOrder { Account = Taker, Destination = Maker, Amount = amount, SendMax = sendMax, Fee = 10, Sequence = 5 },
            Rules).EngineResult;
    }

    [TestMethod]
    [DataRow("015841551A748AD2C1F76FF6ECB0CCCD00000000", "1234567890123456e-96")]
    [DataRow("USD", "1000000000000000e-96")]
    [DataRow("USD", "9999999999999999e80")]
    [DataRow("USD", "-9999999999999999e80")]
    [DataRow("USD", "-0.000001234567890123456")]
    [DataRow("USD", "0")]
    public void TestUAValue_IsTheSameThereAndBack(string code, string value)
    {
        EngineCurrency currency = new EngineCurrency();
        XahauAmount amount = XahauAmount.ReadToken(code, Gateway, value);

        XahauAmount back = currency.Out(currency.In(amount));

        Assert.AreEqual(amount, back);
        Assert.AreEqual(code, back.Currency);
        Assert.AreEqual(Gateway, back.Issuer);
    }

    [TestMethod]
    public void TestUNegativeDrops_AreTheSameThereAndBack()
    {
        EngineCurrency currency = new EngineCurrency();
        XahauAmount amount = XahauAmount.Native(-5);

        Assert.AreEqual(amount, currency.Out(currency.In(amount)));
    }

    private static OfferCreateCrossing.Order Order(XrplAmount pays, XrplAmount gets) =>
        new OfferCreateCrossing.Order { Account = Taker, TakerPays = pays, TakerGets = gets, Fee = 10, Sequence = 5 };

    private static DexTrustLine Line(string account, XrplAmount balance) =>
        new DexTrustLine { Account = account, Balance = balance, Limit = XrplAmount.Parse(balance.Asset, "1000") };

    private static DexOffer Offer(string account, XrplAmount pays, XrplAmount gets) => new DexOffer
    {
        Index = new string('A', 64),
        Account = account,
        TakerPays = pays,
        TakerGets = gets,
        Quality = XrplQuality.FromAmounts(pays, gets, Rules),
    };

    private static DexSnapshot Snapshot(DexTrustLine line = null, DexOffer offer = null) => new DexSnapshot
    {
        ParentCloseTime = 800_000_000,
        ReserveBase = 1_000_000,
        ReserveIncrement = 200_000,
        Accounts = new[] { Gateway, Maker, Taker }.Select(a => new DexAccount { Address = a, Balance = 100_000_000, Sequence = 5 }).ToList(),
        TrustLines = line == null ? Array.Empty<DexTrustLine>() : new[] { line },
        Offers = offer == null ? Array.Empty<DexOffer>() : new[] { offer },
    };
}
