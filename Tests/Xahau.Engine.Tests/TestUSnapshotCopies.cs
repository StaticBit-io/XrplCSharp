using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Amounts;
using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace Xahau.Engine.Tests;

/// <summary>
/// A snapshot that is derived from another one carries everything that the transaction did not change: a property that
/// is added and not copied would be lost in every later quote of a plan. Each property gets a value here; a new one
/// without a value fails the test.
/// </summary>
[TestClass]
public class TestUSnapshotCopies
{
    private const string Gateway = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
    // Before the gateway in the order of the addresses: a line that changed is described from its first account.
    private const string Maker = "rBKPS4oLSaV2KVVuHH8EpQqMGgGefGFQs7";
    private const string Taker = "rf1BiGeXwwQoi8Z2ueFYTEXSwuJYfV2Jpn";
    private const string Bystander = "rDsbeomae4FXwgQTJp9Rs64Qg9vDiTCdBv";

    private const string UsdCode = "0000000000000000000000005553440000000000";

    private static readonly IssuedCurrency Native = new IssuedCurrency { Currency = "XRP" };
    private static readonly IssuedCurrency Usd = new IssuedCurrency { Currency = UsdCode, Issuer = Gateway };
    private static readonly IssuedCurrency Other = new IssuedCurrency { Currency = "0000000000000000000000004555520000000000", Issuer = Gateway };

    private static readonly LedgerRules Rules = TestULayeredDebits.XahauRules();

    // What the transaction of this test changes: it takes a part of the maker's offer.
    private static readonly string[] ChangedOfSnapshot = { nameof(DexSnapshot.Accounts), nameof(DexSnapshot.TrustLines), nameof(DexSnapshot.Offers) };
    private static readonly string[] ChangedOfAccount = { nameof(DexAccount.Balance), nameof(DexAccount.OwnerCount), nameof(DexAccount.Sequence) };
    private static readonly string[] ChangedOfLine = { nameof(DexTrustLine.Balance) };
    private static readonly string[] ChangedOfOffer = { nameof(DexOffer.TakerPays), nameof(DexOffer.TakerGets) };

    [TestMethod]
    public void TestUAfterATransaction_NothingElseIsLost()
    {
        DexSnapshot before = Full();
        RequireValues(new[] { before });

        OfferCrossingResult result = OfferCreateCrossing.Run(before, Order(), Rules);
        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.IsNull(result.PlacedTakerPays);
        DexSnapshot after = result.SnapshotAfter;

        Carried(before, after, ChangedOfSnapshot);
        Carried(Account(before, Maker), Account(after, Maker), ChangedOfAccount);
        Carried(Account(before, Taker), Account(after, Taker), ChangedOfAccount);
        Carried(Line(before, Maker), Line(after, Maker), ChangedOfLine);
        Carried(Line(before, Bystander), Line(after, Bystander), Array.Empty<string>());
        Carried(before.Offers.Single(), after.Offers.Single(), ChangedOfOffer);

        // The transaction did change what it was said to.
        Assert.AreNotEqual(before.Offers.Single().TakerGets, after.Offers.Single().TakerGets);
        Assert.AreNotEqual(Line(before, Maker).Balance, Line(after, Maker).Balance);
    }

    [TestMethod]
    public void TestUWithoutAnOffer_NothingElseIsLost()
    {
        DexSnapshot before = Full();

        DexSnapshot after = before.WithoutOffer(before.Offers.Single().Index, releaseOwnerReserve: true);

        Assert.AreEqual(0, after.Offers.Count);
        // The offer taken out is proven absent.
        Carried(before, after, new[] { nameof(DexSnapshot.Accounts), nameof(DexSnapshot.Offers), nameof(DexSnapshot.Knowledge) });
        Assert.IsTrue(after.Knowledge.IsAbsentOffer(before.Offers.Single().Index));
        Assert.IsTrue(after.Knowledge.IsAbsentOffer(new string('B', 64)));
        Carried(Account(before, Maker), Account(after, Maker), new[] { nameof(DexAccount.OwnerCount) });
    }

    /// <summary>Every property of the four types has a value that differs from the one of a new instance, in one of the objects.</summary>
    private static void RequireValues(IReadOnlyList<DexSnapshot> snapshots)
    {
        Require(new DexSnapshot(), snapshots);
        Require(new DexAccount(), snapshots.SelectMany(s => s.Accounts).ToList());
        Require(new DexTrustLine(), snapshots.SelectMany(s => s.TrustLines).ToList());
        Require(new DexOffer(), snapshots.SelectMany(s => s.Offers).ToList());
    }

    private static void Require<T>(T empty, IReadOnlyList<T> filled)
    {
        foreach (PropertyInfo property in Properties(typeof(T)))
        {
            object none = property.GetValue(empty);
            Assert.IsTrue(
                filled.Any(item => !Same(none, property.GetValue(item))),
                $"{typeof(T).Name}.{property.Name} has no value in this test: give it one, and see that it is copied.");
        }
    }

    private static void Carried<T>(T before, T after, string[] changed)
    {
        foreach (PropertyInfo property in Properties(typeof(T)))
        {
            if (!changed.Contains(property.Name))
                Assert.IsTrue(Same(property.GetValue(before), property.GetValue(after)), $"{typeof(T).Name}.{property.Name} was not carried over.");
        }
    }

    private static IEnumerable<PropertyInfo> Properties(Type type) =>
        type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    private static bool Same(object a, object b) =>
        Equals(a, b) || (a is IEnumerable first && b is IEnumerable second && a is not string && first.Cast<object>().SequenceEqual(second.Cast<object>()));

    private static DexAccount Account(DexSnapshot snapshot, string address) => snapshot.Accounts.Single(a => a.Address == address);

    private static DexTrustLine Line(DexSnapshot snapshot, string account) => snapshot.TrustLines.Single(l => l.Account == account);

    private static OfferCreateCrossing.Order Order() => new OfferCreateCrossing.Order
    {
        Account = Taker,
        TakerPays = XrplAmount.Parse(Usd, "4"),
        TakerGets = XrplAmount.Parse(Native, "4000000"),
        Fee = 10,
        Sequence = 5,
    };

    private static DexAccount Full(string address) => new DexAccount
    {
        Address = address,
        Balance = 1_000_000_000,
        OwnerCount = 3,
        Sequence = 5,
        DefaultRipple = true,
        DisallowIncomingTrustline = true,
        TransferRate = 1_000_000_000,
        TickSize = 15,
        RequireDestinationTag = true,
        DepositAuth = true,
        DepositPreauthorized = new[] { Bystander },
        DepositPreauthorizedCredentials = new[] { new[] { new DexCredentialType { Issuer = Bystander, CredentialType = "AA" } } },
    };

    private static DexSnapshot Full()
    {
        XrplAmount pays = XrplAmount.Parse(Native, "10000000");
        XrplAmount gets = XrplAmount.Parse(Usd, "10");
        // With a boundary of its own: the index of a snapshot states one for a partly read book that has none.
        DexBook unrelated = new DexBook { TakerPays = Other, TakerGets = Native, DomainId = new string('F', 64), WorstReadQuality = XrplQuality.FromAmounts(gets, pays, Rules) };
        LineKey locked = LineKey.Of(Maker, Gateway, UsdCode);
        XrplAmount one = XrplAmount.Parse(Usd, "1");
        return new DexSnapshot(
            new Dictionary<LineKey, XrplAmount> { [locked] = locked.IsFirst(Maker) ? one : -one },
            newAccountSequence: 9,
            knowledge: new DexKnowledge(absentOffers: new[] { new string('B', 64) }))
        {
            ParentCloseTime = 800_000_000,
            LedgerSequence = 7,
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new[]
            {
                new DexAccount { Address = Gateway, Balance = 1_000_000_000 },
                Full(Maker),
                Full(Taker),
                // The two settings of an issuer that would stop this offer are on an account that issues nothing in it.
                new DexAccount { Address = Bystander, Balance = 1_000_000_000, GlobalFreeze = true, RequireAuth = true },
            },
            TrustLines = new[]
            {
                new DexTrustLine
                {
                    Account = Maker,
                    Balance = XrplAmount.Parse(Usd, "10"),
                    Limit = XrplAmount.Parse(Usd, "1000"),
                    PeerLimit = XrplAmount.Parse(Usd, "1"),
                    QualityIn = 1,
                    QualityOut = 2,
                    PeerQualityIn = 3,
                    PeerQualityOut = 4,
                    NoRipple = true,
                    PeerNoRipple = true,
                    Authorized = true,
                    PeerAuthorized = true,
                    Reserve = true,
                    PeerReserve = true,
                },
                // Nothing may move on a frozen line, so these are on a line that the transaction leaves alone.
                new DexTrustLine
                {
                    Account = Bystander,
                    Balance = XrplAmount.Parse(Usd, "1"),
                    Frozen = true,
                    FrozenByAccount = true,
                    DeepFrozen = true,
                },
            },
            Offers = new[]
            {
                new DexOffer
                {
                    Index = new string('A', 64),
                    Account = Maker,
                    TakerPays = pays,
                    TakerGets = gets,
                    Quality = XrplQuality.FromAmounts(pays, gets, Rules),
                    Expiration = 900_000_000,
                    DomainId = new string('D', 64),
                    Hybrid = true,
                    EnteredLater = true,
                },
            },
            // Both books of the offer are read ones, or the index adds them to the partly read books.
            ReadBooks = new[] { new DexBook { TakerPays = Native, TakerGets = Usd }, new DexBook { TakerPays = Native, TakerGets = Usd, DomainId = new string('D', 64) }, unrelated },
            ReachedPartialBook = true,
            Pools = new[] { new DexAmmPool { Account = "rAMMpooLAccount11111111111111111", Balance = XrplAmount.Parse(Native, "1000000"), Balance2 = XrplAmount.Parse(Other, "1") } },
            MptIssuances = new[] { new DexMptIssuance { MptIssuanceId = "00000001B5F762798A53D543A014CAF8B297CFF8F2F937E8", Issuer = Bystander } },
            MptHoldings = new[] { new DexMptHolding { MptIssuanceId = "00000001B5F762798A53D543A014CAF8B297CFF8F2F937E8", Account = Maker, Amount = 1 } },
            // The maker owns the domain of its hybrid offer, or the offer is not one that can be taken.
            Domains = new[] { new DexDomain { DomainId = new string('D', 64), Owner = Maker } },
            // Xahau has no credentials and cannot index one; an entry without a subject is skipped and still has to be carried.
            Credentials = new[] { new DexCredential { Issuer = Gateway, CredentialType = "AA" } },
            PartialBooks = new[] { unrelated },
            ApproximatedOwners = new[] { Bystander },
        };
    }
}
