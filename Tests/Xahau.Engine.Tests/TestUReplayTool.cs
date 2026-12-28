using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Utils;

using XahauReplayTool;

using static Xahau.Engine.Tests.TraceWorld;

namespace Xahau.Engine.Tests;

/// <summary><c>Tools/XahauReplay</c>: what it leaves out, what it chooses, what it reports and what it asks.</summary>
[TestClass]
public class TestUReplayTool
{
    private const string Sender = Taker;
    private const string Receiver = Other;

    private string _folder;

    [TestInitialize]
    public void Setup() => _folder = Directory.CreateTempSubdirectory("replay-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_folder, true);

    // ----- touched before -----

    private static readonly string Held = new('1', 64);
    private static readonly string Absent = new('2', 64);

    private static Holdings Market()
    {
        Holdings holdings = new();
        holdings.Note(Entry(Held), new JsonObject { ["index"] = Held, ["node"] = new JsonObject() });
        holdings.Note(Entry(Absent), new JsonObject { ["error"] = "entryNotFound" });
        holdings.Note(
            new BookOffersRequest { TakerPays = QuoteWorld.UsdIssue, TakerGets = XahauIssue.Native },
            new JsonObject { ["offers"] = new JsonArray() });
        return holdings;
    }

    private static LedgerEntryRequest Entry(string id) => new() { Selector = XahauLedgerEntrySelector.Index(id) };

    private static string Base
        => LedgerIds.BookBase(QuoteWorld.UsdIssue.Currency, QuoteWorld.UsdIssue.Issuer, XahauIssue.Native.Currency, null);

    private static XahauTransactionResponse Earlier(uint index, JsonObject node, string kind = "ModifiedNode")
        => Read(new JsonObject
        {
            ["TransactionType"] = "Payment",
            ["hash"] = new string('E', 64),
            ["meta"] = new JsonObject
            {
                ["TransactionIndex"] = index,
                ["TransactionResult"] = "tesSUCCESS",
                ["AffectedNodes"] = new JsonArray(new JsonObject { [kind] = node }),
            },
        });

    private static XahauTransactionResponse Read(JsonObject json)
        => JsonSerializer.Deserialize<XahauTransactionResponse>(json.ToJsonString(), XahauJsonOptions.Default);

    private static JsonObject Node(string type, string index, JsonObject fields = null, string part = "FinalFields")
    {
        JsonObject node = new() { ["LedgerEntryType"] = type, ["LedgerIndex"] = index };
        if (fields is not null)
            node[part] = fields;
        return node;
    }

    [TestMethod]
    public void TestUALineThatAnEarlierTransactionChangedIsTouched()
        => Assert.IsNotNull(Market().TouchedBy(new[] { Earlier(0, Node("RippleState", Held)) }, 1));

    [TestMethod]
    public void TestUAPageOfABookIsTouched()
    {
        // A later page of a directory: its own id says nothing about the book, its root does.
        JsonObject page = Node("DirectoryNode", new string('3', 64), new JsonObject { ["RootIndex"] = Base + new string('5', 16) });
        Assert.IsNotNull(Market().TouchedBy(new[] { Earlier(0, page) }, 1));
    }

    [TestMethod]
    public void TestUAnOfferPlacedInABookIsTouched()
    {
        JsonObject made = Node(
            "Offer", new string('3', 64), new JsonObject { ["BookDirectory"] = Base + new string('5', 16) }, "NewFields");
        Assert.IsNotNull(Market().TouchedBy(new[] { Earlier(0, made, "CreatedNode") }, 1));
    }

    [TestMethod]
    public void TestUANewLineWhereOneWasProvenAbsentIsTouched()
        => Assert.IsNotNull(Market().TouchedBy(new[] { Earlier(0, Node("RippleState", Absent), "CreatedNode") }, 1));

    [TestMethod]
    public void TestUWhatTheMarketDoesNotHoldIsNotTouched()
    {
        JsonObject other = Node(
            "Offer", new string('3', 64), new JsonObject { ["BookDirectory"] = new string('4', 64) }, "NewFields");
        Assert.IsNull(Market().TouchedBy(new[] { Earlier(0, other, "CreatedNode") }, 1));
    }

    [TestMethod]
    public void TestUATransactionIsNotTouchedByItselfOrByALaterOne()
    {
        XahauTransactionResponse[] ledger = { Earlier(1, Node("RippleState", Held)), Earlier(2, Node("RippleState", Held)) };
        Assert.IsNull(Market().TouchedBy(ledger, 1));
    }

    [TestMethod]
    public void TestUNothingComesBeforeTheFirstTransactionOfALedger()
    {
        // Neither itself nor a later one counts.
        XahauTransactionResponse[] ledger = { Earlier(0, Node("RippleState", Held)), Earlier(2, Node("RippleState", Held)) };
        Assert.IsNull(Market().TouchedBy(ledger, 0));
    }

    // ----- a node that answers from memory -----

    private sealed class FakeNode : INode
    {
        internal Dictionary<string, JsonObject> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal Dictionary<uint, List<JsonObject>> Ledgers { get; } = new();

        internal List<JsonObject> Asked { get; } = new();

        internal Func<JsonObject, bool> Fails { get; set; } = _ => false;

        internal static string HashOf(uint index) => index.ToString("X64", CultureInfo.InvariantCulture);

        public Task<JsonObject> AskAsync(JsonObject request, CancellationToken token)
        {
            Asked.Add((JsonObject)request.DeepClone());
            if (Fails(request))
                throw new OperationCanceledException("stopped by the test");

            if (request["command"]!.GetValue<string>() == "account_tx")
            {
                // A marker on every page: there is always one more.
                return Task.FromResult(new JsonObject
                {
                    ["account"] = request["account"]!.GetValue<string>(),
                    ["transactions"] = new JsonArray(),
                    ["marker"] = new JsonObject { ["page"] = Asked.Count },
                    ["status"] = "success",
                });
            }
            uint index = request["ledger_hash"] is { } hash
                ? uint.Parse(hash.GetValue<string>(), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                : request["ledger_index"] is JsonValue given && given.TryGetValue(out uint number) ? number : 100;
            JsonObject answer = new()
            {
                ["ledger_hash"] = HashOf(index),
                ["ledger_index"] = index,
                ["validated"] = true,
                ["status"] = "success",
            };
            switch (request["command"]!.GetValue<string>())
            {
                case "ledger":
                    JsonObject header = new()
                    {
                        ["ledger_index"] = index,
                        ["ledger_hash"] = HashOf(index),
                        ["parent_hash"] = HashOf(index - 1),
                        ["close_time"] = 800_000_000,
                    };
                    if (request["transactions"] is not null)
                    {
                        header["transactions"] = new JsonArray(
                            Ledgers.GetValueOrDefault(index, new()).Select(one => (JsonNode)one.DeepClone()).ToArray());
                    }
                    answer["ledger"] = header;
                    break;
                case "ledger_entry":
                    string id = request["index"]!.GetValue<string>();
                    if (Entries.TryGetValue(id, out JsonObject entry))
                    {
                        answer["index"] = id;
                        answer["node"] = entry.DeepClone();
                    }
                    else
                    {
                        answer["status"] = "error";
                        answer["error"] = "entryNotFound";
                        answer["request"] = request.DeepClone();
                    }
                    break;
                case "book_offers":
                    answer["offers"] = new JsonArray();
                    break;
                case "ledger_data":
                    answer["state"] = new JsonArray();
                    break;
                default:
                    throw new NotSupportedException(request.ToJsonString());
            }
            return Task.FromResult(answer);
        }
    }

    /// <summary>Two accounts with XAH, and the amendments of mainnet.</summary>
    private static FakeNode World(params string[] also)
    {
        ScriptedLedger ledger = QuoteWorld.Ledger();
        ledger.Account(Sender);
        ledger.Account(Receiver);
        FakeNode node = new();
        foreach (string id in new[] { LedgerIds.AccountRoot(Sender), LedgerIds.AccountRoot(Receiver) })
            node.Entries[id] = (JsonObject)ledger.Entry(id).DeepClone();
        node.Entries[LedgerIds.Amendments()] = new JsonObject
        {
            ["LedgerEntryType"] = "Amendments",
            ["index"] = LedgerIds.Amendments(),
            ["Amendments"] = new JsonArray(ledger.Enabled.Concat(also).Select(id => (JsonNode)JsonValue.Create(id)).ToArray()),
        };
        node.Entries[LedgerIds.FeeSettings()] = new JsonObject
        {
            ["LedgerEntryType"] = "FeeSettings",
            ["index"] = LedgerIds.FeeSettings(),
            ["BaseFeeDrops"] = "10",
            ["ReserveBaseDrops"] = "1000000",
            ["ReserveIncrementDrops"] = "200000",
        };
        return node;
    }

    private static JsonObject Root(string account, long before, long after, bool isSender)
    {
        JsonObject final = new()
        {
            ["Account"] = account,
            ["Balance"] = after.ToString(CultureInfo.InvariantCulture),
            ["OwnerCount"] = 1,
            ["Sequence"] = isSender ? 6 : 5,
        };
        JsonObject previous = new() { ["Balance"] = before.ToString(CultureInfo.InvariantCulture) };
        if (isSender)
            previous["Sequence"] = 5;
        return new JsonObject
        {
            ["ModifiedNode"] = new JsonObject
            {
                ["LedgerEntryType"] = "AccountRoot",
                ["LedgerIndex"] = LedgerIds.AccountRoot(account),
                ["FinalFields"] = final,
                ["PreviousFields"] = previous,
            },
        };
    }

    /// <summary>A payment of 1000 drops as a ledger lists it, with what the node recorded.</summary>
    private static JsonObject Payment(char hash, uint ledger, uint index = 0)
        => new()
        {
            ["hash"] = new string(hash, 64),
            ["ledger_index"] = ledger,
            ["validated"] = true,
            ["tx_json"] = new JsonObject
            {
                ["TransactionType"] = "Payment",
                ["Account"] = Sender,
                ["Destination"] = Receiver,
                ["DeliverMax"] = "1000",
                ["Fee"] = "10",
                ["Flags"] = 0,
                ["Sequence"] = 5,
                ["NetworkID"] = 21337,
                ["SigningPubKey"] = "AB",
                ["TxnSignature"] = "CD",
            },
            ["meta"] = new JsonObject
            {
                ["TransactionIndex"] = index,
                ["TransactionResult"] = "tesSUCCESS",
                ["delivered_amount"] = "1000",
                ["AffectedNodes"] = new JsonArray(
                    Root(Sender, 100_000_000, 99_998_990, true), Root(Receiver, 100_000_000, 100_001_000, false)),
            },
        };

    private static ReplayPlan Plan(params (char Hash, uint Ledger)[] cases)
        => new(1, cases.Select(one => new PlanCase(new string(one.Hash, 64), one.Ledger, Sender, Array.Empty<string>())).ToList());

    private string Report => Path.Combine(_folder, "report.md");

    private async Task<IReadOnlyList<Outcome>> RunAsync(FakeNode node, ReplayPlan plan, string store = "store")
    {
        await Replay.RunAsync(new AnswerStore(Path.Combine(_folder, store), node), plan, Report, CancellationToken.None);
        return Replay.Outcomes(Report);
    }

    private static FakeNode With(params JsonObject[] transactions)
    {
        FakeNode node = World();
        foreach (JsonObject one in transactions)
        {
            uint ledger = one["ledger_index"]!.GetValue<uint>();
            if (!node.Ledgers.TryGetValue(ledger, out List<JsonObject> list))
                node.Ledgers[ledger] = list = new();
            list.Add(one);
        }
        return node;
    }

    // ----- the run -----

    [TestMethod]
    public async Task TestUAnEqualTransactionIsEqual()
    {
        Outcome one = (await RunAsync(With(Payment('A', 100)), Plan(('A', 100)))).Single();

        Assert.AreEqual(Kinds.Equal, one.Kind, $"{one.Reason} {one.Detail} {string.Join(';', one.Differences)}");
        Assert.AreEqual("tesSUCCESS", one.Code);
        Assert.IsTrue(one.Requests > 0);
    }

    [TestMethod]
    public async Task TestUAChangedDigitALineAndAnOfferThatOnlyOneSideHasAreReported()
    {
        JsonObject changed = Payment('A', 100);
        JsonArray nodes = changed["meta"]!["AffectedNodes"]!.AsArray();
        nodes[0]!["ModifiedNode"]!["FinalFields"]!["Balance"] = "99998991";
        nodes.RemoveAt(1);
        nodes.Add(new JsonObject
        {
            ["ModifiedNode"] = new JsonObject
            {
                ["LedgerEntryType"] = "RippleState",
                ["LedgerIndex"] = new string('7', 64),
                ["FinalFields"] = new JsonObject
                {
                    ["Balance"] = new JsonObject { ["currency"] = "USD", ["issuer"] = "rrrrrrrrrrrrrrrrrrrrBZbvji", ["value"] = "2" },
                    ["LowLimit"] = new JsonObject { ["currency"] = "USD", ["issuer"] = Sender, ["value"] = "10" },
                    ["HighLimit"] = new JsonObject { ["currency"] = "USD", ["issuer"] = Receiver, ["value"] = "0" },
                },
                ["PreviousFields"] = new JsonObject
                {
                    ["Balance"] = new JsonObject { ["currency"] = "USD", ["issuer"] = "rrrrrrrrrrrrrrrrrrrrBZbvji", ["value"] = "1" },
                },
            },
        });
        nodes.Add(new JsonObject
        {
            ["DeletedNode"] = new JsonObject
            {
                ["LedgerEntryType"] = "Offer",
                ["LedgerIndex"] = new string('8', 64),
                ["FinalFields"] = new JsonObject { ["Account"] = Sender, ["TakerPays"] = "1", ["TakerGets"] = "1" },
            },
        });

        Outcome one = (await RunAsync(With(changed), Plan(('A', 100)))).Single();

        Assert.AreEqual(Kinds.Differs, one.Kind);
        string differences = string.Join('\n', one.Differences);
        StringAssert.Contains(differences, "Balance: quote 9999899e1, ledger 99998991", differences);
        StringAssert.Contains(differences, "only the quote changes it");
        StringAssert.Contains(differences, "line ");
        StringAssert.Contains(differences, "offer " + new string('8', 64) + ": only the ledger changes it");
    }

    [TestMethod]
    public async Task TestUThePredictionStandsBeforeTheMetadataIsRead()
    {
        // Metadata that the comparison cannot read: the prediction is in the report all the same.
        JsonObject broken = Payment('A', 100);
        broken["meta"]!["AffectedNodes"]![0]!["ModifiedNode"]!["FinalFields"]!.AsObject().Remove("Account");

        Outcome one = (await RunAsync(With(broken), Plan(('A', 100)))).Single();

        Assert.AreEqual(Kinds.Failed, one.Kind);
        StringAssert.Contains(File.ReadAllText(Report), "predicted: {");
    }

    [TestMethod]
    public async Task TestUEachReasonToLeaveOutHasItsName()
    {
        JsonObject emitted = Payment('A', 100);
        emitted["tx_json"]!["EmitDetails"] = new JsonObject
        {
            ["EmitGeneration"] = 1,
            ["EmitBurden"] = "1",
            ["EmitParentTxnID"] = new string('1', 64),
            ["EmitNonce"] = new string('2', 64),
            ["EmitHookHash"] = new string('3', 64),
        };
        JsonObject unknown = Payment('B', 101);
        unknown["tx_json"]!["NoSuchField"] = 1;
        JsonObject refused = Payment('C', 102);
        refused["tx_json"]!["AccountTxnID"] = new string('9', 64);
        JsonObject second = Payment('D', 103, index: 1);
        JsonObject first = Payment('E', 103);
        FakeNode node = With(emitted, unknown, refused, first, second);

        IReadOnlyList<Outcome> outcomes = await RunAsync(node, Plan(('A', 100), ('B', 101), ('C', 102), ('D', 103)));

        CollectionAssert.AreEqual(
            new[] { Reasons.Emitted, Reasons.Fields, Reasons.Fields, Reasons.Touched },
            outcomes.Select(one => one.Reason).ToArray());
        Assert.IsTrue(outcomes.All(one => one.Kind == Kinds.LeftOut));
    }

    [TestMethod]
    public async Task TestUALedgerWithAnAmendmentThatIsRefusedIsLeftOut()
    {
        FakeNode node = World(AmendmentClasses.Named("AMM").Id);
        node.Ledgers[100] = new() { Payment('A', 100) };

        Outcome one = (await RunAsync(node, Plan(('A', 100)))).Single();

        Assert.AreEqual(Reasons.Rules, one.Reason);
    }

    [TestMethod]
    public async Task TestUAnAccountHasAtMostItsShareOfTheRun()
    {
        // 40 cases: 5 % of them are two.
        (char, uint)[] cases = Enumerable.Range(0, 3).Select(i => ((char)('A' + i), (uint)(100 + i))).ToArray();
        ReplayPlan plan = Plan(cases.Concat(Enumerable.Range(0, 37).Select(i => ('F', (uint)(200 + i)))).ToArray());
        FakeNode node = With(Payment('A', 100), Payment('B', 101), Payment('C', 102));

        IReadOnlyList<Outcome> outcomes = await RunAsync(node, new ReplayPlan(1, plan.Cases.Take(3).ToList()) with { });
        Assert.AreEqual(Reasons.Cap, outcomes[1].Reason, "3 cases: one is the share");

        File.Delete(Report);
        outcomes = await RunAsync(node, plan);
        Assert.AreEqual(Kinds.Equal, outcomes[1].Kind);
        Assert.AreEqual(Reasons.Cap, outcomes[2].Reason);
    }

    [TestMethod]
    public async Task TestUARunThatWasStoppedGoesOnWithoutRepeating()
    {
        FakeNode node = With(Payment('A', 100), Payment('B', 101));
        node.Fails = request => request["ledger_index"]?.ToJsonString() == "101";
        ReplayPlan plan = new(1, Plan(('A', 100), ('B', 101)).Cases.Concat(
            Enumerable.Range(0, 38).Select(i => new PlanCase(new string('F', 64), (uint)(300 + i), Sender, Array.Empty<string>())))
            .Take(2).ToList());
        plan = new ReplayPlan(1, plan.Cases);
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => RunAsync(node, plan));
        int asked = node.Asked.Count;

        node.Fails = _ => false;
        IReadOnlyList<Outcome> outcomes = await RunAsync(node, plan);

        Assert.AreEqual(2, outcomes.Count);
        Assert.AreEqual(1, File.ReadAllLines(Report).Count(line => line.StartsWith("- case `AAAA", StringComparison.Ordinal)));
        Assert.IsFalse(
            node.Asked.Skip(asked).Any(request => request["ledger_index"]?.ToJsonString() == "100"), "the first was asked again");
    }

    [TestMethod]
    public async Task TestUABookIsReadToTwentyOffersOrToTheDepthThatIsGiven()
    {
        JsonObject offer = Payment('A', 100);
        offer["tx_json"] = new JsonObject
        {
            ["TransactionType"] = "OfferCreate",
            ["Account"] = Sender,
            ["TakerPays"] = ScriptedLedger.Json(QuoteWorld.InUsd("1")),
            ["TakerGets"] = "1000000",
            ["Fee"] = "10",
            ["Sequence"] = 5,
            ["NetworkID"] = 21337,
        };
        List<string> depths = new();
        foreach (int depth in new[] { Replay.BookDepth, 50 })
        {
            FakeNode node = With((JsonObject)offer.DeepClone());
            File.Delete(Report);
            await Replay.RunAsync(
                new AnswerStore(Path.Combine(_folder, $"store-{depth}"), node), Plan(('A', 100)), Report,
                CancellationToken.None, depth);
            depths.Add(node.Asked.First(request => request["command"]!.GetValue<string>() == "book_offers")["limit"]!.ToJsonString());
        }

        CollectionAssert.AreEqual(new[] { "20", "50" }, depths);
    }

    // ----- the store -----

    [TestMethod]
    public async Task TestUTheStoreNeverAsksTwice()
    {
        FakeNode node = World();
        string folder = Path.Combine(_folder, "store");
        JsonObject Request(string index) => new()
        {
            ["command"] = "ledger_entry",
            ["ledger_hash"] = FakeNode.HashOf(99),
            ["index"] = index,
        };

        AnswerStore store = new(folder, node);
        foreach (string id in new[] { LedgerIds.Amendments(), Absent, LedgerIds.Amendments(), Absent })
            await store.AskAsync("ledger-99", Request(id), CancellationToken.None);
        store.Flush();
        AnswerStore again = new(folder, node);
        JsonObject answer = await again.AskAsync("ledger-99", Request(Absent), CancellationToken.None);
        await again.AskAsync("ledger-99", Request(LedgerIds.Amendments()), CancellationToken.None);

        Assert.AreEqual(2, node.Asked.Count);
        Assert.AreEqual("entryNotFound", answer["error"]!.GetValue<string>());
    }

    // ----- the plan -----

    [TestMethod]
    public async Task TestUTheSameSeedAndStoreGiveTheSamePlan()
    {
        FakeNode node = World();
        AnswerStore store = new(Path.Combine(_folder, "store"), node);
        List<JsonObject> history = Enumerable.Range(0, 30).Select(i =>
        {
            JsonObject one = Payment('A', (uint)(1000 + i));
            one["hash"] = i.ToString("X64", CultureInfo.InvariantCulture);
            one["tx_json"]!["Account"] = $"account {i}";
            one["meta"]!["TransactionResult"] = "tecPATH_DRY";
            one["tx_json"]!["SendMax"] = "1000";
            return one;
        }).ToList();
        store.Keep("history-x", new JsonObject { ["command"] = "account_tx" }, new JsonObject
        {
            ["transactions"] = new JsonArray(history.Select(one => (JsonNode)one).ToArray()),
        });
        store.Flush();

        IReadOnlyList<PlanCase> candidates = Pick.Candidates(new AnswerStore(Path.Combine(_folder, "store"), null));
        string first = Pick.Choose(candidates, 10, 7).ToJson();

        Assert.AreEqual(30, candidates.Count);
        Assert.AreEqual(10, Pick.Choose(candidates, 10, 7).Cases.Count);
        Assert.AreEqual(first, Pick.Choose(candidates.Reverse().ToList(), 10, 7).ToJson());
        Assert.AreNotEqual(first, Pick.Choose(candidates, 10, 8).ToJson());
    }

    [TestMethod]
    public void TestUNoAccountHasMoreThanItsShareOfAPlan()
    {
        List<PlanCase> candidates = Enumerable.Range(0, 100)
            .Select(i => new PlanCase($"{i:X64}", 100, i % 4 == 0 ? Receiver : Sender, new[] { "placed only" }))
            .ToList();

        ReplayPlan plan = Pick.Choose(candidates, 40, 7);

        // 5 % of 40.
        Assert.AreEqual(2, plan.Cases.Count(one => one.Account == Sender));
        Assert.AreEqual(2, plan.Cases.Count(one => one.Account == Receiver));
    }

    [TestMethod]
    public void TestUExactlyTheHashesThatAreGiven()
    {
        ReplayPlan plan = Pick.Exactly(
            new[] { new PlanCase(new string('A', 64), 100, Sender, new[] { "placed only" }) },
            new[] { "# from a file", new string('A', 64), "", $"{new string('B', 64)} 200" });

        CollectionAssert.AreEqual(new[] { 100u, 200u }, plan.Cases.Select(one => one.Ledger).ToArray());
        Assert.AreEqual(Sender, plan.Cases[0].Account);
    }

    // ----- the sample -----

    [TestMethod]
    public async Task TestUASampleRunsWithoutANode()
    {
        JsonObject other = Payment('B', 100, index: 1);
        other["tx_json"]!["Account"] = Receiver;
        FakeNode node = With(Payment('A', 100), other);
        AnswerStore store = new(Path.Combine(_folder, "store"), node);
        ReplayPlan plan = Plan(('A', 100));
        await Replay.RunAsync(store, plan, Report, CancellationToken.None);
        string sample = Path.Combine(_folder, "sample");

        await Replay.SampleAsync(store, plan, sample, CancellationToken.None);
        string report = Path.Combine(_folder, "sample.md");
        await Replay.RunAsync(new AnswerStore(sample, null), plan, report, CancellationToken.None);

        Assert.AreEqual(Kinds.Equal, Replay.Outcomes(report).Single().Kind);
        // Of the ledger only the transaction of the case is kept.
        Assert.AreEqual(
            1, new AnswerStore(sample, null).Read("ledger-100").Single().Answer["ledger"]!["transactions"]!.AsArray().Count);
    }

    // ----- the quality of placed offers -----

    [TestMethod]
    public async Task TestUTheQualityOfAPlacedOfferIsHeldAgainstItsDirectory()
    {
        FakeNode node = World();
        ScriptedLedger ledger = QuoteWorld.Ledger();
        ledger.Account(Gateway);
        node.Entries[LedgerIds.AccountRoot(Gateway)] = (JsonObject)ledger.Entry(LedgerIds.AccountRoot(Gateway)).DeepClone();
        // 1 USD for 1,000,000 drops: the ledger orders it by 10^-6.
        const string Quality = "5006F05B59D3B200";
        const string Right = "4F038D7EA4C68000";
        AnswerStore store = new(Path.Combine(_folder, "store"), node);
        store.Keep("history-x", new JsonObject { ["command"] = "account_tx" }, new JsonObject
        {
            ["transactions"] = new JsonArray(Placed('A', Right), Placed('B', Quality)),
        });

        (int compared, IReadOnlyList<string> different) = await Replay.QualityAsync(store, 10, CancellationToken.None);

        Assert.AreEqual(2, compared);
        Assert.AreEqual(1, different.Count, string.Join(';', different));
        StringAssert.Contains(different[0], new string('B', 64));
    }

    private static JsonObject Placed(char hash, string quality) => new()
    {
        ["hash"] = new string(hash, 64),
        ["ledger_index"] = 100,
        ["validated"] = true,
        ["tx_json"] = new JsonObject
        {
            ["TransactionType"] = "OfferCreate",
            ["Account"] = Sender,
            ["TakerPays"] = ScriptedLedger.Json(QuoteWorld.InUsd("1")),
            ["TakerGets"] = "1000000",
            ["Fee"] = "10",
            ["Sequence"] = 5,
            ["NetworkID"] = 21337,
        },
        ["meta"] = new JsonObject
        {
            ["TransactionIndex"] = 0,
            ["TransactionResult"] = "tesSUCCESS",
            ["AffectedNodes"] = new JsonArray(new JsonObject
            {
                ["CreatedNode"] = new JsonObject
                {
                    ["LedgerEntryType"] = "Offer",
                    ["LedgerIndex"] = new string('5', 64),
                    ["NewFields"] = new JsonObject { ["BookDirectory"] = new string('0', 48) + quality },
                },
            }),
        },
    };

    // ----- the crawl -----

    [TestMethod]
    public async Task TestUTheCrawlReadsThreePagesOfAnAccountAndNothingTwice()
    {
        FakeNode node = World();
        AnswerStore store = new(Path.Combine(_folder, "store"), node);

        await Crawl.RunAsync(store, 90, new[] { Sender }, 10, _ => { }, CancellationToken.None);
        int asked = node.Asked.Count;
        await Crawl.RunAsync(
            new AnswerStore(Path.Combine(_folder, "store"), node), 90, new[] { Sender }, 10, _ => { }, CancellationToken.None);

        Assert.AreEqual(3, node.Asked.Count(request => request["command"]!.GetValue<string>() == "account_tx"));
        Assert.AreEqual(asked, node.Asked.Count);
    }

    // ----- the pace -----

    private sealed class Server(Func<int, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        internal int Requests { get; private set; }

        internal List<string> Agents { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Agents.Add(request.Headers.UserAgent.ToString());
            (HttpStatusCode status, string body) = answer(Requests++);
            await Task.Yield();
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private const string Busy = """{"result":{"error":"slowDown","status":"error"}}""";
    private const string Fine = """{"result":{"status":"success"}}""";

    [TestMethod]
    public async Task TestUTheNodeIsAskedAtMostFiveTimesASecondAndHalfAsOftenAfterARefusal()
    {
        List<TimeSpan> waits = new();
        using Server server = new(i => (HttpStatusCode.OK, i == 1 ? Busy : Fine));
        using HttpClient http = new(server);
        HttpNode node = new(http, new Uri("http://node.invalid"), (wait, _) =>
        {
            waits.Add(wait);
            return Task.CompletedTask;
        });
        Assert.AreEqual(TimeSpan.FromMilliseconds(200), node.Interval);

        await node.AskAsync(new JsonObject { ["command"] = "ledger" }, CancellationToken.None);
        await node.AskAsync(new JsonObject { ["command"] = "ledger" }, CancellationToken.None);

        Assert.AreEqual(TimeSpan.FromMilliseconds(400), node.Interval);
        Assert.AreEqual(3, server.Requests);
        Assert.IsTrue(waits.Count >= 2);
        Assert.IsTrue(server.Agents.All(agent => agent == "ledger-replay-tool"));
    }

    [TestMethod]
    public async Task TestUAfterEightRefusalsTheRunStops()
    {
        using Server server = new(_ => (HttpStatusCode.ServiceUnavailable, "busy"));
        using HttpClient http = new(server);
        HttpNode node = new(http, new Uri("http://node.invalid"), (_, _) => Task.CompletedTask);

        await Assert.ThrowsExactlyAsync<NodeRefusedException>(
            () => node.AskAsync(new JsonObject { ["command"] = "ledger" }, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<NodeRefusedException>(
            () => node.AskAsync(new JsonObject { ["command"] = "ledger" }, CancellationToken.None));

        Assert.AreEqual(8, server.Requests);
    }

    // ----- what of a transaction is quoted -----

    [TestMethod]
    public void TestUTheTransactionThatIsQuotedHasEveryFieldOfTheOneOfTheLedger()
    {
        JsonObject transaction = Payment('A', 100);

        Payment record = (Payment)Replay.Subject(Read(transaction), out string why);

        Assert.IsNull(why);
        Assert.AreEqual("1000", record.Amount.Value);
        Assert.AreEqual(5u, record.Sequence);
        transaction["tx_json"]!["NoSuchField"] = 1;
        Assert.IsNull(Replay.Subject(Read(transaction), out why));
        StringAssert.Contains(why, "NoSuchField");
    }
}
