using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Amounts;
using Xrpl.Models.Common;
using Xrpl.Models.Transactions;
using Xrpl.Utils.Hashes;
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

    private static readonly string DomainId = new string('A', 64);

    private static OfferCrossingResult Buy(DexSnapshot snapshot, string dollars, long drops, string domain = null)
    {
        OfferCreate offer = Create(Bob, Dollars(dollars), Drops(drops), OfferCreateFlags.tfImmediateOrCancel);
        offer.DomainID = domain;
        return OfferCreateCrossing.Cross(snapshot, offer);
    }

    private static OfferCreate DomainBuy(string owner)
    {
        OfferCreate offer = Create(owner, Dollars("1"), Drops(2_000_000), OfferCreateFlags.tfImmediateOrCancel);
        offer.DomainID = DomainId;
        offer.Sequence = 11;
        return offer;
    }

    private static DexBook Book(DexSnapshot snapshot) => snapshot.PartialBooks.Single(b => b.DomainId == null);

    private static XrplQuality Price(long drops, string dollars) => XrplQuality.FromAmounts(Drops(drops), Dollars(dollars));

    /// <summary>The market with its book read down to one XRP a dollar, stated.</summary>
    private static DexSnapshot Stated(DexSnapshot market, params DexOffer[] more) =>
        new DexSnapshot
        {
            ParentCloseTime = market.ParentCloseTime,
            ReserveBase = market.ReserveBase,
            ReserveIncrement = market.ReserveIncrement,
            Accounts = market.Accounts,
            TrustLines = market.TrustLines,
            Offers = market.Offers.Concat(more).ToList(),
            PartialBooks = new[] { new DexBook { TakerPays = Xrp, TakerGets = Usd, WorstReadQuality = Price(1_000_000, "1") } },
        };

    [TestMethod]
    public void APaymentThatSeesThePlacedOfferAsksForDeeperBooks()
    {
        Payment payment = new Payment
        {
            Account = Bob,
            Destination = Carol,
            Amount = Dollars("3").ToCurrency(),
            SendMax = Drops(6_000_000).ToCurrency(),
            Flags = PaymentFlags.tfPartialPayment,
            Fee = new Currency { Value = "10" },
        };

        Assert.IsTrue(PaymentFlow.Evaluate(AfterAlice(10_000_000), payment).NeedsDeeperBooks);
    }

    [TestMethod]
    public void APlacedOfferOfTheBoundaryPriceStandsBehindTheUnreadPart()
    {
        DexSnapshot after = AfterAlice(5_000_000);

        Assert.IsFalse(Buy(after, "0.5", 500_000).NeedsDeeperBooks);
        Assert.IsTrue(Buy(after, "2", 2_000_000).NeedsDeeperBooks);
    }

    [TestMethod]
    public void APlacedOfferOfABetterPriceStandsInFront()
    {
        DexSnapshot after = AfterAlice(4_500_000);

        OfferCrossingResult within = Buy(after, "5", 4_500_000);

        Assert.AreEqual("tesSUCCESS", within.EngineResult);
        Assert.IsFalse(within.NeedsDeeperBooks);
        Assert.IsTrue(Buy(after, "7", 7_000_000).NeedsDeeperBooks);
    }

    [TestMethod]
    [DataRow(7_500_000L, true)]
    [DataRow(4_500_000L, false)]
    public void ASecondPlacedOfferIsMeasuredAgainstTheSameBoundary(long drops, bool behind)
    {
        OfferCreate second = Create(Alice, Drops(drops), Dollars("5"));
        second.Sequence = 11;
        DexSnapshot after = OfferCreateCrossing.Cross(AfterAlice(10_000_000), second).SnapshotAfter;

        Assert.AreEqual(Price(1_000_000, "1").Value, Book(after).WorstReadQuality.Value.Value);
        Assert.AreEqual(behind, Buy(after, "3", 6_000_000).NeedsDeeperBooks);
    }

    [TestMethod]
    public void TheBoundaryIsNotComputedAgain()
    {
        DexSnapshot after = AfterAlice(10_000_000);
        DexSnapshot rebuilt = new DexSnapshot
        {
            ParentCloseTime = after.ParentCloseTime,
            ReserveBase = after.ReserveBase,
            ReserveIncrement = after.ReserveIncrement,
            Accounts = after.Accounts,
            TrustLines = after.TrustLines,
            Offers = after.Offers,
            PartialBooks = after.PartialBooks,
        };

        Assert.AreEqual(Price(1_000_000, "1").Value, Book(after).WorstReadQuality.Value.Value);
        Assert.IsTrue(Buy(rebuilt, "3", 6_000_000).NeedsDeeperBooks);
    }

    [TestMethod]
    public void APartlyFilledOfferOfTheBoundaryPriceKeepsItsPlace()
    {
        OfferCrossingResult result = Buy(AfterAlice(5_000_000), "2", 2_000_000);

        DexOffer left = result.SnapshotAfter.Offers.Single(o => o.Account == Alice);
        Assert.IsTrue(result.NeedsDeeperBooks);
        Assert.AreEqual(Dollars("4"), left.TakerGets);
        Assert.IsTrue(left.EnteredLater);
    }

    [TestMethod]
    [DataRow(10_000_000L)]
    [DataRow(5_000_000L)]
    public void AnOfferReadForOfferSequenceStandsBehindAfterTecKilled(long drops)
    {
        // As the loader adds it: at the boundary price or worse, and not from the book.
        DexOffer resting = Offer(Hashes.HashOfferId(Alice, 5), Alice, Drops(drops), Dollars("5")).With(Drops(drops), Dollars("5"), enteredLater: true);
        DexSnapshot market = Stated(Market(), resting);
        OfferCreate kill = Create(Alice, Dollars("1"), Drops(1), OfferCreateFlags.tfFillOrKill);
        kill.OfferSequence = 5;

        OfferCrossingResult killed = OfferCreateCrossing.Cross(market, kill);

        Assert.AreEqual("tecKILLED", killed.EngineResult);
        Assert.IsFalse(killed.NeedsDeeperBooks);
        Assert.IsTrue(killed.SnapshotAfter.Offers.Single(o => o.Account == Alice).EnteredLater);
        Assert.AreEqual(Price(1_000_000, "1").Value, Book(killed.SnapshotAfter).WorstReadQuality.Value.Value);
        Assert.IsTrue(Buy(killed.SnapshotAfter, "3", 6_000_000).NeedsDeeperBooks);
    }

    [TestMethod]
    public void AnOfferInTwoBooksIsMeasuredInEach()
    {
        DexDomain domain = new DexDomain
        {
            DomainId = DomainId,
            Owner = Carol,
            AcceptedCredentials = new[] { new DexCredentialType { Issuer = Carol, CredentialType = "02" } },
        };
        DexSnapshot market = Stated(Market());
        DexSnapshot snapshot = new DexSnapshot
        {
            ParentCloseTime = market.ParentCloseTime,
            ReserveBase = market.ReserveBase,
            ReserveIncrement = market.ReserveIncrement,
            Accounts = market.Accounts,
            TrustLines = market.TrustLines,
            Offers = market.Offers,
            PartialBooks = market.PartialBooks,
            Domains = new[] { domain },
            Credentials = new[] { Alice, Bob }
                .Select(subject => new DexCredential { Subject = subject, Issuer = Carol, CredentialType = "02", Accepted = true })
                .ToList(),
        };
        OfferCreate hybrid = Create(Alice, Drops(10_000_000), Dollars("5"), OfferCreateFlags.tfHybrid);
        hybrid.DomainID = DomainId;
        DexSnapshot after = OfferCreateCrossing.Cross(snapshot, hybrid).SnapshotAfter;
        OfferCrossingResult inDomain = OfferCreateCrossing.Cross(after, DomainBuy(Bob));

        Assert.AreEqual(2, after.Offers.Count);
        Assert.IsTrue(Buy(after, "3", 6_000_000).NeedsDeeperBooks, "the open book is read in part");
        Assert.AreEqual(Drops(2_000_000), inDomain.Paid, "Alice's hybrid offer, taken by another member");
        Assert.IsFalse(inDomain.NeedsDeeperBooks, "the domain book is held whole");
    }

    [TestMethod]
    public void APoolDoesNotHideAnOfferBehindTheUnreadPart()
    {
        string pool = XrplWallet.Generate().ClassicAddress;
        DexSnapshot market = Stated(Market(), Offer(new string('2', 64), Alice, Drops(10_000_000), Dollars("5")));
        DexSnapshot snapshot = new DexSnapshot
        {
            ParentCloseTime = market.ParentCloseTime,
            ReserveBase = market.ReserveBase,
            ReserveIncrement = market.ReserveIncrement,
            Accounts = market.Accounts,
            TrustLines = market.TrustLines,
            // Without Carol's offer the walk meets the one behind at once.
            Offers = market.Offers.Where(o => o.Account != Carol).ToList(),
            PartialBooks = market.PartialBooks,
            Pools = new[] { new DexAmmPool { Account = pool, Balance = Drops(1_000_000_000), Balance2 = Dollars("2000") } },
        };

        OfferCrossingResult result = Buy(snapshot, "1", 1_000_000);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.IsTrue(result.NeedsDeeperBooks);
    }

    [TestMethod]
    public void TheFlagIsInheritedByTheChain()
    {
        OfferCrossingResult first = Buy(Market(), "3", 6_000_000);

        Assert.IsTrue(first.NeedsDeeperBooks);
        OfferCreate next = Create(Alice, Drops(10_000_000), Dollars("5"));
        Assert.IsTrue(OfferCreateCrossing.Cross(first.SnapshotAfter, next).NeedsDeeperBooks);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void APlacedOfferInABookTheLoaderNeverReadAsksForDeeperBooks(bool loaded)
    {
        DexSnapshot market = Market();
        DexSnapshot snapshot = new DexSnapshot
        {
            ParentCloseTime = market.ParentCloseTime,
            ReserveBase = market.ReserveBase,
            ReserveIncrement = market.ReserveIncrement,
            Accounts = market.Accounts,
            TrustLines = market.TrustLines,
            // The loader lists what it read; by hand, an unlisted book is empty.
            ReadBooks = loaded ? Array.Empty<DexBook>() : null,
        };
        DexSnapshot after = OfferCreateCrossing.Cross(snapshot, Create(Alice, Drops(10_000_000), Dollars("5"))).SnapshotAfter;

        Assert.AreEqual(loaded, Buy(after, "1", 2_000_000).NeedsDeeperBooks);
    }

    // ---- a book the loader never read ----

    /// <summary>The market as a loader read it for one direction: the book that asks XRP, whole.</summary>
    private static DexSnapshot Loaded()
    {
        DexSnapshot market = Market();
        return new DexSnapshot
        {
            ParentCloseTime = market.ParentCloseTime,
            ReserveBase = market.ReserveBase,
            ReserveIncrement = market.ReserveIncrement,
            Accounts = market.Accounts,
            TrustLines = market.TrustLines,
            Offers = market.Offers,
            ReadBooks = new[] { new DexBook { TakerPays = Xrp, TakerGets = Usd } },
        };
    }

    [TestMethod]
    public void SellingBackIntoABookTheLoaderNeverReadAsksForDeeperBooks()
    {
        OfferCrossingResult bought = OfferCreateCrossing.Cross(Loaded(), Create(Alice, Dollars("1"), Drops(1_000_000)));
        OfferCreate sell = Create(Alice, Drops(1_000_000), Dollars("1"));
        sell.Sequence = 11;

        OfferCrossingResult sold = OfferCreateCrossing.Cross(bought.SnapshotAfter, sell);

        Assert.IsFalse(bought.NeedsDeeperBooks);
        Assert.AreEqual("tesSUCCESS", sold.EngineResult);
        Assert.IsTrue(sold.NeedsDeeperBooks);
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public void AnOpenOfferAfterADomainOfferAsksForDeeperBooks(bool domainAgain, bool expected)
    {
        DexDomain domain = new DexDomain
        {
            DomainId = DomainId,
            Owner = Carol,
            AcceptedCredentials = new[] { new DexCredentialType { Issuer = Carol, CredentialType = "02" } },
        };
        DexSnapshot market = Market();
        // As a loader read it for a domain offer: the domain's book of the pair, not the open one.
        DexSnapshot snapshot = new DexSnapshot
        {
            ParentCloseTime = market.ParentCloseTime,
            ReserveBase = market.ReserveBase,
            ReserveIncrement = market.ReserveIncrement,
            Accounts = market.Accounts,
            TrustLines = market.TrustLines,
            Domains = new[] { domain },
            Credentials = new[] { new DexCredential { Subject = Alice, Issuer = Carol, CredentialType = "02", Accepted = true } },
            ReadBooks = new[] { new DexBook { TakerPays = Xrp, TakerGets = Usd, DomainId = DomainId } },
        };
        OfferCreate first = Create(Alice, Dollars("1"), Drops(2_000_000));
        first.DomainID = DomainId;
        OfferCrossingResult inDomain = OfferCreateCrossing.Cross(snapshot, first);
        OfferCreate next = Create(Alice, Dollars("1"), Drops(1_000_000));
        next.Sequence = 11;
        next.DomainID = domainAgain ? DomainId : null;

        OfferCrossingResult result = OfferCreateCrossing.Cross(inDomain.SnapshotAfter, next);

        Assert.AreEqual("tesSUCCESS", inDomain.EngineResult);
        Assert.IsFalse(inDomain.NeedsDeeperBooks);
        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(expected, result.NeedsDeeperBooks);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void OneOfTwoPathsMeetingAPartlyReadBookAsksForDeeperBooks(bool partial)
    {
        IssuedCurrency eur = new IssuedCurrency { Currency = "EUR", Issuer = Gw };
        DexSnapshot market = Market();
        DexSnapshot snapshot = new DexSnapshot
        {
            ParentCloseTime = market.ParentCloseTime,
            ReserveBase = market.ReserveBase,
            ReserveIncrement = market.ReserveIncrement,
            Accounts = market.Accounts,
            TrustLines = market.TrustLines,
            Offers = market.Offers,
            // Only the second path turns to the euro.
            PartialBooks = partial ? new[] { new DexBook { TakerPays = Xrp, TakerGets = eur } } : Array.Empty<DexBook>(),
        };
        Payment payment = new Payment
        {
            Account = Bob,
            Destination = Carol,
            Amount = Dollars("1").ToCurrency(),
            SendMax = Drops(6_000_000).ToCurrency(),
            Flags = PaymentFlags.tfPartialPayment,
            Fee = new Currency { Value = "10" },
            Paths = new List<List<PathStep>>
            {
                new List<PathStep>
                {
                    new PathStep { CurrencyCode = "EUR", Issuer = Gw },
                    new PathStep { CurrencyCode = "USD", Issuer = Gw },
                },
            },
        };

        PaymentFlowResult result = PaymentFlow.Evaluate(snapshot, payment);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(partial, result.NeedsDeeperBooks);
    }
}
