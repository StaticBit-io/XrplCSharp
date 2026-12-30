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

    private sealed class FakeNode : INode
    {
        internal Dictionary<string, JsonObject> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal Dictionary<uint, List<JsonObject>> Ledgers { get; } = new();

        internal List<JsonObject> Asked { get; } = new();

        internal Func<JsonObject, bool> Fails { get; set; } = _ => false;

        internal bool Validated { get; set; } = true;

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
                    ["validated"] = Validated,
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
                ["validated"] = Validated,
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
        => new(1, cases.Select(one => new PlanCase(new string(one.Hash, 64), one.Ledger, Sender, Array.Empty<string>())).ToList())
        {
            // No share of an account.
            Keep = 0,
        };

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
        // 5 % of 40 to keep are two.
        (char, uint)[] cases = Enumerable.Range(0, 3).Select(i => ((char)('A' + i), (uint)(100 + i))).ToArray();
        ReplayPlan plan = Plan(cases);
        FakeNode node = With(Payment('A', 100), Payment('B', 101), Payment('C', 102));

        IReadOnlyList<Outcome> outcomes = await RunAsync(node, plan with { Keep = 20 });
        Assert.AreEqual(Reasons.Cap, outcomes[1].Reason, "20 to keep: one is the share");

        File.Delete(Report);
        outcomes = await RunAsync(node, plan with { Keep = 40 });
        Assert.AreEqual(Kinds.Equal, outcomes[1].Kind);
        Assert.AreEqual(Reasons.Cap, outcomes[2].Reason);
    }

    [TestMethod]
    public async Task TestUARunThatWasStoppedGoesOnWithoutRepeating()
    {
        FakeNode node = With(Payment('A', 100), Payment('B', 101));
        node.Fails = request => request["ledger_index"]?.ToJsonString() == "101";
        ReplayPlan plan = Plan(('A', 100), ('B', 101));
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
        JsonObject emitted = Payment('A', 2000);
        emitted["hash"] = new string('E', 64);
        emitted["meta"]!["TransactionResult"] = "tecPATH_DRY";
        emitted["tx_json"]!["SendMax"] = "1000";
        emitted["tx_json"]!["EmitDetails"] = new JsonObject { ["EmitGeneration"] = 1 };
        history.Add(emitted);
        store.Keep("history-x", new JsonObject { ["command"] = "account_tx" }, new JsonObject
        {
            ["transactions"] = new JsonArray(history.Select(one => (JsonNode)one).ToArray()),
        });
        store.Flush();

        IReadOnlyList<PlanCase> candidates = Pick.Candidates(new AnswerStore(Path.Combine(_folder, "store"), null));
        string first = Pick.Choose(candidates, 1000, 10, 0, 7).ToJson();

        Assert.AreEqual(30, candidates.Count);
        Assert.AreEqual(10, Pick.Choose(candidates, 1000, 10, 0, 7).Cases.Count);
        Assert.AreEqual(first, Pick.Choose(candidates.Reverse().ToList(), 1000, 10, 0, 7).ToJson());
        Assert.AreNotEqual(first, Pick.Choose(candidates, 1000, 10, 0, 8).ToJson());
    }

    [TestMethod]
    public void TestUNoAccountHasMoreThanItsShareOfAPlan()
    {
        List<PlanCase> candidates = Enumerable.Range(0, 100)
            .Select(i => new PlanCase($"{i:X64}", 100, i % 4 == 0 ? Receiver : Sender, new[] { "placed only" }))
            .ToList();

        ReplayPlan plan = Pick.Choose(candidates, 40, 60, 0, 7);

        // 5 % of the 40 to keep, though the plan has room for 60.
        Assert.AreEqual(2, plan.Cases.Count(one => one.Account == Sender));
        Assert.AreEqual(2, plan.Cases.Count(one => one.Account == Receiver));
    }

    private static JsonObject FeeSettings(string previous = "1", string baseDrops = "1000000", string added = null)
    {
        JsonObject final = new() { ["AccountCount"] = "2", ["ReserveBaseDrops"] = baseDrops, ["ReserveIncrementDrops"] = "200000" };
        if (added is not null)
            final[added] = 10;
        JsonObject node = Node("FeeSettings", LedgerIds.FeeSettings(), final);
        node["PreviousFields"] = new JsonObject { ["AccountCount"] = previous };
        return node;
    }

    private static Holdings WithFees()
    {
        Holdings holdings = Market();
        holdings.Note(
            Entry(LedgerIds.FeeSettings()),
            new JsonObject { ["node"] = new JsonObject { ["ReserveBaseDrops"] = "1000000", ["ReserveIncrementDrops"] = "200000" } });
        return holdings;
    }

    [TestMethod]
    public void TestUFeeSettingsThatOnlyCountedAnAccountIsNotTouched()
    {
        Holdings holdings = WithFees();

        Assert.IsNull(holdings.TouchedBy(new[] { Earlier(0, FeeSettings()) }, 1));
        Assert.IsTrue(holdings.LetFeeSettings);
    }

    [TestMethod]
    public void TestUFeeSettingsWithAChangedReserveIsTouched()
    {
        JsonObject node = FeeSettings(baseDrops: "2000000");

        Assert.IsNotNull(WithFees().TouchedBy(new[] { Earlier(0, node) }, 1));
    }

    [TestMethod]
    public void TestUFeeSettingsWithAReserveThatIsAddedIsTouched()
        => Assert.IsNotNull(WithFees().TouchedBy(new[] { Earlier(0, FeeSettings(added: "ReserveBase")) }, 1));

    [TestMethod]
    public void TestUFeeSettingsWithoutItsFinalFieldsIsTouched()
    {
        JsonObject node = FeeSettings();
        node.Remove("FinalFields");

        Assert.IsNotNull(WithFees().TouchedBy(new[] { Earlier(0, node) }, 1));
    }

    [TestMethod]
    public void TestUFeeSettingsThatIsNotModifiedIsTouched()
    {
        JsonObject node = FeeSettings();

        Assert.IsNotNull(WithFees().TouchedBy(new[] { Earlier(0, node, "DeletedNode") }, 1));
    }

    [TestMethod]
    public void TestUFeeSettingsWithAnotherPreviousFieldIsTouched()
    {
        JsonObject node = FeeSettings();
        node["PreviousFields"]!["BaseFeeDrops"] = "10";

        Assert.IsNotNull(WithFees().TouchedBy(new[] { Earlier(0, node) }, 1));
    }

    private static Outcome Compared(int number, string account, string code = "tesSUCCESS", params string[] classes) => new()
    {
        Hash = number.ToString("X64", CultureInfo.InvariantCulture),
        Kind = Kinds.Equal,
        Account = account,
        Code = code,
        Classes = classes,
    };

    /// <summary>100 compared cases of every class, 25 accounts, five codes.</summary>
    private static List<Outcome> Enough()
        => Enumerable.Range(0, 500)
            .Select(i => Compared(
                i, $"account {i % 25}", classes: Replay.RequiredClasses.Append($"tec tec{i % 5}").ToArray()))
            .ToList();

    private static ReplayPlan Chosen(IEnumerable<Outcome> outcomes)
        => new(1, outcomes.Select(one => new PlanCase(one.Hash, 100, one.Account, one.Classes)).ToList()) { Keep = 3000 };

    private static string NotMet(IReadOnlyList<Outcome> outcomes, ReplayPlan plan = null)
        => string.Join(';', Replay.Gates(outcomes, plan ?? Chosen(outcomes)).Where(gate => !gate.Met).Select(gate => gate.Name));

    [TestMethod]
    public void TestUARunThatMeetsEveryGateExitsWithZero()
    {
        List<Outcome> outcomes = Enough();

        Assert.AreEqual("", NotMet(outcomes));
        Assert.AreEqual(0, Replay.ExitCode(outcomes, Chosen(outcomes)));
    }

    [TestMethod]
    public void TestUEveryGateThatIsNotMetGivesAnExitCodeOfItsOwn()
    {
        void Expect(string gate, int code, Func<List<Outcome>, List<Outcome>> change)
        {
            List<Outcome> outcomes = change(Enough());
            StringAssert.Contains(NotMet(outcomes), gate);
            Assert.AreEqual(code, Replay.ExitCode(outcomes, Chosen(outcomes)), gate);
        }

        List<Outcome> Changed(List<Outcome> outcomes, int cases, Func<Outcome, Outcome> to)
            => outcomes.Select((one, i) => i < cases ? to(one) : one).ToList();

        Expect("no difference", 1, o => Changed(o, 1, one => one with { Kind = Kinds.Differs }));
        Expect("reservations", 1, o => Changed(o, 26, one => one with { Kind = Kinds.NoResult }));
        Expect("no failed", 2, o => Changed(o, 1, one => one with { Kind = Kinds.Failed }));
        Expect("no failed", 1, o => Changed(o, 1, one => one with { Kind = Kinds.NotQuoted }));
        Expect("refused by the wallet", 1, o => Changed(
            o, 1, one => one with { Kind = Kinds.LeftOut, Reason = Reasons.Fields, Cause = Causes.Wallet }));
        Expect("every class", 1, o => Changed(o, 401, one => one with { Classes = new[] { "one offer" } }));
        Expect("five codes", 1, o => o.Select(one => one with
        {
            Classes = one.Classes.Select(name => name == "tec tec4" ? "tec tec3" : name).ToArray(),
        }).ToList());
        Expect("5 % of the compared", 1, o => Changed(o, 26, one => one with { Account = "busy" }));
        Expect("something was compared", 1, o => new List<Outcome>());
    }

    [TestMethod]
    public void TestUAQuoteWithoutAResultIsNotCounted()
    {
        // 5 % of 500 is 25: those without a result are among the reservations.
        List<Outcome> outcomes = Enough();
        for (int i = 0; i < 25; i++)
            outcomes[i] = outcomes[i] with { Kind = Kinds.NoResult };

        Assert.AreEqual("", NotMet(outcomes));
        string summary = Replay.Summarize(outcomes, Chosen(outcomes));
        StringAssert.Contains(summary, "quoted and compared: 475");
        StringAssert.Contains(summary, "- tesSUCCESS: 475");
    }

    [TestMethod]
    public void TestURunsByHashesHaveNoGatesForClassesAndShares()
    {
        List<Outcome> outcomes = new() { Compared(1, "one"), Compared(2, "one") };
        ReplayPlan plan = Chosen(outcomes) with { ByHashes = true };

        Assert.AreEqual("", NotMet(outcomes, plan));
        StringAssert.Contains(Replay.Summarize(outcomes, plan), "no gates for classes and shares");
    }

    [TestMethod]
    public async Task TestUAQuoteThatLacksSomethingHasNoResult()
    {
        JsonObject offer = Payment('A', 100);
        offer["tx_json"] = new JsonObject
        {
            ["TransactionType"] = "OfferCreate",
            ["Account"] = Sender,
            ["TakerPays"] = "1000000",
            ["TakerGets"] = ScriptedLedger.Json(QuoteWorld.InUsd("1")),
            ["Fee"] = "10",
            ["Sequence"] = 5,
            ["NetworkID"] = 21337,
        };
        FakeNode node = With(offer);
        ScriptedLedger ledger = QuoteWorld.Ledger();
        ledger.Account(Gateway);
        // A lock that is counted and not there: the line cannot be read, and stays unknown.
        string line = ledger.Line(Sender, Gateway, "10");
        ledger.Entry(line)["LockCount"] = 1;
        foreach (string id in new[] { LedgerIds.AccountRoot(Gateway), line })
            node.Entries[id] = (JsonObject)ledger.Entry(id).DeepClone();

        Outcome one = (await RunAsync(node, Plan(('A', 100)))).Single();

        Assert.AreEqual(Kinds.NoResult, one.Kind, $"{one.Detail} {string.Join(';', one.Differences)}");
        Assert.AreEqual(0, one.Differences.Count);
        StringAssert.Contains(one.Detail, "NotEnoughLoaded");
    }

    [TestMethod]
    public async Task TestUTheCausesForWhichFieldsLeaveACaseOutAreApartAndListed()
    {
        JsonObject unknown = Payment('A', 100);
        unknown["tx_json"]!["NoSuchField"] = 1;
        JsonObject twice = Payment('B', 101);
        twice["tx_json"]!["Amount"] = "1001";
        JsonObject refused = Payment('C', 102);
        refused["tx_json"]!["AccountTxnID"] = new string('9', 64);
        JsonObject wallet = Payment('D', 103);
        wallet["tx_json"]!["Flags"] = 0x00800000;
        ReplayPlan plan = Plan(('A', 100), ('B', 101), ('C', 102), ('D', 103));

        IReadOnlyList<Outcome> outcomes = await RunAsync(With(unknown, twice, refused, wallet), plan);

        CollectionAssert.AreEqual(
            new[] { Causes.NoField, Causes.NoField, Causes.AccountTxnId, Causes.Wallet },
            outcomes.Select(one => one.Cause).ToArray());
        string report = File.ReadAllText(Report);
        string listed = report[report.IndexOf("### Left out by the library", StringComparison.Ordinal)..];
        StringAssert.Contains(listed, new string('D', 64));
        StringAssert.Contains(listed, outcomes[3].Detail);
    }

    [TestMethod]
    public async Task TestUAReportOfAnotherPlanOrDepthIsNotGoneOnWith()
    {
        FakeNode node = With(Payment('A', 100), Payment('B', 101));
        await RunAsync(node, Plan(('A', 100)));

        InvalidOperationException other = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => RunAsync(node, Plan(('A', 100), ('B', 101))));
        StringAssert.Contains(other.Message, "plan");
        InvalidOperationException deeper = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Replay.RunAsync(
                new AnswerStore(Path.Combine(_folder, "store"), node), Plan(('A', 100)), Report, CancellationToken.None, 50));
        StringAssert.Contains(deeper.Message, "depth");
        StringAssert.Contains(File.ReadAllText(Report), "- Xahau: ");
    }

    [TestMethod]
    public async Task TestUThePredictionSaysWhetherTheQuoteIsExact()
    {
        await RunAsync(With(Payment('A', 100)), Plan(('A', 100)));

        string predicted = File.ReadLines(Report).Single(line => line.StartsWith("  - predicted: ", StringComparison.Ordinal));
        foreach (string name in new[] { "reservations", "uncertain", "deliveredInFull", "balanceBefore" })
            StringAssert.Contains(predicted, $"\"{name}\"");
    }

    [TestMethod]
    public async Task TestUASampleHasNoShareOfAccounts()
    {
        AnswerStore store = new(Path.Combine(_folder, "store"), With(Payment('A', 100), Payment('B', 101)));
        ReplayPlan plan = Plan(('A', 100), ('B', 101)) with { Keep = 20 };
        string sample = Path.Combine(_folder, "sample");

        await Replay.SampleAsync(store, plan, sample, CancellationToken.None);
        string report = Path.Combine(_folder, "sample.md");
        ReplayPlan kept = ReplayPlan.FromJson(File.ReadAllText(Path.Combine(sample, "plan.json")));
        await Replay.RunAsync(new AnswerStore(sample, null), kept, report, CancellationToken.None);

        Assert.AreEqual(2, Replay.Outcomes(report).Count(one => one.Kind == Kinds.Equal));
    }

    [TestMethod]
    public async Task TestUASampleWithACaseThatIsNotComparedIsNotWritten()
    {
        // The second stands after a transaction of the same sender: touched before.
        AnswerStore store = new(Path.Combine(_folder, "store"), With(Payment('A', 100), Payment('B', 100, index: 1)));
        string sample = Path.Combine(_folder, "sample");

        InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Replay.SampleAsync(store, Plan(('A', 100), ('B', 100)), sample, CancellationToken.None));

        StringAssert.Contains(error.Message, new string('B', 64));
        Assert.IsFalse(Directory.Exists(sample));
    }

    [TestMethod]
    public void TestUAPickSaysWhatIsShortAndWhatIsAbove()
    {
        List<PlanCase> candidates = Enumerable.Range(0, 100)
            .Select(i => new PlanCase($"{i:X64}", (uint)(100 + i), $"account {i % 2}", new[] { "placed only", "tec tecKILLED" }))
            .ToList();
        ReplayPlan plan = Pick.Choose(candidates, 300, 100, 0, 7);

        string said = string.Join('\n', Pick.Describe(plan));

        StringAssert.Contains(said, "token against token: 0 SHORT");
        StringAssert.Contains(said, "codes of tec: 1 SHORT");
        StringAssert.Contains(said, "placed only: 30 SHORT");
        StringAssert.Contains(said, "ABOVE 5 %");
        Assert.AreEqual(300, plan.Keep);
        Assert.AreEqual(100, plan.Count);
        Assert.AreEqual(100, plan.Candidates);
        Assert.AreEqual(100u, plan.FirstLedger);
        Assert.AreEqual(199u, plan.LastLedger);
    }

    [TestMethod]
    public void TestUAnOfferThatTheSenderCancelsIsNotARemovedOne()
    {
        JsonObject transaction = Placed('A', "4F038D7EA4C68000");
        JsonArray nodes = transaction["meta"]!["AffectedNodes"]!.AsArray();
        nodes.Add(OfferNode("ModifiedNode", '6', Other, changed: true));
        nodes.Add(OfferNode("DeletedNode", '7', Sender, changed: false));
        Assert.IsFalse(Pick.Transactions(Answer(transaction))[0] is var own && Classes.Of(own).Contains("offer removed"));

        nodes.Add(OfferNode("DeletedNode", '8', Other, changed: false));
        CollectionAssert.Contains(Classes.Of(Pick.Transactions(Answer(transaction))[0]).ToList(), "offer removed");
    }

    private static JsonObject Answer(JsonObject transaction)
        => new() { ["transactions"] = new JsonArray(transaction.DeepClone()) };

    private static JsonObject OfferNode(string kind, char id, string owner, bool changed)
    {
        JsonObject node = Node("Offer", new string(id, 64), new JsonObject
        {
            ["Account"] = owner,
            ["TakerPays"] = "1",
            ["TakerGets"] = ScriptedLedger.Json(QuoteWorld.InUsd("1")),
            ["BookDirectory"] = new string('0', 64),
        });
        if (changed)
            node["PreviousFields"] = new JsonObject { ["TakerPays"] = "2" };
        return new JsonObject { [kind] = node };
    }

    [TestMethod]
    public async Task TestUAnAnswerThatTheLibraryRefusesIsNotKept()
    {
        FakeNode node = World();
        node.Validated = false;
        AnswerStore store = new(Path.Combine(_folder, "store"), node);
        JsonObject request = new()
        {
            ["command"] = "ledger_entry",
            ["ledger_hash"] = FakeNode.HashOf(99),
            ["index"] = LedgerIds.Amendments(),
        };

        await store.AskAsync("ledger-99", request, CancellationToken.None);
        await store.AskAsync("ledger-99", request, CancellationToken.None);

        Assert.AreEqual(2, node.Asked.Count);
    }

    [TestMethod]
    public async Task TestUAnOptionThatNoCommandHasIsRefused()
    {
        Assert.AreEqual(2, await Program.RunAsync(
            new[] { "pick", Path.Combine(_folder, "store"), Path.Combine(_folder, "plan.json"), "--hash", "file" }));
        Assert.IsFalse(File.Exists(Path.Combine(_folder, "plan.json")));
    }

    [TestMethod]
    public void TestUExactlyTheHashesThatAreGiven()
    {
        ReplayPlan plan = Pick.Exactly(
            new[] { new PlanCase(new string('A', 64), 100, Sender, new[] { "placed only" }) },
            new[] { "# from a file", new string('A', 64), "", $"{new string('B', 64)} 200" });

        Assert.IsTrue(plan.ByHashes);
        CollectionAssert.AreEqual(new[] { 100u, 200u }, plan.Cases.Select(one => one.Ledger).ToArray());
        Assert.AreEqual(Sender, plan.Cases[0].Account);
    }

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
        Assert.AreEqual(0, ReplayPlan.FromJson(File.ReadAllText(Path.Combine(sample, "plan.json"))).Keep);
        // Of the ledger only the transaction of the case is kept.
        Assert.AreEqual(
            1, new AnswerStore(sample, null).Read("ledger-100").Single().Answer["ledger"]!["transactions"]!.AsArray().Count);
    }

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
            ["transactions"] = new JsonArray(Placed('A', Right), Placed('B', Quality), Unknown(Placed('C', Right))),
        });

        (int compared, IReadOnlyList<string> different, IReadOnlyList<string> skipped) = await Replay.QualityAsync(
            store, 10, CancellationToken.None);

        Assert.AreEqual(1, skipped.Count, string.Join(';', skipped));

        Assert.AreEqual(2, compared);
        Assert.AreEqual(1, different.Count, string.Join(';', different));
        StringAssert.Contains(different[0], new string('B', 64));
    }

    private static JsonObject Unknown(JsonObject transaction)
    {
        transaction["tx_json"]!["NoSuchField"] = 1;
        return transaction;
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

    [TestMethod]
    public async Task TestUTheCrawlGoesFurtherInTheHistoryOfANamedAccount()
    {
        FakeNode node = World();
        AnswerStore store = new(Path.Combine(_folder, "store"), node);
        int Pages() => node.Asked.Count(request => request["command"]!.GetValue<string>() == "account_tx");

        await Crawl.RunAsync(store, 90, new[] { Sender }, 10, _ => { }, CancellationToken.None);
        await Crawl.RunAsync(store, 90, new[] { Sender }, 10, _ => { }, CancellationToken.None, each: 5);

        Assert.AreEqual(5, Pages(), "the three pages of the first crawl are not asked again");
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => Crawl.RunAsync(store, 90, Array.Empty<string>(), 10, _ => { }, CancellationToken.None, each: 5));
    }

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
    public async Task TestUTheNodeIsAskedAtMostOnceASecondAndHalfAsOftenAfterARefusal()
    {
        List<TimeSpan> waits = new();
        using Server server = new(i => (HttpStatusCode.OK, i == 1 ? Busy : Fine));
        using HttpClient http = new(server);
        HttpNode node = new(http, new Uri("http://node.invalid"), (wait, _) =>
        {
            waits.Add(wait);
            return Task.CompletedTask;
        });
        Assert.AreEqual(TimeSpan.FromSeconds(1), node.Interval);

        await node.AskAsync(new JsonObject { ["command"] = "ledger" }, CancellationToken.None);
        await node.AskAsync(new JsonObject { ["command"] = "ledger" }, CancellationToken.None);

        Assert.AreEqual(TimeSpan.FromSeconds(2), node.Interval);
        Assert.AreEqual(3, server.Requests);
        Assert.IsTrue(waits.Count >= 2);
        Assert.IsTrue(server.Agents.All(agent => agent == "ledger-replay-tool"));
    }

    [TestMethod]
    public async Task TestUThePaceComesBackAfterEnoughAnswersAndNoFurtherThanItWas()
    {
        using Server server = new(i => (HttpStatusCode.OK, i < 2 ? Busy : Fine));
        using HttpClient http = new(server);
        HttpNode node = new(http, new Uri("http://node.invalid"), (_, _) => Task.CompletedTask);
        async Task Ask(int times)
        {
            for (int i = 0; i < times; i++)
                await node.AskAsync(new JsonObject { ["command"] = "ledger" }, CancellationToken.None);
        }

        await Ask(HttpNode.AnswersToRecover - 1);
        Assert.AreEqual(TimeSpan.FromSeconds(4), node.Interval);
        await Ask(1);
        Assert.AreEqual(TimeSpan.FromSeconds(2), node.Interval);
        await Ask(HttpNode.AnswersToRecover);
        Assert.AreEqual(TimeSpan.FromSeconds(1), node.Interval);
        await Ask(2 * HttpNode.AnswersToRecover);
        Assert.AreEqual(TimeSpan.FromSeconds(1), node.Interval);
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
