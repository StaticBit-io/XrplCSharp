using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Protocol;
using Xahau.Quotes;

using Xrpl.Amounts;
using Xrpl.BinaryCodec.Numbers;
using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace Xahau.Engine.Tests;

/// <summary>
/// The token arithmetic against the node: vectors that <c>Tools/XahauArithmetic</c> makes with the functions of
/// <c>xahaud</c>, and offers that mainnet has placed.
/// </summary>
[TestClass]
public class TestUArithmetic
{
    private static readonly IssuedCurrency Native = new() { Currency = "XRP" };

    private static readonly IssuedCurrency Token = new()
    {
        Currency = "0000000000000000000000005553440000000000",
        Issuer = "rhub8VRN55s94qWKDv6jmDy1pUykJzF3wq",
    };

    private static readonly LedgerRules Before = Rules();
    private static readonly LedgerRules After = Rules("fixUniversalNumber");

    private static LedgerRules Rules(params string[] more)
    {
        IEnumerable<string> network = XahauSource.Current.Amendments.Where(a => a.EnabledInLedger).Select(a => a.Id);
        IEnumerable<string> added = more.Select(name => Convert.ToHexString(SHA512.HashData(Encoding.UTF8.GetBytes(name)), 0, 32));
        return EngineRules.From(network.Concat(added).ToList(), Array.Empty<string>()).Rules;
    }

    private static IEnumerable<string> Lines(string name)
    {
        using Stream file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
        using GZipStream zip = new(file, CompressionMode.Decompress);
        using StreamReader reader = new(zip);
        while (reader.ReadLine() is { } line)
            yield return line;
    }

    [TestMethod]
    public void TestUVectors()
    {
        SortedDictionary<string, (int Count, int Different)> table = new(StringComparer.Ordinal);
        Dictionary<string, List<string>> examples = new(StringComparer.Ordinal);
        int lines = 0;
        int? recorded = null;
        foreach (string line in Lines("arithmetic.txt.gz"))
        {
            if (line.StartsWith('#'))
            {
                if (line.StartsWith("# lines ", StringComparison.Ordinal))
                    recorded = int.Parse(line.AsSpan(8), CultureInfo.InvariantCulture);
                continue;
            }

            lines++;
            int equals = line.IndexOf(" = ", StringComparison.Ordinal);
            string[] call = line[..equals].Split(' ');
            string got = Evaluate(call[1], call[2..], call[0] == "on" ? After : Before);
            string key = $"{call[0]} {call[1]}";
            table.TryGetValue(key, out (int Count, int Different) row);
            bool different = !line.AsSpan(equals + 3).SequenceEqual(got);
            table[key] = (row.Count + 1, row.Different + (different ? 1 : 0));
            if (!different)
                continue;

            if (!examples.TryGetValue(key, out List<string> some))
                examples[key] = some = new List<string>();
            if (some.Count < 3)
                some.Add($"{line}   got {got}");
        }

        // A file that lost lines must not pass.
        Assert.AreEqual(recorded, lines);
        foreach (string state in new[] { "off", "on" })
        {
            foreach (string operation in Operations)
                Assert.IsTrue(table.ContainsKey($"{state} {operation}"), $"no vector of {operation} with the switch {state}");
        }

        int bad = table.Values.Sum(row => row.Different);
        string report = string.Join(
            Environment.NewLine,
            table.Select(row => $"{row.Key}: {row.Value.Count}, different {row.Value.Different}")
                .Append($"total {lines}, different {bad}")
                .Concat(examples.Values.SelectMany(some => some)));
        Assert.AreEqual(0, bad, report);
    }

    private static readonly string[] Operations =
    {
        "add", "ceilIn", "ceilInStrict", "ceilOut", "ceilOutStrict", "composed", "divRound", "divRoundStrict", "divide",
        "getRate", "iouAdd", "mulRatio", "mulRound", "mulRoundStrict", "multiply", "subtract",
    };

    private static string Evaluate(string operation, string[] a, LedgerRules rules)
    {
        try
        {
            return operation switch
            {
                "mulRound" => Text(XrplAmountMath.MulRound(Amount(a[0]), Amount(a[1]), Asset(a[2]), a[3] == "1", rules)),
                "mulRoundStrict" => Text(XrplAmountMath.MulRoundStrict(Amount(a[0]), Amount(a[1]), Asset(a[2]), a[3] == "1", rules)),
                "divRound" => Text(XrplAmountMath.DivRound(Amount(a[0]), Amount(a[1]), Asset(a[2]), a[3] == "1", rules)),
                "divRoundStrict" => Text(XrplAmountMath.DivRoundStrict(Amount(a[0]), Amount(a[1]), Asset(a[2]), a[3] == "1", rules)),
                "divide" => Text(XrplAmountMath.Divide(Amount(a[0]), Amount(a[1]), Asset(a[2]), rules)),
                "multiply" => Text(XrplAmountMath.Multiply(Amount(a[0]), Amount(a[1]), Asset(a[2]), rules)),
                "add" => Text(XrplAmountMath.Add(Amount(a[0]), Amount(a[1]), rules)),
                "subtract" => Text(XrplAmountMath.Subtract(Amount(a[0]), Amount(a[1]), rules)),
                "iouAdd" => Text(StepMath.Add(Amount(a[0]), Amount(a[1]), rules)),
                "getRate" => Number(XrplQuality.FromAmounts(Amount(a[1]), Amount(a[0]), rules)),
                "ceilIn" => Text(Quality(a[0]).CeilIn(Amount(a[1]), Amount(a[2]), Amount(a[3]), rules)),
                "ceilInStrict" => Text(Quality(a[0]).CeilInStrict(Amount(a[1]), Amount(a[2]), Amount(a[3]), a[4] == "1", rules)),
                "ceilOut" => Text(Quality(a[0]).CeilOut(Amount(a[1]), Amount(a[2]), Amount(a[3]), rules)),
                "ceilOutStrict" => Text(Quality(a[0]).CeilOutStrict(Amount(a[1]), Amount(a[2]), Amount(a[3]), a[4] == "1", rules)),
                "composed" => Number(BookCrossingStep.Composed(Quality(a[0]), Quality(a[1]), rules)),
                "mulRatio" => Text(OfferCrossing.MulRatio(
                    Amount(a[0]), uint.Parse(a[1], CultureInfo.InvariantCulture), uint.Parse(a[2], CultureInfo.InvariantCulture), a[3] == "1", rules)),
                _ => throw new InvalidOperationException($"unknown operation {operation}"),
            };
        }
        catch (Exception exception) when (exception is OverflowException or DivideByZeroException)
        {
            return "!error";
        }
    }

    private static string Number(XrplQuality quality) => quality.Value.ToString(CultureInfo.InvariantCulture);

    private static XrplQuality Quality(string value) => new(ulong.Parse(value, CultureInfo.InvariantCulture));

    private static IssuedCurrency Asset(string kind) => kind == "X" ? Native : Token;

    private static XrplAmount Amount(string text)
    {
        IssuedCurrency asset = Asset(text[..1]);
        bool negative = text[2] == '-';
        int e = text.IndexOf('e', StringComparison.Ordinal);
        int from = negative ? 3 : 2;
        return XrplAmount.Canonical(
            asset,
            XrplAmount.KindOf(asset),
            negative,
            BigInteger.Parse(text.AsSpan(from, e - from), provider: CultureInfo.InvariantCulture),
            int.Parse(text.AsSpan(e + 1), provider: CultureInfo.InvariantCulture),
            NumberRounding.TowardsZero);
    }

    private static string Text(XrplAmount amount) =>
        $"{(amount.Kind == AmountKind.Xrp ? 'X' : 'I')}:{(amount.IsNegative ? "-" : string.Empty)}{amount.StMantissa}e{amount.StExponent}";

    private static string Text((XrplAmount In, XrplAmount Out) amounts) => $"{Text(amounts.In)} {Text(amounts.Out)}";

    /// <summary>
    /// What a quote reports as the change of a balance is what lies between the balances the node records, not their
    /// difference in the ledger's arithmetic, which is zero for up to 10 units of the last digit.
    /// </summary>
    [TestMethod]
    public void TestUBalanceChange_IsNotTheLedgersSubtraction()
    {
        XrplAmount before = Amount("I:1000000000000000e-15");
        XrplAmount after = Amount("I:1000000000000005e-15");

        Assert.IsTrue(XrplAmountMath.Subtract(after, before, Before).IsZero);
        Assert.AreEqual("I:5000000000000000e-30", Text(XrplAmountMath.ExactDifference(after, before)));
    }

    /// <summary>
    /// Offers that mainnet has placed: the quality of each is the last 16 digits of its <c>BookDirectory</c>. Many of them
    /// have another quality under <c>Number</c>, so the old arithmetic is what makes them agree.
    /// </summary>
    [TestMethod]
    public void TestUPlacedOffers()
    {
        List<string> wrong = new();
        int offers = 0;
        int otherUnderNumber = 0;
        foreach (string line in Lines("placed.jsonl.gz"))
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement offer = document.RootElement;
            offers++;
            XrplQuality placed = XrplQuality.FromBookDirectory(offer.GetProperty("directory").GetString());
            XrplAmount pays = Amount(offer.GetProperty("pays"));
            XrplAmount gets = Amount(offer.GetProperty("gets"));
            int tickSize = offer.GetProperty("tick").GetInt32();
            bool sell = offer.GetProperty("sell").GetBoolean();
            if (!Matches(Before, pays, gets))
                wrong.Add(line);
            if (!Matches(After, pays, gets))
                otherUnderNumber++;

            bool Matches(LedgerRules rules, XrplAmount takerPays, XrplAmount takerGets)
            {
                if (tickSize == 0)
                    return XrplQuality.FromAmounts(takerPays, takerGets, rules) == placed;

                if (OfferCreateCrossing.RoundToTickSize(takerPays, takerGets, tickSize, sell, rules) is not { } rounded)
                    return false;

                // An offer that crossed nothing is placed with the rounded amounts.
                if (offer.TryGetProperty("placedPays", out JsonElement placedPays) &&
                    (rounded.TakerPays != Amount(placedPays) || rounded.TakerGets != Amount(offer.GetProperty("placedGets"))))
                {
                    return false;
                }

                return XrplQuality.FromAmounts(rounded.TakerPays, rounded.TakerGets, rules) == placed;
            }
        }

        Assert.AreEqual(4728, offers);
        Assert.AreEqual(0, wrong.Count, string.Join(Environment.NewLine, wrong.Take(5)));
        Assert.IsTrue(otherUnderNumber >= 1500, $"only {otherUnderNumber} offers differ under Number");
    }

    /// <summary>An amount as the node writes it: drops in a string, or a token with its currency and issuer.</summary>
    private static XrplAmount Amount(JsonElement amount)
    {
        if (amount.ValueKind == JsonValueKind.String)
            return XrplAmount.Parse(Native, amount.GetString());

        IssuedCurrency asset = new()
        {
            Currency = amount.GetProperty("currency").GetString(),
            Issuer = amount.GetProperty("issuer").GetString(),
        };
        return XrplAmount.Parse(asset, amount.GetProperty("value").GetString());
    }
}
