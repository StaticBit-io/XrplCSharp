using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Amounts;
using Xrpl.BinaryCodec.Numbers;

using static Xahau.Engine.Tests.TraceWorld;
using static Xrpl.Models.Common.Common;

namespace Xahau.Engine.Tests;

/// <summary>
/// How a path becomes a strand (xahaud: PayStrand_test.cpp, <c>testToStrand</c>), and that the best quality estimated
/// for a strand is never worse than what it gives (xahaud: TheoreticalQuality_test.cpp). Both call functions of the
/// node and send nothing, so no comparison with a ledger covers them.
/// </summary>
[TestClass]
public class TestUStrands
{
    private const string Alice = Taker;
    private const string Bob = Maker;
    private const string Carol = Other;
    private const string Gw = Gateway;

    private static readonly IssuedCurrency UsdG = Usd(Gw);
    private static readonly IssuedCurrency EurG = Eur(Gw);

    private static PathElement Book(IssuedCurrency asset) => PathElement.OfAsset(asset);

    private static PathElement Code(string currency) => new PathElement(null, currency, null);

    private static PathElement XrpBook => new PathElement(null, "XRP", null);

    private static PathElement Via(string account) => PathElement.OfAccount(account);

    /// <summary>The cases, each on the ledger it names.</summary>
    public static IEnumerable<object[]> Cases()
    {
        // Alice and Bob trust the gateway for USD and EUR, and she holds EUR.
        yield return Case("to herself, through two books to XAH", "bridged", Alice, Alice, Native, EurG, new[] { Book(Usd(Bob)), Code(EurCode) }, null);
        yield return Case("to herself, USD and on to XAH", "bridged", Alice, Alice, Native, EurG, new[] { Book(UsdG), XrpBook }, null);

        yield return Case("no line", "bare", Alice, Bob, UsdG, null, null, "terNO_LINE");
        yield return Case("lines with nothing on them", "trusting", Alice, Bob, UsdG, null, null, "tecPATH_DRY");
        yield return Case("the issuer is implied", "held", Alice, Bob, UsdG, null, null, null, "D alice gw", "D gw bob");
        yield return Case("the book is implied", "held", Alice, Bob, EurG, UsdG, null, null, "D alice gw", "B USD EUR", "D gw bob");
        yield return Case("the book is named", "held", Alice, Bob, EurG, UsdG, new[] { Book(EurG) }, null, "D alice gw", "B USD EUR", "D gw bob");
        yield return Case("a book that changes the issuer alone", "held", Alice, Bob, Usd(Carol), UsdG, new[] { new PathElement(null, null, Carol) }, null, "D alice gw", "B USD USD/carol", "D carol bob");
        yield return Case("XAH sent", "held", Alice, Bob, UsdG, Native, new[] { Book(UsdG) }, null, "XAH alice", "B XAH USD", "D gw bob");
        yield return Case("XAH delivered", "held", Alice, Bob, Native, UsdG, new[] { new PathElement(null, "XRP", string.Empty) }, null, "D alice gw", "B USD XAH", "XAH bob");
        yield return Case("two currencies over XAH", "held", Alice, Bob, EurG, UsdG, new[] { XrpBook }, null, "D alice gw", "B USD XAH", "B XAH EUR", "D gw bob");
        yield return Case("XAH for XAH with a path", "held", Alice, Bob, Native, null, new[] { Via(Carol) }, "temBAD_PATH");
        yield return Case("no destination", "held", Alice, string.Empty, Native, UsdG, null, "temBAD_PATH");
        yield return Case("no source", "held", string.Empty, Alice, Native, null, null, "temBAD_PATH");
        yield return Case("a book from a currency to itself", "held", Alice, Bob, EurG, UsdG, new[] { Book(UsdG), Book(EurG) }, "temBAD_PATH");
        yield return Case("an element of no type", "held", Alice, Bob, UsdG, null, new[] { new PathElement(null, null, null) }, "temBAD_PATH");
        yield return Case("an account twice", "held", Alice, Bob, UsdG, null, new[] { Via(Gw), Via(Carol) }, "temBAD_PATH_LOOP");
        yield return Case("a book twice", "held", Alice, Bob, EurG, UsdG, new[] { Book(EurG), Book(UsdG), Book(EurG) }, "temBAD_PATH_LOOP");
        yield return Case("two books out of one currency", "held", Alice, Carol, UsdG, Native, new[] { Book(UsdG), Book(EurG), Book(UsdG) }, "temBAD_PATH_LOOP");

        yield return Case("the gateway does not ripple", "noRipple", Alice, Bob, UsdG, null, null, "terNO_RIPPLE");
        yield return Case("the sender is frozen globally, and may send", "senderFrozen", Alice, Bob, UsdG, null, null, null);
        yield return Case("the issuer is frozen globally", "issuerFrozen", Alice, Bob, UsdG, null, null, "terNO_LINE");
        yield return Case("the receiver is frozen globally", "receiverFrozen", Alice, Bob, UsdG, null, null, "terNO_LINE");
        yield return Case("the gateway froze the sender's line", "lineFrozen", Alice, Bob, UsdG, null, null, "terNO_LINE");
        yield return Case("the receiver is not authorized", "noAuth", Alice, Bob, UsdG, null, null, "terNO_AUTH");
        yield return Case("back to the issuer needs no authorization of the receiver", "noAuth", Alice, Gw, UsdG, null, null, null, "D alice gw");
    }

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void TestUAPathBecomesItsStrand(string name, string ledger, string source, string destination, string deliver, string sendMax, string[] path, string expected, string[] steps)
    {
        IssuedCurrency deliverAsset = Asset(deliver);
        StrandBuilder.Request request = new StrandBuilder.Request
        {
            Source = source,
            Destination = destination,
            Deliver = deliverAsset,
            SendMax = sendMax == null ? null : Asset(sendMax),
            AmmContext = new AmmFlowContext(source),
        };
        DexView view = new DexView(new DexWorld(LedgerOf(ledger)), Rules);

        (string result, List<FlowStep> strand) = StrandBuilder.ToStrand(view, request, path.Select(Element).ToArray());

        Assert.AreEqual(expected, result, name);
        if (steps.Length > 0)
            CollectionAssert.AreEqual(steps, strand.Select(Text).ToArray(), name + ": " + string.Join(", ", strand.Select(Text)));
    }

    private static object[] Case(
        string name,
        string ledger,
        string source,
        string destination,
        IssuedCurrency deliver,
        IssuedCurrency sendMax,
        PathElement[] path,
        string expected,
        params string[] steps) => new object[]
        {
            name,
            ledger,
            source,
            destination,
            Write(deliver),
            sendMax == null ? null : Write(sendMax),
            (path ?? Array.Empty<PathElement>()).Select(Write).ToArray(),
            expected,
            steps,
        };

    // The test adapter carries plain values from the table to the test.
    private static string Write(IssuedCurrency asset) => $"{asset.Currency}|{asset.Issuer}";

    private static IssuedCurrency Asset(string written)
    {
        string[] parts = written.Split('|');
        return new IssuedCurrency { Currency = parts[0], Issuer = parts[1].Length == 0 ? null : parts[1] };
    }

    private static string Write(PathElement element) => $"{element.Account ?? "-"}|{element.Currency ?? "-"}|{element.Issuer ?? "-"}";

    private static PathElement Element(string written)
    {
        string[] parts = written.Split('|').Select(p => p == "-" ? null : p).ToArray();
        return new PathElement(parts[0], parts[1], parts[2]);
    }

    private static string Name(string account) =>
        account == Alice ? "alice" : account == Bob ? "bob" : account == Carol ? "carol" : account == Gw ? "gw" : account;

    private static string Name(IssuedCurrency asset)
    {
        if (XrplAmount.KindOf(asset) == AmountKind.Xrp)
            return "XAH";

        string code = asset.Currency == UsdCode ? "USD" : "EUR";
        return asset.Issuer == Gw ? code : $"{code}/{Name(asset.Issuer)}";
    }

    private static string Text(FlowStep step)
    {
        if (step.BookStepBook is { } book)
            return $"B {Name(book.In)} {Name(book.Out)}";

        (string source, string destination) = step.DirectStepAccounts.Value;
        return step is XrpEndpointStep
            ? $"XAH {Name(source.Length == 0 ? destination : source)}"
            : $"D {Name(source)} {Name(destination)}";
    }

    private static DexSnapshot LedgerOf(string name)
    {
        bool issuerFrozen = name == "issuerFrozen";
        bool noAuth = name == "noAuth";
        DexAccount[] accounts =
        {
            Account(Alice, globalFreeze: name == "senderFrozen"),
            Account(Bob, globalFreeze: name == "receiverFrozen"),
            Account(Carol),
            Account(Gw, globalFreeze: issuerFrozen, requireAuth: noAuth, noRipple: name == "noRipple"),
        };

        List<DexTrustLine> lines = new List<DexTrustLine>();
        if (name == "bare")
            return Snapshot(accounts);

        bool held = name != "trusting";
        lines.Add(With(Line(Alice, UsdG, held ? "100" : "0"), name == "noRipple", name == "lineFrozen", noAuth));
        lines.Add(With(Line(Bob, UsdG, "0"), name == "noRipple", false, false));
        lines.Add(Line(Carol, UsdG, held ? "100" : "0"));
        lines.Add(Line(Alice, EurG, held ? "100" : "0"));
        lines.Add(Line(Bob, EurG, "0"));
        // Bob trusts carol's USD.
        lines.Add(Line(Bob, Usd(Carol), "0"));
        return Snapshot(accounts, lines);

        static DexTrustLine With(DexTrustLine line, bool peerNoRipple, bool frozen, bool authorized) => new DexTrustLine
        {
            Account = line.Account,
            Balance = line.Balance,
            Limit = line.Limit,
            Reserve = true,
            PeerNoRipple = peerNoRipple,
            Frozen = frozen,
            PeerAuthorized = authorized,
        };
    }

    [TestMethod]
    public void TestUTheUpperBoundOfAStrand_IsNeverWorseThanWhatItGives()
    {
        Random random = new Random(20261227);
        int compared = 0;
        List<string> broken = new List<string>();
        for (int seed = 0; seed < 1_000; seed++)
        {
            (DexSnapshot snapshot, IssuedCurrency deliver, IssuedCurrency sendMax, PathElement[] path, XrplAmount wanted) = Seeded(random);
            StrandBuilder.Request request = new StrandBuilder.Request
            {
                Source = Alice,
                Destination = Bob,
                Deliver = deliver,
                SendMax = sendMax,
                AmmContext = new AmmFlowContext(Alice),
            };
            DexView view = new DexView(new DexWorld(snapshot), Rules);
            (string result, List<FlowStep> strand) = StrandBuilder.ToStrand(view, request, path);
            Assert.IsNull(result, $"seed {seed}");

            XrplQuality? bound = StrandFlow.QualityUpperBound(view, strand);
            StrandResult flow = StrandFlow.Run(view, strand, null, StepMath.Typed(wanted));
            if (!flow.Success)
                continue;

            compared++;
            Assert.IsNotNull(bound, $"seed {seed}");
            XrplQuality actual = XrplQuality.FromAmounts(flow.In, flow.Out, Rules);
            if (actual > bound.Value && !XrplQuality.WithinRelativeDistance(actual, bound.Value, new XrplNumber(1, -7), Rules))
                broken.Add($"seed {seed}: bound {bound.Value.Value:X16}, actual {actual.Value:X16}");
        }

        Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, broken.Take(10)));
        Assert.IsTrue(compared > 900, $"{compared} strands gave something.");
    }

    /// <summary>A strand of one of four shapes with rates, line qualities and prices of its own.</summary>
    private static (DexSnapshot, IssuedCurrency, IssuedCurrency, PathElement[], XrplAmount) Seeded(Random random)
    {
        uint Rate() => random.Next(2) == 0 ? 0 : (uint)(1_000_000_000 + random.Next(0, 200_000_000));
        uint Quality() => random.Next(2) == 0 ? 0 : (uint)random.Next(800_000_000, 1_200_000_000);
        string Number(int low, int high) => random.Next(low, high).ToString(System.Globalization.CultureInfo.InvariantCulture) + "." + random.Next(1, 999_999).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

        DexTrustLine Opened(string holder, IssuedCurrency asset, string balance) => new DexTrustLine
        {
            Account = holder,
            Balance = Amount(asset, balance),
            Limit = Amount(asset, "1000000"),
            QualityIn = Quality(),
            QualityOut = Quality(),
            Reserve = true,
        };

        DexAccount[] accounts =
        {
            Account(Alice, 1_000_000_000),
            Account(Bob, 1_000_000_000),
            Account(Carol, 1_000_000_000, transferRate: Rate()),
            Account(Gw, 1_000_000_000, transferRate: Rate()),
        };

        int shape = random.Next(4);
        List<DexOffer> offers = new List<DexOffer>();
        IssuedCurrency pays = shape == 1 ? Native : UsdG;
        IssuedCurrency gets = shape == 2 ? Native : shape == 0 ? UsdG : EurG;
        if (shape != 0)
        {
            XrplAmount asks = pays == Native ? Xah(random.Next(1_000_000, 500_000_000)) : Amount(pays, Number(10, 500));
            XrplAmount gives = gets == Native ? Xah(random.Next(1_000_000, 500_000_000)) : Amount(gets, Number(10, 500));
            offers.Add(TraceWorld.Offer(Carol, 9, asks, gives));
        }

        // Shape 0 ripples USD through carol: alice holds the gateway's, and bob trusts carol's.
        List<DexTrustLine> lines = new List<DexTrustLine>
        {
            Opened(Alice, UsdG, Number(100, 1000)),
            Opened(Bob, UsdG, "0"),
            Opened(Bob, EurG, "0"),
            Opened(Carol, UsdG, Number(100, 1000)),
            Opened(Carol, EurG, Number(100, 1000)),
            Opened(Bob, Usd(Carol), "0"),
        };
        DexSnapshot snapshot = Snapshot(accounts, lines, offers);

        XrplAmount wanted = gets == Native ? Xah(random.Next(1, 1_000_000)) : Amount(gets, "0." + random.Next(1, 999_999).ToString("D6", System.Globalization.CultureInfo.InvariantCulture));
        return shape switch
        {
            0 => (snapshot, Usd(Carol), UsdG, new[] { Via(Carol) }, Amount(Usd(Carol), "0." + random.Next(1, 999_999).ToString("D6", System.Globalization.CultureInfo.InvariantCulture))),
            1 => (snapshot, EurG, Native, new[] { Book(EurG) }, wanted),
            2 => (snapshot, Native, UsdG, new[] { new PathElement(null, "XRP", string.Empty) }, wanted),
            _ => (snapshot, EurG, UsdG, new[] { Book(EurG) }, wanted),
        };
    }
}
