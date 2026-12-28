using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Engine;
using Xahau.Hooks;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Transactions;
using Xahau.Quotes;
using Xahau.Quotes.Loading;
using Xahau.Utils;

using Xrpl.Amounts;

using static Xahau.Engine.Tests.QuoteWorld;
using static Xahau.Engine.Tests.TraceWorld;

namespace Xahau.Engine.Tests;

/// <summary>Which hooks listen, and what a quote then does not promise.</summary>
[TestClass]
public class TestUQuoteReservations
{
    private const uint Collect = 0x00000004;
    private const uint TshCollect = 0x02000000;
    private const uint DepositAuth = 0x01000000;
    private const uint DefaultRipple = 0x00800000;

    // Zero means every type but SetHook; a mask that runs on nothing is made by the library.
    private static readonly string Everything = new('0', 64);
    private static readonly string OnPayment = HookMask.RunOn(XahauTransactionType.Payment).ToString();
    private static readonly string OnOffer = HookMask.RunOn(XahauTransactionType.OfferCreate).ToString();
    private static readonly string Nothing = HookMask.RunOn().ToString();

    // ----- which hooks listen -----

    [TestMethod]
    [DataRow("install direction", "Incoming")]
    [DataRow("install direction", "Outgoing")]
    [DataRow("install HookOn", "Incoming")]
    [DataRow("install HookOn", "Outgoing")]
    [DataRow("definition direction", "Incoming")]
    [DataRow("definition direction", "Outgoing")]
    [DataRow("definition HookOn", "Incoming")]
    [DataRow("definition HookOn", "Outgoing")]
    public void TestUTheFirstMaskThatIsThereDecides(string first, string direction)
    {
        bool incoming = direction == "Incoming";
        // The level under test names Payment alone for the direction asked; everything below it runs on nothing, and so
        // does the other direction of the same level.
        int level = first switch
        {
            "install direction" => 0,
            "install HookOn" => 1,
            "definition direction" => 2,
            _ => 3,
        };
        string Directional(int at, bool forIncoming)
            => at < level ? null : at > level ? Nothing : forIncoming == incoming ? OnPayment : Nothing;
        string Plain(int at) => at < level ? null : at > level ? Nothing : OnPayment;

        InstalledHook installed = new()
        {
            HookHash = new string('B', 64),
            HookOnIncoming = Directional(0, true),
            HookOnOutgoing = Directional(0, false),
            HookOn = Plain(1),
        };
        HookDefinitionEntry definition = new()
        {
            HookOnIncoming = Directional(2, true),
            HookOnOutgoing = Directional(2, false),
            HookOn = Plain(3),
        };
        HookDirection asked = incoming ? HookDirection.Incoming : HookDirection.Outgoing;

        Assert.IsTrue(HookListeners.Listens(installed, definition, asked, XahauTransactionType.Payment));
        Assert.IsFalse(HookListeners.Listens(installed, definition, asked, XahauTransactionType.OfferCreate));
    }

    [TestMethod]
    public void TestUWithoutAMaskAHookListensToEveryTypeButSetHook()
    {
        InstalledHook installed = new() { HookHash = new string('B', 64) };
        HookDefinitionEntry definition = new();

        foreach (HookDirection direction in new[] { HookDirection.Incoming, HookDirection.Outgoing })
        {
            Assert.IsTrue(HookListeners.Listens(installed, definition, direction, XahauTransactionType.Payment));
            Assert.IsTrue(HookListeners.Listens(installed, definition, direction, XahauTransactionType.OfferCreate));
            Assert.IsFalse(HookListeners.Listens(installed, definition, direction, XahauTransactionType.SetHook));
        }
    }

    [TestMethod]
    public void TestUTheNameOfAHookIsNotLookedAt()
        => Assert.IsTrue(HookListeners.Listens(
            new InstalledHook { HookHash = new string('B', 64), HookName = "41" }, new HookDefinitionEntry(),
            HookDirection.Outgoing, XahauTransactionType.Payment));

    [TestMethod]
    public void TestUAnEmptyPositionAndAHookWithoutDefinitionDoNotListen()
    {
        Assert.IsFalse(HookListeners.Listens(
            new InstalledHook(), new HookDefinitionEntry(), HookDirection.Outgoing, XahauTransactionType.Payment));
        // The node skips a position whose definition the ledger does not have (applyHook, executeHookChain).
        Assert.IsFalse(HookListeners.Listens(
            new InstalledHook { HookHash = new string('B', 64) }, null, HookDirection.Outgoing, XahauTransactionType.Payment));
        Assert.IsFalse(HookListeners.Collects(new InstalledHook(), new HookDefinitionEntry { Flags = Collect }));
        Assert.IsFalse(HookListeners.Collects(new InstalledHook { HookHash = new string('B', 64) }, null));
    }

    [TestMethod]
    [DataRow(null, 4u, true)]
    [DataRow(null, 1u, false)]
    [DataRow(1u, 4u, false)]
    [DataRow(4u, 1u, true)]
    public void TestUTheFlagsOfTheInstallationStandBeforeThoseOfTheDefinition(uint? installed, uint definition, bool collects)
        => Assert.AreEqual(collects, HookListeners.Collects(
            new InstalledHook { HookHash = new string('B', 64), Flags = installed }, new HookDefinitionEntry { Flags = definition }));

    // ----- sender and destination -----

    [TestMethod]
    public async Task TestUWithoutAHookThereIsNoReservation()
    {
        XahauOfferQuote quote = await QuoteAsync(Market(), Buy());

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(0, quote.Reservations.Count);
        Assert.AreEqual(0, quote.UncertainAccounts.Count);
        quote.RequireSuccess();
    }

    [TestMethod]
    public async Task TestUAHookOfTheSenderThatListensToPaymentsSaysNothingOfAnOffer()
    {
        ScriptedLedger ledger = Market();
        Hooked(ledger, Taker, hookOn: OnPayment);

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy());

        Assert.AreEqual(0, quote.Reservations.Count);
        Assert.AreEqual(0, quote.UncertainAccounts.Count);
    }

    [TestMethod]
    public async Task TestUAHookOfTheSenderCanRefuse()
    {
        ScriptedLedger ledger = Market();
        Hooked(ledger, Taker, hookOn: Everything);

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy());

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        AssertReserved(quote, XahauReservationKind.HookCanRefuse, Taker);
        CollectionAssert.AreEqual(new[] { Taker }, quote.UncertainAccounts.ToArray());
        Assert.IsFalse(quote.Reservations.Single(r => r.Kind == XahauReservationKind.HookCanRefuse).Detail.Contains(Taker));
        Assert.ThrowsExactly<XahauQuoteNotExactException>(() => quote.RequireExact(XahauAccepted.RefusalBy(Taker)));
        quote.RequireSuccess(XahauAccepted.RefusalBy(Taker), XahauAccepted.ReserveChangeBy(Taker));
    }

    [TestMethod]
    [DataRow("incoming", true)]
    [DataRow("outgoing", false)]
    public async Task TestUTheDestinationOfAPaymentIsAskedForWhatComesIn(string direction, bool listens)
    {
        ScriptedLedger ledger = Market();
        ledger.Account(Other);
        Hooked(
            ledger, Other,
            incoming: direction == "incoming" ? Everything : Nothing, outgoing: direction == "incoming" ? Nothing : Everything);

        XahauPaymentQuote quote = await QuoteAsync(ledger, Pay(Drops(2_000_000)));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        if (listens)
        {
            AssertReserved(quote, XahauReservationKind.HookCanRefuse, Other);
            CollectionAssert.AreEqual(new[] { Other }, quote.UncertainAccounts.ToArray());
            quote.RequireSuccess(XahauAccepted.RefusalBy(Other));
        }
        else
        {
            Assert.AreEqual(0, quote.Reservations.Count);
        }
    }

    [TestMethod]
    public async Task TestUBothPartiesOfAPaymentAreNamedAndEachHasToBeAccepted()
    {
        ScriptedLedger ledger = Market();
        ledger.Account(Other);
        Hooked(ledger, Taker);
        Hooked(ledger, Other);

        XahauPaymentQuote quote = await QuoteAsync(ledger, Pay(Drops(2_000_000)));

        CollectionAssert.AreEquivalent(
            new[] { Taker, Other },
            quote.Reservations.Single(r => r.Kind == XahauReservationKind.HookCanRefuse).Accounts.ToArray());
        XahauQuoteNotExactException left = Assert.ThrowsExactly<XahauQuoteNotExactException>(
            () => quote.RequireExact(XahauAccepted.RefusalBy(Taker), XahauAccepted.ReserveChangeBy(Taker)));
        CollectionAssert.AreEqual(new[] { Other }, left.Reservations.Single().Accounts.ToArray());
    }

    [TestMethod]
    public async Task TestUAHookedSenderThatSellsXahCanHaveItsReserveChanged()
    {
        ScriptedLedger ledger = Market();
        Hooked(ledger, Taker);

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy());

        AssertReserved(quote, XahauReservationKind.HookCanChangeReserve, Taker);
        AssertReserved(quote, XahauReservationKind.HookCanRefuse, Taker);
        Assert.AreEqual(2, quote.Reservations.Count);
    }

    [TestMethod]
    public async Task TestUAHookedSenderThatPlacesATokenOfferCanHaveItsReserveChanged()
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Line(Taker, Gateway, "5");
        Hooked(ledger, Taker);

        XahauOfferQuote quote = await QuoteAsync(ledger, Offer(Drops(1_000_000), InUsd("1")));

        Assert.IsNotNull(quote.Placed);
        AssertReserved(quote, XahauReservationKind.HookCanChangeReserve, Taker);
    }

    [TestMethod]
    public async Task TestUAHookedSenderThatSellsATokenAtOnceHasNothingAtStake()
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Line(Taker, Gateway, "5");
        ledger.Account(Maker, owners: 2);
        ledger.Offer(Maker, 100, InUsd("1"), Drops(1_000_000));
        Hooked(ledger, Taker);

        XahauOfferQuote quote = await QuoteAsync(
            ledger, Offer(Drops(1_000_000), InUsd("1"), flags: OfferCreateFlags.tfImmediateOrCancel));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(Drops(1_000_000), quote.Received);
        Assert.AreEqual(XahauReservationKind.HookCanRefuse, quote.Reservations.Single().Kind);
    }

    // ----- when no hook runs -----

    [TestMethod]
    public async Task TestUARefusalOfTheChecksHasNoHookReservation()
    {
        ScriptedLedger ledger = Market();
        Hooked(ledger, Taker);

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy(sequence: 4));

        Assert.AreEqual("tefPAST_SEQ", quote.EngineResult);
        Assert.AreEqual(0, quote.Reservations.Count);
        Assert.AreEqual(0, quote.UncertainAccounts.Count);
    }

    // The reserve of one owner is 1.2 XAH: at that balance and five drops more the fee of ten is the difference between
    // something to spend before it and nothing after it.
    [TestMethod]
    [DataRow(1_200_000, false)]
    [DataRow(1_200_005, true)]
    public async Task TestUAnUnfundedOfferIsRefusedBeforeOrAfterTheHooks(int drops, bool hooksRan)
    {
        ScriptedLedger ledger = Market(takerDrops: drops);
        Hooked(ledger, Taker);

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy());

        Assert.AreEqual("tecUNFUNDED_OFFER", quote.EngineResult);
        Assert.AreEqual(hooksRan, quote.Reservations.Any(r => r.Kind == XahauReservationKind.HookCanRefuse));
        Assert.AreEqual(hooksRan ? 1 : 0, quote.UncertainAccounts.Count);
        if (!hooksRan)
            Assert.AreEqual(0, quote.Reservations.Count);
    }

    [TestMethod]
    public async Task TestUNoPermissionFromPreclaimHasNoHookReservation()
    {
        ScriptedLedger ledger = Market();
        Hooked(ledger, Taker);
        string others = ledger.Offer(Maker, 200, InUsd("1"), Drops(5_000_000));

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy() with { OfferId = others });

        Assert.AreEqual("tecNO_PERMISSION", quote.EngineResult);
        Assert.AreEqual(0, quote.Reservations.Count);
    }

    [TestMethod]
    public async Task TestUNoPermissionFromTheEngineFollowsTheHooks()
    {
        ScriptedLedger ledger = Market();
        ledger.Account(Other, drops: 100_000_000, flags: DepositAuth);
        Hooked(ledger, Other);

        XahauPaymentQuote quote = await QuoteAsync(ledger, Pay(Drops(2_000_000)));

        Assert.AreEqual("tecNO_PERMISSION", quote.EngineResult);
        AssertReserved(quote, XahauReservationKind.HookCanRefuse, Other);
    }

    // The rules of the wallet refuse all that preflight does, so no quote reaches such a code. What keeps the hooks out
    // of it is that the engine then never gets past the checks, which is what a quote goes by.
    [TestMethod]
    public async Task TestUATemOfPreflightNeverGetsToWhereHooksRun()
    {
        XahauMarket market = await LoadAsync(Market(), Buy());
        DexTrace offer = new() { Stage = DexStage.Checks };
        DexTrace payment = new() { Stage = DexStage.Checks };

        string refusedOffer = OfferCreateCrossing.Run(
            market.State.Snapshot,
            new OfferCreateCrossing.Order
            {
                Account = Taker, TakerPays = Xah(0), TakerGets = Amount(Usd(), "1"), Sequence = 5,
            },
            market.State.Context.Rules.Rules, offer).EngineResult;
        string refusedPayment = PaymentFlow.Run(
            market.State.Snapshot,
            new PaymentFlow.PaymentOrder
            {
                Account = Taker, Destination = Taker, Amount = Xah(1), Sequence = 5,
            },
            market.State.Context.Rules.Rules, payment).EngineResult;

        StringAssert.StartsWith(refusedOffer, "tem");
        StringAssert.StartsWith(refusedPayment, "tem");
        Assert.AreNotEqual(DexStage.Apply, offer.Stage);
        Assert.AreNotEqual(DexStage.Apply, payment.Stage);
    }

    [TestMethod]
    public async Task TestUATemOfTheEngineItselfComesAfterTheHooks()
    {
        ScriptedLedger ledger = Market();
        ledger.Account(Other);
        ledger.Line(Other, Gateway);
        ledger.Line(Taker, Gateway, "5");
        Hooked(ledger, Taker);

        XahauPaymentQuote quote = await QuoteAsync(
            ledger, Pay(InUsd("1"), InUsd("1"), flags: PaymentFlags.tfNoRippleDirect));

        Assert.AreEqual("temRIPPLE_EMPTY", quote.EngineResult);
        // A hook of the sender runs before the engine and can turn this into tecHOOK_REJECTED, which charges the fee.
        AssertReserved(quote, XahauReservationKind.HookCanRefuse, Taker);
    }

    // ----- hooks after the engine -----

    [TestMethod]
    [DataRow(true, true, true)]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    public async Task TestUACollectorOfACrossedTokenIsUncertain(bool tshCollect, bool collects, bool uncertain)
    {
        ScriptedLedger ledger = Market();
        ledger.Account(Gateway, flags: tshCollect ? TshCollect : 0);
        Hooked(ledger, Gateway, flags: collects ? Collect : 1u);

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy());

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.AreEqual(0, quote.Reservations.Count);
        CollectionAssert.AreEqual(uncertain ? new[] { Gateway } : Array.Empty<string>(), quote.UncertainAccounts.ToArray());
    }

    [TestMethod]
    public async Task TestUACollectorThatDoesNotListenToTheTypeIsNotUncertain()
    {
        ScriptedLedger ledger = Market();
        ledger.Account(Gateway, flags: TshCollect);
        Hooked(ledger, Gateway, incoming: OnPayment, outgoing: Everything, flags: Collect);

        Assert.AreEqual(0, (await QuoteAsync(ledger, Buy())).UncertainAccounts.Count);
    }

    [TestMethod]
    public async Task TestUAnOwnerWhoseOfferWasOnlyRemovedIsNotUncertain()
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Account(Maker, owners: 2);
        ledger.Line(Maker, Gateway, "5");
        ledger.Offer(Maker, 100, Drops(1_000_000), InUsd("1"));
        // An owner without funds, whose offer is in front and only removed.
        ledger.Account(Fourth, flags: TshCollect, owners: 2);
        ledger.Line(Fourth, Gateway, "0");
        ledger.Offer(Fourth, 100, Drops(500_000), InUsd("1"));
        Hooked(ledger, Fourth, flags: Collect);

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy());

        Assert.IsTrue(quote.Offers.Any(offer => offer.Owner == Fourth && offer.Change == XahauOfferChange.Unfunded));
        Assert.AreEqual(0, quote.UncertainAccounts.Count);
    }

    // The node runs no collect call for the account that sends (Transactor.cpp:2003-2010).
    [TestMethod]
    public async Task TestUTheSenderCollectsNothingFromItsOwnTransaction()
    {
        ScriptedLedger ledger = Market();
        ledger.Account(Taker, flags: TshCollect);
        Hooked(ledger, Taker, incoming: Everything, outgoing: Nothing, flags: Collect);

        XahauOfferQuote quote = await QuoteAsync(ledger, Buy());

        Assert.AreEqual(0, quote.Reservations.Count);
        Assert.AreEqual(0, quote.UncertainAccounts.Count);
    }

    // The hooks of the maker are loaded for its own transaction, the second; without lsfTshCollect they are not run for
    // the first.
    [TestMethod]
    public async Task TestUAnAccountWithoutTshCollectIsNotNamedThoughItsHooksAreLoaded()
    {
        ScriptedLedger ledger = Market();
        Hooked(ledger, Maker, incoming: Everything, outgoing: Nothing, flags: Collect);
        OfferCreate first = Buy();
        OfferCreate second = Offer(Drops(1_000_000), InUsd("1"), account: Maker);
        XahauMarket market = await LoadAsync(ledger, first, second);

        Assert.AreEqual(0, market.Quote(first).UncertainAccounts.Count);
    }

    // The maker takes and gives the same USD in one payment, so that its line of it ends as it began. The node writes
    // the line all the same and names one side of it (ApplyViewBase.cpp:179-272), which can be the issuer of the USD,
    // whose only lines are that one.
    [TestMethod]
    public async Task TestUTheIssuerOfALineThatEndsAsItBeganIsUncertain()
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Account(Fourth, flags: TshCollect);
        ledger.Account(Other);
        ledger.Line(Other, Gateway, currency: "GBP");
        ledger.Line(Taker, Gateway, "10", currency: "EUR");
        ledger.Account(Maker, owners: 5);
        ledger.Line(Maker, Gateway, currency: "EUR");
        ledger.Line(Maker, Fourth, "10");
        ledger.Line(Maker, Gateway, "10", currency: "GBP");
        XahauAmount gbp = XahauAmount.Issued("GBP", Gateway, "1");
        ledger.Offer(Maker, 100, InEur("1"), InUsd("1", Fourth));
        ledger.Offer(Maker, 101, InUsd("1", Fourth), gbp);
        Hooked(ledger, Fourth, hash: new string('D', 64), flags: Collect);

        XahauPaymentQuote quote = await QuoteAsync(ledger, Pay(
            gbp, InEur("1"),
            paths: new[] { XahauPathStep.Create(null, "USD", Fourth), XahauPathStep.Create(null, "GBP", Gateway) }));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.IsFalse(quote.Lines.Any(line => line.Account == Fourth || line.Peer == Fourth), "The line ends as it began.");
        CollectionAssert.Contains(quote.UncertainAccounts.ToArray(), Fourth);
    }

    // The node compares the lines a transaction wrote with its own view of them, in which a deleted line is not there
    // any more, so that such a line names nobody (ApplyViewBase.cpp:201-204).
    [TestMethod]
    public async Task TestUADeletedLineNamesNobody()
    {
        ScriptedLedger ledger = Market(offers: 0);
        SellerOfItsLastUsd(ledger);
        ledger.Offer(Maker, 100, Drops(1_000_000), InUsd("1"));
        Hooked(ledger, Maker, incoming: Everything, outgoing: Nothing, flags: Collect);
        OfferCreate first = Buy();
        OfferCreate second = Offer(Drops(1_000_000), InUsd("1"), account: Maker);
        XahauMarket market = await LoadAsync(ledger, first, second);

        XahauOfferQuote one = market.Quote(first);

        Assert.AreEqual("tesSUCCESS", one.EngineResult);
        Assert.IsNull(LineOf(one, Maker).Balance, "The line is deleted.");
        Assert.AreEqual(0, one.UncertainAccounts.Count);
        Assert.AreEqual(0, one.After.Quote(second).Reservations.Count);
    }

    [TestMethod]
    public async Task TestUADeletedLineBesideAChangedOneLeavesTheAccountUncertain()
    {
        ScriptedLedger ledger = Market(offers: 0);
        SellerOfItsLastUsd(ledger);
        ledger.Line(Maker, Gateway, "0", currency: "EUR");
        ledger.Line(Taker, Gateway, "5", currency: "EUR");
        ledger.Offer(Maker, 100, InEur("1"), InUsd("1"));
        Hooked(ledger, Maker, incoming: Everything, outgoing: Nothing, flags: Collect);

        XahauOfferQuote quote = await QuoteAsync(ledger, Offer(InUsd("1"), InEur("1")));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        Assert.IsNull(LineOf(quote, Maker).Balance, "The line of the USD is deleted.");
        CollectionAssert.AreEqual(new[] { Maker }, quote.UncertainAccounts.ToArray());
    }

    // ----- the reserve of a destination -----

    // A payment of XAH of no more than the base reserve passes the deposit authorization of an account that holds no
    // more than that: its balance decides (Payment.cpp, verifyDepositPreauth and the exception before it).
    [TestMethod]
    [DataRow(100_000_000, "tecNO_PERMISSION")]
    [DataRow(900_000, "tesSUCCESS")]
    public async Task TestUTheReserveOfAHookedDestinationCanDecideADirectPayment(int drops, string code)
    {
        ScriptedLedger ledger = Market();
        ledger.Account(Other, drops: drops, flags: DepositAuth);
        Hooked(ledger, Other);

        XahauPaymentQuote quote = await QuoteAsync(ledger, Pay(Drops(500_000)));

        Assert.AreEqual(code, quote.EngineResult);
        AssertReserved(quote, XahauReservationKind.HookCanRefuse, Other);
        AssertReserved(quote, XahauReservationKind.HookCanChangeReserve, Other);
    }

    [TestMethod]
    public async Task TestUTheReserveOfAHookedDestinationThatGivesXahInItsOwnOfferCounts()
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Line(Taker, Gateway, "5");
        ledger.Account(Other, owners: 2);
        ledger.Line(Other, Gateway);
        ledger.Offer(Other, 100, InUsd("1"), Drops(1_000_000));
        Hooked(ledger, Other);

        XahauPaymentQuote quote = await QuoteAsync(ledger, Pay(Drops(1_000_000), InUsd("1")));

        Assert.AreEqual("tesSUCCESS", quote.EngineResult);
        AssertReserved(quote, XahauReservationKind.HookCanChangeReserve, Other);
    }

    // ----- a plan -----

    [TestMethod]
    public async Task TestUWhatFollowsAQuoteThatAHookCanRefuseIsNotExact()
    {
        ScriptedLedger ledger = TwoTraders();
        Hooked(ledger, Taker);
        OfferCreate first = Buy();
        OfferCreate second = Offer(InEur("1"), InUsd("1"), account: Other);
        XahauMarket market = await LoadAsync(ledger, first, second);

        XahauOfferQuote one = market.Quote(first);
        one.RequireSuccess(XahauAccepted.RefusalBy(Taker), XahauAccepted.ReserveChangeBy(Taker));
        XahauOfferQuote two = one.After.Quote(second);

        XahauReservation doubt = two.Reservations.Single();
        Assert.AreEqual(XahauReservationKind.StateNotExact, doubt.Kind);
        CollectionAssert.AreEqual(new[] { Taker }, doubt.Accounts.ToArray());
        CollectionAssert.AreEqual(new[] { Taker }, two.UncertainAccounts.ToArray());
        Assert.ThrowsExactly<XahauQuoteNotExactException>(
            () => two.RequireExact(XahauAccepted.RefusalBy(Taker), XahauAccepted.ReserveChangeBy(Taker)));
        // Alone on the market it is exact.
        Assert.AreEqual(0, market.Quote(second).Reservations.Count);
        // And so it stays, step by step.
        XahauOfferQuote three = two.After.Quote(Offer(InEur("1"), InUsd("1"), account: Other, sequence: 6));
        Assert.AreEqual(XahauReservationKind.StateNotExact, three.Reservations.Single().Kind);
    }

    // The sender collects nothing here: the owner of the first offer does, and its second transaction compares its fee
    // with a balance that the collect call has lowered, on either side of the fee.
    [TestMethod]
    [DataRow(10, "tecKILLED")]
    [DataRow(200_000_000, "terINSUF_FEE_B")]
    public async Task TestUAnUncertainAccountComparesItsFeeWithAnUncertainBalance(int fee, string code)
    {
        ScriptedLedger ledger = Market(offers: 0);
        ledger.Account(Maker, flags: TshCollect, owners: 2);
        ledger.Line(Maker, Gateway, "1000");
        ledger.Offer(Maker, 100, Drops(1_000_000), InUsd("1"));
        Hooked(ledger, Maker, incoming: Everything, outgoing: Nothing, flags: Collect);
        OfferCreate first = Buy();
        OfferCreate second = Offer(
            Drops(1_000_000), InUsd("1"), account: Maker, flags: OfferCreateFlags.tfImmediateOrCancel, fee: fee);
        XahauMarket market = await LoadAsync(ledger, first, second);

        XahauOfferQuote one = market.Quote(first);
        Assert.AreEqual(0, one.Reservations.Count);
        CollectionAssert.AreEqual(new[] { Maker }, one.UncertainAccounts.ToArray());
        XahauOfferQuote two = one.After.Quote(second);

        Assert.AreEqual(code, two.EngineResult);
        XahauReservation doubt = two.Reservations.Single();
        Assert.AreEqual(XahauReservationKind.StateNotExact, doubt.Kind);
        CollectionAssert.AreEqual(new[] { Maker }, doubt.Accounts.ToArray());
    }

    [TestMethod]
    public async Task TestUACollectorOfOneQuoteDoesNotDoubtAnotherAccount()
    {
        ScriptedLedger ledger = TwoTraders();
        ledger.Account(Gateway, flags: TshCollect);
        Hooked(ledger, Gateway, flags: Collect);
        OfferCreate first = Buy();
        OfferCreate second = Offer(InEur("1"), InUsd("1"), account: Other);
        XahauMarket market = await LoadAsync(ledger, first, second);

        XahauOfferQuote one = market.Quote(first);
        XahauOfferQuote two = one.After.Quote(second);

        Assert.AreEqual(0, two.Reservations.Count);
        CollectionAssert.AreEqual(new[] { Gateway }, two.UncertainAccounts.ToArray(), "It stays uncertain.");
    }

    [TestMethod]
    public async Task TestUARefusalThatRestsOnAnUncertainBalanceDoubtsWhatFollows()
    {
        ScriptedLedger ledger = TwoTraders();
        ledger.Account(Maker, drops: 5, flags: TshCollect, owners: 2);
        ledger.Line(Maker, Gateway, "1000");
        Hooked(ledger, Maker, flags: Collect);
        OfferCreate first = Buy();
        // Its fee is above what the maker has: a transaction that no ledger takes, on a balance that is not certain.
        OfferCreate second = Offer(Drops(1_000_000), InUsd("1"), account: Maker, fee: 2_000_000);
        OfferCreate third = Offer(InEur("1"), InUsd("1"), account: Other);
        XahauMarket market = await LoadAsync(ledger, first, second, third);

        XahauOfferQuote two = market.Quote(first).After.Quote(second);
        Assert.AreEqual("terINSUF_FEE_B", two.EngineResult);
        Assert.AreEqual(XahauReservationKind.StateNotExact, two.Reservations.Single().Kind);
        XahauOfferQuote three = two.After.Quote(third);

        Assert.AreEqual(XahauReservationKind.StateNotExact, three.Reservations.Single().Kind);
    }

    // ----- what was not loaded -----

    [TestMethod]
    [DataRow("sender account")]
    [DataRow("owner account")]
    [DataRow("line")]
    [DataRow("book")]
    [DataRow("ticket")]
    [DataRow("offer to cancel")]
    [DataRow("preauthorization")]
    [DataRow("hook of the sender")]
    [DataRow("definition of the sender")]
    [DataRow("hook of the destination")]
    [DataRow("definition of the destination")]
    [DataRow("hook of a collector")]
    public async Task TestUWhatWasNotLoadedIsSaidAndNothingElse(string what)
    {
        string mine = new('B', 64);
        string theirs = new('C', 64);
        ScriptedLedger ledger = Market(offers: 1);
        ledger.Account(Other, flags: DepositAuth);
        ledger.Account(Taker, owners: 2);
        ledger.Ticket(Taker, 3);
        ledger.Preauth(Other, Taker);
        Hooked(ledger, Taker, hash: mine);
        Hooked(ledger, Other, hash: theirs);
        ledger.Account(Gateway, flags: TshCollect);
        Hooked(ledger, Gateway, hash: new string('D', 64), flags: Collect);
        string named = ledger.Offer(Taker, 3, InEur("1"), Drops(1_000_000));

        bool pays = what is "preauthorization" or "hook of the destination" or "definition of the destination";
        XahauTransaction transaction = pays
            ? Pay(Drops(2_000_000))
            : Buy() with
            {
                Sequence = what == "ticket" ? null : 5,
                TicketSequence = what == "ticket" ? 3u : null,
                OfferId = what == "offer to cancel" ? named : null,
            };
        XahauMarket market = await LoadAsync(ledger, transaction);
        Assert.IsNotNull(market.Quote(transaction).EngineResult);

        MarketNeed missing = what switch
        {
            "sender account" => MarketNeed.Account(Taker),
            "owner account" => MarketNeed.Account(Maker),
            "line" => MarketNeed.Line(Maker, Gateway, "USD"),
            "book" => MarketNeed.Book(XahauIssue.Native, UsdIssue),
            "ticket" => MarketNeed.Ticket(Taker, 3),
            "offer to cancel" => MarketNeed.OfferToCancel(named),
            "preauthorization" => MarketNeed.DepositPreauth(Other, Taker),
            "hook of the sender" => MarketNeed.Hook(Taker),
            "definition of the sender" => MarketNeed.HookDefinition(mine),
            "hook of the destination" => MarketNeed.Hook(Other),
            "definition of the destination" => MarketNeed.HookDefinition(theirs),
            _ => MarketNeed.Hook(Gateway),
        };
        XahauQuote quote = Without(market, missing).Quote(transaction);

        Assert.IsNull(quote.EngineResult);
        XahauReservation only = quote.Reservations.Single();
        Assert.AreEqual(XahauReservationKind.NotEnoughLoaded, only.Kind);
        Assert.AreEqual(0, quote.UncertainAccounts.Count);
        Assert.IsNull(quote.Spent);
        Assert.AreEqual(0, quote.Accounts.Count + quote.Lines.Count + quote.Offers.Count);
        if (what is "hook of the sender" or "hook of a collector" or "definition of the destination")
        {
            // The engine had all it needs: what it gives is shown, and is not the result.
            Assert.AreEqual("tesSUCCESS", quote.LoadedPart.EngineResult);
            Assert.IsNotNull(quote.LoadedPart.Spent);
            Assert.IsNotNull(quote.LoadedPart.Received);
        }
        if (what is "sender account" or "ticket")
            Assert.IsNull(quote.LoadedPart, "The checks before the engine could not be made.");
    }

    [TestMethod]
    public async Task TestUALoadedPartOfAnOfferSaysWhatItGives()
    {
        ScriptedLedger ledger = Market(offers: 130, takerDrops: 1_000_000_000);
        OfferCreate offer = Buy("120");
        XahauMarket market = await LoadAsync(ledger, offer);

        XahauOfferQuote quote = market.Quote(offer);

        Assert.AreEqual(XahauReservationKind.NotEnoughLoaded, quote.Reservations.Single().Kind);
        Assert.AreEqual("tesSUCCESS", quote.LoadedPart.EngineResult);
        Assert.AreEqual(Drops(50_000_000), quote.LoadedPart.Spent);
        Assert.AreEqual(InUsd("50"), quote.LoadedPart.Received);
    }

    // ----- helpers -----

    // A maker that collects, whose line of USD is at its defaults and goes when the 1 USD in it is sold.
    private static void SellerOfItsLastUsd(ScriptedLedger ledger)
    {
        ledger.Account(Maker, flags: TshCollect | DefaultRipple, owners: 3);
        ledger.Line(Maker, Gateway, "1", holderLimit: "0");
    }

    private static ScriptedLedger TwoTraders()
    {
        ScriptedLedger ledger = Market(offers: 1);
        ledger.Account(Other);
        ledger.Line(Other, Gateway, "10");
        return ledger;
    }

    private static void Hooked(
        ScriptedLedger ledger, string account, string hash = null, string hookOn = null, string incoming = null,
        string outgoing = null, uint flags = 1)
    {
        hash ??= new string(account == Taker ? 'B' : account == Gateway ? 'D' : 'C', 64);
        ledger.Hook(account, hash);
        JsonObject definition = ledger.Entry(LedgerIds.HookDefinition(hash));
        definition["Flags"] = flags;
        if (hookOn is not null)
            definition["HookOn"] = hookOn;
        if (incoming is not null)
            definition["HookOnIncoming"] = incoming;
        if (outgoing is not null)
            definition["HookOnOutgoing"] = outgoing;
    }

    private static XahauMarket Without(XahauMarket market, MarketNeed missing)
    {
        MarketState state = market.State;
        MarketState without = new(
            state.Context,
            state.Entries.Where(pair => pair.Key != missing).ToDictionary(pair => pair.Key, pair => pair.Value),
            state.Books.Where(pair => pair.Key != missing).ToDictionary(pair => pair.Key, pair => pair.Value),
            Array.Empty<MarketNeed>());
        return new XahauMarket(market.Base, market.Rules, Array.Empty<XahauTransaction>(), XahauNetwork.Testnet, without);
    }

    private static void AssertReserved(XahauQuote quote, XahauReservationKind kind, params string[] accounts)
        => CollectionAssert.AreEqual(
            accounts, quote.Reservations.Single(r => r.Kind == kind).Accounts.ToArray(), kind.ToString());
}
