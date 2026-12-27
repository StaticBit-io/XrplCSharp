using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Amounts;
using Xrpl.Client;
using Xrpl.Models.Common;
using Xrpl.Models.Ledger;
using Xrpl.Models.Methods;
using Xrpl.Models.Transactions;
using Xrpl.Sugar;
using Xrpl.Wallet;

using static Xrpl.Models.Common.Common;
using static XrplTests.Xrpl.ClientLib.Integration.BookCrossingHarness;

namespace XrplTests.Xrpl.ClientLib.Integration;

/// <summary>
/// Senders so near their reserve that half an owner reserve decides: the node drops a used ticket and
/// the offer named by <c>OfferSequence</c> from the owner count before it asks how much XRP the sender
/// can spend.
/// </summary>
[TestClass]
public class TestIReserveCrossing
{
    private static IXrplClient client;
    private static BookCrossingHarness dex;
    private static readonly TestNodeType nodeType = IntegrationTestConfig.CurrentNodeType;

    [ClassInitialize]
    public static async Task ClassInitializeAsync(TestContext testContext)
    {
        client = await IntegrationTestConfig.CreateClientAsync(nodeType);
        dex = new BookCrossingHarness(client, nodeType);
    }

    [ClassCleanup]
    public static void ClassCleanup() => client?.Dispose();

    /// <summary>A book that sells USD for XRP at 1:1, a sender, and the node's reserves in drops.</summary>
    private sealed record Market(XrplWallet Gateway, XrplWallet Sender, XrplWallet Receiver, IssuedCurrency Usd, long Base, long Increment);

    private static async Task<Market> Open(long depth = 100_000_000)
    {
        XrplWallet[] w = await dex.Wallets(4);
        XrplWallet gw = w[0], maker = w[1], sender = w[2], receiver = w[3];
        IssuedCurrency usd = Iou("USD", gw);
        await dex.Issuer(gw);
        await dex.Trusts((maker, usd), (receiver, usd));
        await dex.Pays((gw, maker, Amount(usd, "500")));
        await dex.Offer(maker, Amount(usd, Usd(depth)), Drops(depth));

        DexSnapshot snapshot = await DexSnapshot.FromNodeAsync(client, sender.ClassicAddress, usd, Xrp);
        return new Market(gw, sender, receiver, usd, (long)snapshot.ReserveBase, (long)snapshot.ReserveIncrement);
    }

    private static string Usd(long drops) => (drops / 1_000_000m).ToString(CultureInfo.InvariantCulture);

    private static long Held(XrplAmount drops) => (long)drops.StMantissa;

    private static async Task<(long Balance, uint OwnerCount)> Account(XrplWallet wallet)
    {
        AccountInfo info = await client.AccountInfo(new AccountInfoRequest(wallet.ClassicAddress)
        {
            LedgerIndex = new LedgerIndex(LedgerIndexType.Validated),
        }).Typed();
        return (long.Parse(info.AccountData.Balance.Value, CultureInfo.InvariantCulture), info.AccountData.OwnerCount ?? 0);
    }

    private static async Task<uint> Ticket(XrplWallet wallet)
    {
        TicketCreate filled = await client.Autofill(new TicketCreate { Account = wallet.ClassicAddress, TicketCount = 1 });
        await client.SubmitAndWait(filled, wallet, false);
        return filled.Sequence.Value + 1;
    }

    /// <summary>Sends away what the sender holds above <paramref name="balance"/> drops.</summary>
    private static async Task LeaveOnly(Market market, long balance)
    {
        Payment payment = await client.Autofill(new Payment
        {
            Account = market.Sender.ClassicAddress,
            Destination = market.Gateway.ClassicAddress,
            Amount = Drops(1).ToCurrency(),
        });
        long fee = long.Parse(payment.Fee.Value, CultureInfo.InvariantCulture);
        long held = (await Account(market.Sender)).Balance;
        payment.Amount = Drops(held - balance - fee).ToCurrency();
        await client.SubmitAndWait(payment, market.Sender, false);
        Assert.AreEqual(balance, (await Account(market.Sender)).Balance, "the setup");
    }

    /// <summary>An offer that would sell ten owner reserves of XRP at the book's price, more than the sender has.</summary>
    private static OfferCreate SellXrp(Market market, uint? ticket = null, uint? cancel = null, OfferCreateFlags flags = OfferCreateFlags.tfImmediateOrCancel) => new OfferCreate
    {
        Account = market.Sender.ClassicAddress,
        TakerPays = Amount(market.Usd, Usd(10 * market.Increment)).ToCurrency(),
        TakerGets = Drops(10 * market.Increment).ToCurrency(),
        TicketSequence = ticket,
        OfferSequence = cancel,
        Flags = flags,
    };

    private static async Task AssertOwnerCount(Market market, DexSnapshot after, uint expected)
    {
        Assert.AreEqual(expected, (await Account(market.Sender)).OwnerCount, "the ledger");
        Assert.AreEqual(expected, after.Accounts.Single(a => a.Address == market.Sender.ClassicAddress).OwnerCount, "the snapshot rolled forward");
    }

    /// <summary>A resting offer of the sender's that nothing crosses.</summary>
    private static Task<uint> RestingOffer(Market market) =>
        dex.OfferWithSequence(market.Sender, Drops(market.Increment), Amount(market.Usd, "1000"));

    private static async Task SellsDownTo(Market market, long balance, uint? ticket, uint? cancel, uint ownerCount)
    {
        OfferCrossingResult result = await dex.CrossAndCompare(market.Sender, SellXrp(market, ticket, cancel));

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        long fee = balance - Held(result.Paid) - (await Account(market.Sender)).Balance;
        Assert.AreEqual(balance - fee - market.Base - ownerCount * market.Increment, Held(result.Paid), "all above the reserve");
        await AssertOwnerCount(market, result.SnapshotAfter, ownerCount);
    }

    [TestMethod]
    public async Task ATicketFreesItsReserveBeforeTheCrossing()
    {
        Market market = await Open();
        await dex.Trust(market.Sender, market.Usd);
        uint ticket = await Ticket(market.Sender);
        long balance = market.Base + 2 * market.Increment + market.Increment / 2;
        await LeaveOnly(market, balance);

        await SellsDownTo(market, balance, ticket, null, 1);
    }

    [TestMethod]
    public async Task ACancelledOfferFreesItsReserveBeforeTheCrossing()
    {
        Market market = await Open();
        await dex.Trust(market.Sender, market.Usd);
        uint resting = await RestingOffer(market);
        long balance = market.Base + 2 * market.Increment + market.Increment / 2;
        await LeaveOnly(market, balance);

        await SellsDownTo(market, balance, null, resting, 1);
    }

    [TestMethod]
    public async Task ATicketAndACancelledOfferBothFreeTheirReserves()
    {
        Market market = await Open();
        await dex.Trust(market.Sender, market.Usd);
        uint resting = await RestingOffer(market);
        uint ticket = await Ticket(market.Sender);
        long balance = market.Base + 3 * market.Increment + market.Increment / 2;
        await LeaveOnly(market, balance);

        await SellsDownTo(market, balance, ticket, resting, 1);
    }

    [TestMethod]
    public async Task AKilledOfferConsumesTheTicketAndCancelsNothing()
    {
        Market market = await Open();
        await dex.Trust(market.Sender, market.Usd);
        uint resting = await RestingOffer(market);
        uint ticket = await Ticket(market.Sender);
        await LeaveOnly(market, market.Base + 3 * market.Increment + market.Increment / 2);

        OfferCrossingResult result = await dex.CrossAndCompare(market.Sender, SellXrp(market, ticket, resting, OfferCreateFlags.tfFillOrKill));

        Assert.AreEqual("tecKILLED", result.EngineResult);
        await AssertOwnerCount(market, result.SnapshotAfter, 2);
    }

    [TestMethod]
    public async Task ASenderWithOnlyATicketPlacesAnOfferWithIt()
    {
        Market market = await Open();
        uint ticket = await Ticket(market.Sender);
        await LeaveOnly(market, market.Base + market.Increment + market.Increment / 2);

        // Nothing crosses, so the reserve for the offer alone decides.
        OfferCrossingResult result = await dex.CrossAndCompare(market.Sender, new OfferCreate
        {
            Account = market.Sender.ClassicAddress,
            TakerPays = Amount(market.Usd, "1000").ToCurrency(),
            TakerGets = Drops(market.Increment).ToCurrency(),
            TicketSequence = ticket,
        });

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        await AssertOwnerCount(market, result.SnapshotAfter, 1);
    }

    [TestMethod]
    public async Task APaymentThroughABookWithATicketSpendsTheFreedReserve()
    {
        Market market = await Open();
        uint ticket = await Ticket(market.Sender);
        long balance = market.Base + market.Increment + market.Increment / 2;
        await LeaveOnly(market, balance);

        PaymentFlowResult result = await dex.PayAndCompare(market.Sender, new Payment
        {
            Account = market.Sender.ClassicAddress,
            Destination = market.Receiver.ClassicAddress,
            Amount = Amount(market.Usd, Usd(10 * market.Increment)).ToCurrency(),
            SendMax = Drops(10 * market.Increment).ToCurrency(),
            Flags = PaymentFlags.tfPartialPayment,
            TicketSequence = ticket,
        });

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        long fee = balance - Held(result.Paid.Value) - (await Account(market.Sender)).Balance;
        Assert.AreEqual(balance - fee - market.Base, Held(result.Paid.Value), "all above the reserve");
        await AssertOwnerCount(market, result.SnapshotAfter, 0);
    }

    [TestMethod]
    public async Task ADirectXrpPaymentWithATicketSpendsTheFreedReserve()
    {
        Market market = await Open();
        uint ticket = await Ticket(market.Sender);
        await LeaveOnly(market, market.Base + market.Increment + market.Increment / 2);

        PaymentFlowResult result = await dex.PayAndCompare(market.Sender, new Payment
        {
            Account = market.Sender.ClassicAddress,
            Destination = market.Receiver.ClassicAddress,
            Amount = Drops(market.Increment).ToCurrency(),
            TicketSequence = ticket,
        });

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        await AssertOwnerCount(market, result.SnapshotAfter, 0);
    }

    [TestMethod]
    public async Task AnExpiredCredentialFreesItsReserveBeforeTheCrossing()
    {
        Market market = await Open();
        XrplWallet owner = market.Gateway;
        string domain = await dex.Domain(owner, (owner, "OLD"), (owner, "KYC"));
        await dex.Trust(market.Sender, market.Usd);
        uint expiration = await dex.LastCloseTime() + 30;
        await dex.Credential(owner, market.Sender, "OLD", expiration);
        await dex.Credential(owner, market.Sender, "KYC");
        await dex.Offer(owner, Amount(market.Usd, "100"), Drops(100_000_000), domainId: domain);
        long balance = market.Base + 3 * market.Increment + market.Increment / 2;
        await LeaveOnly(market, balance);
        await dex.WaitForCloseAfter(expiration);

        OfferCreate offer = SellXrp(market);
        offer.DomainID = domain;
        OfferCrossingResult result = await dex.CrossAndCompare(market.Sender, offer);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        long fee = balance - Held(result.Paid) - (await Account(market.Sender)).Balance;
        Assert.AreEqual(balance - fee - market.Base - 2 * market.Increment, Held(result.Paid), "all above the reserve");
        await AssertOwnerCount(market, result.SnapshotAfter, 2);
    }

    [TestMethod]
    public async Task APaymentPresentingAnExpiredCredentialDeletesIt()
    {
        Market market = await Open();
        await dex.Trust(market.Sender, market.Usd);
        uint expiration = await dex.LastCloseTime() + 30;
        await dex.Credential(market.Gateway, market.Sender, "OLD", expiration);
        await dex.WaitForCloseAfter(expiration);

        PaymentFlowResult result = await dex.PayAndCompare(market.Sender, new Payment
        {
            Account = market.Sender.ClassicAddress,
            Destination = market.Receiver.ClassicAddress,
            Amount = Amount(market.Usd, "1").ToCurrency(),
            SendMax = Drops(2_000_000).ToCurrency(),
            CredentialIDs = new List<string> { CredentialId(market.Sender, market.Gateway, "OLD") },
        });

        Assert.AreEqual("tecEXPIRED", result.EngineResult);
        Assert.AreEqual(0, result.SnapshotAfter.Credentials.Count);
        await AssertOwnerCount(market, result.SnapshotAfter, 1);
    }

    [TestMethod]
    public async Task TheRemainderIsPlacedAfterACancellationNearTheReserve()
    {
        Market market = await Open(depth: 1_000_000);
        await dex.Trust(market.Sender, market.Usd);
        uint resting = await RestingOffer(market);
        await LeaveOnly(market, market.Base + 2 * market.Increment + market.Increment / 2);

        OfferCrossingResult result = await dex.CrossAndCompare(market.Sender, SellXrp(market, cancel: resting, flags: 0));

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        await AssertOwnerCount(market, result.SnapshotAfter, 2);
    }

    [TestMethod]
    public async Task AnOfferSequenceThatIsGoneFreesNothing()
    {
        Market market = await Open();
        await dex.Trust(market.Sender, market.Usd);
        uint gone = await RestingOffer(market);
        await dex.Submit(new OfferCancel { Account = market.Sender.ClassicAddress, OfferSequence = gone }, market.Sender);
        uint ticket = await Ticket(market.Sender);
        long balance = market.Base + 2 * market.Increment + market.Increment / 2;
        await LeaveOnly(market, balance);

        await SellsDownTo(market, balance, ticket, gone, 1);
    }

    [TestMethod]
    public async Task AnOfferWithATicketIsRefusedWhenTheFreedReserveIsNotEnough()
    {
        Market market = await Open();
        await dex.Fund(market.Gateway, market.Sender, market.Usd, "5");
        uint ticket = await Ticket(market.Sender);

        // A payment keeps the reserve of the line and the ticket; only a fee goes below it.
        await LeaveOnly(market, market.Base + 2 * market.Increment);
        await dex.Submit(
            new AccountSet { Account = market.Sender.ClassicAddress, Fee = Drops(market.Increment / 2).ToCurrency() },
            market.Sender);

        OfferCrossingResult result = await dex.CrossAndCompare(market.Sender, new OfferCreate
        {
            Account = market.Sender.ClassicAddress,
            TakerPays = Drops(1_000_000_000).ToCurrency(),
            TakerGets = Amount(market.Usd, "1").ToCurrency(),
            TicketSequence = ticket,
        });

        Assert.AreEqual("tecINSUF_RESERVE_OFFER", result.EngineResult);
        await AssertOwnerCount(market, result.SnapshotAfter, 1);
    }

    [TestMethod]
    public async Task AnOfferPlacedBehindTheUnreadPartOfABookIsReported()
    {
        XrplWallet[] w = await dex.Wallets(4);
        XrplWallet gw = w[0], alice = w[1], other = w[2], bob = w[3];
        IssuedCurrency usd = Iou("USD", gw);
        await dex.Issuer(gw);
        await dex.Trusts((alice, usd), (other, usd), (bob, usd));
        await dex.Pays((gw, alice, Amount(usd, "100")), (gw, other, Amount(usd, "100")));
        await dex.Offer(alice, Amount(usd, "1"), Drops(1_000_000));
        await dex.Offer(other, Amount(usd, "10"), Drops(11_000_000));

        // Read one offer deep: the one at 1.1 XRP stays unread.
        DexSnapshot snapshot = await DexSnapshot.FromNodeAsync(client, bob.ClassicAddress, usd, Xrp, new DexSnapshotOptions { BookDepth = 1 });
        LedgerRules rules = await LedgerRules.FromNodeAsync(client);
        OfferCreate placed = await client.Autofill(new OfferCreate
        {
            Account = alice.ClassicAddress,
            TakerPays = Drops(10_000_000).ToCurrency(),
            TakerGets = Amount(usd, "5").ToCurrency(),
        });
        OfferCrossingResult first = OfferCreateCrossing.Cross(snapshot, placed, rules);
        await client.SubmitAndWait(placed, alice, false);

        OfferCreate buy = await client.Autofill(new OfferCreate
        {
            Account = bob.ClassicAddress,
            TakerPays = Amount(usd, "3").ToCurrency(),
            TakerGets = Drops(6_000_000).ToCurrency(),
        });
        OfferCrossingResult predicted = OfferCreateCrossing.Cross(first.SnapshotAfter, buy, rules);
        long before = (await Account(bob)).Balance;
        await client.SubmitAndWait(buy, bob, false);
        long paid = before - (await Account(bob)).Balance - long.Parse(buy.Fee.Value, CultureInfo.InvariantCulture);

        Assert.IsTrue(predicted.NeedsDeeperBooks);
        Assert.AreEqual(3_200_000, paid, "1 USD at 1 XRP and 2 USD at 1.1");
    }

    [TestMethod]
    public async Task TheOfferSequenceOfferBehindAPartlyReadBookIsReported()
    {
        XrplWallet[] w = await dex.Wallets(4);
        XrplWallet gw = w[0], sender = w[1], best = w[2], unread = w[3];
        IssuedCurrency usd = Iou("USD", gw);
        await dex.Issuer(gw);
        await dex.Trusts((sender, usd), (best, usd), (unread, usd));
        await dex.Pays((gw, sender, Amount(usd, "100")), (gw, best, Amount(usd, "100")), (gw, unread, Amount(usd, "100")));
        await dex.Offer(best, Amount(usd, "1"), Drops(1_000_000));
        await dex.Offer(unread, Amount(usd, "10"), Drops(11_000_000));
        uint own = await dex.OfferWithSequence(sender, Amount(usd, "5"), Drops(10_000_000));

        // Cancels its own offer at 2 XRP a dollar, deeper than the one offer read, and is killed.
        OfferCreate kill = new OfferCreate
        {
            Account = sender.ClassicAddress,
            TakerPays = Amount(usd, "1").ToCurrency(),
            TakerGets = Drops(1).ToCurrency(),
            OfferSequence = own,
            Flags = OfferCreateFlags.tfFillOrKill,
        };
        DexSnapshotOptions depth = new DexSnapshotOptions { BookDepth = 1 };
        OfferCrossingResult killed = await dex.CrossAndCompare(sender, kill, depth);

        OfferCreate buy = await client.Autofill(new OfferCreate
        {
            Account = sender.ClassicAddress,
            TakerPays = Amount(usd, "3").ToCurrency(),
            TakerGets = Drops(6_000_000).ToCurrency(),
        });
        LedgerRules rules = await LedgerRules.FromNodeAsync(client);
        OfferCrossingResult predicted = OfferCreateCrossing.Cross(killed.SnapshotAfter, buy, rules);
        long before = (await Account(sender)).Balance;
        await client.SubmitAndWait(buy, sender, false);
        long paid = before - (await Account(sender)).Balance - long.Parse(buy.Fee.Value, CultureInfo.InvariantCulture);

        Assert.AreEqual("tecKILLED", killed.EngineResult);
        Assert.IsFalse(killed.NeedsDeeperBooks);
        Assert.AreEqual(
            XrplQuality.FromAmounts(Drops(1_000_000), Amount(usd, "1")).Value,
            killed.SnapshotAfter.PartialBooks.Single().WorstReadQuality.Value.Value,
            "the boundary is the book's, not the cancelled offer's");
        Assert.IsTrue(predicted.NeedsDeeperBooks);
        Assert.AreEqual(3_200_000, paid, "1 USD at 1 XRP and 2 USD at 1.1");
    }
}
