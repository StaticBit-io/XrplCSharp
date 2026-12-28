using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Quotes;

using Xrpl.Amounts;
using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace Xahau.Engine.Tests;

/// <summary>The result codes of the shared engine as Xahau names them.</summary>
[TestClass]
public class TestUEngineCodes
{
    private const string Gateway = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";
    private const string Holder = "rPT1Sjq2YGrBMTttX4GZHjKu9dyfzbpAYe";
    private const string Other = "rf1BiGeXwwQoi8Z2ueFYTEXSwuJYfV2Jpn";
    private const string Second = "rDsbeomae4FXwgQTJp9Rs64Qg9vDiTCdBv";
    private const string UsdCode = "0000000000000000000000005553440000000000";

    private static readonly IssuedCurrency Native = new IssuedCurrency { Currency = "XRP" };
    private static readonly IssuedCurrency Usd = new IssuedCurrency { Currency = UsdCode, Issuer = Gateway };

    private static readonly LedgerRules Rules = TestULayeredDebits.XahauRules();

    [TestMethod]
    [DataRow("tecNO_DST_INSUF_XRP", "tecNO_DST_INSUF_NATIVE")]
    [DataRow("temBAD_SEND_XRP_LIMIT", "temBAD_SEND_NATIVE_LIMIT")]
    [DataRow("temBAD_SEND_XRP_MAX", "temBAD_SEND_NATIVE_MAX")]
    [DataRow("temBAD_SEND_XRP_NO_DIRECT", "temBAD_SEND_NATIVE_NO_DIRECT")]
    [DataRow("temBAD_SEND_XRP_PARTIAL", "temBAD_SEND_NATIVE_PARTIAL")]
    [DataRow("temBAD_SEND_XRP_PATHS", "temBAD_SEND_NATIVE_PATHS")]
    [DataRow("tesSUCCESS", "tesSUCCESS")]
    [DataRow("tecKILLED", "tecKILLED")]
    public void TestUACode_HasItsNameOnXahau(string ofEngine, string ofXahau) =>
        Assert.AreEqual(ofXahau, EngineCodes.Of(ofEngine));

    /// <summary>
    /// <c>tecINTERNAL</c> says that something could not be computed, and <c>terLOCKED</c> is of multi-purpose tokens,
    /// which Xahau does not have: neither is a forecast.
    /// </summary>
    [TestMethod]
    [DataRow("tecINTERNAL")]
    [DataRow("terLOCKED")]
    public void TestUACodeThatIsNoForecast_IsNotGivenOn(string code)
    {
        XahauQuoteUnsupportedException refused =
            Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => EngineCodes.Of(code));

        Assert.AreEqual(0, refused.Amendments.Count);
        StringAssert.Contains(refused.Message, code);
    }

    // A balance of 100 of which 33.33333333333333 are locked: all that is free is 66.66666666666667, and what stays
    // after it, cut to sixteen digits, is 33.3333333333333, less than the lock. Selling everything does that.
    [TestMethod]
    public void TestUALineLeftBelowItsLock_SaysWhatToDo()
    {
        XrplAmount all = XrplAmount.Parse(Usd, "100");
        DexSnapshot snapshot = Holders(all, "33.33333333333333");

        PaymentFlowResult payment = PaymentFlow.Run(
            snapshot,
            new PaymentFlow.PaymentOrder
            {
                Account = Holder, Destination = Gateway, Amount = all, PartialPayment = true, Fee = 10, Sequence = 5,
            },
            Rules);
        OfferCrossingResult offer = OfferCreateCrossing.Run(
            snapshot,
            new OfferCreateCrossing.Order
            {
                Account = Holder, TakerPays = XrplAmount.Parse(Native, "100000000"), TakerGets = all, Flags = OfferOrderFlags.Sell,
                Fee = 10, Sequence = 5,
            },
            Rules);

        foreach (Action refused in new Action[] { () => EngineCodes.Of(payment), () => EngineCodes.Of(offer) })
        {
            string message = Assert.ThrowsExactly<XahauQuoteUnsupportedException>(refused).Message;
            StringAssert.Contains(message, "a line would hold less than is locked on it");
            StringAssert.Contains(message, "Sell or take slightly less");
            // The node refuses it with tecINVARIANT_FAILED: tecINTERNAL is the code of the engine alone.
            Assert.IsFalse(message.Contains("tecINTERNAL", StringComparison.Ordinal), message);
        }
    }

    // A maker under a global freeze takes USD of the gateway and gives USD of a second issuer: as the issuer of its own
    // two lines it has sent and received "USD", which its freeze forbids.
    [TestMethod]
    public void TestUFrozenFundsThatWouldMove_AreNamed()
    {
        IssuedCurrency secondUsd = new IssuedCurrency { Currency = UsdCode, Issuer = Second };
        XrplAmount ten = XrplAmount.Parse(Usd, "10");
        XrplAmount otherTen = XrplAmount.Parse(secondUsd, "10");
        DexSnapshot snapshot = new DexSnapshot
        {
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new[] { Gateway, Second, Holder, Other }
                .Select(a => new DexAccount { Address = a, Balance = 1_000_000_000, Sequence = 5, GlobalFreeze = a == Holder })
                .ToList(),
            TrustLines = new[]
            {
                new DexTrustLine { Account = Holder, Balance = XrplAmount.Zero(Usd), Limit = XrplAmount.Parse(Usd, "1000") },
                new DexTrustLine { Account = Holder, Balance = XrplAmount.Parse(secondUsd, "20"), Limit = XrplAmount.Parse(secondUsd, "1000") },
                new DexTrustLine { Account = Other, Balance = XrplAmount.Parse(Usd, "20"), Limit = XrplAmount.Parse(Usd, "1000") },
                new DexTrustLine { Account = Other, Balance = XrplAmount.Zero(secondUsd), Limit = XrplAmount.Parse(secondUsd, "1000") },
            },
            Offers = new[]
            {
                new DexOffer
                {
                    Index = new string('A', 64),
                    Account = Holder,
                    TakerPays = ten,
                    TakerGets = otherTen,
                    Quality = XrplQuality.FromAmounts(ten, otherTen, Rules),
                },
            },
        };

        OfferCrossingResult result = OfferCreateCrossing.Run(
            snapshot,
            new OfferCreateCrossing.Order
            {
                Account = Other, TakerPays = otherTen, TakerGets = ten, Flags = OfferOrderFlags.ImmediateOrCancel,
                Fee = 10, Sequence = 5,
            },
            Rules);

        string message = Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => EngineCodes.Of(result)).Message;
        StringAssert.Contains(message, "frozen");
    }

    [TestMethod]
    public void TestUAComputationThatFailed_IsNotBlamedOnALine()
    {
        string message = Assert.ThrowsExactly<XahauQuoteUnsupportedException>(() => EngineCodes.Of("tecINTERNAL")).Message;

        StringAssert.Contains(message, "could not be computed");
    }

    private static DexSnapshot Holders(XrplAmount balance, string locked)
    {
        LineKey key = LineKey.Of(Holder, Gateway, UsdCode);
        Dictionary<LineKey, XrplAmount> locks = new Dictionary<LineKey, XrplAmount>
        {
            [key] = key.IsFirst(Holder) ? XrplAmount.Parse(Usd, locked) : -XrplAmount.Parse(Usd, locked),
        };
        XrplAmount limit = XrplAmount.Parse(Usd, "1000");
        XrplAmount pays = XrplAmount.Parse(Usd, "1000");
        XrplAmount gets = XrplAmount.Parse(Native, "2000000000");
        return new DexSnapshot(locks)
        {
            ReserveBase = 1_000_000,
            ReserveIncrement = 200_000,
            Accounts = new[] { Gateway, Holder, Other }
                .Select(a => new DexAccount { Address = a, Balance = 10_000_000_000, Sequence = 5, DefaultRipple = a == Gateway })
                .ToList(),
            TrustLines = new[]
            {
                new DexTrustLine { Account = Holder, Balance = balance, Limit = limit },
                new DexTrustLine { Account = Other, Balance = XrplAmount.Zero(Usd), Limit = limit },
            },
            // Buys the USD of whoever sells them, at more than the seller asks.
            Offers = new[]
            {
                new DexOffer
                {
                    Index = new string('A', 64),
                    Account = Other,
                    TakerPays = pays,
                    TakerGets = gets,
                    Quality = XrplQuality.FromAmounts(pays, gets, Rules),
                },
            },
        };
    }

    [TestMethod]
    public void TestUEveryCodeOfTheSharedFiles_IsOneOfXahau()
    {
        string root = Root();
        Regex code = new Regex("\"((?:tes|tec|tem|ter|tel|tef)[A-Z][A-Z0-9_]*)\"", RegexOptions.CultureInvariant);
        SortedSet<string> found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string file in XDocument.Load(Path.Combine(root, "Xrpl.Engine.Shared.props"))
                     .Descendants("SharedEngineFile")
                     .Select(item => item.Attribute("Include").Value.Replace("$(MSBuildThisFileDirectory)", string.Empty)))
        {
            foreach (string line in File.ReadAllLines(Path.Combine(root, file)).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)))
                found.UnionWith(code.Matches(line).Select(m => m.Groups[1].Value));
        }

        using JsonDocument definitions = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "Xahau", "Protocol", "definitions.json")));
        JsonElement codes = definitions.RootElement.GetProperty("TRANSACTION_RESULTS");

        // The reading of the sources works.
        Assert.IsTrue(found.Count > 40, string.Join(", ", found));
        List<string> refused = new List<string>();
        foreach (string one in found)
        {
            try
            {
                Assert.IsTrue(codes.TryGetProperty(EngineCodes.Of(one), out _), one);
            }
            catch (XahauQuoteUnsupportedException)
            {
                refused.Add(one);
            }
        }

        CollectionAssert.AreEqual(
            new[] { "tecINTERNAL", "tefEXCEPTION", "tefINTERNAL", "telFAILED_PROCESSING", "terLOCKED" }, refused,
            string.Join(", ", refused));
    }

    private static string Root()
    {
        for (DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "XrplCSharp.sln")))
                return directory.FullName;
        }

        throw new InvalidOperationException("The tests have to run inside the repository.");
    }
}
