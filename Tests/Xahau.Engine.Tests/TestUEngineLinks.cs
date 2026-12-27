using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Amounts;
using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace Xahau.Engine.Tests;

/// <summary>The engine of Xrpl.Amounts as <c>Xahau</c> compiles it: which files, what of it is public, and its seams.</summary>
[TestClass]
public class TestUEngineLinks
{
    private const string Gateway = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
    private const string Maker = "rPT1Sjq2YGrBMTttX4GZHjKu9dyfzbpAYe";
    private const string Taker = "rf1BiGeXwwQoi8Z2ueFYTEXSwuJYfV2Jpn";

    /// <summary>USD as 40 hex digits, the form in which the engine of this library gets a token.</summary>
    private const string UsdCode = "0000000000000000000000005553440000000000";

    private static readonly IssuedCurrency Native = new IssuedCurrency { Currency = "XRP" };
    private static readonly IssuedCurrency Usd = new IssuedCurrency { Currency = UsdCode, Issuer = Gateway };

    [TestMethod]
    public void TestUEveryFileOfTheEngine_IsInOneOfTheTwoLists()
    {
        string root = Root();
        XDocument props = XDocument.Load(Path.Combine(root, "Xrpl.Engine.Shared.props"));
        List<string> shared = Listed(props, "SharedEngineFile");
        List<string> only = Listed(props, "XrplOnlyEngineFile");
        List<string> listed = shared.Concat(only).ToList();

        CollectionAssert.AreEqual(Array.Empty<string>(), listed.GroupBy(f => f, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToArray(), "listed twice");

        string[] sugar = { "Xrpl/Sugar/AmmFormulas.cs", "Xrpl/Sugar/AssetRounding.cs", "Xrpl/Sugar/LedgerRules.cs" };
        foreach (string file in sugar)
            CollectionAssert.Contains(shared, file);

        string[] onDisk = Directory.GetFiles(Path.Combine(root, "Xrpl", "Amounts"), "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();

        CollectionAssert.AreEqual(onDisk, listed.Except(sugar).Order(StringComparer.Ordinal).ToArray(), string.Join(", ", onDisk.Except(listed).Concat(listed.Except(sugar).Except(onDisk))));
    }

    [TestMethod]
    public void TestUPublicTypes_AreTheRecordedOnes()
    {
        string[] exported = typeof(DexSnapshot).Assembly.GetExportedTypes()
            .Select(t => t.FullName)
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] recorded = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "PublicTypes.txt"))
            .Where(line => line.Length > 0)
            .ToArray();

        Assert.AreEqual("Xahau", typeof(DexSnapshot).Assembly.GetName().Name);
        Assert.AreEqual(string.Empty, string.Join(", ", exported.Where(n => n.StartsWith("Xrpl.", StringComparison.Ordinal))));
        Assert.AreEqual(
            string.Empty,
            string.Join(", ", exported.Except(recorded).Select(n => "+" + n).Concat(recorded.Except(exported).Select(n => "-" + n))),
            "PublicTypes.txt is the public API of Xahau: a type is added to it on purpose.");
        CollectionAssert.AreEqual(recorded, exported);
    }

    [TestMethod]
    public void TestUSharedFiles_KeepTheRules()
    {
        string root = Root();
        Regex forbidden = new Regex(
            @"new LedgerRules\(\)|Xrpl\.Client|Xahau|Xrpl\.Models(?!\.Common\.Common\b)",
            RegexOptions.CultureInvariant);
        List<string> broken = new List<string>();

        foreach (string file in Listed(XDocument.Load(Path.Combine(root, "Xrpl.Engine.Shared.props")), "SharedEngineFile"))
        {
            string[] lines = File.ReadAllLines(Path.Combine(root, file));
            if (!lines.Contains("#nullable disable"))
                broken.Add($"{file}: no #nullable disable");

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimStart();
                bool otherCondition = (line.StartsWith("#if", StringComparison.Ordinal) && line != "#if XAHAU_ENGINE")
                                      || line.StartsWith("#elif", StringComparison.Ordinal);
                bool otherNullable = line.StartsWith("#nullable", StringComparison.Ordinal) && line != "#nullable disable";
                if (otherCondition || otherNullable || forbidden.IsMatch(line))
                    broken.Add($"{file}:{i + 1}: {line}");
            }
        }

        Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, broken));
    }

    [TestMethod]
    public void TestURulesHaveToBeGiven()
    {
        XrplAmount one = XrplAmount.Parse(Usd, "1");
        XrplAmount two = XrplAmount.Parse(Usd, "2");

        Assert.ThrowsExactly<RulesNotGivenException>(
            () => OfferCreateCrossing.Run(Snapshot(), new OfferCreateCrossing.Order { Account = Taker }, null));
        Assert.ThrowsExactly<RulesNotGivenException>(
            () => PaymentFlow.Run(Snapshot(), new PaymentFlow.PaymentOrder { Account = Taker, Destination = Maker }, null));
        Assert.ThrowsExactly<RulesNotGivenException>(() => XrplQuality.FromAmounts(one, two));
        Assert.ThrowsExactly<RulesNotGivenException>(() => XrplAmountMath.Add(one, two));
        Assert.ThrowsExactly<RulesNotGivenException>(() => XrplAmountMath.Divide(one, two, Usd));
        Assert.ThrowsExactly<RulesNotGivenException>(() => OfferCrossing.MulRatio(one, 1, 2, roundUp: true));
    }

    [TestMethod]
    public void TestULostRules_ComeThroughTheCatchOfAPoolsOffer()
    {
        (XrplAmount In, XrplAmount Out) balances = (XrplAmount.Parse(Native, "1000000000"), XrplAmount.Parse(Usd, "1000"));

        Assert.ThrowsExactly<RulesNotGivenException>(() => AmmBookLiquidity.OfferFor(
            balances,
            0,
            null,
            new LedgerRules(),
            slice =>
            {
                LedgerRules.WhenNotGiven();
                return slice;
            }));
    }

    [TestMethod]
    public void TestULostRules_ComeThroughTheCatchOfRippleCalc()
    {
        DexView view = new DexView(new DexWorld(Snapshot()), new LedgerRules());

        Assert.ThrowsExactly<RulesNotGivenException>(() => RippleCalc.Calculate(
            view,
            XrplAmount.Parse(Native, "10000000"),
            XrplAmount.Parse(Usd, "10"),
            Maker,
            Taker,
            new LostRules<IReadOnlyList<PathElement>>(),
            domainId: null,
            defaultPaths: false,
            partialPayment: false));
    }

    [TestMethod]
    public void TestULostRules_ComeThroughTheCatchOfAPayment()
    {
        DexWorld world = new DexWorld(Snapshot());
        PaymentFlow.PaymentOrder payment = new PaymentFlow.PaymentOrder { Account = Taker, Destination = Maker };

        Lost(typeof(PaymentFlow), "Ripple",
            world,
            new DexView(world, new LedgerRules()),
            payment,
            Taker,
            Maker,
            Account(Maker),
            XrplAmount.Parse(Usd, "10"),
            XrplAmount.Parse(Native, "10000000"),
            null,
            new List<IReadOnlyList<PathElement>> { new LostRules<PathElement>() },
            false,
            false,
            false,
            new LedgerRules());
    }

    [TestMethod]
    public void TestULostRules_ComeThroughTheCatchOfACrossing()
    {
        DexWorld world = new DexWorld(Snapshot());
        LedgerRules rules = new LedgerRules();

        // The views have their rules; the crossing itself is given none, and finds out inside its catch.
        Lost(typeof(OfferCreateCrossing), "FlowCross",
            new DexView(world, rules),
            new DexView(world, rules),
            Maker,
            (XrplAmount.Parse(Usd, "10"), XrplAmount.Parse(Native, "10000000")),
            default(OfferOrderFlags),
            null,
            null);
    }

    [TestMethod]
    public void TestUAnOfferCrosses()
    {
        OfferCreateCrossing.Order order = new OfferCreateCrossing.Order
        {
            Account = Taker,
            TakerPays = XrplAmount.Parse(Usd, "10"),
            TakerGets = XrplAmount.Parse(Native, "10000000"),
            Fee = 10,
            Sequence = 5,
        };

        OfferCrossingResult result = OfferCreateCrossing.Run(Snapshot(), order, new LedgerRules());

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.IsNull(result.PlacedTakerPays);
        Assert.IsNull(result.PlacedTakerGets);
        Assert.AreEqual(
            XrplAmount.Parse(Usd, "10"),
            result.BalanceChanges.Single(c => c.Account == Taker && !c.Change.Asset.IsXrp()).Change);
        Assert.AreEqual(
            XrplAmount.Parse(Native, "10000000"),
            result.BalanceChanges.Single(c => c.Account == Maker && c.Change.Asset.IsXrp()).Change);
    }

    [TestMethod]
    public void TestUIssuedCurrency_IsTheTwin()
    {
        // The source of Xrpl is read: this project does not reference it.
        string source = File.ReadAllText(Path.Combine(Root(), "Xrpl", "Models", "Common", "Common.cs"));
        Match declared = Regex.Match(source, @"public class IssuedCurrency\r?\n\s*\{(.*?)\r?\n        \}", RegexOptions.Singleline);
        Assert.IsTrue(declared.Success, "IssuedCurrency of Xrpl is not where it was.");

        string[] ofXrpl = Regex.Matches(declared.Groups[1].Value, @"public ([\w?]+) (\w+) \{ get; set; \}")
            .Select(m => $"{m.Groups[1].Value} {m.Groups[2].Value}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] ofXahau = typeof(IssuedCurrency).GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p => p.SetMethod != null)
            .Select(p => $"{(p.PropertyType == typeof(string) ? "string" : p.PropertyType.Name)} {p.Name}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        CollectionAssert.AreEqual(ofXrpl, ofXahau);

        // The two predicates of Xrpl, as they are written there.
        StringAssert.Contains(declared.Groups[1].Value, "return Issuer is null && MptIssuanceId is null;");
        StringAssert.Contains(declared.Groups[1].Value, "return !string.IsNullOrWhiteSpace(MptIssuanceId);");
        foreach (string issuer in new[] { null, Gateway })
        {
            foreach (string mpt in new[] { null, "00000001B5F762798A53D543A014CAF8B297CFF8F2F937E8" })
            {
                IssuedCurrency asset = new IssuedCurrency { Currency = UsdCode, Issuer = issuer, MptIssuanceId = mpt };
                Assert.AreEqual(issuer is null && mpt is null, asset.IsXrp(), $"IsXrp of {issuer} and {mpt}");
                Assert.AreEqual(mpt is not null, asset.IsMpt(), $"IsMpt of {issuer} and {mpt}");
            }
        }
    }

    /// <summary>A private step of the engine, called so that the rules are lost inside it.</summary>
    private static void Lost(Type type, string method, params object[] arguments)
    {
        MethodInfo step = type.GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic);
        Assert.IsNotNull(step, $"{type.Name}.{method}");
        TargetInvocationException thrown = Assert.ThrowsExactly<TargetInvocationException>(() => step.Invoke(null, arguments));
        Assert.IsInstanceOfType<RulesNotGivenException>(thrown.InnerException);
    }

    private static List<string> Listed(XDocument props, string item) =>
        props.Descendants(item)
            .Select(e => e.Attribute("Include").Value.Replace("$(MSBuildThisFileDirectory)", string.Empty, StringComparison.Ordinal))
            .ToList();

    private static string Root()
    {
        for (DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "XrplCSharp.sln")))
                return directory.FullName;
        }

        throw new InvalidOperationException("The tests have to run inside the repository.");
    }

    private static DexAccount Account(string address) =>
        new DexAccount { Address = address, Balance = 1_000_000_000, OwnerCount = 1, Sequence = 5 };

    /// <summary>The maker holds 10 USD and offers them for 10 XAH.</summary>
    private static DexSnapshot Snapshot()
    {
        XrplAmount pays = XrplAmount.Parse(Native, "10000000");
        XrplAmount gets = XrplAmount.Parse(Usd, "10");
        return new DexSnapshot
        {
            ParentCloseTime = 800_000_000,
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new List<DexAccount> { Account(Gateway), Account(Maker), Account(Taker) },
            TrustLines = new List<DexTrustLine>
            {
                new DexTrustLine { Account = Maker, Balance = XrplAmount.Parse(Usd, "10"), Limit = XrplAmount.Parse(Usd, "1000") },
            },
            Offers = new List<DexOffer>
            {
                new DexOffer
                {
                    Index = new string('A', 64),
                    Account = Maker,
                    TakerPays = pays,
                    TakerGets = gets,
                    Quality = XrplQuality.FromAmounts(pays, gets, new LedgerRules()),
                },
            },
        };
    }

    /// <summary>A list whose reading is a step of the engine that lost the rules.</summary>
    private sealed class LostRules<T> : IReadOnlyList<T>
    {
        public int Count => 1;

        public T this[int index] => throw Lose();

        public IEnumerator<T> GetEnumerator() => throw Lose();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private static Exception Lose()
        {
            LedgerRules.WhenNotGiven();
            return new AssertFailedException("The rules were not missed.");
        }
    }
}
