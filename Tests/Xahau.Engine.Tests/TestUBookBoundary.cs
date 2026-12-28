using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Amounts;

using static Xahau.Engine.Tests.TraceWorld;

namespace Xahau.Engine.Tests;

/// <summary>
/// A book of 100 offers of which 50 are loaded, and two transactions. The first places an offer in it or cancels the
/// last loaded one; the second takes 49, 50 or 51 offers. What was not loaded is needed as soon as the walk comes to
/// what stands behind the price of the 50th offer, and with the whole book loaded never.
/// </summary>
[TestClass]
public class TestUBookBoundary
{
    private const int Whole = 100;
    private const int Loaded = 50;

    /// <summary>What the offer <paramref name="number"/> asks for its one USD, in millionths of XAH.</summary>
    private static long Price(int number) => 1_000_000 + (number * 1_000);

    public enum First
    {
        Worse,
        Same,
        Better,
        CancelsTheLast,
    }

    [TestMethod]
    [DataRow(First.Worse, 49, false)]
    [DataRow(First.Worse, 50, true)]
    [DataRow(First.Worse, 51, true)]
    [DataRow(First.Same, 49, false)]
    [DataRow(First.Same, 50, true)]
    [DataRow(First.Same, 51, true)]
    [DataRow(First.Better, 49, false)]
    [DataRow(First.Better, 50, false)]
    [DataRow(First.Better, 51, true)]
    [DataRow(First.CancelsTheLast, 49, true)]
    [DataRow(First.CancelsTheLast, 50, true)]
    [DataRow(First.CancelsTheLast, 51, true)]
    public void TestUTheLoadedPartEndsAtItsBoundary(First first, int taken, bool needed)
    {
        (DexTrace part, OfferCrossingResult result) = Second(Loaded, first, taken);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        CollectionAssert.AreEqual(
            needed ? new[] { $"EndOfBook XRP/ {UsdCode}/{Gateway}" } : System.Array.Empty<string>(),
            Books(part));
        Assert.AreEqual(needed, result.NeedsDeeperBooks);

        (DexTrace whole, OfferCrossingResult all) = Second(Whole, first, taken);
        Assert.AreEqual("tesSUCCESS", all.EngineResult);
        CollectionAssert.AreEqual(System.Array.Empty<string>(), Books(whole));
        Assert.IsFalse(all.NeedsDeeperBooks);
    }

    // Offers 50 to 70 have one price, and offers 1 to 50 are read. A transaction names offer 70, is refused and
    // leaves it; the next takes 50 offers and half of one. Offers 51 to 69 stand before offer 70.
    [TestMethod]
    public void TestUANamedOfferOfTheBoundaryPrice_StandsBehindWhatWasNotRead()
    {
        DexOffer named = TraceWorld.Offer(Maker, 170, Xah(Price(Loaded)), Amount(Usd(), "1"));
        named = named.With(named.TakerPays, named.TakerGets, enteredLater: true);
        List<DexOffer> offers = Enumerable.Range(1, Loaded)
            .Select(n => TraceWorld.Offer(Maker, (uint)(100 + n), Xah(Price(n)), Amount(Usd(), "1")))
            .Append(named)
            .ToList();
        DexSnapshot snapshot = Snapshot(
            new[]
            {
                Account(Gateway),
                Account(Maker, 1_000_000_000, owners: 101, sequence: 500),
                Account(Other, 1_000_000_000, owners: 2),
                Account(Taker, 1_000_000_000, owners: 2),
            },
            new[] { Line(Maker, Usd(), "1000"), Line(Other, Usd(), "10") },
            offers,
            partial: new[] { new DexBook { TakerPays = Native, TakerGets = Usd(), WorstReadQuality = named.Quality } });

        OfferCrossingResult refused = OfferCreateCrossing.Run(
            snapshot, Order(Other, Amount(Eur(), "1"), Amount(Usd(), "1"), offerId: named.Index), Rules, new DexTrace());
        Assert.AreEqual("tecNO_PERMISSION", refused.EngineResult);
        DexTrace trace = new DexTrace();
        OfferCrossingResult taken = OfferCreateCrossing.Run(
            refused.SnapshotAfter,
            Order(Taker, Amount(Usd(), "50.5"), Xah(101_000_000), OfferOrderFlags.ImmediateOrCancel),
            Rules,
            trace);

        Assert.AreEqual("tesSUCCESS", taken.EngineResult);
        Assert.AreEqual(Amount(Usd(), "0.5"), taken.Offers.Single(o => o.Index == named.Index).TakerGets);
        CollectionAssert.AreEqual(new[] { $"EndOfBook XRP/ {UsdCode}/{Gateway}" }, Books(trace));
    }

    // A book with a price it was read down to is one read in part, however it is listed.
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TestUABookWithAReadPrice_IsReadInPart(bool amongTheReadOnes)
    {
        DexOffer offer = TraceWorld.Offer(Maker, 101, Xah(Price(1)), Amount(Usd(), "1"));
        DexBook[] others = { Book(Usd(), Native) };
        DexSnapshot snapshot = Snapshot(
            new[] { Account(Gateway), Account(Maker, owners: 2), Account(Taker, 1_000_000_000) },
            new[] { Line(Maker, Usd(), "1000") },
            new[] { offer },
            amongTheReadOnes ? others.Append(Book(Native, Usd())).ToArray() : others,
            partial: new[] { new DexBook { TakerPays = Native, TakerGets = Usd(), WorstReadQuality = offer.Quality } });
        DexTrace trace = new DexTrace();

        OfferCreateCrossing.Run(snapshot, Order(Taker, Amount(Usd(), "2"), Xah(4_000_000)), Rules, trace);

        CollectionAssert.AreEqual(new[] { $"EndOfBook XRP/ {UsdCode}/{Gateway}" }, Books(trace));
    }

    // The taker has no line for USD yet, which is asked for and is not what this is about.
    private static string[] Books(DexTrace trace) =>
        Needs(trace).Where(need => need.StartsWith("Book", System.StringComparison.Ordinal) || need.StartsWith("EndOfBook", System.StringComparison.Ordinal)).ToArray();

    private static (DexTrace Trace, OfferCrossingResult Result) Second(int loaded, First first, int taken)
    {
        List<DexOffer> offers = Enumerable.Range(1, loaded)
            .Select(n => TraceWorld.Offer(Maker, (uint)(100 + n), Xah(Price(n)), Amount(Usd(), "1")))
            .ToList();
        DexSnapshot snapshot = Snapshot(
            new[]
            {
                Account(Gateway),
                Account(Maker, 1_000_000_000, owners: 101, sequence: 500),
                Account(Other, 1_000_000_000, owners: 2),
                Account(Taker, 1_000_000_000, owners: 2),
            },
            new[] { Line(Maker, Usd(), "1000"), Line(Other, Usd(), "10"), Line(Maker, Eur(), "0") },
            offers,
            // The book itself and the books the other offers go into, which hold nothing.
            new[] { Book(Native, Usd()), Book(Usd(), Native), Book(Eur(), Usd()), Book(Usd(), Eur()), Book(Eur(), Native), Book(Native, Eur()) },
            partial: loaded < Whole ? new[] { Book(Native, Usd()) } : null);

        OfferCreateCrossing.Order order = first switch
        {
            // Another account sells a USD: the offer enters the book at this price.
            First.Worse => Order(Other, Xah(Price(Loaded) + 500), Amount(Usd(), "1")),
            First.Same => Order(Other, Xah(Price(Loaded)), Amount(Usd(), "1")),
            First.Better => Order(Other, Xah(Price(Loaded) - 500), Amount(Usd(), "1")),
            // The maker cancels her 50th offer in favour of one in another book.
            _ => Order(Maker, Amount(Eur(), "1000"), Amount(Usd(), "1"), offerSequence: 100 + Loaded, sequence: 500),
        };

        OfferCrossingResult placed = OfferCreateCrossing.Run(snapshot, order, Rules, new DexTrace());
        Assert.AreEqual("tesSUCCESS", placed.EngineResult);
        Assert.IsNotNull(placed.PlacedTakerGets);

        DexTrace trace = new DexTrace();
        OfferCreateCrossing.Order take = Order(
            Taker,
            Amount(Usd(), taken.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Xah(taken * 2_000_000L),
            OfferOrderFlags.ImmediateOrCancel);
        return (trace, OfferCreateCrossing.Run(placed.SnapshotAfter, take, Rules, trace));
    }
}
