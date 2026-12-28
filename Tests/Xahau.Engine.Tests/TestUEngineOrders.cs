using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Models.Common;
using Xahau.Models.Transactions;

using Xrpl.AddressCodec;
using Xrpl.Amounts;
using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace Xahau.Engine.Tests;

/// <summary>Offers and payments of Xahau as the engine takes them, and the number of an account that a payment makes.</summary>
[TestClass]
public class TestUEngineOrders
{
    private const string Gateway = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
    private const string Maker = "rPT1Sjq2YGrBMTttX4GZHjKu9dyfzbpAYe";
    private const string Taker = "rf1BiGeXwwQoi8Z2ueFYTEXSwuJYfV2Jpn";
    private const string Newcomer = "rDsbeomae4FXwgQTJp9Rs64Qg9vDiTCdBv";

    private const string UsdCode = "0000000000000000000000005553440000000000";

    private static readonly LedgerRules Rules = TestULayeredDebits.XahauRules();

    private static readonly XahauAmount Usd = XahauAmount.Issued("USD", Gateway, "5");

    [TestMethod]
    public void TestUAnOffer_WithEveryMember()
    {
        OfferCreate offer = new OfferCreate
        {
            Account = Taker,
            TakerPays = Usd,
            TakerGets = XahauAmount.Native(7),
            Fee = XahauAmount.Native(12),
            Flags = (uint)(OfferCreateFlags.tfSell | OfferCreateFlags.tfPassive),
            Sequence = 9,
            OfferSequence = 4,
            TicketSequence = 8,
            Expiration = 900_000_000,
            OfferId = new string('B', 64),
        };
        EngineCurrency currency = new EngineCurrency();

        Members(EngineOrders.Of(offer, 100, currency), new Dictionary<string, object>
        {
            ["Account"] = Taker,
            ["TakerPays"] = currency.In(Usd),
            ["TakerGets"] = currency.In(XahauAmount.Native(7)),
            ["Fee"] = 12UL,
            ["FeePayer"] = null,
            ["Flags"] = OfferOrderFlags.Sell | OfferOrderFlags.Passive,
            ["Sequence"] = 9U,
            ["OfferSequence"] = 4U,
            ["TicketSequence"] = 8U,
            ["Expiration"] = 900_000_000U,
            ["DomainId"] = null,
            ["OfferId"] = new string('B', 64),
            ["OfferIdIsForeign"] = false,
        });
    }

    [TestMethod]
    public void TestUAnOffer_WithNothingButWhatItMustHave()
    {
        OfferCreate offer = new OfferCreate { Account = Taker, TakerPays = Usd, TakerGets = XahauAmount.Native(7) };
        EngineCurrency currency = new EngineCurrency();

        Members(EngineOrders.Of(offer, 100, currency), new Dictionary<string, object>
        {
            ["Account"] = Taker,
            ["TakerPays"] = currency.In(Usd),
            ["TakerGets"] = currency.In(XahauAmount.Native(7)),
            ["Fee"] = 0UL,
            ["FeePayer"] = null,
            ["Flags"] = (OfferOrderFlags)0,
            ["Sequence"] = 100U,
            ["OfferSequence"] = null,
            ["TicketSequence"] = null,
            ["Expiration"] = null,
            ["DomainId"] = null,
            ["OfferId"] = null,
            ["OfferIdIsForeign"] = false,
        });
    }

    [TestMethod]
    public void TestUAPayment_WithEveryMember()
    {
        Payment payment = new Payment
        {
            Account = Taker,
            Destination = Maker,
            DestinationTag = 3,
            Amount = Usd,
            SendMax = XahauAmount.Native(7),
            DeliverMin = XahauAmount.Issued("USD", Gateway, "4"),
            Fee = XahauAmount.Native(12),
            Flags = (uint)(PaymentFlags.tfPartialPayment | PaymentFlags.tfLimitQuality | PaymentFlags.tfNoRippleDirect),
            Sequence = 9,
            TicketSequence = 8,
            Paths = new[] { new[] { XahauPathStep.Create(null, "XAH", null) } },
        };
        EngineCurrency currency = new EngineCurrency();

        PaymentFlow.PaymentOrder order = EngineOrders.Of(payment, 100, currency);

        Members(order, new Dictionary<string, object>
        {
            ["Account"] = Taker,
            ["Destination"] = Maker,
            ["DestinationTag"] = 3U,
            ["Amount"] = currency.In(Usd),
            ["SendMax"] = currency.In(XahauAmount.Native(7)),
            ["DeliverMin"] = currency.In(XahauAmount.Issued("USD", Gateway, "4")),
            ["PartialPayment"] = true,
            ["LimitQuality"] = true,
            ["DefaultPaths"] = false,
            ["Paths"] = order.Paths,
            ["Fee"] = 12UL,
            ["FeePayer"] = null,
            ["Sequence"] = 9U,
            ["TicketSequence"] = 8U,
            ["DomainID"] = null,
            ["CredentialIDs"] = null,
        });
        Assert.AreEqual("XRP", order.Paths.Single().Single().Currency);
    }

    [TestMethod]
    public void TestUAPayment_WithNothingButWhatItMustHave()
    {
        Payment payment = new Payment { Account = Taker, Destination = Maker, Amount = Usd };
        EngineCurrency currency = new EngineCurrency();

        Members(EngineOrders.Of(payment, 100, currency), new Dictionary<string, object>
        {
            ["Account"] = Taker,
            ["Destination"] = Maker,
            ["DestinationTag"] = null,
            ["Amount"] = currency.In(Usd),
            ["SendMax"] = null,
            ["DeliverMin"] = null,
            ["PartialPayment"] = false,
            ["LimitQuality"] = false,
            ["DefaultPaths"] = true,
            ["Paths"] = null,
            ["Fee"] = 0UL,
            ["FeePayer"] = null,
            ["Sequence"] = 100U,
            ["TicketSequence"] = null,
            ["DomainID"] = null,
            ["CredentialIDs"] = null,
        });
    }

    [TestMethod]
    public void TestUAPaymentOnATicket_HasNoNumber()
    {
        Payment payment = new Payment { Account = Taker, Destination = Maker, Amount = Usd, TicketSequence = 8 };
        OfferCreate offer = new OfferCreate { Account = Taker, TakerPays = Usd, TakerGets = XahauAmount.Native(7), TicketSequence = 8 };

        Assert.IsNull(EngineOrders.Of(payment, 100, new EngineCurrency()).Sequence);
        Assert.AreEqual(0U, EngineOrders.Of(offer, 100, new EngineCurrency()).Sequence);
    }

    [TestMethod]
    [DataRow(OfferCreateFlags.tfPassive, "Passive")]
    [DataRow(OfferCreateFlags.tfImmediateOrCancel, "ImmediateOrCancel")]
    [DataRow(OfferCreateFlags.tfFillOrKill, "FillOrKill")]
    [DataRow(OfferCreateFlags.tfSell, "Sell")]
    public void TestUEachFlagOfAnOffer(OfferCreateFlags flag, string expected)
    {
        OfferCreate offer = new OfferCreate { Account = Taker, TakerPays = Usd, TakerGets = XahauAmount.Native(7), TypeFlags = flag };

        Assert.AreEqual(expected, EngineOrders.Of(offer, 1, new EngineCurrency()).Flags.ToString());
    }

    [TestMethod]
    [DataRow(PaymentFlags.tfPartialPayment, true, false, true)]
    [DataRow(PaymentFlags.tfLimitQuality, false, true, true)]
    [DataRow(PaymentFlags.tfNoRippleDirect, false, false, false)]
    public void TestUEachFlagOfAPayment(PaymentFlags flag, bool partial, bool limit, bool defaultPaths)
    {
        Payment payment = new Payment { Account = Taker, Destination = Maker, Amount = Usd, TypeFlags = flag };

        PaymentFlow.PaymentOrder order = EngineOrders.Of(payment, 1, new EngineCurrency());

        Assert.AreEqual(partial, order.PartialPayment);
        Assert.AreEqual(limit, order.LimitQuality);
        Assert.AreEqual(defaultPaths, order.DefaultPaths);
    }

    [TestMethod]
    [DataRow(Maker, null, null, Maker, null, null)]
    [DataRow(null, "XAH", null, null, "XRP", null)]
    [DataRow(null, "USD", null, null, UsdCode, null)]
    [DataRow(null, null, Gateway, null, null, Gateway)]
    [DataRow(null, "USD", Gateway, null, UsdCode, Gateway)]
    public void TestUEachStepOfAPath(string account, string currency, string issuer, string ofAccount, string ofCurrency, string ofIssuer)
    {
        Payment payment = new Payment
        {
            Account = Taker,
            Destination = Maker,
            Amount = Usd,
            Paths = new[] { new[] { XahauPathStep.Create(account, currency, issuer) }, Array.Empty<XahauPathStep>() },
        };

        List<IReadOnlyList<PathElement>> paths = EngineOrders.Of(payment, 1, new EngineCurrency()).Paths;

        Assert.AreEqual(2, paths.Count);
        Assert.AreEqual(0, paths[1].Count);
        PathElement element = paths[0].Single();
        Assert.AreEqual(ofAccount, element.Account);
        Assert.AreEqual(ofCurrency, element.Currency);
        Assert.AreEqual(ofIssuer, element.Issuer);
        Assert.IsFalse(element.HasMpt);
    }

    // The wallet signs the classic address and the tag of an X-address: the forecast is of what is signed.
    [TestMethod]
    public void TestUAnXAddress_IsTheAccountAndTheTagItStandsFor()
    {
        Payment payment = new Payment
        {
            Account = XrplAddressCodec.ClassicAddressToXAddress(Taker, null, true),
            Destination = XrplAddressCodec.ClassicAddressToXAddress(Maker, 17, true),
            Amount = Usd,
        };
        OfferCreate offer = new OfferCreate
        {
            Account = XrplAddressCodec.ClassicAddressToXAddress(Taker, null, false),
            TakerPays = Usd,
            TakerGets = XahauAmount.Native(7),
        };

        PaymentFlow.PaymentOrder order = EngineOrders.Of(payment, 1, new EngineCurrency());

        Assert.AreEqual(Taker, order.Account);
        Assert.AreEqual(Maker, order.Destination);
        Assert.AreEqual(17U, order.DestinationTag);
        Assert.AreEqual(Taker, EngineOrders.Of(offer, 1, new EngineCurrency()).Account);
    }

    [TestMethod]
    public void TestUAFeeThatIsNotXah_IsRefused()
    {
        OfferCreate offer = new OfferCreate { Account = Taker, TakerPays = Usd, TakerGets = XahauAmount.Native(7), Fee = Usd };

        Assert.ThrowsExactly<ArgumentException>(() => EngineOrders.Of(offer, 1, new EngineCurrency()));
    }

    // newAccountSeqNo (xahaud: ledger/View.h:1270-1284).
    [TestMethod]
    [DataRow(true, true, 800_000_000U, 800_000_000U)]
    [DataRow(true, false, 800_000_000U, 800_000_000U)]
    [DataRow(true, true, 0U, 1U)]
    [DataRow(false, true, 800_000_000U, 8U)]
    [DataRow(false, false, 800_000_000U, 1U)]
    public void TestUTheNumberOfANewAccount(bool genesis, bool ofLedger, uint closeTime, uint expected)
    {
        EngineRules rules = new EngineRules(Rules, genesis, ofLedger, Array.Empty<string>());

        Assert.AreEqual(expected, rules.NewAccountSequence(closeTime, 8));
    }

    // The account that a payment makes has this number afterwards, and a later transaction of the plan sees it.
    [TestMethod]
    [DataRow(null, 8U)]
    [DataRow(800_000_000U, 800_000_000U)]
    public void TestUAPaymentThatMakesAnAccount_GivesItItsNumber(uint? number, uint expected)
    {
        DexSnapshot snapshot = new DexSnapshot(null, number)
        {
            LedgerSequence = 7,
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new[] { new DexAccount { Address = Taker, Balance = 100_000_000, Sequence = 5 } },
        };
        Payment payment = new Payment { Account = Taker, Destination = Newcomer, Amount = XahauAmount.Native(2_000_000), Fee = XahauAmount.Native(10) };

        PaymentFlowResult result = PaymentFlow.Run(snapshot, EngineOrders.Of(payment, 5, new EngineCurrency()), Rules);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        DexSnapshot after = result.SnapshotAfter;
        Assert.AreEqual(expected, after.Accounts.Single(a => a.Address == Newcomer).Sequence);
        Assert.AreEqual(number, after.NewAccountSequence);
        Assert.AreEqual(number, after.WithoutOffer(new string('A', 64), releaseOwnerReserve: true).NewAccountSequence);
    }

    /// <summary>Every member of the order, and no other: a new one fails the test until the adapter sets it.</summary>
    private static void Members(object order, Dictionary<string, object> expected)
    {
        PropertyInfo[] members = order.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        CollectionAssert.AreEquivalent(expected.Keys, members.Select(m => m.Name).ToList());
        foreach (PropertyInfo member in members)
            Assert.AreEqual(expected[member.Name], member.GetValue(order), member.Name);
    }
}
