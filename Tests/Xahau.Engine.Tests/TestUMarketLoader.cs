using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Engine;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Quotes.Loading;
using Xahau.Utils;

using Xrpl.Amounts;
using Xrpl.Client.Exceptions;

using static Xahau.Engine.Tests.TraceWorld;

using Codec = Xrpl.AddressCodec.XrplCodec;
using RippleTimeout = Xrpl.Client.Exceptions.TimeoutException;

namespace Xahau.Engine.Tests;

/// <summary>
/// The loader over a scripted ledger: what it asks for, and that what it could not read is unknown and never taken for
/// absent.
/// </summary>
[TestClass]
public class TestUMarketLoader
{
    private const string Nobody = "rrrrrrrrrrrrrrrrrrrrBZbvji";

    private static readonly string HookHash = new('B', 64);
    private static readonly string OwnerHookHash = new('C', 64);

    private static XahauAmount Drops(long drops) => XahauAmount.Native(drops);

    private static XahauAmount InUsd(string value, string issuer = Gateway) => XahauAmount.Issued("USD", issuer, value);

    private static XahauAmount InEur(string value) => XahauAmount.Issued("EUR", Gateway, value);

    private static XahauIssue UsdIssue => XahauIssue.Issued("USD", Gateway);

    private static XahauIssue EurIssue => XahauIssue.Issued("EUR", Gateway);

    private static OfferCreate Offer(
        XahauAmount pays, XahauAmount gets, string account = Taker, uint? ticket = null, uint? offerSequence = null, string offerId = null)
        => new()
        {
            Account = account,
            TakerPays = pays,
            TakerGets = gets,
            TicketSequence = ticket,
            OfferSequence = offerSequence,
            OfferId = offerId,
        };

    private static Task<XahauMarket> LoadAsync(ScriptedLedger ledger, params XahauTransaction[] transactions)
        => XahauMarket.LoadAsync(ledger.Client(), transactions);

    private static Task<XahauMarket> LoadAsync(ScriptedLedger ledger, XahauMarketOptions options, params XahauTransaction[] transactions)
        => XahauMarket.LoadAsync(ledger.Client(), transactions, options);

    /// <summary>A taker with XAH who buys USD, and a maker with offers of it.</summary>
    private static ScriptedLedger Market(int offers = 1)
    {
        ScriptedLedger ledger = new();
        ledger.Account(Gateway);
        ledger.Account(Taker);
        ledger.Account(Maker, owners: (uint)offers + 1);
        ledger.Line(Maker, Gateway, "1000");
        for (uint i = 0; i < offers; i++)
            ledger.Offer(Maker, 10 + i, Drops(1_000_000), InUsd("1"));
        return ledger;
    }

    private static OfferCreate BuyUsd(string value = "1") => Offer(InUsd(value), Drops(10_000_000));

    private static Loaded<AccountRootEntry> Account(MarketState state, string address)
        => state.Find<AccountRootEntry>(MarketNeed.Account(address));

    private static MarketNeed TheBook => MarketNeed.Book(XahauIssue.Native, UsdIssue);

    // ----- what is there, what is proven absent -----

    [TestMethod]
    public async Task TestUTheLedgerIsResolvedFirstAndNamedByItsHash()
    {
        ScriptedLedger ledger = Market();

        XahauMarket market = await LoadAsync(ledger, BuyUsd());

        Assert.AreEqual(ScriptedLedger.Index, market.Base.Index);
        Assert.AreEqual(ScriptedLedger.Index + 1, market.ForLedger);
        Assert.AreEqual(ScriptedLedger.Hash, market.Base.Hash);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(946_684_800L + ScriptedLedger.CloseTime), market.Base.CloseTime);
        Assert.AreEqual(new Sent("ledger", "validated"), ledger.Requests[0]);
        CollectionAssert.AreEquivalent(
            new[] { LedgerIds.Amendments(), LedgerIds.FeeSettings() },
            ledger.Requests.Skip(1).Take(2).Select(sent => sent.What).ToArray(),
            "The rules come before anything else.");
        Assert.AreEqual(ScriptedLedger.CloseTime, market.State.Snapshot.ParentCloseTime);
        Assert.AreEqual(1_000_000ul, market.State.Snapshot.ReserveBase);
        Assert.AreEqual(200_000ul, market.State.Snapshot.ReserveIncrement);
        Assert.AreEqual(0, market.Applied.Count);
    }

    [TestMethod]
    public async Task TestUTheBookOfAnOfferAndItsOwnersAreLoaded()
    {
        ScriptedLedger ledger = Market();

        XahauMarket market = await LoadAsync(ledger, BuyUsd());

        MarketState state = market.State;
        Assert.AreEqual(1, state.Book(TheBook).Offers.Count);
        Assert.IsTrue(state.Book(TheBook).IsWhole);
        Assert.AreEqual(InUsd("1000"), market.BalanceOf(Maker, UsdIssue));
        Assert.IsNotNull(Account(state, Maker).Value);
        Assert.IsNotNull(Account(state, Gateway).Value);
        Assert.AreEqual(0, state.Unknown.Count);
        Assert.AreEqual(1, ledger.Requests.Count(sent => sent.Command == "book_offers"));
        // An offer of XAH for a token against one maker.
        Assert.AreEqual(10, ledger.Requests.Count, string.Join('\n', ledger.Requests));
    }

    [TestMethod]
    public async Task TestUWhatIsNotThereIsProvenAbsent()
    {
        ScriptedLedger ledger = Market();
        OfferCreate offer = Offer(InUsd("1"), Drops(10_000_000), ticket: 3, offerSequence: 2);
        Payment payment = new() { Account = Taker, Destination = Other, Amount = Drops(2_000_000), Sequence = 6 };

        MarketState state = (await LoadAsync(ledger, offer, payment)).State;

        foreach (MarketNeed need in new[]
        {
            MarketNeed.Account(Other),
            MarketNeed.Line(Taker, Gateway, "USD"),
            MarketNeed.Ticket(Taker, 3),
            MarketNeed.OfferToCancel(LedgerIds.Offer(Taker, 2)),
            MarketNeed.Hook(Taker),
            MarketNeed.Hook(Other),
        })
        {
            Assert.IsTrue(state.IsKnown(need), need.ToString());
            Assert.IsNull(state.Find<XahauLedgerEntry>(need).Value, need.ToString());
        }

        Assert.IsTrue(state.Snapshot.Knowledge.IsAbsent(Other));
        Assert.IsTrue(state.Snapshot.Knowledge.IsAbsentOffer(LedgerIds.Offer(Taker, 2)));
    }

    // ----- errors -----

    [TestMethod]
    [DataRow("ledger", "lgrNotFound")]
    [DataRow("ledger_entry", "lgrNotFound")]
    [DataRow("ledger_entry", "tooBusy")]
    [DataRow("book_offers", "lgrNotFound")]
    [DataRow("ledger_data", "tooBusy")]
    public async Task TestUAnErrorOfTheNodeEndsTheLoad(string command, string code)
    {
        ScriptedLedger ledger = Market(101);
        ledger.Tamper = (sent, answer) => sent.Command == command
            ? new JsonObject { ["error"] = code, ["status"] = "error" }
            : answer;

        XahauNodeException error = await Assert.ThrowsExactlyAsync<XahauNodeException>(
            () => LoadAsync(ledger, new XahauMarketOptions { BookDepth = 200 }, BuyUsd()));

        Assert.AreEqual(code, error.Error);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TestUALostConnectionOrATimeoutEndsTheLoad(bool connection)
    {
        ScriptedLedger ledger = Market();
        Exception lost = connection ? new NotConnectedException("gone") : new RippleTimeout("too slow");
        ledger.OnRequest = sent =>
        {
            if (sent.What == LedgerIds.Hook(Taker))
                throw lost;
        };

        Exception thrown = await Assert.ThrowsAsync<XrplException>(() => LoadAsync(ledger, BuyUsd()));

        Assert.AreSame(lost, thrown);
    }

    private static IEnumerable<object[]> Answers()
    {
        foreach (string command in new[] { "ledger_entry", "entryNotFound", "book_offers", "ledger_data" })
        {
            foreach (string fault in new[] { "another hash", "no hash", "not validated" })
                yield return new object[] { command, fault };
        }

        yield return new object[] { "ledger", "not validated" };
        yield return new object[] { "ledger", "no hash" };
        yield return new object[] { "ledger_entry", "another index" };
        yield return new object[] { "entryNotFound", "another index" };
    }

    [TestMethod]
    [DynamicData(nameof(Answers))]
    public async Task TestUAnAnswerAboutSomethingElseEndsTheLoad(string command, string fault)
    {
        ScriptedLedger ledger = Market(101);
        ledger.Tamper = (sent, answer) =>
        {
            bool absent = answer.ContainsKey("error");
            string kind = absent ? "entryNotFound" : sent.Command;
            // The rules come first and are all there; the fault is in the answer to one of them or a later one.
            if (kind != command)
                return answer;

            JsonObject names = absent ? answer["request"].AsObject() : answer;
            switch (fault)
            {
                case "another hash":
                    names["ledger_hash"] = new string('F', 64);
                    break;
                case "no hash":
                    names.Remove("ledger_hash");
                    if (sent.Command == "ledger")
                        answer["ledger"].AsObject().Remove("ledger_hash");
                    break;
                case "not validated":
                    answer["validated"] = false;
                    break;
                default:
                    names["index"] = new string('F', 64);
                    break;
            }
            return answer;
        };

        XahauMarketLoadException error = await Assert.ThrowsExactlyAsync<XahauMarketLoadException>(
            () => LoadAsync(ledger, new XahauMarketOptions { BookDepth = 200 }, BuyUsd()));

        Assert.AreEqual(command == "entryNotFound" ? "ledger_entry" : command, error.Command);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TestUAnotherLedgerThanTheOneAskedForEndsTheLoad(bool byIndex)
    {
        ScriptedLedger ledger = Market();
        XahauLedgerSpecifier asked = byIndex
            ? XahauLedgerSpecifier.Index(ScriptedLedger.Index - 1)
            : XahauLedgerSpecifier.Hash(new string('E', 64));

        XahauMarketLoadException error = await Assert.ThrowsExactlyAsync<XahauMarketLoadException>(
            () => LoadAsync(ledger, new XahauMarketOptions { Ledger = asked }, BuyUsd()));

        Assert.AreEqual("ledger", error.Command);
        Assert.AreEqual(1, ledger.Requests.Count);
    }

    [TestMethod]
    public async Task TestUAMarketWithAmmIsRefusedBeforeABookIsRead()
    {
        ScriptedLedger ledger = Market();
        ledger.Enabled.Add(AmendmentClasses.Named("AMM").Id);

        XahauQuoteUnsupportedException error = await Assert.ThrowsExactlyAsync<XahauQuoteUnsupportedException>(
            () => LoadAsync(ledger, BuyUsd()));

        Assert.AreEqual("AMM", error.Amendments.Single().Name);
        Assert.AreEqual(3, ledger.Requests.Count, string.Join('\n', ledger.Requests));
    }

    [TestMethod]
    public async Task TestUAnAcceptedAmendmentAndAMajorityAreShown()
    {
        ScriptedLedger ledger = Market();
        string unknown = new('D', 64);
        ledger.Enabled.Add(unknown);
        ledger.Tamper = (sent, answer) =>
        {
            if (sent.What == LedgerIds.Amendments())
            {
                answer["node"]["Majorities"] = new JsonArray(new JsonObject
                {
                    ["Majority"] = new JsonObject { ["Amendment"] = AmendmentClasses.Named("AMM").Id, ["CloseTime"] = 700_000_000 },
                });
            }
            return answer;
        };

        await Assert.ThrowsExactlyAsync<XahauQuoteUnsupportedException>(() => LoadAsync(ledger, BuyUsd()));
        XahauMarket market = await LoadAsync(ledger, new XahauMarketOptions { AcceptedAmendments = [unknown] }, BuyUsd());

        Assert.IsFalse(market.Rules.Enabled.Single(amendment => amendment.Id == unknown).IsSupported);
        Assert.IsTrue(market.Rules.Enabled.Where(amendment => amendment.Id != unknown).All(amendment => amendment.IsSupported));
        XahauMarketAmendment coming = market.Rules.Majorities.Single();
        Assert.AreEqual(("AMM", false), (coming.Name, coming.IsSupported));
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1_646_684_800), coming.MajoritySince);
    }

    // As in the ledger the stand starts from: XRPFees is enabled and no vote on fees has written the object anew.
    [TestMethod]
    public async Task TestUTheReservesAreReadInEitherForm()
    {
        ScriptedLedger ledger = Market();
        ledger.Put(LedgerIds.FeeSettings(), "FeeSettings", new JsonObject
        {
            ["BaseFee"] = "A",
            ["ReserveBase"] = 1_000_000,
            ["ReserveIncrement"] = 200_000,
        });

        MarketState state = (await LoadAsync(ledger, BuyUsd())).State;

        Assert.AreEqual(1_000_000ul, state.Snapshot.ReserveBase);
        Assert.AreEqual(200_000ul, state.Snapshot.ReserveIncrement);
    }

    [TestMethod]
    public async Task TestUFeeSettingsWithoutBothReservesEndTheLoad()
    {
        ScriptedLedger ledger = Market();
        ledger.Put(LedgerIds.FeeSettings(), "FeeSettings", new JsonObject { ["ReserveBaseDrops"] = "1000000" });

        await Assert.ThrowsExactlyAsync<XahauMarketLoadException>(() => LoadAsync(ledger, BuyUsd()));
    }

    // ----- the limit of requests -----

    /// <summary>A plan that needs one of everything.</summary>
    private static (ScriptedLedger Ledger, XahauTransaction[] Plan) Everything()
    {
        ScriptedLedger ledger = new();
        ledger.Account(Gateway);
        ledger.Account(Taker);
        ledger.Account(Maker, flags: (uint)AccountRootFlags.TshCollect);
        ledger.Account(Other, flags: (uint)AccountRootFlags.DepositAuth);
        ledger.Line(Maker, Gateway, "1000");
        ledger.Line(Taker, Gateway, "1000", "EUR");
        ledger.Line(Maker, Gateway, "0", "EUR");
        ledger.Line(Other, Gateway, "0");
        ledger.Offer(Maker, 10, InEur("500"), InUsd("500"));
        ledger.Preauth(Other, Taker);
        ledger.Ticket(Taker, 3);
        ledger.Offer(Taker, 2, InUsd("50"), Drops(1_000_000));
        ledger.Hook(Taker, HookHash, null);
        ledger.Hook(Maker, OwnerHookHash);
        return (ledger, new XahauTransaction[]
        {
            new Payment { Account = Taker, Destination = Other, Amount = InUsd("5"), SendMax = InEur("10"), TicketSequence = 3 },
            Offer(InUsd("1"), Drops(10_000_000), offerSequence: 2),
        });
    }

    private static IEnumerable<object[]> Kinds() => Enum.GetValues<MarketNeedKind>()
        .Where(kind => kind != MarketNeedKind.EndOfBook)
        .Select(kind => new object[] { kind.ToString() });

    private static (MarketNeed Need, string Request) First(MarketNeedKind kind) => kind switch
    {
        MarketNeedKind.Account => (MarketNeed.Account(Taker), LedgerIds.AccountRoot(Taker)),
        MarketNeedKind.Line => (MarketNeed.Line(Maker, Gateway, "USD"), LedgerIds.RippleState(Maker, Gateway, "USD")),
        MarketNeedKind.Book => (MarketNeed.Book(XahauIssue.Native, UsdIssue), ScriptedLedger.Key(XahauIssue.Native, UsdIssue)),
        MarketNeedKind.Ticket => (MarketNeed.Ticket(Taker, 3), LedgerIds.Ticket(Taker, 3)),
        MarketNeedKind.OfferToCancel => (MarketNeed.OfferToCancel(LedgerIds.Offer(Taker, 2)), LedgerIds.Offer(Taker, 2)),
        MarketNeedKind.DepositPreauth => (MarketNeed.DepositPreauth(Other, Taker), LedgerIds.DepositPreauth(Other, Taker)),
        MarketNeedKind.Hook => (MarketNeed.Hook(Taker), LedgerIds.Hook(Taker)),
        MarketNeedKind.HookDefinition => (MarketNeed.HookDefinition(HookHash), LedgerIds.HookDefinition(HookHash)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    [TestMethod]
    public async Task TestUEverythingIsLoadedWithoutALimit()
    {
        (ScriptedLedger ledger, XahauTransaction[] plan) = Everything();

        MarketState state = (await LoadAsync(ledger, plan)).State;

        foreach (MarketNeedKind kind in Enum.GetValues<MarketNeedKind>().Where(kind => kind != MarketNeedKind.EndOfBook))
        {
            MarketNeed need = First(kind).Need;
            Assert.IsTrue(state.IsKnown(need), need.ToString());
            if (kind != MarketNeedKind.Book)
                Assert.IsNotNull(state.Find<XahauLedgerEntry>(need).Value, need.ToString());
        }

        Assert.IsTrue(state.IsKnown(MarketNeed.HookDefinition(OwnerHookHash)), "Of an account with lsfTshCollect.");
        CollectionAssert.AreEqual(
            new[] { Taker },
            state.Snapshot.Accounts.Single(account => account.Address == Other).DepositPreauthorized.ToArray());
    }

    [TestMethod]
    [DynamicData(nameof(Kinds))]
    public async Task TestUWhatTheRequestsDoNotReachIsUnknown(string name)
    {
        MarketNeedKind kind = Enum.Parse<MarketNeedKind>(name);
        (MarketNeed need, string request) = First(kind);
        (ScriptedLedger measured, XahauTransaction[] plan) = Everything();
        XahauMarketOptions options = new() { MaxParallelRequests = 1 };
        await LoadAsync(measured, options, plan);
        int before = measured.Requests.Select(sent => sent.What).ToList().IndexOf(request);
        Assert.IsTrue(before > 2, $"{need} is asked for after the rules.");

        (ScriptedLedger ledger, plan) = Everything();
        MarketState state = (await LoadAsync(ledger, options with { MaxRequests = before }, plan)).State;

        Assert.AreEqual(before, ledger.Requests.Count);
        Assert.IsFalse(state.IsKnown(need), need.ToString());
        AssertNothingProvenThatIsThere(state);
    }

    // Everything of the scripted plan that is absent from its ledger, and nothing else, may count as absent.
    private static void AssertNothingProvenThatIsThere(MarketState state)
    {
        DexKnowledge knowledge = state.Snapshot.Knowledge;
        foreach (string account in new[] { Gateway, Taker, Maker, Other })
            Assert.IsFalse(knowledge.IsAbsent(account), account);
        foreach ((string holder, string currency) in new[] { (Maker, "USD"), (Taker, "EUR"), (Maker, "EUR"), (Other, "USD") })
            Assert.IsFalse(knowledge.IsAbsent(holder, Gateway, new EngineCurrency().In(XahauIssue.Issued(currency, Gateway)).Currency));
        foreach (uint sequence in new uint[] { 2 })
            Assert.IsFalse(knowledge.IsAbsentOffer(LedgerIds.Offer(Taker, sequence)));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task TestUTooFewRequestsForTheRulesEndTheLoad(int requests)
    {
        ScriptedLedger ledger = Market();

        XahauMarketLoadException error = await Assert.ThrowsExactlyAsync<XahauMarketLoadException>(
            () => LoadAsync(ledger, new XahauMarketOptions { MaxRequests = requests }, BuyUsd()));

        Assert.IsNull(error.Command);
        Assert.AreEqual(requests, ledger.Requests.Count);
    }

    // The walk past the 100 offers of book_offers: the page of the last one, the pages after it, the offers.
    [TestMethod]
    [DataRow(0, 100)]
    [DataRow(1, 100)]
    [DataRow(5, 104)]
    public async Task TestUABookWhoseRequestsRunOutIsReadInPart(int further, int offers)
    {
        ScriptedLedger measured = Market(130);
        XahauMarketOptions options = new() { BookDepth = 200, MaxParallelRequests = 1 };
        measured.PageSize = 200;
        await LoadAsync(measured, options, BuyUsd());
        int book = measured.Requests.Select(sent => sent.Command).ToList().IndexOf("book_offers");

        ScriptedLedger ledger = Market(130);
        ledger.PageSize = 200;
        MarketState state = (await LoadAsync(ledger, options with { MaxRequests = book + 1 + further }, BuyUsd())).State;

        Assert.AreEqual(offers, state.Book(TheBook).Offers.Count);
        Assert.IsFalse(state.IsKnown(MarketNeed.EndOfBook(XahauIssue.Native, UsdIssue)));
        Assert.AreEqual(1, state.Snapshot.PartialBooks.Count);
    }

    // ----- books -----

    private static string[] Ids(MarketState state) => state.Book(TheBook).Offers.Select(offer => offer.Id).ToArray();

    private static string[] Ids(ScriptedLedger ledger, int count)
        => ledger.Book(XahauIssue.Native, UsdIssue).Take(count).Select(offer => offer["index"].GetValue<string>()).ToArray();

    [TestMethod]
    [DataRow(100, 100, 100, false)]
    [DataRow(100, 200, 100, true)]
    [DataRow(101, 100, 100, false)]
    [DataRow(101, 101, 101, true)]
    [DataRow(101, 400, 101, true)]
    [DataRow(99, 100, 99, true)]
    public async Task TestUAHundredOffersAreNeverTheWholeBookWithoutALookFurther(int inBook, int depth, int read, bool whole)
    {
        ScriptedLedger ledger = Market(inBook);

        MarketState state = (await LoadAsync(ledger, new XahauMarketOptions { BookDepth = depth }, BuyUsd())).State;

        CollectionAssert.AreEqual(Ids(ledger, read), Ids(state));
        Assert.AreEqual(whole, state.Book(TheBook).IsWhole);
        if (depth <= 100)
        {
            Assert.IsFalse(ledger.Requests.Any(sent => sent.Command == "ledger_data"), "No request beyond the depth.");
        }
    }

    [TestMethod]
    [DataRow(32, 400, true)]
    [DataRow(50, 400, true)]
    [DataRow(50, 134, false)]
    [DataRow(50, 135, true)]
    [DataRow(50, 130, false)]
    [DataRow(50, 101, false)]
    public async Task TestUTheDirectoriesOfABookAreReadInTheOrderOfTheLedger(int pageSize, int depth, bool whole)
    {
        // 130 offers of one price, in pages, and 5 of a worse one, placed first.
        ScriptedLedger ledger = Market(0);
        ledger.PageSize = pageSize;
        for (uint i = 0; i < 5; i++)
            ledger.Offer(Maker, 500 + i, Drops(2_000_000), InUsd("1"));
        for (uint i = 0; i < 130; i++)
            ledger.Offer(Maker, 10 + i, Drops(1_000_000), InUsd("1"));

        MarketState state = (await LoadAsync(ledger, new XahauMarketOptions { BookDepth = depth }, BuyUsd())).State;

        CollectionAssert.AreEqual(Ids(ledger, Math.Min(depth, 135)), Ids(state));
        Assert.AreEqual(whole, state.Book(TheBook).IsWhole);
        CollectionAssert.AreEqual(
            Ids(ledger, Math.Min(depth, 135)), state.Snapshot.Offers.Select(offer => offer.Index).ToArray());
    }

    [TestMethod]
    public async Task TestUAPartOfABookEndsAtThePriceOfItsLastOffer()
    {
        ScriptedLedger ledger = Market(0);
        for (uint i = 0; i < 60; i++)
            ledger.Offer(Maker, 10 + i, Drops(1_000_000 + i * 1000), InUsd("1"));

        MarketState state = (await LoadAsync(ledger, BuyUsd())).State;

        Assert.AreEqual(50, state.Book(TheBook).Offers.Count);
        Assert.IsFalse(state.Book(TheBook).IsWhole);
        DexBook partial = state.Snapshot.PartialBooks.Single();
        string last = ledger.Book(XahauIssue.Native, UsdIssue)[49]["BookDirectory"].GetValue<string>();
        Assert.AreEqual(XrplQuality.FromBookDirectory(last), partial.WorstReadQuality);
        Assert.IsFalse(ledger.Requests.Any(sent => sent.Command == "ledger_data"));
        Assert.AreEqual(1, ledger.Requests.Count(sent => sent.Command == "book_offers"));
    }

    [TestMethod]
    [DataRow("no BookDirectory")]
    [DataRow("no TakerGets")]
    [DataRow("another asset")]
    [DataRow("another directory")]
    [DataRow("out of order")]
    [DataRow("twice")]
    [DataRow("unreadable")]
    public async Task TestUAnOfferThatIsNoneOfTheBookEndsTheLoad(string fault)
    {
        ScriptedLedger ledger = Market(0);
        ledger.Offer(Maker, 10, Drops(1_000_000), InUsd("1"));
        ledger.Offer(Maker, 11, Drops(2_000_000), InUsd("1"));
        ledger.Tamper = (sent, answer) =>
        {
            if (sent.Command != "book_offers")
                return answer;

            JsonArray offers = answer["offers"].AsArray();
            JsonObject offer = offers[0].AsObject();
            switch (fault)
            {
                case "no BookDirectory":
                    offer.Remove("BookDirectory");
                    break;
                case "no TakerGets":
                    offer.Remove("TakerGets");
                    break;
                case "another asset":
                    offer["TakerGets"] = ScriptedLedger.Json(InEur("1"));
                    break;
                case "another directory":
                    offer["BookDirectory"] = new string('1', 64);
                    break;
                case "out of order":
                    offers.RemoveAt(0);
                    offers.Add(offer);
                    break;
                case "twice":
                    offers.Insert(1, offer.DeepClone());
                    break;
                default:
                    offer["TakerGets"] = "much";
                    break;
            }
            return answer;
        };

        XahauMarketLoadException error = await Assert.ThrowsExactlyAsync<XahauMarketLoadException>(
            () => LoadAsync(ledger, BuyUsd()));

        Assert.AreEqual("book_offers", error.Command);
    }

    [TestMethod]
    public void TestUTheDirectoryOfABookIsThatOfTheNode()
        // The BookDirectory of an offer of XAH for EVR on mainnet, without its price.
        => Assert.AreEqual(
            "8D435A556FDD43C69159CD987BADCDEB6B7EBAA3284592F8",
            LedgerIds.BookBase("XAH", null, "EVR", "rEvernodee8dJLaFsujS6q1EiXvZYmHXr8"));

    // ----- payments, rounds, limits of time -----

    /// <summary>EUR for USD through XAH: the sender, the two makers and the issuer, two books.</summary>
    private static (ScriptedLedger Ledger, Payment Payment) ThroughTwoBooks()
    {
        ScriptedLedger ledger = new();
        ledger.Account(Gateway);
        ledger.Account(Taker);
        ledger.Account(Maker);
        ledger.Account(Fourth);
        ledger.Account(Other);
        ledger.Line(Taker, Gateway, "100", "EUR");
        ledger.Line(Maker, Gateway, "0", "EUR");
        ledger.Line(Fourth, Gateway, "100");
        ledger.Line(Other, Gateway, "0");
        ledger.Offer(Maker, 10, InEur("20"), Drops(20_000_000));
        ledger.Offer(Fourth, 10, Drops(20_000_000), InUsd("20"));
        return (ledger, new Payment
        {
            Account = Taker,
            Destination = Other,
            Amount = InUsd("5"),
            SendMax = InEur("10"),
            Paths = [[XahauPathStep.Create(null, "XAH", null)]],
            // The path alone: the default one would add the book of EUR for USD.
            TypeFlags = PaymentFlags.tfNoRippleDirect,
        });
    }

    [TestMethod]
    public async Task TestUAPaymentThroughTwoBooksLoadsEveryLineAndBookOnIt()
    {
        (ScriptedLedger ledger, Payment payment) = ThroughTwoBooks();

        MarketState state = (await LoadAsync(ledger, payment)).State;

        DexTrace trace = new();
        PaymentFlowResult result = PaymentFlow.Run(
            state.Snapshot, EngineOrders.Of(payment, 5, new EngineCurrency()), state.Context.Rules.Rules, trace);
        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(0, trace.Needs.Count, string.Join('\n', trace.Needs));
        Assert.AreEqual(2, state.Books.Count);
        Assert.AreEqual(0, state.Unknown.Count);
        Assert.AreEqual(Requests, ledger.Requests.Count, string.Join('\n', ledger.Requests));
    }

    /// <summary>What the payment above costs.</summary>
    private const int Requests = 16;

    [TestMethod]
    public async Task TestUNoMoreRequestsAreOpenThanAllowed()
    {
        (ScriptedLedger ledger, Payment payment) = ThroughTwoBooks();
        ledger.Delay = TimeSpan.FromMilliseconds(5);

        await LoadAsync(ledger, new XahauMarketOptions { MaxParallelRequests = 2 }, payment);

        Assert.AreEqual(2, ledger.MostOpen);
    }

    [TestMethod]
    public async Task TestUACancelledLoadSendsNothingMore()
    {
        (ScriptedLedger ledger, Payment payment) = ThroughTwoBooks();
        using CancellationTokenSource stop = new();
        int sentThen = 0;
        // A line of a payment is asked for by the engine: after the first round.
        ledger.OnRequest = sent =>
        {
            if (sentThen == 0 && sent.What == LedgerIds.RippleState(Taker, Gateway, "EUR"))
            {
                sentThen = ledger.Requests.Count;
                stop.Cancel();
            }
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() => XahauMarket.LoadAsync(
            ledger.Client(), [payment], new XahauMarketOptions { MaxParallelRequests = 1 }, stop.Token));

        Assert.IsTrue(sentThen > 0);
        Assert.AreEqual(sentThen, ledger.Requests.Count);
    }

    [TestMethod]
    public async Task TestUWhatIsNoLoadOfAMarketSendsNothing()
    {
        ScriptedLedger ledger = Market();

        Assert.ThrowsExactly<ArgumentException>(() => new XahauMarketOptions { Ledger = XahauLedgerSpecifier.Current });
        Assert.ThrowsExactly<ArgumentException>(() => new XahauMarketOptions { Ledger = XahauLedgerSpecifier.Closed });
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => LoadAsync(ledger));
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => LoadAsync(ledger, new OfferCancel { Account = Taker, OfferSequence = 2 }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => LoadAsync(ledger, BuyUsd(), null));

        Assert.AreEqual(0, ledger.Requests.Count);
    }

    [TestMethod]
    public async Task TestUTwoSpellingsOfACurrencyAreOneBook()
    {
        ScriptedLedger ledger = Market();
        XahauAmount spelled = XahauAmount.Issued(UsdCode, Gateway, "1");

        await LoadAsync(ledger, BuyUsd(), Offer(spelled, Drops(10_000_000)));

        Assert.AreEqual(1, ledger.Requests.Count(sent => sent.Command == "book_offers"));
    }

    // ----- what the plan leaves to the loader -----

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TestUTheLockIsTurnedByTheAccountIds(bool textOrderIsIdOrder)
    {
        // Of the line of these two, whose first account by text is or is not the low one.
        string[] candidates = { Gateway, Maker, Taker, Other, Fourth };
        (string holder, string issuer) = (
            from one in candidates
            from two in candidates
            where string.CompareOrdinal(one, two) < 0
                && (string.CompareOrdinal(ScriptedLedger.Id(one), ScriptedLedger.Id(two)) < 0) == textOrderIsIdOrder
            select (one, two)).First();
        foreach ((string owner, string of) in new[] { (holder, issuer), (issuer, holder) })
        {
            ScriptedLedger ledger = new();
            ledger.Account(owner);
            ledger.Account(of);
            ledger.Line(owner, of, "100", lockedForHolder: "40");
            Payment payment = new() { Account = owner, Destination = of, Amount = InUsd("1", of) };

            XahauMarket market = await LoadAsync(ledger, payment);

            DexTrustLine line = market.State.Snapshot.TrustLines.Single();
            XrplAmount locked = market.State.Snapshot.Locks.Single().Value;
            int sign = line.Account == owner ? 1 : -1;
            Assert.AreEqual(sign * 100m, decimal.Parse(line.Balance.ToString()), "balance");
            Assert.AreEqual(sign * 40m, decimal.Parse(locked.ToString()), "locked");
            Assert.AreEqual(InUsd("100", of), market.BalanceOf(owner, XahauIssue.Issued("USD", of)));
            Assert.AreEqual(InUsd("-100", owner), market.BalanceOf(of, XahauIssue.Issued("USD", owner)));
        }
    }

    [TestMethod]
    [DataRow("another currency")]
    [DataRow("a count without an amount")]
    public async Task TestUALineWhoseLockCannotBeReadIsUnknown(string fault)
    {
        ScriptedLedger ledger = Market();
        string index = ledger.Line(Taker, Gateway, "100", lockedForHolder: "40");
        if (fault == "another currency")
            ledger.Entry(index)["LockedBalance"]["currency"] = "EUR";
        else
            ledger.Entry(index).Remove("LockedBalance");

        XahauMarket market = await LoadAsync(ledger, Offer(Drops(1_000_000), InUsd("1")));

        Assert.IsFalse(market.State.IsKnown(MarketNeed.Line(Taker, Gateway, "USD")));
        Assert.IsFalse(market.State.Snapshot.Knowledge.IsAbsent(Taker, Gateway, UsdCode));
        Assert.IsFalse(market.State.Snapshot.TrustLines.Any(line => line.Account == Taker || line.Balance.Asset.Issuer == Taker));
        Assert.IsNull(market.BalanceOf(Taker, UsdIssue));
        CollectionAssert.Contains(market.State.Unknown.ToArray(), MarketNeed.Line(Taker, Gateway, "USD"));
        Assert.AreEqual(1, ledger.Requests.Count(sent => sent.What == index), "It is not asked for again.");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TestUAnOfferThatIsNamedAndNotReadFromItsBookStandsBehind(bool read)
    {
        ScriptedLedger ledger = Market(0);
        for (uint i = 0; i < 60; i++)
            ledger.Offer(Maker, 10 + i, Drops(1_000_000 + i * 1000), InUsd("1"));
        // Of the taker's own, named by OfferID: among the 50 that are read, or behind them.
        string named = ledger.Offer(Taker, 2, Drops(read ? 500_000 : 9_000_000), InUsd("1"));

        MarketState state = (await LoadAsync(ledger, Offer(InUsd("1"), Drops(10_000_000), offerId: named))).State;

        DexOffer offer = state.Snapshot.Offers.Single(one => one.Index == named);
        Assert.AreEqual(!read, offer.EnteredLater);
        Assert.AreEqual(50, state.Book(TheBook).Offers.Count);
        Assert.AreEqual(read ? 50 : 51, state.Snapshot.Offers.Count);
    }

    [TestMethod]
    public async Task TestUTheBookOfANamedOfferIsNotReadByIt()
    {
        ScriptedLedger ledger = Market();
        string named = ledger.Offer(Taker, 2, InEur("1"), Drops(1_000_000));

        MarketState state = (await LoadAsync(ledger, Offer(InUsd("1"), Drops(10_000_000), offerId: named))).State;

        Assert.IsTrue(state.Snapshot.Offers.Single(one => one.Index == named).EnteredLater);
        Assert.IsFalse(state.IsKnown(MarketNeed.Book(EurIssue, XahauIssue.Native)));
        Assert.AreEqual(1, state.Snapshot.ReadBooks.Count);
    }

    [TestMethod]
    public async Task TestUAnOfferIdOfAnotherObjectIsForeign()
    {
        ScriptedLedger ledger = Market();
        ledger.Ticket(Taker, 3);

        MarketState state = (await LoadAsync(
            ledger, Offer(InUsd("1"), Drops(10_000_000), offerId: LedgerIds.Ticket(Taker, 3)))).State;

        Assert.IsTrue(state.IsForeignOffer(LedgerIds.Ticket(Taker, 3)));
        Assert.IsFalse(state.Snapshot.Knowledge.IsAbsentOffer(LedgerIds.Ticket(Taker, 3)));
    }

    [TestMethod]
    public async Task TestUTheNewAccountSequenceIsThatOfTheRules()
    {
        ScriptedLedger ledger = Market();
        ledger.Enabled.Add(AmendmentClasses.Named("XahauGenesis").Id);

        MarketState state = (await LoadAsync(ledger, BuyUsd())).State;

        Assert.AreEqual(ScriptedLedger.CloseTime, state.Snapshot.NewAccountSequence);
    }

    [TestMethod]
    public async Task TestUBalances()
    {
        ScriptedLedger ledger = Market();

        XahauMarket market = await LoadAsync(ledger, BuyUsd(), new Payment { Account = Taker, Destination = Other, Amount = Drops(1) });

        Assert.AreEqual(Drops(100_000_000), market.BalanceOf(Taker, XahauIssue.Native));
        Assert.AreEqual(Drops(0), market.BalanceOf(Other, XahauIssue.Native), "No such account.");
        Assert.IsNull(market.BalanceOf(Fourth, XahauIssue.Native), "Not loaded.");
        Assert.AreEqual(InUsd("0"), market.BalanceOf(Taker, UsdIssue), "No such line.");
        Assert.IsNull(market.BalanceOf(Taker, EurIssue), "Not loaded.");
        Assert.AreEqual(InUsd("0"), market.BalanceOf(Gateway, UsdIssue));
        Assert.AreEqual(XahauAmount.Issued(UsdCode, Gateway, "1000"), market.BalanceOf(Maker, XahauIssue.Issued(UsdCode, Gateway)));
    }

    [TestMethod]
    public async Task TestUAPartOfABookIsReadWholeWhenAskedDeeper()
    {
        ScriptedLedger ledger = Market(130);
        XahauMarketOptions options = new() { BookDepth = 50 };
        LedgerReader reader = await LedgerReader.OpenAsync(ledger.Client(), options, default);
        MarketState state = await MarketLoader.LoadAsync(reader, [BuyUsd()], options, default);
        MarketNeed end = MarketNeed.EndOfBook(XahauIssue.Native, UsdIssue);
        Assert.IsFalse(state.IsKnown(end));

        MarketState deeper = await MarketLoader.DeepenAsync(reader, state, [end], 400, default);

        Assert.IsTrue(deeper.IsKnown(end));
        Assert.AreEqual(130, deeper.Book(end).Offers.Count);
        Assert.AreEqual(0, deeper.Snapshot.PartialBooks.Count);
        Assert.AreEqual(50, state.Book(end).Offers.Count, "The state before is as it was.");
    }

    [TestMethod]
    public async Task TestUTheEndOfABookThatTheRequestsDoNotReachStaysUnknown()
    {
        ScriptedLedger measured = Market(130);
        XahauMarketOptions options = new() { BookDepth = 50 };
        await LoadAsync(measured, options, BuyUsd());

        ScriptedLedger ledger = Market(130);
        LedgerReader reader = await LedgerReader.OpenAsync(
            ledger.Client(), options with { MaxRequests = measured.Requests.Count }, default);
        MarketState state = await MarketLoader.LoadAsync(reader, [BuyUsd()], options, default);
        MarketNeed end = MarketNeed.EndOfBook(XahauIssue.Native, UsdIssue);

        MarketState deeper = await MarketLoader.DeepenAsync(reader, state, [end], 400, default);

        Assert.IsFalse(deeper.IsKnown(end));
        Assert.AreEqual(50, deeper.Book(end).Offers.Count);
        Assert.AreEqual(measured.Requests.Count, ledger.Requests.Count);
    }
}
