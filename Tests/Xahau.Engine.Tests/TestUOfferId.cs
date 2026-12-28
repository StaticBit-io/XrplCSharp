using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Models.Common;
using Xahau.Models.Transactions;

using Xrpl.Amounts;
using Xrpl.Sugar;

namespace Xahau.Engine.Tests;

/// <summary><c>OfferID</c> of an offer (xahaud: CreateOffer.cpp:73-90, CreateOffer.cpp:175-197, CreateOffer.cpp:1024-1045).</summary>
[TestClass]
public class TestUOfferId
{
    private const string Gateway = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
    private const string Maker = "rPT1Sjq2YGrBMTttX4GZHjKu9dyfzbpAYe";
    private const string Taker = "rf1BiGeXwwQoi8Z2ueFYTEXSwuJYfV2Jpn";

    private static readonly LedgerRules Rules = TestULayeredDebits.XahauRules();

    private static readonly XahauAmount Usd = XahauAmount.Issued("USD", Gateway, "10");

    private static readonly string Own = Xahau.Utils.LedgerIds.Offer(Taker, 3);
    private static readonly string OfMaker = Xahau.Utils.LedgerIds.Offer(Maker, 3);

    // The taker holds 1.3 XAH, has one offer and places another at a price at which nothing crosses. The reserve of a
    // second offer is 1.4 XAH; with its own one gone before the crossing it needs 1.2.
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TestUTheOwnOffer_IsCancelledAsByItsSequence(bool lowerCase)
    {
        OfferCrossingResult byId = Run(Sell(offerId: lowerCase ? Own.ToLowerInvariant() : Own));
        OfferCrossingResult bySequence = Run(Sell(offerSequence: 3));
        OfferCrossingResult without = Run(Sell());

        foreach (OfferCrossingResult result in new[] { byId, bySequence })
        {
            Assert.AreEqual("tesSUCCESS", result.EngineResult);
            OfferChange change = result.Offers.Single(o => o.Index == Own);
            Assert.AreEqual(OfferRemovalReason.Cancelled, change.Reason);
            Assert.IsNotNull(result.PlacedTakerGets);
        }

        Assert.AreEqual("tecINSUF_RESERVE_OFFER", without.EngineResult);
        Assert.AreEqual(
            bySequence.SnapshotAfter.Accounts.Single(a => a.Address == Taker).OwnerCount,
            byId.SnapshotAfter.Accounts.Single(a => a.Address == Taker).OwnerCount);
        Assert.AreEqual(1U, byId.SnapshotAfter.Accounts.Single(a => a.Address == Taker).OwnerCount);
    }

    [TestMethod]
    public void TestUAnOfferThatDoesNotExist_IsNoError()
    {
        OfferCrossingResult result = Run(Sell(offerId: new string('C', 64)));

        // As without the field: the own offer stays, and the reserve does not reach for another.
        Assert.AreEqual("tecINSUF_RESERVE_OFFER", result.EngineResult);
        Assert.AreEqual(0, result.Offers.Count);
    }

    [TestMethod]
    public void TestUSomebodyElsesOffer_IsRefusedWithTheFee()
    {
        OfferCrossingResult result = Run(Sell(offerId: OfMaker));

        Assert.AreEqual("tecNO_PERMISSION", result.EngineResult);
        Assert.IsTrue(result.Applied);
        Assert.AreEqual(0, result.Offers.Count);
        Assert.AreEqual(1_299_990UL, result.SnapshotAfter.Accounts.Single(a => a.Address == Taker).Balance);
    }

    // A snapshot holds offers of books alone: what else the id names, whoever loads it says.
    [TestMethod]
    public void TestUAnotherObject_IsRefused()
    {
        OfferCreateCrossing.Order order = Sell(offerId: new string('C', 64));
        order.OfferIdIsForeign = true;

        Assert.AreEqual("tecNO_PERMISSION", Run(order).EngineResult);
    }

    [TestMethod]
    public void TestUBothFields_AreMalformed()
    {
        OfferCrossingResult result = Run(Sell(offerId: Own, offerSequence: 3));

        Assert.AreEqual("temBAD_SEQUENCE", result.EngineResult);
        Assert.IsFalse(result.Applied);
    }

    // preclaim: the funds are looked at before the offer to cancel, the number to cancel after it.
    [TestMethod]
    public void TestUTheOrderOfPreclaim()
    {
        OfferCreateCrossing.Order unfunded = Sell(offerId: OfMaker, gets: XahauAmount.Issued("EUR", Gateway, "1"));
        Assert.AreEqual("tecUNFUNDED_OFFER", Run(unfunded).EngineResult);

        OfferCreateCrossing.Order expired = Sell(offerId: OfMaker, expiration: 1);
        Assert.AreEqual("tecNO_PERMISSION", Run(expired).EngineResult);
    }

    // A plan: the first transaction takes the named offer of somebody else whole, and the second finds nothing under its
    // id, which is no error. Taken in part, the offer is still somebody else's. Whoever loads it marks neither: the offer
    // is in the snapshot with its owner.
    [TestMethod]
    [DataRow("10", "tesSUCCESS")]
    [DataRow("4", "tecNO_PERMISSION")]
    public void TestUAnOfferOfSomebodyElse_IsRefusedAsLongAsItStands(string taken, string expected)
    {
        EngineCurrency currency = new EngineCurrency();
        XrplAmount ten = currency.In(Usd);
        XrplAmount xah = currency.In(XahauAmount.Native(10_000_000));
        DexSnapshot snapshot = new DexSnapshot
        {
            ParentCloseTime = 800_000_000,
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new[] { Gateway, Maker, Taker }
                .Select(a => new DexAccount { Address = a, Balance = 100_000_000, Sequence = 5 })
                .ToList(),
            TrustLines = new[] { new DexTrustLine { Account = Maker, Balance = ten, Limit = currency.In(XahauAmount.Issued("USD", Gateway, "1000")) } },
            Offers = new[] { Resting(OfMaker, Maker, xah, ten) },
        };
        OfferCreate take = new OfferCreate
        {
            Account = Taker,
            TakerPays = XahauAmount.Issued("USD", Gateway, taken),
            TakerGets = XahauAmount.Native(long.Parse(taken) * 1_000_000),
            Fee = XahauAmount.Native(10),
            TypeFlags = OfferCreateFlags.tfImmediateOrCancel,
        };
        OfferCrossingResult first = OfferCreateCrossing.Run(snapshot, EngineOrders.Of(take, 5, currency), Rules);
        Assert.AreEqual("tesSUCCESS", first.EngineResult);
        OfferCreate replace = new OfferCreate
        {
            Account = Taker,
            TakerPays = XahauAmount.Issued("USD", Gateway, "1"),
            TakerGets = XahauAmount.Native(100_000),
            Fee = XahauAmount.Native(10),
            OfferId = OfMaker,
        };

        OfferCrossingResult second = OfferCreateCrossing.Run(first.SnapshotAfter, EngineOrders.Of(replace, 6, currency), Rules);

        Assert.AreEqual(expected, second.EngineResult);
    }

    // After a tec result the offer that was to be cancelled is still in its book.
    [TestMethod]
    [DataRow("tecKILLED")]
    [DataRow("tecINSUF_RESERVE_OFFER")]
    [DataRow("tecEXPIRED")]
    public void TestUTheOwnOffer_StaysAfterAResultThatOnlyCostsTheFee(string expected)
    {
        EngineCurrency currency = new EngineCurrency();
        XrplAmount usd = currency.In(Usd);
        XrplAmount xah = currency.In(XahauAmount.Native(90_000_000));
        DexSnapshot snapshot = new DexSnapshot
        {
            ParentCloseTime = 800_000_000,
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new[]
            {
                new DexAccount { Address = Gateway, Balance = 100_000_000, Sequence = 1 },
                new DexAccount { Address = Taker, Balance = 1_100_000, Sequence = 5, OwnerCount = 2 },
            },
            TrustLines = new[] { new DexTrustLine { Account = Taker, Balance = usd, Limit = currency.In(XahauAmount.Issued("USD", Gateway, "1000")) } },
            Offers = new[] { Resting(Own, Taker, xah, usd) },
        };
        // Sells the token, so that the reserve is looked at only where the rest would be placed.
        OfferCreate offer = new OfferCreate
        {
            Account = Taker,
            TakerPays = XahauAmount.Native(50_000_000),
            TakerGets = Usd,
            Fee = XahauAmount.Native(10),
            OfferId = Own,
            Expiration = expected == "tecEXPIRED" ? 1U : null,
            TypeFlags = expected == "tecKILLED" ? OfferCreateFlags.tfImmediateOrCancel : null,
        };

        OfferCrossingResult result = OfferCreateCrossing.Run(snapshot, EngineOrders.Of(offer, 5, currency), Rules);

        Assert.AreEqual(expected, result.EngineResult);
        Assert.AreEqual(Own, result.SnapshotAfter.Offers.Single().Index);
        Assert.AreEqual(2U, result.SnapshotAfter.Accounts.Single(a => a.Address == Taker).OwnerCount);
    }

    private static OfferCreateCrossing.Order Sell(
        string offerId = null,
        uint? offerSequence = null,
        XahauAmount gets = null,
        uint? expiration = null)
    {
        OfferCreate offer = new OfferCreate
        {
            Account = Taker,
            TakerPays = Usd,
            TakerGets = gets ?? XahauAmount.Native(2_000_000),
            Fee = XahauAmount.Native(10),
            OfferId = offerId,
            OfferSequence = offerSequence,
            Expiration = expiration,
        };
        return EngineOrders.Of(offer, 5, new EngineCurrency());
    }

    private static OfferCrossingResult Run(OfferCreateCrossing.Order order) =>
        OfferCreateCrossing.Run(Snapshot(), order, Rules);

    private static DexSnapshot Snapshot()
    {
        EngineCurrency currency = new EngineCurrency();
        XrplAmount usd = currency.In(Usd);
        XrplAmount xah = currency.In(XahauAmount.Native(90_000_000));
        return new DexSnapshot
        {
            ParentCloseTime = 800_000_000,
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new[]
            {
                new DexAccount { Address = Gateway, Balance = 100_000_000, Sequence = 1 },
                new DexAccount { Address = Maker, Balance = 100_000_000, Sequence = 5, OwnerCount = 1 },
                new DexAccount { Address = Taker, Balance = 1_300_000, Sequence = 5, OwnerCount = 1 },
            },
            // Each asks far more XAH than the taker's price: nothing crosses.
            Offers = new[] { Resting(Own, Taker, xah, usd), Resting(OfMaker, Maker, xah, usd) },
        };
    }

    private static DexOffer Resting(string index, string account, XrplAmount pays, XrplAmount gets) => new DexOffer
    {
        Index = index,
        Account = account,
        TakerPays = pays,
        TakerGets = gets,
        Quality = XrplQuality.FromAmounts(pays, gets, Rules),
    };
}
