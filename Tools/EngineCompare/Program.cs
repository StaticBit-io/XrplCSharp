// Runs one build of the engine of Xrpl.Amounts over generated ledgers and writes what came out, so that two builds
// can be compared. .ci-config/compare-engines.sh makes both builds, outside the repository, and does the rest.
//   EngineCompare run <seed> <cases> <results.tsv> [--threads n]
//   EngineCompare counts <results.tsv>
//   EngineCompare compare <reference.tsv> <new.tsv> <expected.jsonl> [--write <actual.jsonl>]
//   EngineCompare alloc <results.tsv>
//   EngineCompare alloc-limits <reference.tsv> <new.tsv>
//   EngineCompare bench <times.tsv> <round> [cell,...]
//   EngineCompare time-limits <reference,...> <new,...> <reference again,...> <over.txt> [over before.txt]
// The program uses public API only: it is built against the published package too.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Amounts;
using Xrpl.BinaryCodec.Numbers;
using Xrpl.Models.Ledger;
using Xrpl.Models.Methods;
using Xrpl.Models.Transactions;
using Xrpl.Sugar;

using static Xrpl.Models.Common.Common;

namespace EngineCompare;

internal static class Program
{
    private const char Separator = '\u001f';

    private static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        switch (args.Length == 0 ? "" : args[0])
        {
            case "run":
                int threads = args.Length > 5 && args[4] == "--threads" ? int.Parse(args[5], CultureInfo.InvariantCulture) : 1;
                Run(int.Parse(args[1], CultureInfo.InvariantCulture), int.Parse(args[2], CultureInfo.InvariantCulture), args[3], threads);
                return 0;
            case "counts":
                return Counts(args[1]);
            case "compare":
                return Compare(args[1], args[2], args[3], args.Length > 5 && args[4] == "--write" ? args[5] : null);
            case "alloc":
                Alloc(args[1]);
                return 0;
            case "alloc-limits":
                return AllocLimits(args[1], args[2]);
            case "bench":
                Bench(args[1], int.Parse(args[2], CultureInfo.InvariantCulture), args.Length > 3 ? args[3].Split(',') : null);
                return 0;
            case "time-limits":
                return TimeLimits(args[1].Split(','), args[2].Split(','), args[3].Split(','), args[4], args.Length > 5 ? args[5] : null);
            default:
                Console.Error.WriteLine("EngineCompare run|counts|compare|alloc|alloc-limits|bench|time-limits, see Program.cs");
                return 2;
        }
    }

    // ---- run ----

    private static void Run(int seed, int cases, string output, int threads)
    {
        Type engine = typeof(PaymentFlow);
        Console.WriteLine($"{engine.Assembly.Location}: {engine.Assembly.GetName().Version}, {new FileInfo(engine.Assembly.Location).Length} bytes");

        Random master = new Random(seed);
        int[] caseSeeds = Seeds(master, cases);
        int[] mathSeeds = Seeds(master, cases * 5);
        int[] pathSeeds = Seeds(master, cases / 40);
        // The classes added later draw their seeds after these, so that these do not move.
        int[][] moreSeeds = Worlds.MoreClasses.Select(c => Seeds(master, cases * c.PerThousand / 1000)).ToArray();
        int[] ruleMathSeeds = Seeds(master, cases * 2);
        int[] apiSeeds = Seeds(master, cases);
        int[] loadSeeds = Seeds(master, cases / 50);
        int[][] laterSeeds = Worlds.LaterClasses.Select(c => Seeds(master, cases * c.PerThousand / 1000)).ToArray();
        int[] searchSeeds = Seeds(master, cases * 3 / 200);
        Stopwatch watch = Stopwatch.StartNew();
        using StreamWriter writer = new StreamWriter(output) { NewLine = "\n" };
        Lines(writer, cases, threads, i => Case(i, cases, caseSeeds[i]));
        Lines(writer, mathSeeds.Length, threads, i => Arithmetic("math", i, mathSeeds[i], Worlds.RuleSets[i % Worlds.RuleSets.Length]));

        // Path finding runs on the ledgers of the payment class, which starts after 45 % of the cases.
        int firstPay = Enumerable.Range(0, cases).FirstOrDefault(i => Worlds.ClassOf(i, cases) == "pay");
        Lines(writer, pathSeeds.Length, threads, i => Path(i, firstPay + i * 10, cases, caseSeeds[firstPay + i * 10], pathSeeds[i]));
        Console.WriteLine($"{cases} cases, {mathSeeds.Length} calls of the arithmetic, {pathSeeds.Length} path searches in {watch.Elapsed.TotalSeconds:F0} s");

        for (int c = 0; c < moreSeeds.Length; c++)
        {
            string name = Worlds.MoreClasses[c].Name;
            int[] seeds = moreSeeds[c];
            Lines(writer, seeds.Length, threads, i => Evaluated(Worlds.More(name, i, seeds[i]), seeds[i], derived: true));
        }

        Lines(writer, ruleMathSeeds.Length, threads, i => Arithmetic("mathr", i, ruleMathSeeds[i], Worlds.DrawRules(new Random(~ruleMathSeeds[i]))));
        Lines(writer, apiSeeds.Length, threads, i => Api(i, apiSeeds[i]));
        Lines(writer, loadSeeds.Length, threads, i => Loader.Case(i, loadSeeds[i]));
        for (int c = 0; c < laterSeeds.Length; c++)
        {
            string name = Worlds.LaterClasses[c].Name;
            int[] seeds = laterSeeds[c];
            Lines(writer, seeds.Length, threads, i => Evaluated(Worlds.More(name, i, seeds[i]), seeds[i], derived: true));
        }

        // Path finding runs outside a transaction, where some rules read otherwise than inside one.
        Lines(writer, searchSeeds.Length, threads, i =>
            Search("pathx-" + i.ToString("D4", CultureInfo.InvariantCulture), Worlds.ToSearch(i, searchSeeds[i]), searchSeeds[i]));

        // The books that take seconds once, not in the short runs that compare the threads.
        Console.WriteLine($"with the added classes, {watch.Elapsed.TotalSeconds:F0} s");
        if (cases >= 20_000)
        {
            World[] limits = Worlds.Limits().ToArray();
            Cell[] cells = Matrix().ToArray();

            // Few at a time: a large book takes gigabytes while it is evaluated.
            Lines(writer, limits.Length + cells.Length, Math.Min(threads, 4), i =>
            {
                if (i < limits.Length)
                    return Evaluated(limits[i], 1, derived: true);
                Cell cell = cells[i - limits.Length];
                string name = "cell-" + cell.Name;
                return Line(name, name, AloneFields(Fresh(cell.Snapshot), cell.Transaction, null));
            });
        }

        Console.WriteLine($"with the large books, {watch.Elapsed.TotalSeconds:F0} s");
    }

    private static int[] Seeds(Random master, int count)
    {
        int[] seeds = new int[count];
        for (int i = 0; i < count; i++)
            seeds[i] = master.Next();
        return seeds;
    }

    private static void Lines(StreamWriter writer, int count, int threads, Func<int, string> line)
    {
        const int Block = 256;
        string[] block = new string[Block];
        for (int start = 0; start < count; start += Block)
        {
            int size = Math.Min(Block, count - start);
            Parallel.For(0, size, new ParallelOptions { MaxDegreeOfParallelism = threads }, i => block[i] = line(start + i));
            for (int i = 0; i < size; i++)
                writer.WriteLine(block[i]);
        }
    }

    internal static string Line(string id, string input, List<string> fields, string tags = "") =>
        id + "\t" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))) + "\t" + string.Join(Separator, fields) + "\t" + tags;

    /// <summary>
    /// Whether a field says only how much of the ledger the result rests on, not what happens:
    /// <c>NeedsDeeperBooks</c>, and the books a snapshot holds in part.
    /// </summary>
    private static bool IsFlag(string path) =>
        path.EndsWith(".NeedsDeeperBooks", StringComparison.Ordinal) || path.Contains(".PartialBooks", StringComparison.Ordinal);

    internal static LedgerRules Rules(string name) => name switch
    {
        "none" => null,
        "newest" => new LedgerRules { MPTokensV2 = true },
        _ when name.StartsWith("r:", StringComparison.Ordinal) => Flags(name[2..].Split(',')),
        _ when name.StartsWith("f:", StringComparison.Ordinal) => LedgerRules.FromFeatures(Features(name[2..])),

        // XRPL mainnet on 2026-12-26.
        "mainnet" => new LedgerRules { FixCleanup3_5_0 = false, LargeNumbers = false, LendingProtocolV1_1 = false },
        _ => new LedgerRules
        {
            FixCleanup3_1_3 = false,
            FixCleanup3_2_0 = false,
            FixCleanup3_3_0 = false,
            FixCleanup3_4_0 = false,
            FixCleanup3_5_0 = false,
            LargeNumbers = false,
            FixAMMv1_1 = false,
            FixAMMv1_2 = false,
            FixAMMv1_3 = false,
            MPTokensV2 = false,
            FixReducedOffersV2 = false,
            FixFillOrKill = false,
            LendingProtocolV1_1 = false,
        },
    };

    private static LedgerRules Flags(string[] on)
    {
        bool On(string flag) => Array.IndexOf(on, flag) >= 0;
        return new LedgerRules
        {
            FixCleanup3_1_3 = On(nameof(LedgerRules.FixCleanup3_1_3)),
            FixCleanup3_2_0 = On(nameof(LedgerRules.FixCleanup3_2_0)),
            FixCleanup3_3_0 = On(nameof(LedgerRules.FixCleanup3_3_0)),
            FixCleanup3_4_0 = On(nameof(LedgerRules.FixCleanup3_4_0)),
            FixCleanup3_5_0 = On(nameof(LedgerRules.FixCleanup3_5_0)),
            LargeNumbers = On(nameof(LedgerRules.LargeNumbers)),
            FixAMMv1_1 = On(nameof(LedgerRules.FixAMMv1_1)),
            FixAMMv1_2 = On(nameof(LedgerRules.FixAMMv1_2)),
            FixAMMv1_3 = On(nameof(LedgerRules.FixAMMv1_3)),
            MPTokensV2 = On(nameof(LedgerRules.MPTokensV2)),
            FixReducedOffersV2 = On(nameof(LedgerRules.FixReducedOffersV2)),
            FixFillOrKill = On(nameof(LedgerRules.FixFillOrKill)),
            LendingProtocolV1_1 = On(nameof(LedgerRules.LendingProtocolV1_1)),
        };
    }

    private static ServerFeatures Features(string named) => new ServerFeatures
    {
        Features = named.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Split('=')).ToDictionary(
            pair => pair[0], pair => new FeatureInfo { Name = pair[0], Enabled = pair[1] == "1" }),
    };

    private static object Evaluate(DexSnapshot snapshot, object transaction, LedgerRules rules) => transaction switch
    {
        PlainOffer plain => OfferCreateCrossing.Cross(snapshot, plain.Account, plain.TakerPays, plain.TakerGets, plain.Fee, plain.Flags, rules),
        OfferCreate offer => OfferCreateCrossing.Cross(snapshot, offer, rules),
        Payment payment => PaymentFlow.Evaluate(snapshot, payment, rules),
        _ => throw new InvalidOperationException("Not a transaction: " + transaction),
    };

    private static string Case(int number, int cases, int seed) => Evaluated(Worlds.Make(number, cases, seed), seed, derived: false);

    /// <summary>The line of a case: both transactions, and the snapshot without one of its offers.</summary>
    /// <param name="world">The case.</param>
    /// <param name="seed">Draws the offer that is left out.</param>
    /// <param name="derived">Whether an offer is also left out of the snapshot the first transaction leaves.</param>
    private static string Evaluated(World world, int seed, bool derived)
    {
        string input = Worlds.Describe(world);
        LedgerRules rules = Rules(world.Rules);
        List<string> fields = new List<string>();

        SortedSet<string> reached = new SortedSet<string>(StringComparer.Ordinal);
        DexSnapshot next = Transaction("1", world.Snapshot, world.First, rules, fields, reached);
        int before = fields.Count;
        Transaction("2", next, world.Second, rules, fields, reached);
        if (!ReferenceEquals(next, world.Snapshot) && Alone(next, world.Second, rules) != Alone(world.Snapshot, world.Second, rules))
            fields.Insert(before, "2.#differs=true");

        Random random = new Random(seed ^ 0x57A7E);

        // In the first classes without a transaction on it: its result would differ wherever a listed
        // correction changes it, and say nothing more than the fields of the first transaction do.
        Without("0.without", world.Snapshot, derived ? world.First : null, rules, random, fields);
        if (derived && !ReferenceEquals(next, world.Snapshot))
            Without("2.without", next, world.Second, rules, random, fields);

        // What the case reached goes with the tags, which are counted and not compared.
        return Line(world.Id, input, fields, string.Join(",", reached.Select(r => Reached + r).Prepend(world.Tags())));
    }

    /// <summary>
    /// The snapshot without one of its offers, and a transaction on it when one is given, as one hash:
    /// what <c>WithoutOffer</c> copies, and the index it derives. How much of a book was read is left
    /// out, as in the flags of a result.
    /// </summary>
    private static void Without(string name, DexSnapshot snapshot, object transaction, LedgerRules rules, Random random, List<string> fields)
    {
        if (snapshot.Offers.Count == 0)
            return;

        string index = snapshot.Offers[random.Next(snapshot.Offers.Count)].Index;
        bool release = random.Next(2) == 0;
        List<string> text = new List<string>();
        try
        {
            DexSnapshot without = snapshot.WithoutOffer(index, release);
            ResultText.Write("s", without, null, text);
            text.RemoveAll(f => IsFlag(f[..f.IndexOf('=', StringComparison.Ordinal)]));
            if (transaction != null)
                text.Add(Alone(without, transaction, rules));
        }
        catch (Exception error)
        {
            text.Add(ResultText.Thrown(error));
        }

        fields.Add(name + "=" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(Separator, text))), 0, 16));
    }

    /// <summary>Everything of one call, the snapshot it leaves included.</summary>
    internal static List<string> AloneFields(DexSnapshot snapshot, object transaction, LedgerRules rules)
    {
        List<string> fields = new List<string>();
        Transaction("1", snapshot, transaction, rules, fields);
        return fields;
    }

    private const string Reached = "reach:";

    private static DexSnapshot Transaction(string name, DexSnapshot snapshot, object transaction, LedgerRules rules, List<string> fields,
        SortedSet<string> reached = null)
    {
        object result;
        try
        {
            result = Evaluate(snapshot, transaction, rules);
        }
        catch (Exception error)
        {
            fields.Add(name + ".throws=" + ResultText.Thrown(error));
            return snapshot;
        }

        IReadOnlyList<OfferChange> offers = result is OfferCrossingResult crossing ? crossing.Offers : ((PaymentFlowResult)result).Offers;
        int taken = offers.Count(o => !o.FilledTakerPays.IsZero || !o.FilledTakerGets.IsZero);
        if (taken > 0)
            fields.Add(name + ".#taken=" + taken.ToString(CultureInfo.InvariantCulture));
        ResultText.Write(name, result, snapshot, fields);
        try
        {
            DexSnapshot after = result is OfferCrossingResult offer ? offer.SnapshotAfter : ((PaymentFlowResult)result).SnapshotAfter;
            if (reached != null)
                Mark(snapshot, after, transaction, result, offers, reached);
            return after;
        }
        catch (Exception)
        {
            // Already in the fields, as what reading the property throws.
            return snapshot;
        }
    }

    /// <summary>What of the engine a call reached that its code does not tell.</summary>
    private static void Mark(DexSnapshot before, DexSnapshot after, object transaction, object result, IReadOnlyList<OfferChange> offers,
        SortedSet<string> reached)
    {
        bool success = (result is OfferCrossingResult crossed ? crossed.EngineResult : ((PaymentFlowResult)result).EngineResult) == "tesSUCCESS";
        static bool Named(string domain) => !string.IsNullOrEmpty(domain) && domain.Trim('0').Length != 0;
        bool Issues(string account, IssuedCurrency asset) => !string.IsNullOrEmpty(asset.MptIssuanceId)
            ? before.MptIssuances.Any(i => i.Issuer == account && i.MptIssuanceId == asset.MptIssuanceId)
            : asset.Issuer == account;

        foreach (OfferChange taken in offers.Where(o => !o.FilledTakerGets.IsZero))
        {
            if (before.Offers.FirstOrDefault(o => o.Index == taken.Index) is not { } offer)
                continue;
            if (Issues(offer.Account, offer.TakerPays.Asset) || Issues(offer.Account, offer.TakerGets.Asset))
                reached.Add("issuer-offer");
            if (offer.TakerGets.Kind == AmountKind.Mpt && Issues(offer.Account, offer.TakerGets.Asset))
                reached.Add("mpt-issuer-offer");
        }

        if (success && ((transaction is OfferCreate create && Named(create.DomainID)) || (transaction is Payment within && Named(within.DomainID))))
            reached.Add("domain");

        DexTrustLine Same(DexTrustLine line) => before.TrustLines.FirstOrDefault(l => l.Account == line.Account &&
            l.Balance.Asset.Issuer == line.Balance.Asset.Issuer && l.Balance.Asset.Currency == line.Balance.Asset.Currency);
        if (after.TrustLines.Any(line => line.DeepFrozen && Same(line) is { } old && old.Balance != line.Balance))
            reached.Add("deep-written");

        if (transaction is not Payment payment)
            return;

        PaymentFlowResult paid = (PaymentFlowResult)result;
        if (!success)
            return;

        if (payment.DestinationTag != null && before.Accounts.Any(a => a.Address == payment.Destination && a.RequireDestinationTag))
            reached.Add("tag");
        if (payment.Account == payment.Destination)
            reached.Add("self");
        if (paid.DeliveredAmount is { } delivered && delivered < payment.Amount.ToXrplAmount())
            reached.Add("short");
        // A step of an account in the middle that redeems at its own quality: it holds less than before.
        if (after.TrustLines.Any(line => line.Account != payment.Account && line.QualityOut is not (0 or OfferCrossing.QualityOne) &&
                Same(line) is { } old && !old.Balance.IsNegative && line.Balance < old.Balance))
        {
            reached.Add("quality-out");
        }

        if (paid.Passes.Count >= 30 && paid.Pools.Count > 0)
            reached.Add("long-pool-flow");
    }

    /// <summary>A result without the snapshot it leaves.</summary>
    private static string Alone(DexSnapshot snapshot, object transaction, LedgerRules rules)
    {
        try
        {
            List<string> fields = new List<string>();
            ResultText.Write("2", Evaluate(snapshot, transaction, rules), null, fields);
            return string.Join(Separator, fields.Where(f => !IsFlag(f[..f.IndexOf('=', StringComparison.Ordinal)])));
        }
        catch (Exception error)
        {
            return ResultText.Thrown(error);
        }
    }

    // ---- arithmetic ----

    private static readonly IssuedCurrency[] Assets =
    {
        new IssuedCurrency { Currency = "XRP" },
        new IssuedCurrency { Currency = "USD", Issuer = Worlds.Address("gw1") },
        new IssuedCurrency { Currency = "USD", Issuer = Worlds.Address("gw1") },
        new IssuedCurrency { MptIssuanceId = "00000001A407AF5856CCF3C42619DAA925813FC955C72983" },
    };

    private static XrplAmount Number(Random random, IssuedCurrency asset, List<string> input)
    {
        string text;
        bool negative = random.Next(12) == 0;
        if (asset.Currency == "XRP" || asset.Currency == null)
        {
            long limit = asset.Currency == "XRP" ? 100_000_000_000_000_000 : long.MaxValue;
            long magnitude = random.Next(10) == 0 ? random.NextInt64(limit) : random.NextInt64((long)Math.Pow(10, random.Next(1, 13)));
            text = (negative ? "-" : "") + magnitude.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            long mantissa = random.Next(4) == 0 ? random.Next(1, 20) : random.NextInt64(1, 10_000_000_000_000_000);
            if (random.Next(10) == 0)
                mantissa = 9_999_999_999_999_999 - random.Next(3);
            int exponent = random.Next(20) == 0 ? random.Next(-96, 81) : random.Next(-20, 4);
            if (random.Next(40) == 0)
                mantissa = 0;
            text = (negative ? "-" : "") + mantissa.ToString(CultureInfo.InvariantCulture) + "e" + exponent.ToString(CultureInfo.InvariantCulture);
        }

        input.Add(ResultText.Asset(asset) + " " + text);
        return XrplAmount.Parse(asset, text);
    }

    private static string Arithmetic(string name, int number, int seed, string ruleSet)
    {
        Random random = new Random(seed);
        List<string> input = new List<string>();
        List<string> fields = new List<string>();
        LedgerRules rules = Rules(ruleSet);

        // MulRatio and the step functions built on it have no rule to vary, and weigh most in the engine.
        int kind = random.Next(24);
        input.Add(ruleSet + " " + kind.ToString(CultureInfo.InvariantCulture));
        try
        {
            Call(random, kind, rules, input, fields);
        }
        catch (Exception error)
        {
            fields.Add("r.throws=" + ResultText.Thrown(error));
        }

        return Line(name + "-" + number.ToString("D6", CultureInfo.InvariantCulture), string.Join("\n", input), fields,
            "kind-" + kind.ToString("D2", CultureInfo.InvariantCulture));
    }

    private static void Call(Random random, int kind, LedgerRules rules, List<string> input, List<string> fields)
    {
        IssuedCurrency asset = Assets[random.Next(Assets.Length)];
        IssuedCurrency other = Assets[random.Next(Assets.Length)];
        IssuedCurrency into = Assets[random.Next(Assets.Length)];
        void Write(string name, object value) => ResultText.Write(name, value, null, fields);
        void Pair(string name, (XrplAmount In, XrplAmount Out) pair)
        {
            Write(name + ".In", pair.In);
            Write(name + ".Out", pair.Out);
        }

        XrplAmount A() => Number(random, asset, input);
        XrplAmount B() => Number(random, other, input);
        XrplQuality Price() => XrplQuality.FromAmounts(Positive(A()), Positive(B()), rules);
        bool Flag()
        {
            bool flag = random.Next(2) == 0;
            input.Add(flag ? "up" : "down");
            return flag;
        }

        uint Ratio()
        {
            uint ratio = random.Next(3) == 0 ? OfferCrossing.QualityOne : (uint)random.Next(1, 2_100_000_000);
            input.Add(ratio.ToString(CultureInfo.InvariantCulture));
            return ratio;
        }

        switch (kind)
        {
            case 0:
                Write("r", XrplAmountMath.Add(A(), Number(random, asset, input), rules));
                break;
            case 1:
                Write("r", XrplAmountMath.Subtract(A(), Number(random, asset, input), rules));
                break;
            case 2:
            {
                XrplAmount amount = A();
                long mantissa = random.NextInt64(1, 1_000_000_000_000);
                NumberRounding rounding = (NumberRounding)random.Next(4);
                input.Add(mantissa.ToString(CultureInfo.InvariantCulture) + " " + rounding);
                Write("r", XrplAmountMath.Multiply(amount, new XrplNumber(mantissa, -random.Next(6, 13)), rounding, rules));
                break;
            }

            case 3:
                Write("r", XrplAmountMath.Multiply(A(), B(), into, rules));
                break;
            case 4:
                Write("r", XrplAmountMath.Divide(A(), B(), into, rules));
                break;
            case 5:
                Write("r", XrplAmountMath.MulRound(A(), B(), into, Flag(), rules));
                break;
            case 6:
                Write("r", XrplAmountMath.MulRoundStrict(A(), B(), into, Flag(), rules));
                break;
            case 7:
                Write("r", XrplAmountMath.DivRound(A(), B(), into, Flag(), rules));
                break;
            case 8:
                Write("r", XrplAmountMath.DivRoundStrict(A(), B(), into, Flag(), rules));
                break;
            case 9:
                Write("r", Price());
                break;
            case 10:
            {
                XrplAmount @in = Positive(A()), @out = Positive(B());
                Pair("r", XrplQuality.FromAmounts(@in, @out, rules).CeilIn(@in, @out, Positive(Number(random, asset, input)), rules));
                break;
            }

            case 11:
            {
                XrplAmount @in = Positive(A()), @out = Positive(B());
                Pair("r", Price().CeilInStrict(@in, @out, Positive(Number(random, asset, input)), Flag(), rules));
                break;
            }

            case 12:
            {
                XrplAmount @in = Positive(A()), @out = Positive(B());
                Pair("r", XrplQuality.FromAmounts(@in, @out, rules).CeilOut(@in, @out, Positive(Number(random, other, input)), rules));
                break;
            }

            case 13:
            {
                XrplAmount @in = Positive(A()), @out = Positive(B());
                Pair("r", Price().CeilOutStrict(@in, @out, Positive(Number(random, other, input)), Flag(), rules));
                break;
            }

            case 14:
            {
                XrplQuality price = Price();
                int digits = random.Next(3, 17);
                input.Add(digits.ToString(CultureInfo.InvariantCulture));
                Write("r", price.Round(digits));
                Write("rate", price.Rate);
                break;
            }

            case 15:
                Write("r", XrplQuality.WithinRelativeDistance(Price(), Price(), new XrplNumber(1, -random.Next(0, 9)), rules));
                break;
            case 16:
            case 17:
            case 18:
            case 19:
                Write("r", OfferCrossing.MulRatio(A(), Ratio(), Ratio(), Flag(), rules));
                break;
            case 20:
            {
                XrplAmount @in = Positive(A()), @out = Positive(B());
                XrplQuality price = XrplQuality.FromAmounts(@in, @out, rules);
                XrplAmount funds = Positive(Number(random, other, input));
                OfferStep funded = OfferCrossing.Fund(price, @in, @out, funds, Ratio(), Ratio(), rules);
                Write("funded", funded);
                Write("in", OfferCrossing.LimitStepIn(funded, Positive(Number(random, asset, input)), rules));
                Write("out", OfferCrossing.LimitStepOut(funded, Positive(Number(random, other, input)), rules));
                Write("cross", OfferCrossing.Cross(funded, Positive(Number(random, other, input)), Positive(Number(random, asset, input)), rules));
                break;
            }

            case 21:
                Write("r", OfferCrossing.PassesQualityLimit(Positive(A()), Positive(B()), Price(), Flag(), rules));
                break;
            default:
            {
                decimal value = random.Next(3) == 0
                    ? random.NextInt64(1, 1_000_000_000_000) / 1_000_000_000_000_000m
                    : random.NextInt64(1, long.MaxValue) / (decimal)Math.Pow(10, random.Next(0, 24));
                if (random.Next(5) == 0)
                    value = -value;
                bool xrp = random.Next(2) == 0;
                input.Add(value.ToString(CultureInfo.InvariantCulture) + " " + xrp);
                Write("down", LedgerAmountGrid.RoundDown(value, xrp));
                Write("up", LedgerAmountGrid.RoundUp(value, xrp));
                Write("step", LedgerAmountGrid.Step(value, xrp));
                Write("below", LedgerAmountGrid.IsBelowSmallest(value, xrp));
                break;
            }
        }
    }

    private static XrplAmount Positive(XrplAmount amount) => amount.IsNegative ? -amount : amount;

    // ---- the other public calls ----

    private static string Api(int number, int seed)
    {
        Random random = new Random(seed);
        List<string> input = new List<string>();
        List<string> fields = new List<string>();
        string ruleSet = random.Next(2) == 0 ? Worlds.RuleSets[random.Next(Worlds.RuleSets.Length)] : Worlds.DrawRules(random);
        int kind = random.Next(12);
        input.Add(ruleSet + " " + kind.ToString(CultureInfo.InvariantCulture));
        try
        {
            ApiCall(random, kind, ruleSet, input, fields);
        }
        catch (Exception error)
        {
            fields.Add("r.throws=" + ResultText.Thrown(error));
        }

        return Line("api-" + number.ToString("D5", CultureInfo.InvariantCulture), string.Join("\n", input), fields,
            "call-" + kind.ToString("D2", CultureInfo.InvariantCulture));
    }

    private static void ApiCall(Random random, int kind, string ruleSet, List<string> input, List<string> fields)
    {
        LedgerRules rules = Rules(ruleSet);
        IssuedCurrency asset = Assets[random.Next(Assets.Length)];
        IssuedCurrency other = Assets[random.Next(Assets.Length)];
        void Write(string name, object value) => ResultText.Write(name, value, null, fields);
        XrplAmount A() => Positive(Number(random, asset, input));
        XrplAmount B() => Positive(Number(random, other, input));
        bool Flag()
        {
            bool flag = random.Next(2) == 0;
            input.Add(flag ? "up" : "down");
            return flag;
        }

        // A pool of ordinary size, so that most calls have an answer.
        XrplAmount Pooled(IssuedCurrency currency)
        {
            long units = random.NextInt64(1_000, 1_000_000_000_000);
            input.Add(units.ToString(CultureInfo.InvariantCulture));
            return XrplAmount.Parse(currency, units.ToString(CultureInfo.InvariantCulture));
        }

        ushort Fee()
        {
            ushort fee = (ushort)random.Next(0, 1002);
            input.Add(fee.ToString(CultureInfo.InvariantCulture));
            return fee;
        }

        uint Ratio()
        {
            uint ratio = random.Next(3) == 0 ? OfferCrossing.QualityOne : (uint)random.Next(1, 2_100_000_000);
            input.Add(ratio.ToString(CultureInfo.InvariantCulture));
            return ratio;
        }

        switch (kind)
        {
            case 0:
                Write("r", AmmOfferMath.SwapIn(Pooled(asset), Pooled(other), Pooled(asset), Fee(), rules));
                break;
            case 1:
                Write("r", AmmOfferMath.SwapOut(Pooled(asset), Pooled(other), Pooled(other), Fee(), rules));
                break;
            case 2:
            {
                XrplAmount @in = Pooled(asset), @out = Pooled(other);
                XrplQuality price = XrplQuality.FromAmounts(Pooled(asset), Pooled(other), rules);
                Write("r", AmmOfferMath.ChangeSpotPriceQuality(@in, @out, price, Fee(), rules));
                break;
            }

            case 3:
            {
                XrplAmount @in = Pooled(asset), @out = Pooled(other);
                XrplQuality? price = random.Next(3) == 0 ? null : XrplQuality.FromAmounts(Pooled(asset), Pooled(other), rules);
                Write("r", AmmOfferMath.PoolOffer(@in, @out, Fee(), price, rules));
                break;
            }

            case 4:
            case 5:
            {
                XrplAmount @in = A(), @out = B();
                XrplQuality price = XrplQuality.FromAmounts(@in, @out, rules);
                (XrplAmount In, XrplAmount Out) cut = kind == 4
                    ? OfferCrossing.LimitIn(price, @in, @out, A(), Flag(), rules)
                    : OfferCrossing.LimitOut(price, @in, @out, B(), Flag(), rules);
                Write("r.In", cut.In);
                Write("r.Out", cut.Out);
                break;
            }

            case 6:
            {
                XrplAmount @in = A(), @out = B();
                XrplQuality price = XrplQuality.FromAmounts(@in, @out, rules);
                OfferStep funded = OfferCrossing.Fund(price, @in, @out, B(), Ratio(), Ratio(), rules);
                OfferStep reverse = OfferCrossing.LimitStepOut(funded, B(), rules);
                XrplAmount reaches = random.Next(2) == 0 ? reverse.StepIn : A();
                Write("r", OfferCrossing.ForwardPass(funded, reaches, reverse, rules));
                break;
            }

            case 7:
            {
                int tick = random.Next(0, 18);
                input.Add(tick.ToString(CultureInfo.InvariantCulture));
                (XrplAmount TakerPays, XrplAmount TakerGets)? rounded = OfferCreateCrossing.RoundToTickSize(A(), B(), tick, Flag(), rules);
                Write("r.TakerPays", rounded?.TakerPays);
                Write("r.TakerGets", rounded?.TakerGets);
                break;
            }

            case 8:
            {
                string directory = new string('A', 48) + random.NextInt64().ToString("X16", CultureInfo.InvariantCulture);
                if (random.Next(10) == 0)
                    directory = directory[..random.Next(0, 64)];
                input.Add(directory);
                Write("r", XrplQuality.FromBookDirectory(directory));
                break;
            }

            case 9:
                // The rules themselves: what FromFeatures and the initializer give.
                Write("r", rules ?? new LedgerRules());
                break;
            case 10:
            {
                // Reads FixAMMv1_3 and FixCleanup3_3_0.
                long balance = random.NextInt64(1_000, 1_000_000_000_000), balance2 = random.NextInt64(1_000, 1_000_000_000_000);
                long amount = random.NextInt64(1, 1_000_000_000);
                ushort fee = (ushort)random.Next(0, 1001);
                input.Add($"{balance} {balance2} {amount} {fee}");
                AmmPool pool = new AmmPool
                {
                    Asset = Assets[0],
                    Asset2 = Assets[1],
                    Balance = new XrplNumber(balance, 0),
                    Balance2 = new XrplNumber(balance2, -6),
                    LpTokenBalance = new XrplNumber(1_000_000_000, -3),
                    TradingFee = fee,
                };
                Write("r", random.Next(2) == 0
                    ? AmmLiquidity.DepositSingle(pool, Assets[0], new XrplNumber(amount, 0), rules: rules)
                    : AmmLiquidity.DepositBoth(pool, new XrplNumber(amount, 0), new XrplNumber(amount, -6), rules: rules));
                break;
            }

            default:
            {
                // Reads FixCleanup3_1_3: a loan that does not take overpayments is refused by another code.
                bool overpayment = Flag();
                uint remaining = (uint)random.Next(0, 3);
                input.Add(remaining.ToString(CultureInfo.InvariantCulture));
                LOLoan loan = new LOLoan { PaymentRemaining = remaining };
                Write("r", LoanPayments.PaymentForAmount(loan, Assets[1], 0, new XrplNumber(1, 0), DateTime.UnixEpoch, overpayment, rules));
                break;
            }
        }
    }

    // ---- paths ----

    private static string Path(int number, int caseNumber, int cases, int caseSeed, int seed)
    {
        return Search("path-" + number.ToString("D4", CultureInfo.InvariantCulture), Worlds.Make(caseNumber, cases, caseSeed), seed);
    }

    private static string Search(string id, World world, int seed)
    {
        Random random = new Random(seed);
        Payment payment = (Payment)world.First;
        XrplAmount amount = payment.Amount.ToXrplAmount();
        bool everything = random.Next(5) == 0;
        List<IssuedCurrency> sources = new List<IssuedCurrency>();
        if (payment.SendMax != null && random.Next(2) == 0)
            sources.Add(new IssuedCurrency { Currency = payment.SendMax.CurrencyCode });
        PathFindRequest request = new PathFindRequest
        {
            SourceAccount = payment.Account,
            DestinationAccount = payment.Destination,
            DestinationAmount = everything ? XrplAmount.Parse(amount.Asset, "-1") : amount,
            SendMax = everything ? payment.SendMax?.ToXrplAmount() : null,
            SourceCurrencies = sources,
            DomainId = payment.DomainID,
        };
        string input = Worlds.Describe(world) + "\n" + everything + " " + sources.Count;
        List<string> fields = new List<string>();
        try
        {
            PathFindResult result = PathFinding.FindAsync(PathfindingSource.FromSnapshot(world.Snapshot), request, Rules(world.Rules))
                .GetAwaiter().GetResult();
            ResultText.Write("r", result, null, fields);
        }
        catch (Exception error)
        {
            fields.Add("r.throws=" + ResultText.Thrown(error));
        }

        return Line(id, input, fields);
    }

    // ---- counts ----

    private static IEnumerable<(string Id, string Hash, string Fields, string Tags)> Read(string path)
    {
        foreach (string line in File.ReadLines(path))
        {
            string[] parts = line.Split('\t');
            yield return (parts[0], parts[1], parts[2], parts[3]);
        }
    }

    private static Dictionary<string, string> Fields(string text)
    {
        Dictionary<string, string> fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string field in text.Split(Separator, StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = field.IndexOf('=', StringComparison.Ordinal);
            fields.Add(field[..equals], field[(equals + 1)..]);
        }

        return fields;
    }

    private static readonly (string Code, int Floor)[] CodeFloors =
    {
        ("tesSUCCESS", 8000), ("tecKILLED", 50), ("tecUNFUNDED_OFFER", 50), ("tecINSUF_RESERVE_OFFER", 50), ("tecPATH_PARTIAL", 50),
        ("tecPATH_DRY", 50), ("tecFROZEN", 50), ("tecNO_AUTH", 50), ("tecEXPIRED", 50), ("tecUNFUNDED_PAYMENT", 50),
        ("tecNO_PERMISSION", 50), ("tecNO_DST_INSUF_XRP", 50),
    };

    /// <summary>About half of what the inputs give: below, a part of the engine is no longer reached.</summary>
    private static readonly (string Name, int Floor)[] ReachFloors =
    {
        ("a pool", 1000), ("two pools", 250), ("passes on a second strand", 3200), ("an MPT trade", 400), ("a success in a domain", 700),
        ("lines: cut short by a line", 270), ("chains: cut short by a line", 180), ("chains: a redeeming step with QualityOut", 110),
        ("a payment with the tag required of it", 45), ("an offer of an issuer taken", 190), ("an offer of an MPT issuer taken", 55),
        ("a payment to oneself", 130), ("a deep frozen line written back", 135), ("thirty passes or more with a pool", 70),
        ("path searches that find a path", 130), ("path searches outside a transaction that find one", 90),
    };

    private static void Reach(string kind, HashSet<string> reached, Dictionary<string, string> fields, SortedDictionary<string, int> reach)
    {
        static void Add(SortedDictionary<string, int> counts, string key) => counts[key] = counts.GetValueOrDefault(key) + 1;
        string pools = fields.GetValueOrDefault("1.Pools.count", "0");
        if (pools != "0")
            Add(reach, "a pool");
        if (pools != "0" && pools != "1")
            Add(reach, "two pools");
        if (fields.Any(f => f.Key.StartsWith("1.Passes[", StringComparison.Ordinal) && f.Key.EndsWith("].Strand", StringComparison.Ordinal) && f.Value != "0"))
            Add(reach, "passes on a second strand");
        if (kind is "mpt" or "mptx" or "mptown" && fields.ContainsKey("1.#taken"))
            Add(reach, "an MPT trade");
        foreach ((string mark, string name) in new[]
                 {
                     ("domain", "a success in a domain"), ("tag", "a payment with the tag required of it"),
                     ("issuer-offer", "an offer of an issuer taken"), ("mpt-issuer-offer", "an offer of an MPT issuer taken"),
                     ("self", "a payment to oneself"), ("deep-written", "a deep frozen line written back"),
                     ("long-pool-flow", "thirty passes or more with a pool"),
                 })
        {
            if (reached.Contains(mark))
                Add(reach, name);
        }

        if (kind is "lines" or "chains" && reached.Contains("short"))
            Add(reach, kind + ": cut short by a line");
        if (kind == "chains" && reached.Contains("quality-out"))
            Add(reach, "chains: a redeeming step with QualityOut");
    }

    /// <summary>
    /// What each book at a limit shows when the limit is what stops it: the offers the first
    /// transaction takes, out of 1,100, 1,015 and 1,600 in one book and 1,710 in two strands.
    /// </summary>
    private static readonly (string Id, int Least, int Most)[] LimitsShown =
    {
        ("limit-consume", 1000, 1000), ("limit-consume-expired", 5, 5), ("limit-consume-expired-payment", 5, 5),
        ("limit-consider", 750, 750), ("limit-consider-strands-0", 7, 7), ("limit-consider-strands-1", 5, 5),
        ("limit-consider-strands-2", 4, 4),
    };

    private static int Counts(string results)
    {
        SortedDictionary<string, int> classes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        SortedDictionary<string, int> first = new SortedDictionary<string, int>(StringComparer.Ordinal);
        SortedDictionary<string, int> second = new SortedDictionary<string, int>(StringComparer.Ordinal);
        SortedDictionary<string, int> reasons = new SortedDictionary<string, int>(StringComparer.Ordinal);
        SortedDictionary<string, int> other = new SortedDictionary<string, int>(StringComparer.Ordinal);
        static void Add(SortedDictionary<string, int> counts, string key) => counts[key] = counts.GetValueOrDefault(key) + 1;
        SortedDictionary<string, int> features = new SortedDictionary<string, int>(StringComparer.Ordinal);
        SortedDictionary<string, int> calls = new SortedDictionary<string, int>(StringComparer.Ordinal);
        SortedDictionary<string, int> reach = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (string name in ReachFloors.Select(f => f.Name))
            reach[name] = 0;
        foreach (string name in Enumerable.Range(0, 24).Select(k => "math kind-" + k.ToString("D2", CultureInfo.InvariantCulture))
                     .Concat(Enumerable.Range(0, 12).Select(k => "api call-" + k.ToString("D2", CultureInfo.InvariantCulture))))
        {
            calls[name] = 0;
        }

        int several = 0, differs = 0, deeper = 0;
        int loads = 0, loaded = 0;
        Dictionary<string, int> limits = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((string id, _, string text, string tags) in Read(results))
        {
            string kind = id[..id.IndexOf('-', StringComparison.Ordinal)];
            Add(classes, kind);
            Dictionary<string, string> fields = Fields(text);
            if (kind is "math" or "mathr" or "api")
            {
                if (fields.ContainsKey("r.throws"))
                    Add(other, kind + " that throw");
                else
                    Add(calls, (kind == "api" ? "api " : "math ") + tags);
                continue;
            }

            if (kind == "pathx")
            {
                if (fields.GetValueOrDefault("r.Alternatives.count", "0") != "0")
                    Add(reach, "path searches outside a transaction that find one");
                continue;
            }

            if (kind == "load")
            {
                loads++;
                if (!fields.ContainsKey("loaded.throws"))
                    loaded++;
                continue;
            }

            if (kind == "cell")
                continue;
            if (kind == "limit")
                limits[id] = int.Parse(fields.GetValueOrDefault("1.#taken", "0"), CultureInfo.InvariantCulture);

            if (kind == "path")
            {
                if (fields.ContainsKey("r.throws"))
                    Add(other, "path that throw");
                if (fields.GetValueOrDefault("r.Alternatives.count", "0") != "0")
                    Add(reach, "path searches that find a path");
                continue;
            }

            HashSet<string> marks = tags.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            Reach(kind, marks.Where(t => t.StartsWith(Reached, StringComparison.Ordinal)).Select(t => t[Reached.Length..]).ToHashSet(), fields, reach);

            Add(first, fields.GetValueOrDefault("1.EngineResult") ?? "throws " + fields.GetValueOrDefault("1.throws"));
            Add(second, fields.GetValueOrDefault("2.EngineResult") ?? "throws " + fields.GetValueOrDefault("2.throws"));
            foreach (string reason in fields.Where(f => f.Key.StartsWith("1.Offers[", StringComparison.Ordinal) || f.Key.StartsWith("2.Offers[", StringComparison.Ordinal))
                         .Where(f => f.Key.EndsWith("].Reason", StringComparison.Ordinal)).Select(f => f.Value).Distinct())
            {
                Add(reasons, reason);
            }

            foreach (string tag in marks.Where(t => !t.StartsWith(Reached, StringComparison.Ordinal)))
                Add(features, tag);
            if (fields.ContainsKey("1.NeedsDeeperBooks") || fields.ContainsKey("2.NeedsDeeperBooks"))
                deeper++;
            if (fields.TryGetValue("1.#taken", out string taken) && int.Parse(taken, CultureInfo.InvariantCulture) >= 2)
                several++;
            if (fields.ContainsKey("2.#differs"))
                differs++;
        }

        static void Print(string title, SortedDictionary<string, int> counts)
        {
            Console.WriteLine(title);
            foreach (KeyValuePair<string, int> pair in counts)
                Console.WriteLine($"  {pair.Key,-40} {pair.Value,8}");
        }

        Print("Calls with an answer, by kind", calls);
        Print("Cases that reach", reach);
        Print("Cases by class", classes);
        Print("Cases by the code of the first transaction", first);
        Print("Cases by the code of the second transaction", second);
        Print("Cases by removal reason", reasons);
        Print("Cases by what their inputs have", features);
        Print("Other", other);
        Console.WriteLine($"NeedsDeeperBooks in one of the two results: {deeper}");
        Console.WriteLine($"Two or more offers taken by the first transaction: {several}");
        Console.WriteLine($"Second transaction differs from itself on the first snapshot: {differs}");

        List<string> missed = new List<string>();
        foreach ((string code, int floor) in CodeFloors)
        {
            if (first.GetValueOrDefault(code) < floor)
                missed.Add($"{code}: {first.GetValueOrDefault(code)} of {floor}");
        }

        foreach (string reason in Enum.GetNames<OfferRemovalReason>())
        {
            // Taking an offer is what every class does: far more of it than of the faults.
            int floor = reason == nameof(OfferRemovalReason.Consumed) ? 8000 : 50;
            if (reasons.GetValueOrDefault(reason) < floor)
                missed.Add($"{reason}: {reasons.GetValueOrDefault(reason)} of {floor}");
        }

        foreach (string tag in new[] { "ticket", "cancel", "offer-fee-payer", "payment-fee-payer", "expired-credential", "partial-book" })
        {
            if (features.GetValueOrDefault(tag) < 50)
                missed.Add($"cases with {tag}: {features.GetValueOrDefault(tag)} of 50");
        }

        if (deeper < 50)
            missed.Add($"NeedsDeeperBooks: {deeper} of 50");
        if (several < 4000)
            missed.Add($"two or more offers in one crossing: {several} of 4000");
        if (differs < 2000)
            missed.Add($"a second transaction that differs: {differs} of 2000");

        foreach ((string name, int floor) in ReachFloors)
        {
            if (reach[name] < floor)
                missed.Add($"cases that reach {name}: {reach[name]} of {floor}");
        }

        foreach ((string name, int count) in calls)
        {
            int floor = name.StartsWith("math", StringComparison.Ordinal) ? 2500 : 500;
            if (count < floor)
                missed.Add($"{name} with an answer: {count} of {floor}");
        }

        // Of 400 loads, ten may throw.
        if (loaded < loads - loads / 40)
            missed.Add($"loads that do not throw: {loaded} of {loads}");
        Console.WriteLine($"Loads that do not throw: {loaded} of {loads}");
        foreach ((string id, int least, int most) in LimitsShown)
        {
            int taken = limits.GetValueOrDefault(id, -1);
            Console.WriteLine($"{id}: the first transaction takes {taken} offers");
            if (taken < least || taken > most)
                missed.Add($"{id}: {taken} offers taken, not {least} to {most}");
        }

        foreach (string miss in missed)
            Console.WriteLine("BELOW THE FLOOR " + miss);
        return missed.Count == 0 ? 0 : 1;
    }

    // ---- compare ----

    private sealed record Expected(string Reason, SortedDictionary<string, string[]> Fields, SortedDictionary<string, string[]> Flags);

    private static SortedDictionary<string, string[]> Differences(string before, string after)
    {
        Dictionary<string, string> old = Fields(before), now = Fields(after);
        SortedDictionary<string, string[]> differences = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
        foreach (string path in old.Keys.Union(now.Keys))
        {
            string left = old.GetValueOrDefault(path), right = now.GetValueOrDefault(path);
            if (left != right)
                differences.Add(path, new[] { left, right });
        }

        return differences;
    }

    private static SortedDictionary<string, string[]> Part(SortedDictionary<string, string[]> differences, bool flags) =>
        new SortedDictionary<string, string[]>(differences.Where(d => IsFlag(d.Key) == flags).ToDictionary(d => d.Key, d => d.Value), StringComparer.Ordinal);

    /// <summary>What an entry of the list and the difference found do not say alike.</summary>
    private static void Match(SortedDictionary<string, string[]> found, SortedDictionary<string, string[]> listed, List<string> wrong)
    {
        foreach (string path in found.Keys.Union(listed.Keys))
        {
            if (!listed.TryGetValue(path, out string[] listedValues))
                wrong.Add($"      {path}: not in the entry, {Show(found[path])}");
            else if (!found.TryGetValue(path, out string[] values))
                wrong.Add($"      {path}: in the entry, but does not differ");
            else if (!values.SequenceEqual(listedValues))
                wrong.Add($"      {path}: {Show(values)}, the entry has {Show(listedValues)}");
        }
    }

    private static string Show(string[] values) => (values[0] ?? "absent") + " -> " + (values[1] ?? "absent");

    private static int Compare(string reference, string current, string list, string actual)
    {
        Dictionary<string, Expected> expected = new Dictionary<string, Expected>(StringComparer.Ordinal);
        List<string> errors = new List<string>();
        foreach (string line in File.ReadLines(list).Where(l => l.Length != 0))
        {
            using JsonDocument entry = JsonDocument.Parse(line);
            string id = entry.RootElement.GetProperty("id").GetString();
            string reason = entry.RootElement.GetProperty("reason").GetString();
            SortedDictionary<string, string[]> Listed(string name)
            {
                SortedDictionary<string, string[]> listed = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
                if (!entry.RootElement.TryGetProperty(name, out JsonElement part))
                    return listed;
                foreach (JsonProperty field in part.EnumerateObject())
                    listed.Add(field.Name, field.Value.EnumerateArray().Select(v => v.GetString()).ToArray());
                return listed;
            }

            if (string.IsNullOrWhiteSpace(reason) || reason == "TODO")
                errors.Add($"{id}: the entry in the list has no reason");
            if (!expected.TryAdd(id, new Expected(reason, Listed("fields"), Listed("flags"))))
                errors.Add($"{id}: in the list twice");
        }

        using StreamWriter writer = actual == null ? null : new StreamWriter(actual) { NewLine = "\n" };
        int cases = 0, differing = 0, flagOnly = 0;
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        using IEnumerator<(string Id, string Hash, string Fields, string Tags)> left = Read(reference).GetEnumerator();
        using IEnumerator<(string Id, string Hash, string Fields, string Tags)> right = Read(current).GetEnumerator();
        while (true)
        {
            bool more = left.MoveNext();
            if (more != right.MoveNext())
            {
                errors.Add("the two files have different numbers of cases");
                break;
            }

            if (!more)
                break;

            cases++;
            string id = left.Current.Id;
            if (id != right.Current.Id || left.Current.Hash != right.Current.Hash)
            {
                errors.Add($"{id}: the two builds were given different inputs");
                continue;
            }

            seen.Add(id);
            bool listed = expected.TryGetValue(id, out Expected entry);
            if (left.Current.Fields == right.Current.Fields)
            {
                if (listed)
                    errors.Add($"{id}: in the list, but no longer differs");
                continue;
            }

            differing++;
            SortedDictionary<string, string[]> found = Differences(left.Current.Fields, right.Current.Fields);
            SortedDictionary<string, string[]> flags = Part(found, true);
            found = Part(found, false);
            if (found.Count == 0)
                flagOnly++;
            List<string> wrong = new List<string>();
            if (listed)
            {
                Match(found, entry.Fields, wrong);
                Match(flags, entry.Flags, wrong);
            }

            string kept = listed && wrong.Count == 0 ? entry.Reason : "TODO";
            writer?.WriteLine(JsonSerializer.Serialize(new { id, reason = kept, tags = right.Current.Tags, fields = found, flags }));
            if (!listed)
            {
                errors.Add($"{id}: differs and is not in the list, {found.Count} fields, {flags.Count} flags, inputs with {right.Current.Tags}\n" +
                    string.Join("\n", found.Concat(flags).Take(5).Select(f => $"      {f.Key}: {Show(f.Value)}")));
                continue;
            }

            if (wrong.Count != 0)
                errors.Add($"{id}: in the list, but differs otherwise, {wrong.Count} fields\n" + string.Join("\n", wrong.Take(5)));
        }

        errors.AddRange(expected.Keys.Where(id => !seen.Contains(id)).Select(id => $"{id}: in the list, but there is no such case"));
        Console.WriteLine($"Of the cases that differ, {differing - flagOnly} differ in what happens and {flagOnly} only in NeedsDeeperBooks and partly read books");
        Console.WriteLine($"{cases} cases, {differing} differ, {expected.Count} in the list of expected differences, {errors.Count} errors");
        foreach (string error in errors.Take(25))
            Console.WriteLine("ERROR " + error);
        if (errors.Count > 25)
        {
            Console.WriteLine($"... and {errors.Count - 25} more, of these classes: " + string.Join(", ",
                errors.GroupBy(e => e.Split(new[] { '-', ':' })[0]).Select(g => $"{g.Key} {g.Count()}")));
        }

        return errors.Count == 0 ? 0 : 1;
    }

    // ---- memory and time ----

    private sealed record Cell(string Name, DexSnapshot Snapshot, object Transaction);

    private static IEnumerable<Cell> Matrix()
    {
        foreach (int size in new[] { 10, 100, 1000 })
        {
            foreach (bool onePrice in new[] { true, false })
            {
                (DexSnapshot snapshot, OfferCreate whole, Payment pay, _, _) = Worlds.Sized(size, onePrice);
                string name = size.ToString(CultureInfo.InvariantCulture) + (onePrice ? "/one-price" : "/own-price");
                yield return new Cell("offer/" + name, snapshot, whole);
                yield return new Cell("payment/" + name, snapshot, pay);
            }
        }
    }

    private static DexSnapshot Fresh(DexSnapshot s) => new DexSnapshot
    {
        ParentCloseTime = s.ParentCloseTime,
        LedgerSequence = s.LedgerSequence,
        ReserveBase = s.ReserveBase,
        ReserveIncrement = s.ReserveIncrement,
        Accounts = s.Accounts,
        TrustLines = s.TrustLines,
        Offers = s.Offers,
    };

    private static DexSnapshot After(object result) =>
        result is OfferCrossingResult offer ? offer.SnapshotAfter : ((PaymentFlowResult)result).SnapshotAfter;

    /// <summary>What is measured of a cell: a call on a fresh snapshot, a warm call on the same one, and reading the snapshot left.</summary>
    private static readonly string[] Measures = { "fresh", "warm", "after" };

    /// <summary>
    /// One round over a cell: the three measures, each as <paramref name="counter"/> before and after.
    /// The snapshot is made outside the measurement. With <paramref name="collect"/> the heap is collected
    /// before the snapshot is read: a collection inside that short step would be most of its time.
    /// </summary>
    private static double[] Round(Cell cell, Func<double> counter, bool collect = false)
    {
        DexSnapshot snapshot = Fresh(cell.Snapshot);
        double a = counter();
        object result = Evaluate(snapshot, cell.Transaction, null);
        double b = counter();
        object again = Evaluate(snapshot, cell.Transaction, null);
        double warm = counter() - b;
        if (collect)
            GC.Collect();
        double c = counter();
        DexSnapshot after = After(result);
        double d = counter();
        GC.KeepAlive(again);
        GC.KeepAlive(after);
        return new[] { b - a, warm, d - c };
    }

    private static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.OrderBy(v => v).ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    private static void Alloc(string output)
    {
        using StreamWriter writer = new StreamWriter(output) { NewLine = "\n" };

        // One cell at a time: a collection that another thread causes moves this thread's count by kilobytes.
        foreach (Cell cell in Matrix())
        {
            Stopwatch first = Stopwatch.StartNew();
            object check = Evaluate(cell.Snapshot, cell.Transaction, null);
            first.Stop();
            string code = check is OfferCrossingResult o ? o.EngineResult : ((PaymentFlowResult)check).EngineResult;
            if (code != "tesSUCCESS")
                throw new InvalidOperationException($"{cell.Name} measures nothing: {code}");

            // A call that takes a large book whole runs for seconds. Its allocation does not vary
            // from call to call, so it is not repeated 301 times.
            // Above a second the call just made is warm-up enough.
            (int warm, int measured) = first.Elapsed.TotalMilliseconds > 1000 ? (0, 1)
                : first.Elapsed.TotalMilliseconds > 20 ? (1, 3)
                : (200, 101);
            for (int i = 0; i < warm; i++)
                Round(cell, static () => GC.GetAllocatedBytesForCurrentThread());

            double[][] samples = new double[measured][];
            for (int i = 0; i < measured; i++)
                samples[i] = Round(cell, static () => GC.GetAllocatedBytesForCurrentThread());

            for (int m = 0; m < Measures.Length; m++)
                writer.WriteLine($"allocated\t{cell.Name}/{Measures[m]}\t{Median(samples.Select(s => s[m])).ToString("F0", CultureInfo.InvariantCulture)}");

            Console.WriteLine($"{cell.Name}: {first.Elapsed.TotalMilliseconds:F0} ms a call, {measured} measured");
        }

        foreach (int size in new[] { 10, 100, 1000 })
        {
            foreach (bool onePrice in new[] { true, false })
            {
                (DexSnapshot snapshot, _, _, OfferCreate little, Payment littlePay) = Worlds.Sized(size, onePrice);
                foreach ((string kind, object transaction) in new (string, object)[] { ("offer", little), ("payment", littlePay) })
                {
                    Retain(snapshot, transaction);
                    long[] samples = { Retain(snapshot, transaction), Retain(snapshot, transaction), Retain(snapshot, transaction) };
                    Array.Sort(samples);
                    writer.WriteLine($"retained\t{kind}/{size}{(onePrice ? "/one-price" : "/own-price")}\t{samples[1].ToString(CultureInfo.InvariantCulture)}");
                }
            }
        }
    }

    /// <summary>The managed heap that 100 snapshots, each left by a transaction on the one before, hold.</summary>
    private static long Retain(DexSnapshot snapshot, object transaction)
    {
        // A copy of its own, indexed before the measurement starts.
        DexSnapshot start = Fresh(snapshot);
        Evaluate(start, transaction, null);
        DexSnapshot[] kept = new DexSnapshot[100];
        long before = Heap();
        DexSnapshot last = start;
        for (int i = 0; i < kept.Length; i++)
        {
            last = After(Evaluate(last, transaction, null));
            kept[i] = last;
        }

        long held = Heap() - before;
        if (ReferenceEquals(kept[0], start))
            throw new InvalidOperationException("The transaction measures nothing: it is not applied.");
        GC.KeepAlive(kept);
        GC.KeepAlive(start);
        return held;
    }

    private static long Heap()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        return GC.GetTotalMemory(forceFullCollection: true);
    }

    private static Dictionary<string, double> Table(string path) => File.ReadLines(path)
        .Select(line => line.Split('\t'))
        .ToDictionary(parts => parts[0] + " " + parts[1], parts => double.Parse(parts[2], CultureInfo.InvariantCulture), StringComparer.Ordinal);

    private static int AllocLimits(string reference, string current)
    {
        Dictionary<string, double> old = Table(reference), now = Table(current);
        int over = 0;
        Console.WriteLine($"{"bytes",-45} {"reference",12} {"new",12} {"more",10}");
        foreach ((string name, double value) in old)
        {
            // "allocated offer/1000/own-price/fresh": 1 KiB, and 16 bytes for each offer of the cell, which
            // is what one new field in an object made for each offer taken may cost.
            double limit = name.StartsWith("retained", StringComparison.Ordinal)
                ? 25_600
                : 1_024 + 16 * int.Parse(name.Split('/')[1], CultureInfo.InvariantCulture);
            double more = now[name] - value;
            Console.WriteLine($"{name,-45} {value,12:F0} {now[name],12:F0} {more,10:F0}{(more > limit ? "  OVER THE LIMIT" : "")}");
            if (more > limit)
                over++;
        }

        return over == 0 ? 0 : 1;
    }

    /// <summary>The rounds of a call that takes a second or more: those of the books of 1,000 offers.</summary>
    private const int SlowRounds = 3;

    private static void Bench(string output, int round, string[] only)
    {
        using StreamWriter writer = new StreamWriter(output) { NewLine = "\n" };
        Func<double> microseconds = static () => Stopwatch.GetTimestamp() * 1e6 / Stopwatch.Frequency;
        foreach (Cell cell in Matrix())
        {
            bool slow = cell.Name.Contains("/1000/", StringComparison.Ordinal);
            if ((slow && round > SlowRounds) || (only != null && !only.Contains(cell.Name)))
                continue;

            // Every cell is warmed by one result and one reading of its snapshot, or several where they
            // cost little: the first read of a large result in a process is several times a later one,
            // and says more about the heap the calls before it left than about the engine.
            for (int i = 0; i < (slow ? 1 : 6); i++)
                Round(cell, microseconds, collect: true);

            List<double[]> samples = new List<double[]>();
            GC.Collect();
            Stopwatch total = Stopwatch.StartNew();
            while (samples.Count < (slow ? 1 : 15) || (!slow && total.ElapsedMilliseconds < 150 && samples.Count < 2000))
                samples.Add(Round(cell, microseconds, collect: true));

            for (int m = 0; m < Measures.Length; m++)
                writer.WriteLine($"time\t{cell.Name}/{Measures[m]}\t{Median(samples.Select(s => s[m])).ToString("F3", CultureInfo.InvariantCulture)}");
        }
    }

    /// <summary>
    /// A cell is over when the new build is slower than the mean of the two reference runs by more than
    /// the larger of 5 %, 15 % for reading a snapshot, which takes less than a millisecond, and twice
    /// the distance between the two reference runs.
    /// </summary>
    /// <param name="first">The times of the reference, a file for each round.</param>
    /// <param name="current">Those of the new build.</param>
    /// <param name="again">Those of the reference once more.</param>
    /// <param name="over">Where the cells that are over go, one a line.</param>
    /// <param name="before">The cells over at the measurement before: only those fail now. Null fails none.</param>
    private static int TimeLimits(string[] first, string[] current, string[] again, string over, string before)
    {
        // A slow cell is in the files of the first rounds only.
        static Dictionary<string, double> Medians(string[] files) => files.SelectMany(Table)
            .GroupBy(entry => entry.Key, entry => entry.Value)
            .ToDictionary(group => group.Key, group => Median(group), StringComparer.Ordinal);

        Dictionary<string, double> a = Medians(first), b = Medians(current), c = Medians(again);
        List<string> slower = new List<string>();
        Console.WriteLine($"{"microseconds",-45} {"reference",10} {"again",10} {"new",10} {"limit",10}");
        foreach ((string name, double value) in a)
        {
            double reference = (value + c[name]) / 2;
            double share = name.EndsWith("/after", StringComparison.Ordinal) ? 0.15 : 0.05;
            double limit = Math.Max(reference * share, 2 * Math.Abs(value - c[name]));
            bool isOver = b[name] - reference > limit;
            Console.WriteLine($"{name,-45} {value,10:F1} {c[name],10:F1} {b[name],10:F1} {limit,10:F1}{(isOver ? "  SLOWER" : "")}");
            if (isOver)
                slower.Add(name["time ".Length..]);
        }

        if (before == null)
        {
            File.WriteAllLines(over, slower);
            Console.WriteLine($"{slower.Count} cells over the limit");
            return 0;
        }

        string[] twice = File.ReadAllLines(before).Intersect(slower).ToArray();
        File.WriteAllLines(over, twice);
        Console.WriteLine($"{twice.Length} cells over the limit at both measurements{(twice.Length == 0 ? "" : ": " + string.Join(", ", twice))}");
        return twice.Length == 0 ? 0 : 1;
    }
}
