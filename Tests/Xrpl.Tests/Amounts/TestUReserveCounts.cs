using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xrpl.Amounts;
using Xrpl.Models.Common;
using Xrpl.Models.Transactions;
using Xrpl.Sugar;
using Xrpl.Utils;
using Xrpl.Utils.Hashes;
using Xrpl.Wallet;

using static Xrpl.Models.Common.Common;

namespace XrplTests.Xrpl.Amounts;

/// <summary>
/// The owner count the reserve is computed from, for a sender half an owner reserve above a
/// threshold: what is released before the crossing, what is remembered during it, and who pays the fee.
/// </summary>
[TestClass]
public class TestUReserveCounts
{
    private const uint Now = 800_000_000;
    private const long Base = 10_000_000;
    private const long Increment = 2_000_000;
    private const long Fee = 10;
    private const string Old = "01";
    private const string Valid = "02";

    // Real addresses: offers and credentials are keyed by the hash of their accounts.
    private static readonly string Gw = XrplWallet.Generate().ClassicAddress;
    private static readonly string Alice = XrplWallet.Generate().ClassicAddress;
    private static readonly string Bob = XrplWallet.Generate().ClassicAddress;
    private static readonly string Carol = XrplWallet.Generate().ClassicAddress;
    private static readonly IssuedCurrency Xrp = new IssuedCurrency { Currency = "XRP" };
    private static readonly IssuedCurrency Usd = new IssuedCurrency { Currency = "USD", Issuer = Gw };
    private static readonly string DomainId = new string('A', 64);

    private static XrplAmount Dollars(string value) => XrplAmount.Parse(Usd, value);

    private static XrplAmount Drops(long drops) => XrplAmount.Parse(Xrp, drops.ToString(CultureInfo.InvariantCulture));

    private static long Held(XrplAmount drops) => (long)drops.StMantissa;

    /// <summary>A balance that, once the fee is paid, is half an owner reserve above the reserve of <paramref name="owned"/> objects.</summary>
    private static long Above(int owned) => Base + owned * Increment + Increment / 2 + Fee;

    private static DexAccount Account(string address, long balance = 1_000_000_000, uint ownerCount = 2) =>
        new DexAccount { Address = address, Balance = (ulong)balance, OwnerCount = ownerCount, Sequence = 10 };

    private static DexTrustLine Line(string holder, string balance) =>
        new DexTrustLine { Account = holder, Balance = Dollars(balance), Limit = Dollars("1000"), Reserve = true };

    private static DexOffer Offer(string owner, uint sequence, XrplAmount takerPays, XrplAmount takerGets, string domain = null) =>
        new DexOffer
        {
            Index = Hashes.HashOfferId(owner, sequence),
            Account = owner,
            TakerPays = takerPays,
            TakerGets = takerGets,
            Quality = XrplQuality.FromAmounts(takerPays, takerGets),
            DomainId = domain,
        };

    /// <summary>Carol sells a hundred dollars at one XRP each; Alice and Bob hold a line for them.</summary>
    private static DexSnapshot Snapshot(DexAccount alice, IEnumerable<DexOffer> offers = null, string domain = null, params DexCredential[] credentials) =>
        new DexSnapshot
        {
            ParentCloseTime = Now,
            ReserveBase = Base,
            ReserveIncrement = Increment,
            Accounts = new[] { Account(Gw), alice, Account(Bob), Account(Carol) },
            TrustLines = new[] { Line(Alice, "10"), Line(Bob, "0"), Line(Carol, "500") },
            Offers = (offers ?? Array.Empty<DexOffer>()).Append(Offer(Carol, 1, Drops(100_000_000), Dollars("100"), domain)).ToList(),
            Domains = new[]
            {
                new DexDomain
                {
                    DomainId = DomainId,
                    Owner = Carol,
                    AcceptedCredentials = new[] { new DexCredentialType { Issuer = Carol, CredentialType = Old }, new DexCredentialType { Issuer = Carol, CredentialType = Valid } },
                },
            },
            Credentials = credentials,
        };

    /// <summary>Alice offers ten owner reserves of XRP at Carol's price, more than she can spend.</summary>
    private static OfferCreate SellXrp(uint? ticket = null, uint? cancel = null, OfferCreateFlags flags = OfferCreateFlags.tfImmediateOrCancel, string domain = null) =>
        new OfferCreate
        {
            Account = Alice,
            TakerPays = Dollars("20").ToCurrency(),
            TakerGets = Drops(10 * Increment).ToCurrency(),
            Flags = flags,
            Fee = new Currency { Value = Fee.ToString(CultureInfo.InvariantCulture) },
            Sequence = ticket == null ? 10u : 0u,
            TicketSequence = ticket,
            OfferSequence = cancel,
            DomainID = domain,
        };

    private static uint OwnerCount(DexSnapshot snapshot) => snapshot.Accounts.Single(a => a.Address == Alice).OwnerCount;

    // ---- expired credentials of a domain ----

    private static DexCredential Credential(string subject, string type, uint? expiration = null) =>
        new DexCredential { Subject = subject, Issuer = Carol, CredentialType = type, Accepted = true, Expiration = expiration };

    [TestMethod]
    public void AnExpiredCredentialFreesItsReserveBeforeTheCrossing()
    {
        // Alice owns a line and two credentials, one of them expired.
        DexSnapshot snapshot = Snapshot(Account(Alice, Above(3), 3), null, DomainId, Credential(Alice, Old, Now - 1), Credential(Alice, Valid));

        OfferCrossingResult result = OfferCreateCrossing.Cross(snapshot, SellXrp(domain: DomainId));

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(Increment + Increment / 2, Held(result.Paid));
        Assert.AreEqual(2u, OwnerCount(result.SnapshotAfter));
        Assert.AreEqual(Valid, result.SnapshotAfter.Credentials.Single().CredentialType);
    }

    [TestMethod]
    public void ADomainPaymentSpendsWhatAnExpiredCredentialFrees()
    {
        DexSnapshot snapshot = Snapshot(Account(Alice, Above(3), 3), null, DomainId, Credential(Alice, Old, Now - 1), Credential(Alice, Valid), Credential(Bob, Valid));
        Payment payment = new Payment
        {
            Account = Alice,
            Destination = Bob,
            Amount = Dollars("20").ToCurrency(),
            SendMax = Drops(10 * Increment).ToCurrency(),
            Flags = PaymentFlags.tfPartialPayment,
            Fee = new Currency { Value = "10" },
            DomainID = DomainId,
        };

        PaymentFlowResult result = PaymentFlow.Evaluate(snapshot, payment);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(Increment + Increment / 2, Held(result.Paid.Value));
        Assert.AreEqual(2u, OwnerCount(result.SnapshotAfter));
    }

    [TestMethod]
    public void TecExpiredKeepsTheDeletionOnce()
    {
        DexSnapshot snapshot = Snapshot(Account(Alice, Above(3), 2), null, DomainId, Credential(Alice, Old, Now - 1));

        OfferCrossingResult first = OfferCreateCrossing.Cross(snapshot, SellXrp(domain: DomainId));
        OfferCrossingResult second = OfferCreateCrossing.Cross(first.SnapshotAfter, SellXrp(domain: DomainId));

        Assert.AreEqual("tecEXPIRED", first.EngineResult);
        Assert.AreEqual(1u, OwnerCount(first.SnapshotAfter));
        Assert.AreEqual("tecNO_PERMISSION", second.EngineResult);
        Assert.AreEqual(1u, OwnerCount(second.SnapshotAfter));
    }

    [TestMethod]
    public void TecKilledKeepsTheExpiredCredential()
    {
        DexSnapshot snapshot = Snapshot(Account(Alice, Above(3), 3), null, DomainId, Credential(Alice, Old, Now - 1), Credential(Alice, Valid));

        OfferCrossingResult result = OfferCreateCrossing.Cross(snapshot, SellXrp(flags: OfferCreateFlags.tfFillOrKill, domain: DomainId));

        Assert.AreEqual("tecKILLED", result.EngineResult);
        Assert.AreEqual(3u, OwnerCount(result.SnapshotAfter));
        Assert.AreEqual(2, result.SnapshotAfter.Credentials.Count);
    }

    // ---- a used ticket and a cancelled offer ----

    /// <summary>An offer of Alice's that nothing crosses.</summary>
    private static DexOffer Resting() => Offer(Alice, 5, Dollars("1000"), Drops(1_000_000));

    private static OfferCrossingResult Sell(int owned, uint? ticket, uint? cancel, params DexOffer[] offers) =>
        OfferCreateCrossing.Cross(Snapshot(Account(Alice, Above(owned), (uint)owned), offers), SellXrp(ticket, cancel));

    [TestMethod]
    public void ATicketFreesItsReserve()
    {
        // A line and a ticket.
        OfferCrossingResult result = Sell(2, 7, null);

        Assert.AreEqual(Increment + Increment / 2, Held(result.Paid));
        Assert.AreEqual(1u, OwnerCount(result.SnapshotAfter));
    }

    [TestMethod]
    public void ACancelledOfferFreesItsReserve()
    {
        OfferCrossingResult result = Sell(2, null, 5, Resting());

        Assert.AreEqual(Increment + Increment / 2, Held(result.Paid));
        Assert.AreEqual(1u, OwnerCount(result.SnapshotAfter));
    }

    [TestMethod]
    public void ATicketAndACancelledOfferFreeBothReserves()
    {
        OfferCrossingResult result = Sell(3, 7, 5, Resting());

        Assert.AreEqual(2 * Increment + Increment / 2, Held(result.Paid));
        Assert.AreEqual(1u, OwnerCount(result.SnapshotAfter));
    }

    [TestMethod]
    public void AnOfferRemovedInsideTheCrossingStaysInTheReserve()
    {
        // A line, the offer to cancel and Alice's own offer at the top of the book she crosses. The
        // crossing removes the latter in its sandbox, which keeps the owner count at its highest.
        DexOffer own = Offer(Alice, 6, Drops(900_000), Dollars("1"));
        DexSnapshot snapshot = Snapshot(Account(Alice, Base + 3 * Increment + Increment / 2 + Fee, 3), new[] { Resting(), own });

        OfferCrossingResult result = OfferCreateCrossing.Cross(snapshot, SellXrp(cancel: 5));

        Assert.AreEqual(Increment + Increment / 2, Held(result.Paid));
        Assert.AreEqual(1u, OwnerCount(result.SnapshotAfter));
    }

    [TestMethod]
    public void ADirectXrpPaymentWithATicketSpendsTheFreedReserve()
    {
        DexSnapshot snapshot = Snapshot(Account(Alice, Above(1), 1));
        Payment payment = new Payment
        {
            Account = Alice,
            Destination = Bob,
            Amount = Drops(Increment).ToCurrency(),
            Fee = new Currency { Value = "10" },
            Sequence = 0,
            TicketSequence = 7,
        };

        PaymentFlowResult result = PaymentFlow.Evaluate(snapshot, payment);

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(0u, OwnerCount(result.SnapshotAfter));
    }

    // ---- the fee payer ----

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ADelegateOrAFeeSponsorPaysTheFeeOfAnOffer(bool delegated)
    {
        DexSnapshot snapshot = Snapshot(Account(Alice, Above(1), 1));
        OfferCreate offer = SellXrp();
        if (delegated)
        {
            offer.Delegate = Bob;
        }
        else
        {
            offer.Sponsor = Bob;
            offer.SponsorFlags = SponsorCoverage.spfSponsorFee;
        }

        OfferCrossingResult result = OfferCreateCrossing.Cross(snapshot, offer);

        // The fee stays with Alice, so she can sell it too.
        Assert.AreEqual(Increment / 2 + Fee, Held(result.Paid));
        Assert.AreEqual((ulong)(1_000_000_000 - Fee), result.SnapshotAfter.Accounts.Single(a => a.Address == Bob).Balance);
    }

    // ---- expired credentials a payment presents ----

    private const string Other = "03";

    private static Payment Presenting(string type, string domain = null) =>
        new Payment
        {
            Account = Alice,
            Destination = Bob,
            Amount = Drops(Increment / 2).ToCurrency(),
            Fee = new Currency { Value = "10" },
            CredentialIDs = new List<string> { Hashes.HashCredential(Alice, Carol, type) },
            DomainID = domain,
        };

    [TestMethod]
    public void TecExpiredDeletesTheCredentialAPaymentPresents()
    {
        DexSnapshot snapshot = Snapshot(Account(Alice, Above(3), 2), null, null, Credential(Alice, Other, Now - 1));

        PaymentFlowResult result = PaymentFlow.Evaluate(snapshot, Presenting(Other));

        Assert.AreEqual("tecEXPIRED", result.EngineResult);
        Assert.AreEqual(1u, OwnerCount(result.SnapshotAfter));
        Assert.AreEqual(0, result.SnapshotAfter.Credentials.Count);
    }

    [TestMethod]
    public void TecExpiredDeletesTheDomainsCredentialsAndThePresentedOne()
    {
        DexSnapshot snapshot = Snapshot(Account(Alice, Above(4), 4), null, DomainId,
            Credential(Alice, Old, Now - 1), Credential(Alice, Valid), Credential(Alice, Other, Now - 1), Credential(Bob, Valid));

        PaymentFlowResult result = PaymentFlow.Evaluate(snapshot, Presenting(Other, DomainId));

        Assert.AreEqual("tecEXPIRED", result.EngineResult);
        Assert.AreEqual(2u, OwnerCount(result.SnapshotAfter));
        Assert.AreEqual(2, result.SnapshotAfter.Credentials.Count);
    }

    [TestMethod]
    public void TecExpiredDeletesTheCredentialAnIssuedCurrencyPaymentPresents()
    {
        DexSnapshot snapshot = Snapshot(Account(Alice, Above(3), 2), null, null, Credential(Alice, Other, Now - 1));
        Payment payment = Presenting(Other);
        payment.Amount = Dollars("1").ToCurrency();
        payment.SendMax = Drops(Increment).ToCurrency();

        PaymentFlowResult result = PaymentFlow.Evaluate(snapshot, payment);

        Assert.AreEqual("tecEXPIRED", result.EngineResult);
        Assert.AreEqual(1u, OwnerCount(result.SnapshotAfter));
        Assert.AreEqual(0, result.SnapshotAfter.Credentials.Count);
    }

    /// <summary>
    /// An MPT moves directly before MPTokensV2 and through the payment engine with it; both delete
    /// the expired credential the payment presents.
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TecExpiredDeletesTheCredentialAnMptPaymentPresents(bool mptV2)
    {
        string id = ParseMPTID.GenerateMPTokenIssuanceID(1, Gw);
        DexSnapshot snapshot = new DexSnapshot
        {
            ParentCloseTime = Now,
            ReserveBase = Base,
            ReserveIncrement = Increment,
            Accounts = new[] { Account(Gw), Account(Alice, Above(3), 2), Account(Bob) },
            MptIssuances = new[] { new DexMptIssuance { MptIssuanceId = id, Issuer = Gw, OutstandingAmount = 1000, CanTransfer = true } },
            MptHoldings = new[]
            {
                new DexMptHolding { Account = Alice, MptIssuanceId = id, Amount = 1000 },
                new DexMptHolding { Account = Bob, MptIssuanceId = id },
            },
            Credentials = new[] { Credential(Alice, Other, Now - 1) },
        };
        Payment payment = Presenting(Other);
        payment.Amount = XrplAmount.Parse(new IssuedCurrency { MptIssuanceId = id }, "100").ToCurrency();

        PaymentFlowResult result = PaymentFlow.Evaluate(snapshot, payment, new LedgerRules { MPTokensV2 = mptV2 });

        Assert.AreEqual("tecEXPIRED", result.EngineResult);
        Assert.AreEqual(1u, OwnerCount(result.SnapshotAfter));
        Assert.AreEqual(0, result.SnapshotAfter.Credentials.Count);
    }

    private static uint OwnerCount(DexSnapshot snapshot, string address) => snapshot.Accounts.Single(a => a.Address == address).OwnerCount;

    [TestMethod]
    public void AnUnacceptedExpiredCredentialFreesTheIssuersReserve()
    {
        DexCredential offered = new DexCredential { Subject = Alice, Issuer = Carol, CredentialType = Old, Accepted = false, Expiration = Now - 1 };
        DexSnapshot snapshot = Snapshot(Account(Alice, Above(2), 2), null, DomainId, offered, Credential(Alice, Valid));

        OfferCrossingResult result = OfferCreateCrossing.Cross(snapshot, SellXrp(domain: DomainId));

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(Increment / 2, Held(result.Paid), "nothing freed for Alice");
        Assert.AreEqual(1u, OwnerCount(result.SnapshotAfter, Carol));
    }

    private static Payment InDomain(string destination) =>
        new Payment
        {
            Account = Alice,
            Destination = destination,
            Amount = Dollars("20").ToCurrency(),
            SendMax = Drops(10 * Increment).ToCurrency(),
            Flags = PaymentFlags.tfPartialPayment,
            Fee = new Currency { Value = "10" },
            DomainID = DomainId,
        };

    [TestMethod]
    public void TheDestinationsExpiredCredentialIsDeletedToo()
    {
        DexSnapshot snapshot = Snapshot(Account(Alice, Above(2), 2), null, DomainId,
            Credential(Alice, Valid), Credential(Bob, Old, Now - 1), Credential(Bob, Valid));

        PaymentFlowResult result = PaymentFlow.Evaluate(snapshot, InDomain(Bob));

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(1u, OwnerCount(result.SnapshotAfter, Bob));
        Assert.AreEqual(2, result.SnapshotAfter.Credentials.Count);
    }

    [TestMethod]
    public void TheDomainOwnersExpiredCredentialStays()
    {
        DexSnapshot snapshot = Snapshot(Account(Alice, Above(2), 2), null, DomainId, Credential(Alice, Valid), Credential(Carol, Old, Now - 1));

        PaymentFlowResult result = PaymentFlow.Evaluate(snapshot, InDomain(Carol));

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(2u, OwnerCount(result.SnapshotAfter, Carol));
        Assert.AreEqual(2, result.SnapshotAfter.Credentials.Count);
    }

    [TestMethod]
    public void WithoutFixCleanup3_4_0NothingIsDeleted()
    {
        DexSnapshot snapshot = Snapshot(Account(Alice, Above(3), 3), null, DomainId, Credential(Alice, Old, Now - 1), Credential(Alice, Valid));

        OfferCrossingResult result = OfferCreateCrossing.Cross(snapshot, SellXrp(domain: DomainId), new LedgerRules { FixCleanup3_4_0 = false });

        Assert.AreEqual("tesSUCCESS", result.EngineResult);
        Assert.AreEqual(Increment / 2, Held(result.Paid));
        Assert.AreEqual(3u, OwnerCount(result.SnapshotAfter));
        Assert.AreEqual(2, result.SnapshotAfter.Credentials.Count);
    }
}
