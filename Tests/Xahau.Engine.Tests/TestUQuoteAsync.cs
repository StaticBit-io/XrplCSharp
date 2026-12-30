using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Quotes.Loading;
using Xahau.Utils;

using static Xahau.Engine.Tests.QuoteWorld;
using static Xahau.Engine.Tests.TraceWorld;

namespace Xahau.Engine.Tests;

/// <summary>Loading and quoting in one call, with books read deeper while that helps.</summary>
[TestClass]
public class TestUQuoteAsync
{
    private static ScriptedLedger Deep() => Market(offers: 130, takerDrops: 1_000_000_000);

    [TestMethod]
    public async Task TestUABookIsReadDeeperUntilTheTransactionFits()
    {
        ScriptedLedger ledger = Deep();

        XahauOfferQuote quote = await ledger.Client().QuoteAsync(Buy("120"));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(0, quote.Reservations.Count);
        Assert.AreEqual(InUsd("120"), quote.Received);
        Assert.AreEqual(Drops(120_000_000), quote.Spent);
        Assert.AreEqual(1, ledger.Requests.Count(sent => sent.Command == "ledger"), "One ledger for every round.");
    }

    [TestMethod]
    public async Task TestUABookIsNotReadPastTheGreatestDepth()
    {
        ScriptedLedger ledger = Deep();

        XahauOfferQuote quote = await ledger.Client().QuoteAsync(Buy("120"), new XahauMarketOptions { MaxBookDepth = 60 });

        Assert.AreEqual(XahauReservationKind.NotEnoughLoaded, quote.Reservations.Single().Kind);
        Assert.AreEqual(Drops(60_000_000), quote.LoadedPart.Spent);
    }

    [TestMethod]
    public async Task TestUTheRequestsEndTheDeepening()
    {
        ScriptedLedger first = Deep();
        await first.Client().QuoteAsync(Buy("120"), new XahauMarketOptions { MaxBookDepth = 50 });
        int firstRound = first.Requests.Count;

        ScriptedLedger ledger = Deep();
        XahauOfferQuote quote = await ledger.Client().QuoteAsync(
            Buy("120"), new XahauMarketOptions { MaxRequests = firstRound + 1 });

        Assert.AreEqual(XahauReservationKind.NotEnoughLoaded, quote.Reservations.Single().Kind);
        Assert.IsTrue(ledger.Requests.Count <= firstRound + 1);
    }

    [TestMethod]
    public async Task TestUAPlanBeginsAgainAndTheFirstStaysAsItWas()
    {
        ScriptedLedger ledger = Deep();
        OfferCreate first = Buy("1");
        OfferCreate second = Buy("120", sequence: 6);

        IReadOnlyList<XahauQuote> plan = await ledger.Client().QuoteAsync([first, second]);

        Assert.AreEqual(2, plan.Count);
        Assert.IsTrue(plan.All(step => step.EngineResult == "tesSUCCESS" && step.Reservations.Count == 0));
        Assert.AreSame(first, plan[0].Transaction);
        Assert.AreSame(second, plan[1].Transaction);
        CollectionAssert.AreEqual(new XahauTransaction[] { first }, plan[1].RestsOn.ToArray());
        Assert.AreEqual(Drops(120_000_000), plan[1].Spent);
        Assert.AreEqual(Text(await Deep().Client().QuoteAsync(first)), Text(plan[0]));
    }

    [TestMethod]
    public async Task TestUAPlanEndsAtTheFirstQuoteThatIsNotKnown()
    {
        ScriptedLedger ledger = Deep();

        IReadOnlyList<XahauQuote> plan = await ledger.Client().QuoteAsync(
            [Buy("1"), Buy("120", sequence: 6), Buy("1", sequence: 7)], new XahauMarketOptions { MaxBookDepth = 60 });

        Assert.AreEqual(2, plan.Count);
        Assert.AreEqual("tesSUCCESS", plan[0].EngineResult);
        Assert.IsNull(plan[1].EngineResult);
    }

    [TestMethod]
    public async Task TestUAPlanGoesOnAfterAFailure()
    {
        IReadOnlyList<XahauQuote> plan = await Market().Client().QuoteAsync([Buy(sequence: 4), Buy()]);

        Assert.AreEqual("tefPAST_SEQ", plan[0].EngineResult);
        Assert.AreEqual("tesSUCCESS", plan[1].EngineResult);
    }

    [TestMethod]
    public async Task TestUAPaymentIsDeepenedToo()
    {
        ScriptedLedger ledger = Deep();
        ledger.Account(Other);
        ledger.Line(Other, Gateway);

        XahauPaymentQuote quote = await ledger.Client().QuoteAsync(Pay(InUsd("120"), Drops(200_000_000)));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(Drops(120_000_000), quote.Spent);
    }

    [TestMethod]
    public async Task TestUAnErrorOfTheNodeInALaterRoundGivesNoQuote()
    {
        ScriptedLedger first = Deep();
        await first.Client().QuoteAsync(Buy("120"), new XahauMarketOptions { MaxBookDepth = 50 });
        int firstRound = first.Requests.Count;

        ScriptedLedger ledger = Deep();
        ledger.Tamper = (_, answer) => ledger.Requests.Count <= firstRound
            ? answer
            : new JsonObject { ["error"] = "lgrNotFound", ["error_code"] = 21, ["status"] = "error" };

        await Assert.ThrowsExactlyAsync<XahauNodeException>(() => ledger.Client().QuoteAsync(Buy("120")));
    }

    [TestMethod]
    public async Task TestUNothingIsSentForATransactionThatCannotBeQuoted()
    {
        ScriptedLedger ledger = Market();
        IXahauClient client = ledger.Client();

        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.QuoteAsync(Buy() with { Fee = null }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.QuoteAsync(Buy() with { Sequence = null }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => client.QuoteAsync([Buy(), Buy(sequence: 6) with { Fee = null }]));
        await Assert.ThrowsExactlyAsync<XahauQuoteUnsupportedException>(
            () => client.QuoteAsync(Buy() with { AccountTxnId = new string('1', 64) }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.QuoteAsync(Array.Empty<XahauTransaction>()));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.QuoteAsync(
            [new OfferCancel { Account = Taker, OfferSequence = 1, Sequence = 5, Fee = Drops(10) }]));
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => client.QuoteAsync(Buy(), new XahauMarketOptions { BookDepth = 100, MaxBookDepth = 50 }));
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => client.QuoteAsync((OfferCreate)null));
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => ((IXahauClient)null).QuoteAsync(Buy()));

        Assert.AreEqual(0, ledger.Requests.Count);
    }

    [TestMethod]
    public async Task TestUCancellationEndsTheDeepening()
    {
        ScriptedLedger ledger = Deep();
        using CancellationTokenSource source = new();
        ledger.OnRequest = sent =>
        {
            if (sent.Command == "ledger_data")
                source.Cancel();
        };

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => ledger.Client().QuoteAsync(Buy("120"), cancellationToken: source.Token));
    }

    // A line that holds locked XAH but does not say how much is unknown; here the node gives it whole the second time,
    // which the deeper load asks for. No book is lacking.
    [TestMethod]
    public async Task TestUAnObjectThatIsLackingIsAskedForAgain()
    {
        ScriptedLedger ledger = Market();
        string line = LedgerIds.RippleState(Maker, Gateway, "USD");
        ledger.Tamper = (sent, answer) =>
        {
            if (sent.What == line && ledger.Requests.Count(one => one.What == line) == 1)
                answer["node"]["LockCount"] = 1;
            return answer;
        };

        XahauOfferQuote quote = await ledger.Client().QuoteAsync(Buy());

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(0, quote.Reservations.Count);
        Assert.AreEqual(2, ledger.Requests.Count(sent => sent.What == line));
    }

    [TestMethod]
    [DataRow("Account")]
    [DataRow("Line")]
    [DataRow("Hook")]
    public async Task TestUAnObjectCanBeHadUntilItIsThere(string kind)
    {
        XahauMarket market = await LoadAsync(Market(), Buy());
        MarketNeed Need(string account) => kind switch
        {
            "Account" => MarketNeed.Account(account),
            "Line" => MarketNeed.Line(account, Gateway, "USD"),
            _ => MarketNeed.Hook(account),
        };

        // Of the maker the account and the line are loaded; its hooks are not, as it does not collect.
        Assert.IsTrue(XahauQuoting.CanBeHad(market.State, Need(Fourth), 50));
        string loaded = kind == "Hook" ? Taker : Maker;
        Assert.IsFalse(XahauQuoting.CanBeHad(market.State, Need(loaded), 400));
    }

    // The engine can say that a book has to be read further without naming one. No quote of the library comes to that:
    // the recorder names the book wherever the engine says it.
    [TestMethod]
    public async Task TestUWithoutANameEveryBookReadInPartIsReadFurther()
    {
        ScriptedLedger ledger = Deep();
        ledger.Account(Other);
        XahauMarket market = await LoadAsync(ledger, Buy("1"), Offer(InEur("1"), Drops(1_000_000), sequence: 6));
        MarketNeed partial = MarketNeed.EndOfBook(XahauIssue.Native, UsdIssue);

        CollectionAssert.AreEqual(new[] { partial }, XahauQuoting.Wanted(market.State, []).ToArray());
        Assert.IsTrue(XahauQuoting.CanBeHad(market.State, partial, 100));
        Assert.IsFalse(XahauQuoting.CanBeHad(market.State, partial, 50));
        MarketNeed[] named = [MarketNeed.Account(Fourth)];
        CollectionAssert.AreEqual(named, XahauQuoting.Wanted(market.State, named).ToArray());
    }

    // Above the bound on the bytes of the metadata a quote throws, also one that was read deeper to get there.
    [TestMethod]
    public async Task TestUAQuoteThatIsTooLargeAfterDeepeningThrows()
    {
        ScriptedLedger ledger = Market(offers: 60, takerDrops: 1_000_000_000);
        JsonArray remarks = new(Enumerable.Range(0, 32).Select(number => (JsonNode)new JsonObject
        {
            ["Remark"] = new JsonObject
            {
                ["RemarkName"] = number.ToString("X2", CultureInfo.InvariantCulture) + new string('A', 510),
                ["RemarkValue"] = new string('B', 512),
            },
        }).ToArray());
        foreach (JsonObject entry in ledger.Book(XahauIssue.Native, UsdIssue))
            entry["Remarks"] = remarks.DeepClone();

        await Assert.ThrowsExactlyAsync<XahauQuoteUnsupportedException>(() => ledger.Client().QuoteAsync(Buy("60")));
    }
}
