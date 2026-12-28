using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Quotes.Loading;
using Xahau.Wallet;

using static Xahau.Engine.Tests.QuoteWorld;
using static Xahau.Engine.Tests.TraceWorld;

namespace Xahau.Engine.Tests;

/// <summary>Asking the node for the paths of a payment and quoting the payment with each of them.</summary>
[TestClass]
public class TestUQuotePaths
{
    // The path of the direct book from XAH to USD, and the one over EUR.
    private static JsonArray Direct() => Ways(Way(Step("USD")));

    private static JsonArray OverEur() => Ways(Way(Step("EUR"), Step("USD")));

    private static JsonNode Step(string currency, string issuer = Gateway)
        => new JsonObject { ["currency"] = currency, ["issuer"] = issuer, ["type"] = 48 };

    private static JsonArray Way(params JsonNode[] steps) => new(steps);

    private static JsonArray Ways(params JsonArray[] ways) => new(ways.Cast<JsonNode>().ToArray());

    // The taker pays XAH, Other receives USD. A maker sells USD for XAH, EUR for XAH and USD for EUR; how much each of the
    // three offers gives, and for how many XAH the first two, is up to the test.
    private static ScriptedLedger Routes(
        string usd = "1000", long usdDrops = 1_000_000_000, string eur = "1000", long eurDrops = 1_000_000_000,
        string usdForEur = "1000")
    {
        ScriptedLedger ledger = Ledger();
        ledger.Account(Gateway);
        ledger.Account(Taker, 5_000_000_000);
        ledger.Account(Other);
        ledger.Line(Other, Gateway);
        ledger.Account(Maker, owners: 6);
        ledger.Line(Maker, Gateway, "100000", holderLimit: "1000000");
        ledger.Line(Maker, Gateway, "100000", currency: "EUR", holderLimit: "1000000");
        ledger.Offer(Maker, 100, Drops(usdDrops), InUsd(usd));
        ledger.Offer(Maker, 101, Drops(eurDrops), InEur(eur));
        ledger.Offer(Maker, 102, InEur(usdForEur), InUsd(usdForEur));
        return ledger;
    }

    private static Payment Order(
        string amount = "10", long sendMaxDrops = 1_000_000_000, PaymentFlags flags = PaymentFlags.None)
        => Pay(InUsd(amount), Drops(sendMaxDrops), flags: flags);

    private static ScriptedLedger With(ScriptedLedger ledger, params JsonArray[] alternatives)
    {
        ledger.Alternatives.AddRange(alternatives);
        return ledger;
    }

    private static string PathsOf(XahauPaymentQuote quote) => PathsOf(quote.Transaction);

    private static string PathsOf(Payment payment)
        => payment.Paths is null
            ? "default"
            : string.Join(';', payment.Paths.Select(path => string.Join(',', path.Select(step => step.Currency))));

    [TestMethod]
    [DataRow(PaymentFlags.None, 1)]
    [DataRow(PaymentFlags.tfNoRippleDirect, 0)]
    public async Task TestUWithoutAnAlternativeOnlyTheDefaultPathIsQuoted(PaymentFlags flags, int quotes)
    {
        ScriptedLedger ledger = Routes();
        Payment payment = Order(flags: flags);

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(payment);

        Assert.AreEqual(quotes, paths.Quotes.Count);
        Assert.AreEqual(0, paths.Unquoted.Count);
        Assert.AreEqual(ForLedger, paths.Market.ForLedger);
        Assert.AreEqual(0, paths.Market.Applied.Count);
        if (quotes == 0)
        {
            Assert.IsNull(paths.BestFullDelivery);
        }
        else
        {
            Assert.AreSame(payment, paths.Quotes[0].Transaction);
            Assert.AreSame(paths.Quotes[0], paths.BestFullDelivery);
        }
    }

    [TestMethod]
    public async Task TestUTheNodeIsAskedOnceAboutTheLedgerOfTheMarket()
    {
        ScriptedLedger ledger = With(Routes(), Direct());

        await ledger.Client().QuotePathsAsync(Order());

        CollectionAssert.AreEqual(
            new[] { "ledger", "ripple_path_find" }, ledger.Requests.Take(2).Select(sent => sent.Command).ToArray());
        Assert.AreEqual(1, ledger.Requests.Count(sent => sent.Command == "ripple_path_find"));
        Assert.AreEqual(1, ledger.Requests.Count(sent => sent.Command == "ledger"));
        Assert.AreEqual(ScriptedLedger.Hash, ledger.PathRequests[0].Ledger.LedgerHash);
        Assert.AreEqual(Taker, ledger.PathRequests[0].SourceAccount);
        Assert.AreEqual(Other, ledger.PathRequests[0].DestinationAccount);
        Assert.AreEqual(InUsd("10"), ledger.PathRequests[0].DestinationAmount);
    }

    // The node takes send_max only where the destination amount is -1 (PathRequest.cpp:328-335), so the asset that pays is
    // named by source_currencies. Without an issuer the node takes the sender, which stands for any issuer.
    [TestMethod]
    [DataRow("XAH", "XAH", null)]
    [DataRow("own EUR", "EUR", null)]
    [DataRow("EUR", "EUR", Gateway)]
    [DataRow("none", "USD", null)]
    public async Task TestUTheNodeIsAskedForThePayingAssetAlone(string sendMax, string currency, string issuer)
    {
        ScriptedLedger ledger = Routes();
        XahauAmount max = sendMax switch
        {
            "XAH" => Drops(1_000_000_000),
            "own EUR" => InEur("100", Taker),
            "EUR" => InEur("100"),
            _ => null,
        };

        await ledger.Client().QuotePathsAsync(Pay(InUsd("10"), max));

        XahauSourceCurrencyAssert(ledger, currency, issuer);
        Assert.IsNull(ledger.PathRequests[0].SendMax);
    }

    private static void XahauSourceCurrencyAssert(ScriptedLedger ledger, string currency, string issuer)
    {
        Models.Methods.XahauSourceCurrency source = ledger.PathRequests.Single().SourceCurrencies.Single();
        Assert.AreEqual(currency, source.Currency);
        Assert.AreEqual(issuer, source.Issuer);
    }

    [TestMethod]
    public async Task TestUTwoAlternativesThatTakeTheSameOfferAreEachQuotedAlone()
    {
        JsonArray both = Ways(Way(Step("USD")), Way(Step("EUR"), Step("USD")));
        ScriptedLedger ledger = With(Routes(usd: "10", usdDrops: 10_000_000, eurDrops: 3_000_000_000), Direct(), both);

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(Order(flags: PaymentFlags.tfNoRippleDirect));

        CollectionAssert.AreEqual(new[] { "USD", "USD;EUR,USD" }, paths.Quotes.Select(PathsOf).ToArray());
        foreach (XahauPaymentQuote quote in paths.Quotes)
        {
            Assert.AreEqual("tesSUCCESS", quote.EngineResult);
            Assert.AreEqual(Drops(10_000_000), quote.Spent);
            Assert.AreEqual(0, quote.RestsOn.Count);
        }
    }

    // The loader runs each alternative on the ledger as loaded, not one after the other: after the first the destination
    // could take no more, and the books of the second would not be asked for. A deeper load would repair that, so what
    // is looked at is the first load.
    [TestMethod]
    public async Task TestUTheAlternativesAreNotLoadedAsAPlan()
    {
        ScriptedLedger ledger = Routes();
        // Room for one of the two payments.
        ledger.Line(Other, Gateway, holderLimit: "10");
        Payment order = Order(flags: PaymentFlags.tfNoRippleDirect);
        Payment direct = order with { Paths = [[XahauPathStep.Create(null, "USD", Gateway)]] };
        Payment overEur = order with
        {
            Paths = [[XahauPathStep.Create(null, "EUR", Gateway), XahauPathStep.Create(null, "USD", Gateway)]],
        };
        XahauMarketOptions options = new();
        LedgerReader reader = await LedgerReader.OpenAsync(ledger.Client(), options, default);

        MarketState state = await MarketLoader.LoadAsync(
            reader, [direct, overEur], options, default, areAlternatives: true);

        XahauMarket market = XahauMarket.Loaded(state, XahauNetwork.Testnet);
        Assert.AreEqual("tesSUCCESS", market.Quote(direct).EngineResult);
        Assert.AreEqual("tesSUCCESS", market.Quote(overEur).EngineResult);
    }

    private static string PathsText(XahauPathQuotes paths)
        => string.Join('\n', paths.Quotes.Select(quote => $"{PathsOf(quote)}\n{Text(quote)}"));

    [TestMethod]
    public async Task TestUAnAlternativeThatFailsIsListed()
    {
        ScriptedLedger ledger = With(Routes(), Ways(Way(Step("JPY"), Step("USD"))), Direct());

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(Order(flags: PaymentFlags.tfNoRippleDirect));

        Assert.AreEqual(2, paths.Quotes.Count);
        Assert.AreEqual("tecPATH_PARTIAL", paths.Quotes[0].EngineResult);
        Assert.AreSame(paths.Quotes[1], paths.BestFullDelivery);
    }

    [TestMethod]
    public async Task TestUTheSamePathTwiceIsQuotedOnce()
    {
        ScriptedLedger ledger = With(Routes(), Direct(), new JsonArray(), Direct(), OverEur());

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(Order());

        CollectionAssert.AreEqual(new[] { "default", "USD", "EUR,USD" }, paths.Quotes.Select(PathsOf).ToArray());
    }

    // An empty set says that the default path does it, which this payment forbids.
    [TestMethod]
    public async Task TestUTheDefaultPathIsNotTriedWithNoRippleDirect()
    {
        ScriptedLedger ledger = With(Routes(), new JsonArray(), Direct());

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(Order(flags: PaymentFlags.tfNoRippleDirect));

        CollectionAssert.AreEqual(new[] { "USD" }, paths.Quotes.Select(PathsOf).ToArray());
    }

    // 90 of 100 for 100 XAH over EUR, and 1 for 1 XAH directly: which is better is the caller's matter.
    [TestMethod]
    public async Task TestUPartialDeliveriesAreNotRanked()
    {
        ScriptedLedger ledger = With(
            Routes(usd: "1", usdDrops: 1_000_000, eur: "90", eurDrops: 100_000_000), OverEur(), Direct());

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(Order(
            "100", 100_000_000, PaymentFlags.tfPartialPayment | PaymentFlags.tfNoRippleDirect));

        CollectionAssert.AreEqual(new[] { InUsd("90"), InUsd("1") }, paths.Quotes.Select(quote => quote.Received).ToArray());
        Assert.IsTrue(paths.Quotes.All(quote => quote.IsDeliveredInFull == false && quote.Reservations.Count == 0));
        Assert.IsNull(paths.BestFullDelivery);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TestUTheCheaperOfTwoFullDeliveriesIsTheBest(bool second)
    {
        // Over EUR a USD costs one XAH, directly two.
        ScriptedLedger ledger = Routes(usdDrops: 2_000_000_000);
        With(ledger, second ? [Direct(), OverEur()] : [OverEur(), Direct()]);

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(Order(flags: PaymentFlags.tfNoRippleDirect));

        Assert.AreEqual("EUR,USD", PathsOf(paths.BestFullDelivery));
        Assert.AreEqual(Drops(10_000_000), paths.BestFullDelivery.Spent);
        Assert.AreSame(paths.Quotes[second ? 1 : 0], paths.BestFullDelivery);
    }

    [TestMethod]
    public async Task TestUAQuoteWithAReservationIsNotChosen()
    {
        ScriptedLedger ledger = With(Routes(usdDrops: 2_000_000_000), Direct(), OverEur());
        // A hook of the destination is asked about for every way.
        ledger.Hook(Other, new string('C', 64));

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(Order(flags: PaymentFlags.tfNoRippleDirect));

        Assert.IsTrue(paths.Quotes.All(quote => quote.Reservations.Count == 1));
        Assert.IsNull(paths.BestFullDelivery);
    }

    [TestMethod]
    public async Task TestUAQuoteThatLacksSomethingIsNotChosenOverAnExactOne()
    {
        ScriptedLedger ledger = With(Routes(eurDrops: 2_000_000_000), Direct(), OverEur());
        // Two more levels of the direct book stand before the one that would fill: with a depth of one it is not read.
        ledger.Offer(Maker, 103, Drops(100_000), InUsd("1"));
        ledger.Offer(Maker, 104, Drops(100_000), InUsd("1"));

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(
            Order(flags: PaymentFlags.tfNoRippleDirect), new XahauMarketOptions { BookDepth = 1, MaxBookDepth = 1 });

        Assert.AreEqual(XahauReservationKind.NotEnoughLoaded, paths.Quotes[0].Reservations.Single().Kind);
        Assert.AreSame(paths.Quotes[1], paths.BestFullDelivery);
    }

    [TestMethod]
    public async Task TestUTheBooksOfTheAlternativesAreReadDeeper()
    {
        ScriptedLedger ledger = With(Routes(), Direct(), OverEur());
        // Cheaper than the direct offer of 1000 USD, so that they stand before it: 8 of the 10 USD come from them.
        for (uint i = 0; i < 80; i++)
            ledger.Offer(Maker, 200 + i, Drops(90_000), InUsd("0.1"));

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(
            Order(flags: PaymentFlags.tfNoRippleDirect), new XahauMarketOptions { BookDepth = 10 });

        Assert.IsTrue(paths.Quotes.All(quote => quote.EngineResult == "tesSUCCESS" && quote.Reservations.Count == 0), PathsText(paths));
        Assert.AreEqual(1, ledger.Requests.Count(sent => sent.Command == "ledger"));
        Assert.AreEqual(1, ledger.Requests.Count(sent => sent.Command == "ripple_path_find"));
    }

    // Offers with remarks of 16 KiB each: 60 of them taken are more metadata than a ledger takes.
    private static ScriptedLedger TooLargeOverEur()
    {
        ScriptedLedger ledger = With(Routes(usd: "60", usdDrops: 60_000_000), OverEur(), Direct());
        ledger.Cancel(LedgerIdOfOffer(102));
        JsonArray remarks = new(Enumerable.Range(0, 32).Select(number => (JsonNode)new JsonObject
        {
            ["Remark"] = new JsonObject
            {
                ["RemarkName"] = number.ToString("X2", System.Globalization.CultureInfo.InvariantCulture) + new string('A', 510),
                ["RemarkValue"] = new string('B', 512),
            },
        }).ToArray());
        for (uint i = 0; i < 60; i++)
            ledger.Entry(ledger.Offer(Maker, 300 + i, InEur("1"), InUsd("1")))["Remarks"] = remarks.DeepClone();
        return ledger;
    }

    private static string LedgerIdOfOffer(uint sequence) => Utils.LedgerIds.Offer(Maker, sequence);

    [TestMethod]
    public async Task TestUAnAlternativeThatCannotBeQuotedDoesNotTakeTheOthersWithIt()
    {
        ScriptedLedger ledger = TooLargeOverEur();

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(
            Order("60", flags: PaymentFlags.tfNoRippleDirect), new XahauMarketOptions { BookDepth = 100 });

        CollectionAssert.AreEqual(new[] { "USD" }, paths.Quotes.Select(PathsOf).ToArray());
        XahauUnquotedPath unquoted = paths.Unquoted.Single();
        Assert.AreEqual("EUR,USD", PathsOf(unquoted.Transaction));
        Assert.IsInstanceOfType<XahauQuoteUnsupportedException>(unquoted.Error);
        Assert.AreSame(paths.Quotes[0], paths.BestFullDelivery);
    }

    // A path set that the wallet would not sign, here seven paths where six are the most.
    [TestMethod]
    public async Task TestUAnAlternativeThatTheWalletWouldNotSignIsUnquoted()
    {
        JsonArray seven = Ways(Enumerable.Range(0, 7).Select(_ => Way(Step("USD"))).ToArray());
        ScriptedLedger ledger = With(Routes(), seven, seven.DeepClone().AsArray(), Direct());

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(Order());

        Assert.AreEqual(2, paths.Quotes.Count);
        Assert.IsInstanceOfType<XahauTransactionException>(paths.Unquoted.Single().Error);
        Assert.AreEqual(7, paths.Unquoted.Single().Transaction.Paths.Count);
    }

    [TestMethod]
    [DataRow("ledger_hash")]
    [DataRow("ledger_index")]
    [DataRow("validated")]
    [DataRow("source_account")]
    [DataRow("destination_account")]
    [DataRow("alternatives")]
    [DataRow("paths_computed")]
    [DataRow("step")]
    public async Task TestUAnAnswerThatIsNotAboutThisOrCannotBeReadEndsTheCall(string what)
    {
        ScriptedLedger ledger = With(Routes(), Direct());
        ledger.Tamper = (sent, answer) =>
        {
            if (sent.Command != "ripple_path_find")
                return answer;
            switch (what)
            {
                case "ledger_hash": answer[what] = new string('B', 64); break;
                case "ledger_index": answer[what] = ScriptedLedger.Index + 1; break;
                case "validated": answer[what] = false; break;
                case "source_account": answer[what] = Maker; break;
                case "destination_account": answer[what] = Maker; break;
                case "alternatives": answer.Remove(what); break;
                case "paths_computed": answer["alternatives"][0].AsObject().Remove(what); break;
                default: answer["alternatives"][0]["paths_computed"][0][0] = new JsonObject { ["type"] = 48 }; break;
            }
            return answer;
        };

        XahauMarketLoadException error = await Assert.ThrowsExactlyAsync<XahauMarketLoadException>(
            () => ledger.Client().QuotePathsAsync(Order()));

        Assert.AreEqual("ripple_path_find", error.Command);
    }

    // A search that the node refuses must not pass for one that found nothing.
    [TestMethod]
    public async Task TestUAnErrorOfTheSearchGivesNoQuotes()
    {
        ScriptedLedger ledger = Routes();
        ledger.Tamper = (sent, answer) => sent.Command == "ripple_path_find"
            ? new JsonObject { ["error"] = "tooBusy", ["error_code"] = 9, ["status"] = "error" }
            : answer;

        XahauNodeException error = await Assert.ThrowsExactlyAsync<XahauNodeException>(
            () => ledger.Client().QuotePathsAsync(Order()));

        Assert.AreEqual("tooBusy", error.Error);
    }

    [TestMethod]
    public async Task TestURequestsThatDoNotReachToTheSearchGiveNoQuotes()
    {
        ScriptedLedger ledger = Routes();

        await Assert.ThrowsExactlyAsync<XahauMarketLoadException>(
            () => ledger.Client().QuotePathsAsync(Order(), new XahauMarketOptions { MaxRequests = 1 }));

        Assert.AreEqual(1, ledger.Requests.Count);
    }

    [TestMethod]
    public async Task TestUWhatCannotBeAskedIsRefusedBeforeTheFirstRequest()
    {
        ScriptedLedger ledger = Routes();
        IXahauClient client = ledger.Client();
        Payment withPaths = Pay(InUsd("10"), Drops(1), paths: [XahauPathStep.Create(null, "USD", Gateway)]);

        ArgumentException paths = await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.QuotePathsAsync(withPaths));
        StringAssert.Contains(paths.Message, "Paths");
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.QuotePathsAsync(Order() with { Paths = [] }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.QuotePathsAsync(Order() with { Fee = null }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.QuotePathsAsync(Order() with { Sequence = null }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => client.QuotePathsAsync(Order(), new XahauMarketOptions { BookDepth = 100, MaxBookDepth = 50 }));
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => client.QuotePathsAsync(null));
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => ((IXahauClient)null).QuotePathsAsync(Order()));

        Assert.AreEqual(0, ledger.Requests.Count);
    }

    // The node takes no paths for XAH sent as XAH (Payment.cpp:177-184), so there is nothing to ask for.
    [TestMethod]
    public async Task TestUForXahAloneNoPathIsAskedFor()
    {
        ScriptedLedger ledger = Routes();

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(Pay(Drops(2_000_000)));

        Assert.AreEqual("tesSUCCESS", paths.BestFullDelivery.EngineResult);
        Assert.AreEqual(1, paths.Quotes.Count);
        Assert.IsFalse(ledger.Requests.Any(sent => sent.Command == "ripple_path_find"));
    }

    // To oneself in one currency only a payment with paths can be sent (Payment.cpp:159).
    [TestMethod]
    public async Task TestUAPaymentToOneselfInOneCurrencyHasNoDefaultPath()
    {
        ScriptedLedger ledger = With(Routes(), new JsonArray(), Ways(Way(Step("EUR"), Step("USD", Gateway))));
        ledger.Account(Fourth);
        Payment payment = Pay(InUsd("1"), InUsd("2", Fourth), destination: Taker);
        ledger.Line(Taker, Gateway, "5");

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(payment with { SendMax = InUsd("2") });

        CollectionAssert.AreEqual(new[] { "EUR,USD" }, paths.Quotes.Select(PathsOf).ToArray());
    }

    // Without a SendMax the most that is paid is Amount, in the sender's own name (Payment.cpp:56-63): a way that costs
    // more, here for the fee of the issuer, does not succeed.
    [TestMethod]
    public async Task TestUWithoutSendMaxNoMoreThanTheAmountIsPaid()
    {
        ScriptedLedger ledger = Routes();
        ledger.Account(Gateway, transferRate: 1_010_000_000);
        ledger.Line(Taker, Gateway, "50");

        XahauPathQuotes paths = await ledger.Client().QuotePathsAsync(Pay(InUsd("10")));

        Assert.AreEqual("tecPATH_PARTIAL", paths.Quotes.Single().EngineResult);
        Assert.IsNull(paths.BestFullDelivery);
    }
}
