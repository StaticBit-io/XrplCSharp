using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Amounts;
using Xrpl.Models.Common;
using Xrpl.Models.Transactions;
using Xrpl.Wallet;

using static Xrpl.Models.Common.Common;

namespace XrplTests.Xrpl.Amounts;

/// <summary>
/// An offer that enters a partly read book behind the part that was not read: placed by an earlier
/// transaction of a chain, or read for <c>OfferSequence</c>. A walk that sees it must report that the
/// book needs to be read deeper, as the ledger takes the unread offers first.
/// </summary>
[TestClass]
public class TestUPartialBookBoundary
{
    private static readonly string Gw = XrplWallet.Generate().ClassicAddress;
    private static readonly string Alice = XrplWallet.Generate().ClassicAddress;
    private static readonly string Bob = XrplWallet.Generate().ClassicAddress;
    private static readonly string Carol = XrplWallet.Generate().ClassicAddress;
    private static readonly IssuedCurrency Xrp = new IssuedCurrency { Currency = "XRP" };
    private static readonly IssuedCurrency Usd = new IssuedCurrency { Currency = "USD", Issuer = Gw };

    private static XrplAmount Dollars(string value) => XrplAmount.Parse(Usd, value);

    private static XrplAmount Drops(long drops) => XrplAmount.Parse(Xrp, drops.ToString(CultureInfo.InvariantCulture));

    private static DexAccount Account(string address, uint ownerCount = 2) =>
        new DexAccount { Address = address, Balance = 1_000_000_000, OwnerCount = ownerCount, Sequence = 10 };

    private static DexTrustLine Line(string holder, string balance) =>
        new DexTrustLine { Account = holder, Balance = Dollars(balance), Limit = Dollars("1000"), Reserve = true };

    private static DexOffer Offer(string index, string owner, XrplAmount takerPays, XrplAmount takerGets) =>
        new DexOffer
        {
            Index = index,
            Account = owner,
            TakerPays = takerPays,
            TakerGets = takerGets,
            Quality = XrplQuality.FromAmounts(takerPays, takerGets),
        };

    /// <summary>The book that asks XRP for USD, read down to Carol's offer at 1 XRP a dollar.</summary>
    private static DexSnapshot Market(params DexOffer[] more) =>
        new DexSnapshot
        {
            ParentCloseTime = 800_000_000,
            ReserveBase = 10_000_000,
            ReserveIncrement = 2_000_000,
            Accounts = new[] { Account(Gw, 0), Account(Alice), Account(Bob), Account(Carol) },
            TrustLines = new[] { Line(Alice, "100"), Line(Bob, "0"), Line(Carol, "100") },
            Offers = new[] { Offer(new string('1', 64), Carol, Drops(1_000_000), Dollars("1")) }.Concat(more).ToList(),
            PartialBooks = new[] { new DexBook { TakerPays = Xrp, TakerGets = Usd } },
        };

    private static OfferCreate Create(string account, XrplAmount takerPays, XrplAmount takerGets, OfferCreateFlags flags = 0) =>
        new OfferCreate
        {
            Account = account,
            TakerPays = takerPays.ToCurrency(),
            TakerGets = takerGets.ToCurrency(),
            Flags = flags == 0 ? null : flags,
            Fee = new Currency { Value = "10" },
            Sequence = 10,
        };

    /// <summary>The market after Alice has placed an offer of 5 USD at <paramref name="drops"/> for them.</summary>
    private static DexSnapshot AfterAlice(long drops) =>
        OfferCreateCrossing.Cross(Market(), Create(Alice, Drops(drops), Dollars("5"))).SnapshotAfter;

    [TestMethod]
    public void APlacedOfferBehindTheUnreadPartAsksForDeeperBooks()
    {
        OfferCrossingResult result = OfferCreateCrossing.Cross(AfterAlice(10_000_000), Create(Bob, Dollars("3"), Drops(6_000_000)));

        Assert.IsTrue(result.NeedsDeeperBooks);
    }

    [TestMethod]
    [DataRow((OfferCreateFlags)0, "tesSUCCESS")]
    [DataRow(OfferCreateFlags.tfFillOrKill, "tecKILLED")]
    public void APlacedOfferBeyondTheLimitStillAsksForDeeperBooks(OfferCreateFlags flags, string engineResult)
    {
        OfferCrossingResult result = OfferCreateCrossing.Cross(AfterAlice(10_000_000), Create(Bob, Dollars("3"), Drops(4_500_000), flags));

        Assert.AreEqual(engineResult, result.EngineResult);
        Assert.IsTrue(result.NeedsDeeperBooks);
    }
}
