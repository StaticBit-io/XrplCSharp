using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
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

    /// <summary>The ids of the offers of the taker with sequence 3 and 5: SHA-512Half of the space, account and sequence.</summary>
    private const string TakersThirdOffer = "BC85F3DBE7E2F3E90DAF456540E4C6883656AE27ED74159D63F65D57ED121DEA";
    private const string TakersFifthOffer = "00BCD944C4793626E04FD52E4222F536553171C5D1AFA34DB7C24E9BFE528E15";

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
        List<string> shared = Listed(XDocument.Load(Path.Combine(root, "Xrpl.Engine.Shared.props")), "SharedEngineFile");
        Regex forbidden = new Regex(@"Xrpl\.Client|Xahau|Xrpl\.Models(?!\.Common\.Common\b)", RegexOptions.CultureInvariant);

        // The only form of the condition: it changes the visibility of the type that follows, and nothing else.
        string[] visibility = { "#if XAHAU_ENGINE", "internal", "#else", "public", "#endif" };
        Regex typeDeclaration = new Regex(
            @"^(?:(?:sealed|static|readonly|abstract|partial|record|ref) )*(?:class|struct|enum|interface|record|delegate)\b",
            RegexOptions.CultureInvariant);
        List<string> broken = new List<string>();

        foreach (string file in shared)
        {
            string[] lines = File.ReadAllLines(Path.Combine(root, file)).Select(l => l.Trim()).ToArray();
            if (!lines.Contains("#nullable disable"))
                broken.Add($"{file}: no #nullable disable");

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                bool badCondition = (line.StartsWith("#if", StringComparison.Ordinal) || line.StartsWith("#elif", StringComparison.Ordinal))
                                    && !(lines.Skip(i).Take(visibility.Length).SequenceEqual(visibility)
                                         && i + visibility.Length < lines.Length
                                         && typeDeclaration.IsMatch(lines[i + visibility.Length]));
                bool otherNullable = line.StartsWith("#nullable", StringComparison.Ordinal) && line != "#nullable disable";
                if (badCondition || otherNullable || forbidden.IsMatch(line))
                    broken.Add($"{file}:{i + 1}: {line}");
            }
        }

        Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, broken));
    }

    /// <summary>
    /// Rules that the engine makes for itself are those of the XRP Ledger. Only <c>Xahau/Engine/EngineRules.cs</c> builds
    /// rules; everywhere else they are passed on.
    /// </summary>
    [TestMethod]
    public void TestUNoSource_BuildsRulesOfItsOwn()
    {
        const string Builder = "Xahau/Engine/EngineRules.cs";

        // ToInt64 makes a whole number: what counts of the context is its rounding, which the caller gives as the mode.
        const string RoundingFile = "Xrpl/Amounts/Dex/StepMath.cs";
        const string RoundingLine = "long units = value.ToInt64(NumberContext.Default.WithRounding(mode));";

        string root = Root();
        List<string> shared = Listed(XDocument.Load(Path.Combine(root, "Xrpl.Engine.Shared.props")), "SharedEngineFile");
        List<string> own = Directory.GetFiles(Path.Combine(root, "Xahau"), "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(f => !f.Contains("/bin/", StringComparison.Ordinal) && !f.Contains("/obj/", StringComparison.Ordinal))
            .ToList();

        // "new LedgerRules(this)" is the copy that the With methods of the type change.
        Regex construction = new Regex(@"\bnew\s+(?:global::)?(?:\w+\.)*LedgerRules\b(?!\s*\(this\))", RegexOptions.CultureInvariant);

        // A shared file names its types, so it has no target-typed new at all. The other files have many for other
        // types: there it is looked for where the line names the rules, and the compiled code is searched too.
        Regex anyTargetTyped = new Regex(@"\bnew\s*[({]", RegexOptions.CultureInvariant);
        Regex targetTypedRules = new Regex(
            @"(?:\bLedgerRules\b.*|\brules\s*(?:=|\?\?=?|:|=>)\s*)\bnew\s*[({]",
            RegexOptions.CultureInvariant);

        List<string> broken = new List<string>();
        int roundingLines = 0;
        foreach ((string file, Regex targetTyped) in shared.Select(f => (f, anyTargetTyped)).Concat(own.Select(f => (f, targetTypedRules))))
        {
            string[] lines = File.ReadAllLines(Path.Combine(root, file));
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.StartsWith("//", StringComparison.Ordinal))
                    continue;

                bool builds = file != Builder && (construction.IsMatch(line) || targetTyped.IsMatch(line));
                bool newest = line.Contains("NumberContext.Default", StringComparison.Ordinal);
                if (newest && file == RoundingFile && line == RoundingLine && ++roundingLines == 1)
                    newest = false;
                if (builds || newest)
                    broken.Add($"{file}:{i + 1}: {line}");
            }
        }

        Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, broken));
    }

    /// <summary>The same in the compiled code, where the form of the source does not matter.</summary>
    [TestMethod]
    public void TestUNoCode_BuildsRulesOfItsOwn()
    {
        int constructor = typeof(LedgerRules)
            .GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(c => c.GetParameters().Length == 0)
            .MetadataToken;

        List<string> callers = typeof(LedgerRules).Assembly.GetTypes()
            .Where(t => Outermost(t).Name != "EngineRules")
            .SelectMany(Bodies)
            .Where(method => Creates(method, constructor))
            .Select(method => $"{method.DeclaringType.FullName}.{method.Name}")
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, callers));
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
        PaymentFlow.PaymentOrder payment = new PaymentFlow.PaymentOrder
        {
            Account = Taker,
            Destination = Maker,
            Amount = XrplAmount.Parse(Usd, "10"),
            SendMax = XrplAmount.Parse(Native, "10000000"),
            DefaultPaths = false,
            Paths = new List<IReadOnlyList<PathElement>> { new LostRules<PathElement>() },
            Sequence = 5,
        };

        // Without FixCleanup3_5_0 the preflight does not read the elements of a path: the flow is the first to.
        Assert.ThrowsExactly<RulesNotGivenException>(
            () => PaymentFlow.Run(Snapshot(), payment, new LedgerRules { FixCleanup3_5_0 = false }));
    }

    [TestMethod]
    public void TestULostRules_ComeThroughTheCatchOfACrossing()
    {
        DexWorld world = new DexWorld(Snapshot());
        LedgerRules rules = new LedgerRules();

        // The views have their rules; the crossing itself is given none, and finds out inside its catch.
        Assert.ThrowsExactly<RulesNotGivenException>(() => OfferCreateCrossing.FlowCross(
            new DexView(world, rules),
            new DexView(world, rules),
            Maker,
            (XrplAmount.Parse(Usd, "10"), XrplAmount.Parse(Native, "10000000")),
            default,
            null,
            null));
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
    public void TestUAnOfferRests()
    {
        // The book asks 1 XAH for a USD; this offer pays half of that.
        OfferCrossingResult result = OfferCreateCrossing.Run(Snapshot(), RestingOrder(null), new LedgerRules());

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(XrplAmount.Parse(Usd, "20"), result.PlacedTakerPays);
        Assert.AreEqual(TakersFifthOffer, result.SnapshotAfter.Offers.Single(o => o.Account == Taker).Index);
    }

    [TestMethod]
    public void TestUAnOfferCancelsTheOneItNames()
    {
        DexSnapshot snapshot = Snapshot(new DexOffer
        {
            Index = TakersThirdOffer,
            Account = Taker,
            TakerPays = XrplAmount.Parse(Usd, "100"),
            TakerGets = XrplAmount.Parse(Native, "10000000"),
            Quality = XrplQuality.FromAmounts(XrplAmount.Parse(Usd, "100"), XrplAmount.Parse(Native, "10000000"), new LedgerRules()),
        });

        OfferCrossingResult result = OfferCreateCrossing.Run(snapshot, RestingOrder(3), new LedgerRules());

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        OfferChange cancelled = result.Offers.Single();
        Assert.AreEqual(TakersThirdOffer, cancelled.Index);
        Assert.AreEqual(OfferRemovalReason.Cancelled, cancelled.Reason);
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
    private static DexSnapshot Snapshot(params DexOffer[] more)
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
            }.Concat(more).ToList(),
        };
    }

    private static OfferCreateCrossing.Order RestingOrder(uint? cancel) => new OfferCreateCrossing.Order
    {
        Account = Taker,
        TakerPays = XrplAmount.Parse(Usd, "20"),
        TakerGets = XrplAmount.Parse(Native, "10000000"),
        Fee = 10,
        Sequence = 5,
        OfferSequence = cancel,
    };

    private static Type Outermost(Type type) => type.DeclaringType is null ? type : Outermost(type.DeclaringType);

    private static IEnumerable<MethodBase> Bodies(Type type)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        return type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all));
    }

    /// <summary>Whether the IL of a method has a <c>newobj</c> of the constructor with this token of its own module.</summary>
    private static bool Creates(MethodBase method, int constructor)
    {
        byte[] il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
            return false;

        for (int position = 0; position < il.Length;)
        {
            short value = il[position] == 0xFE ? (short)(0xFE00 | il[position + 1]) : il[position];
            OpCode code = OpCodesByValue[value];
            position += code.Size;
            if (code == OpCodes.Newobj && BitConverter.ToInt32(il, position) == constructor)
                return true;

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

        return false;
    }

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Static | BindingFlags.Public)
        .Select(f => (OpCode)f.GetValue(null))
        .ToDictionary(c => c.Value);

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
