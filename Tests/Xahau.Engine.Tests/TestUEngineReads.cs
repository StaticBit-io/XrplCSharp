using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Amounts;

using static Xahau.Engine.Tests.TraceWorld;
using static Xrpl.Models.Common.Common;

namespace Xahau.Engine.Tests;

/// <summary>
/// Holds the engine to recording what it reads of the ledger: a read that the recorder does not see makes a wrong
/// quote look exact. It is held from two sides: the places of the code that reach the loaded state are listed with the
/// reason for each, and on a number of ledgers accounts, lines, books and offers are taken away, and accounts' XAH and
/// owner counts changed, to see that whatever changes a result has been recorded.
/// </summary>
/// <remarks>
/// What is not seen: a new use of a value that was read already (the list counts calls, not what is done with their
/// results); the properties of <see cref="DexAccount"/> other than its balance and owner count; and whatever only a
/// scenario that is not in the list would reach.
/// </remarks>
[TestClass]
public class TestUEngineReads
{
    /// <summary>
    /// The places of the engine that call a member which hands out loaded entries, a balance or an owner count past
    /// the recorder. A new one fails here: see that it records what it asks for, and write it into the list with why.
    /// A new use of what such a place has read already is not seen, nor another property of an account.
    /// </summary>
    [TestMethod]
    public void TestUEveryReadOfTheState_HasBeenLookedAt()
    {
        Dictionary<int, string> guarded = Guarded().ToDictionary(m => m.MetadataToken, m => $"{m.DeclaringType.Name}.{m.Name}");

        string[] found = typeof(DexSnapshot).Assembly.GetTypes()
            .Where(t => Outermost(t).Namespace == "Xrpl.Amounts" && Outermost(t) != typeof(DexIndex))
            .SelectMany(Bodies)
            .SelectMany(method => Calls(method)
                .Where(guarded.ContainsKey)
                .Select(token => $"{Source(method)} -> {guarded[token]}"))
            .GroupBy(read => read, StringComparer.Ordinal)
            .Select(reads => $"{reads.Key} x{reads.Count()}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] reviewed = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "ReviewedReads.txt"))
            .Select(line => line.Split('#')[0].Trim())
            .Where(line => line.Length > 0)
            .ToArray();

        Assert.AreEqual(
            string.Empty,
            string.Join(
                Environment.NewLine,
                found.Except(reviewed).Select(r => "+ " + r).Concat(reviewed.Except(found).Select(r => "- " + r))),
            "ReviewedReads.txt is the reads of the ledger the engine has: see that a new one is recorded.");
    }

    private static IEnumerable<MethodInfo> Guarded()
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        string[] entries =
        {
            "Accounts", "TrustLines", "Lines", "Offers", "Pools", "PoolAccounts", "MptIssuances", "MptHoldings", "Domains",
            "Credentials", "CredentialsById", "PartialBooks", "Locks",
        };

        // Every member of the index, so that one for a new kind of entry is guarded too.
        IEnumerable<MethodInfo> index = typeof(DexIndex).GetMethods(all)
            .Where(m => m.Name is not ("Of" or "Register" or "CredentialKey" or "get_Snapshot") && !m.Name.Contains('<')
                        && m.Name is not ("AddLine" or "AddMptHolding" or "AddPoolHoldings" or "AddUnreadBooks" or "WorstRead" or "ReadDownTo" or "BooksOf" or "BookForWrite" or "FirstView" or "StableSortByQuality"));
        IEnumerable<MethodInfo> world = typeof(DexWorld).GetMethods(all)
            .Where(m => entries.Any(e => m.Name == "get_" + e && m.Name != "get_Accounts") || m.Name == "Book");
        IEnumerable<MethodInfo> snapshot = typeof(DexSnapshot).GetMethods(all).Where(m => entries.Any(e => m.Name == "get_" + e));
        IEnumerable<MethodInfo> account = typeof(DexAccount).GetMethods(all).Where(m => m.Name is "get_Balance" or "get_OwnerCount");
        IEnumerable<MethodInfo> view = typeof(DexView).GetMethods(all)
            .Where(m => m.Name is "Read" or "Initial" or "SnapshotBalance" or "OwnerCount" or "ReserveOwnerCount" or "ReadXrp" or "InitialXrp" or "Counts" or "XrpForWrite");

        // What hands the offers of a book, and the writable XRP of an account, to whoever calls it.
        IEnumerable<MethodInfo> books = typeof(BookCrossingStep).GetMethods(all).Where(m => m.Name == "Offers");

        return index.Concat(world).Concat(snapshot).Concat(account).Concat(view).Concat(books);
    }

    /// <summary>The method of the source a body belongs to: local functions and lambdas count for the one they stand in.</summary>
    private static string Source(MethodBase method)
    {
        Type type = method.DeclaringType;
        Match named = Regex.Match(method.Name, @"<(\.?\w+)>");
        for (; type.Name.Contains('<'); type = type.DeclaringType)
        {
            if (!named.Success)
                named = Regex.Match(type.Name, @"<(\.?\w+)>");
        }

        return $"{type.Name}.{(named.Success ? named.Groups[1].Value : method.Name)}";
    }

    private static Type Outermost(Type type) => type.DeclaringType is null ? type : Outermost(type.DeclaringType);

    private static IEnumerable<MethodBase> Bodies(Type type)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        return type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all));
    }

    /// <summary>The tokens a method calls or takes the address of.</summary>
    private static IEnumerable<int> Calls(MethodBase method)
    {
        byte[] il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
            yield break;

        for (int position = 0; position < il.Length;)
        {
            short value = il[position] == 0xFE ? (short)(0xFE00 | il[position + 1]) : il[position];
            OpCode code = OpCodesByValue[value];
            position += code.Size;
            if (code == OpCodes.Call || code == OpCodes.Callvirt || code == OpCodes.Ldftn || code == OpCodes.Ldvirtftn)
                yield return BitConverter.ToInt32(il, position);

            position += code.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, position)),
                _ => 4,
            };
        }
    }

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Static | BindingFlags.Public)
        .Select(f => (OpCode)f.GetValue(null))
        .ToDictionary(c => c.Value);

    // ---- what is taken away or changed ----

    private const string Issuer = Fourth;

    private static IssuedCurrency Theirs => Eur(Issuer);

    /// <summary>A transaction on a ledger, run with whatever of the ledger it is given.</summary>
    private sealed record Scenario(
        string Name,
        DexAccount[] Accounts,
        DexTrustLine[] Lines,
        DexOffer[] Offers,
        string Sender,
        Func<DexSnapshot, DexTrace, (string Signature, bool RefusedInPreclaim)> Run,
        IReadOnlyDictionary<LineKey, XrplAmount> Locks = null);

    private static Scenario Crossing(string name, OfferCreateCrossing.Order order, DexAccount[] accounts, DexTrustLine[] lines, DexOffer[] offers) =>
        new Scenario(name, accounts, lines, offers, order.Account, (s, t) => (Signature(OfferCreateCrossing.Run(s, order, Rules, t)), t.RefusedInPreclaim));

    private static Scenario Paying(string name, PaymentFlow.PaymentOrder payment, DexAccount[] accounts, DexTrustLine[] lines, DexOffer[] offers) =>
        new Scenario(name, accounts, lines, offers, payment.Account, (s, t) => (Signature(PaymentFlow.Run(s, payment, Rules, t)), t.RefusedInPreclaim));

    private static IEnumerable<Scenario> Scenarios()
    {
        DexAccount[] Accounts(bool depositAuth = false, ulong destination = 100_000_000, bool frozen = false) => new[]
        {
            Account(Gateway, globalFreeze: frozen),
            Account(Issuer, transferRate: 1_002_000_000),
            Account(Maker, 30_000_000, owners: 5),
            Account(Taker, 30_000_000, owners: 5),
            Account(Other, destination, owners: 5, depositAuth: depositAuth),
        };
        DexTrustLine[] Lines() => new[]
        {
            Line(Maker, Usd(), "100"),
            Line(Maker, Theirs, "100"),
            Line(Taker, Usd(), "30"),
            Line(Other, Usd(), "5"),
        };
        DexOffer usdForXah = TestUTrace.MakersUsd();
        DexOffer xahForUsd = TraceWorld.Offer(Maker, 4, Amount(Usd(), "10"), Xah(10_000_000));
        DexOffer xahForEur = TraceWorld.Offer(Maker, 6, Amount(Theirs, "10"), Xah(10_000_000));
        DexOffer eurForXah = TraceWorld.Offer(Maker, 7, Xah(10_000_000), Amount(Theirs, "10"));
        DexOffer[] Book() => new[] { usdForXah, xahForUsd, xahForEur, eurForXah };

        yield return Crossing("XAH for USD, the rest placed", Order(Taker, Amount(Usd(), "20"), Xah(20_000_000)), Accounts(), Lines(), Book());
        yield return Crossing("XAH for USD with no line yet", Order(Taker, Amount(Theirs, "20"), Xah(20_000_000)), Accounts(), Lines(), Book());
        yield return Crossing("USD for XAH, the rest placed", Order(Taker, Xah(20_000_000), Amount(Usd(), "20")), Accounts(), Lines(), Book());
        yield return Crossing("USD for EUR over XAH", Order(Taker, Amount(Theirs, "5"), Amount(Usd(), "8")), Accounts(), Lines(), Book());
        yield return Crossing("immediate or cancel", Order(Taker, Xah(20_000_000), Amount(Usd(), "20"), OfferOrderFlags.ImmediateOrCancel), Accounts(), Lines(), Book());
        yield return Crossing(
            "an offer cancelled",
            Order(Taker, Amount(Usd(), "1"), Xah(100), offerSequence: 3),
            Accounts(),
            Lines(),
            Book().Append(TraceWorld.Offer(Taker, 3, Amount(Usd(), "100"), Xah(1_000_000))).ToArray());
        yield return Crossing("an offer of another named", Order(Taker, Amount(Usd(), "1"), Xah(100), offerId: usdForXah.Index), Accounts(), Lines(), Book());
        yield return Paying("XAH to an account", Payment(Taker, Other, Xah(5_000_000)), Accounts(), Lines(), Book());
        yield return Paying("a small payment to a closed account", Payment(Taker, Other, Xah(500_000)), Accounts(depositAuth: true, destination: 500_000), Lines(), Book());
        yield return Paying("USD through the gateway", Payment(Taker, Other, Amount(Usd(), "3")), Accounts(), Lines(), Book());
        yield return Paying(
            "USD bought with XAH",
            Payment(Taker, Other, Amount(Usd(), "3"), Xah(5_000_000)),
            Accounts(),
            Lines(),
            Book());
        yield return Paying(
            "EUR bought with USD over XAH",
            Payment(Taker, Maker, Amount(Theirs, "3"), Amount(Usd(), "6"), new IReadOnlyList<PathElement>[] { new[] { new PathElement(null, "XRP", null) } }),
            Accounts(),
            Lines(),
            Book());
        yield return Paying("a frozen issuer", Payment(Taker, Other, Amount(Usd(), "3")), Accounts(frozen: true), Lines(), Book());

        // Every holder of the gateway's USD but the other is authorized.
        DexAccount[] authorizing = Accounts().Select(a => a.Address == Gateway ? Account(Gateway, requireAuth: true) : a).ToArray();
        DexTrustLine[] authorized = Lines().Select(l => l.Account == Other ? l : Authorized(l)).ToArray();
        yield return Crossing("an issuer that requires authorization", Order(Taker, Amount(Usd(), "20"), Xah(20_000_000)), authorizing, authorized, Book());

        // Of the maker's 100 USD all but 4 are locked: her offer is funded in part.
        LineKey line = LineKey.Of(Maker, Gateway, UsdCode);
        XrplAmount locked = Amount(Usd(), "96");
        yield return Crossing("a locked line", Order(Taker, Amount(Usd(), "20"), Xah(20_000_000)), Accounts(), Lines(), Book()) with
        {
            Locks = new Dictionary<LineKey, XrplAmount> { [line] = line.IsFirst(Maker) ? locked : -locked },
        };
    }

    /// <summary>
    /// What a loader would prove for the scenario: it asks for what was missed, finds that the ledger does not have
    /// it, and runs again, until nothing is missed.
    /// </summary>
    private static DexKnowledge Proven(Scenario scenario)
    {
        List<string> accounts = new List<string>();
        List<LineKey> lines = new List<LineKey>();
        List<string> offers = new List<string>();
        for (;;)
        {
            DexKnowledge knowledge = new DexKnowledge(accounts, lines, offers);
            DexTrace trace = new DexTrace();
            scenario.Run(Loaded(scenario, knowledge), trace);
            if (trace.Needs.Count == 0)
                return knowledge;

            foreach (DexNeed need in trace.Needs)
            {
                if (need.Kind == DexNeedKind.Account)
                    accounts.Add(need.First);
                else if (need.Kind == DexNeedKind.Line)
                    lines.Add(new LineKey(need.First, need.Second, need.Currency));
                else if (need.Kind == DexNeedKind.Offer)
                    offers.Add(need.First);
                else
                    Assert.Fail($"{scenario.Name}: every book of the scenario is read, and {Text(need)} is asked for.");
            }
        }
    }

    private static DexTrustLine Authorized(DexTrustLine line) => new DexTrustLine
    {
        Account = line.Account,
        Balance = line.Balance,
        Limit = line.Limit,
        Reserve = line.Reserve,
        PeerAuthorized = true,
    };

    private static DexSnapshot Loaded(Scenario scenario, DexKnowledge knowledge, DexAccount[] accounts = null, DexTrustLine[] lines = null, DexOffer[] offers = null, DexBook[] books = null)
    {
        IssuedCurrency[] assets = { Native, Usd(), Theirs };
        books ??= (from pays in assets from gets in assets where pays != gets select TraceWorld.Book(pays, gets)).ToArray();
        return Snapshot(accounts ?? scenario.Accounts, lines ?? scenario.Lines, offers ?? scenario.Offers, books, knowledge, locks: scenario.Locks);
    }

    [TestMethod]
    public void TestUTakingSomethingAway_ChangesNothingThatIsNotRecorded()
    {
        List<string> missed = new List<string>();
        int changed = 0;
        foreach (Scenario scenario in Scenarios())
        {
            DexKnowledge knowledge = Proven(scenario);
            string expected = scenario.Run(Loaded(scenario, knowledge), new DexTrace()).Signature;

            // Any of the needs named will do: a book may take the offer a transaction names along with it.
            void Without(DexSnapshot snapshot, params string[] needs)
            {
                DexTrace trace = new DexTrace();
                string result = scenario.Run(snapshot, trace).Signature;
                if (result == expected)
                    return;

                changed++;
                if (!Needs(trace).Intersect(needs, StringComparer.Ordinal).Any())
                    missed.Add($"{scenario.Name}: without {needs[0]} the result is {result.Split('|')[0]} and not {expected.Split('|')[0]}, recorded: {string.Join(", ", Needs(trace))}");
            }

            foreach (DexAccount account in scenario.Accounts.Where(a => a.Address != scenario.Sender))
                Without(Loaded(scenario, knowledge, accounts: scenario.Accounts.Where(a => a != account).ToArray()), "account " + account.Address);

            foreach (DexTrustLine line in scenario.Lines)
            {
                Without(
                    Loaded(scenario, knowledge, lines: scenario.Lines.Where(l => l != line).ToArray()),
                    LineNeed(line.Account, line.Balance.Asset.Issuer, line.Balance.Asset.Currency));
            }

            foreach (DexOffer offer in scenario.Offers.Where(o => o.Account == scenario.Sender))
                Without(Loaded(scenario, knowledge, offers: scenario.Offers.Where(o => o != offer).ToArray()), "offer " + offer.Index);

            foreach (IGrouping<(IssuedCurrency, IssuedCurrency), DexOffer> book in scenario.Offers.GroupBy(o => (o.TakerPays.Asset, o.TakerGets.Asset), new Pair()))
            {
                (IssuedCurrency pays, IssuedCurrency gets) = book.Key;
                DexSnapshot snapshot = Loaded(
                    scenario,
                    knowledge,
                    offers: scenario.Offers.Except(book).ToArray(),
                    books: Loaded(scenario, knowledge).ReadBooks.Where(b => !(XrplAmount.SameAsset(b.TakerPays, pays) && XrplAmount.SameAsset(b.TakerGets, gets))).ToArray());
                Without(
                    snapshot,
                    book.Where(o => o.Account == scenario.Sender).Select(o => "offer " + o.Index)
                        .Prepend($"Book {pays.Currency}/{pays.Issuer} {gets.Currency}/{gets.Issuer}")
                        .ToArray());
            }
        }

        Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, missed));
        Assert.IsTrue(changed > 40, $"{changed} removals changed a result.");
    }

    [TestMethod]
    public void TestUChangingAnAccountsXah_ChangesNothingThatIsNotRecorded()
    {
        List<string> missed = new List<string>();
        int changed = 0;
        foreach (Scenario scenario in Scenarios())
        {
            DexKnowledge knowledge = Proven(scenario);
            string expected = scenario.Run(Loaded(scenario, knowledge), new DexTrace()).Signature;
            foreach (DexAccount account in scenario.Accounts)
            {
                // The sender keeps the fee: whether it can be paid is asked before the engine.
                ulong least = account.Address == scenario.Sender ? 10UL : 0;
                ulong[] balances = { least, 500_000, 1_000_000, 2_000_010, 5_000_000, 1_000_000_000_000 };
                uint[] owners = { 0, 500 };
                IEnumerable<(ulong Balance, uint Owners)> variants = balances.Select(b => (b, account.OwnerCount))
                    .Concat(owners.Select(o => (account.Balance, o)));
                foreach ((ulong balance, uint count) in variants)
                {
                    DexAccount other = With(account, balance, count);
                    DexTrace trace = new DexTrace();
                    (string result, bool refused) = scenario.Run(Loaded(scenario, knowledge, accounts: scenario.Accounts.Select(a => a == account ? other : a).ToArray()), trace);
                    if (result == expected)
                        continue;

                    changed++;
                    // What refuses in preclaim read there; whatever else changes a result is read after the fee.
                    DexStage stage = refused ? DexStage.Preclaim : DexStage.Apply;
                    if (!trace.NativeReads.Contains((account.Address, stage)))
                        missed.Add($"{scenario.Name}: {account.Address} with {balance} and {count} objects gives {result.Split('|')[0]} and not {expected.Split('|')[0]}, not read at {stage}");
                }
            }
        }

        Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, missed.Distinct()));
        Assert.IsTrue(changed > 40, $"{changed} changes changed a result.");
    }

    private static DexAccount With(DexAccount account, ulong balance, uint owners) => new DexAccount
    {
        Address = account.Address,
        Balance = balance,
        OwnerCount = owners,
        Sequence = account.Sequence,
        DefaultRipple = account.DefaultRipple,
        DepositAuth = account.DepositAuth,
        GlobalFreeze = account.GlobalFreeze,
        TransferRate = account.TransferRate,
    };

    private sealed class Pair : IEqualityComparer<(IssuedCurrency Pays, IssuedCurrency Gets)>
    {
        public bool Equals((IssuedCurrency Pays, IssuedCurrency Gets) a, (IssuedCurrency Pays, IssuedCurrency Gets) b) =>
            XrplAmount.SameAsset(a.Pays, b.Pays) && XrplAmount.SameAsset(a.Gets, b.Gets);

        public int GetHashCode((IssuedCurrency Pays, IssuedCurrency Gets) pair) => HashCode.Combine(pair.Pays.Currency, pair.Gets.Currency);
    }
}
