using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Transactions;
using Xahau.Quotes;

using static Xahau.Engine.Tests.QuoteWorld;
using static Xahau.Engine.Tests.TraceWorld;

namespace Xahau.Engine.Tests;

/// <summary>Every public member of the quotes is called once: none is left without code.</summary>
[TestClass]
public class TestUQuoteApi
{
    [TestMethod]
    public async Task TestUEveryPublicMemberOfAQuoteIsCalled()
    {
        ScriptedLedger ledger = Market();
        ledger.Account(Other);
        IXahauClient client = ledger.Client();
        OfferCreate offer = Buy();
        Payment payment = Pay(Drops(2_000_000), sequence: 6);

        XahauMarket market = await XahauMarket.LoadAsync(client, [offer, payment], new XahauMarketOptions(), default);
        Assert.AreEqual(ScriptedLedger.Index, market.Base.Index);
        Assert.AreEqual(ScriptedLedger.Hash, market.Base.Hash);
        Assert.IsTrue(market.Base.CloseTime > DateTimeOffset.UnixEpoch);
        Assert.AreEqual(ForLedger, market.ForLedger);
        Assert.IsTrue(market.Rules.Enabled.Count > 0);
        Assert.AreEqual(0, market.Rules.Majorities.Count);
        Assert.AreEqual(0, market.Applied.Count);
        Assert.AreEqual(5u, market.NextSequence(Taker));
        Assert.AreEqual(Drops(100_000_000), market.BalanceOf(Taker, XahauIssue.Native));
        Assert.IsTrue(market.QualityOf(offer).Value > 0);
        Assert.AreEqual(Drops(5), market.LargestTakerGets(Drops(5)));

        XahauOfferQuote bought = market.Quote(offer);
        XahauPaymentQuote paid = bought.After.Quote(payment);
        XahauQuote either = market.Quote((XahauTransaction)offer);

        foreach (XahauQuote quote in new[] { bought, paid, either })
        {
            Assert.IsNotNull(quote.Transaction);
            Assert.AreEqual(ForLedger, quote.ForLedger);
            Assert.IsNotNull(quote.RestsOn);
            Assert.AreEqual("tesSUCCESS", quote.EngineResult);
            Assert.AreEqual(true, quote.IsApplied);
            Assert.IsNotNull(quote.Spent);
            Assert.IsNotNull(quote.Received);
            Assert.IsNotNull(quote.Offers);
            Assert.IsNotNull(quote.Accounts);
            Assert.IsNotNull(quote.Lines);
            Assert.AreEqual(0, quote.Reservations.Count);
            Assert.AreEqual(0, quote.UncertainAccounts.Count);
            Assert.AreEqual(0, quote.AcceptedAmendments.Count);
            Assert.IsNull(quote.LoadedPart);
            Assert.AreSame(quote, quote.RequireExact());
            Assert.AreSame(quote, quote.RequireSuccess());
            Assert.IsNotNull(quote.After);
        }
        Assert.IsNotNull(bought.ForecastTotal);
        Assert.IsNull(bought.Placed);
        Assert.AreEqual(true, bought.IsFilled);
        Assert.AreEqual(true, paid.IsDeliveredInFull);
        Assert.AreSame(bought, bought.RequireExact());
        Assert.AreSame(paid, paid.RequireSuccess());

        XahauOfferQuote one = await client.QuoteAsync(offer);
        XahauPaymentQuote two = await client.QuoteAsync(Pay(Drops(2_000_000)), new XahauMarketOptions(), default);
        IReadOnlyList<XahauQuote> plan = await client.QuoteAsync([offer, payment]);
        Assert.AreEqual(Text(bought), Text(one));
        Assert.AreEqual("tesSUCCESS", two.EngineResult);
        Assert.AreEqual(2, plan.Count);

        XahauPathQuotes paths = await client.QuotePathsAsync(Pay(Drops(2_000_000)), new XahauMarketOptions(), default);
        Assert.AreEqual(ForLedger, paths.Market.ForLedger);
        Assert.AreSame(paths.Quotes.Single(), paths.BestFullDelivery);
        // Of this scripted ledger every way is quoted; what an unquoted one has is in TestUQuotePaths.
        Assert.AreEqual(0, paths.Unquoted.Select(way => (way.Transaction, way.Error)).Count());
    }

    [TestMethod]
    public void TestUNothingOfTheQuotesIsLeftToBeWritten()
    {
        DirectoryInfo directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "XrplCSharp.sln")))
            directory = directory.Parent;
        Assert.IsNotNull(directory, "The tests have to run inside the repository.");

        string[] left = Directory.GetFiles(Path.Combine(directory.FullName, "Xahau", "Quotes"), "*.cs", SearchOption.AllDirectories)
            .Where(file => File.ReadAllText(file).Contains("NotImplementedException", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToArray();

        Assert.AreEqual(0, left.Length, string.Join(", ", left));
    }
}
