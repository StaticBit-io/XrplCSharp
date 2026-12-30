using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary>Payments, tickets, trust lines, clawback and permissions to pay, made with the classes of the library.</summary>
    [TestClass]
    public class TestIPayments
    {
        private const string Hash = WalletTransactions.Hash;

        [TestMethod]
        public async Task TestIPayment_OfXahArrivesWithWhatItSays()
        {
            Party[] parties = await PartiesAsync(2);
            using Party sender = parties[0];
            using Party receiver = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();

            PaymentResponse sent = (PaymentResponse)(await SendAsync(client, sender, new Payment
            {
                Account = sender.Address,
                Destination = receiver.Address,
                Amount = XahauAmount.Native(1_000_000),
                DestinationTag = 7,
                SourceTag = 8,
                InvoiceId = Hash,
                Memos = [Memo.FromText("hello", format: "text/plain")],
                HookParameters = [new HookParameter { HookParameterName = "4E", HookParameterValue = "56" }],
            }))!;

            Assert.AreEqual(51_000_000, await DropsAsync(client, receiver));
            Assert.AreEqual(XahauAmount.Native(1_000_000), sent.DeliveredAmount!.Amount);
            Assert.AreEqual(7u, sent.DestinationTag);
            Assert.AreEqual(8u, sent.SourceTag);
            Assert.AreEqual(Hash, sent.InvoiceId);
            Assert.AreEqual("hello", sent.Memos!.Single().DataText);
            Assert.AreEqual("56", sent.HookParameters!.Single().HookParameterValue);
            Assert.IsNull(sent.Flags, "Nobody set one.");
        }

        [TestMethod]
        public async Task TestIPayment_OfMoreThanThereIsFails()
        {
            Party[] parties = await PartiesAsync(2);
            using Party sender = parties[0];
            using Party receiver = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();

            await SendAsync(client, sender, Pay(sender, receiver, XahauAmount.Native(60_000_000)), "tecUNFUNDED_PAYMENT");

            Assert.AreEqual(50_000_000, await DropsAsync(client, receiver));
        }

        /// <summary>The trap for receivers: 50 are named, 10 arrive, and the result is a success.</summary>
        [TestMethod]
        public async Task TestIPartialPayment_DeliversWhatItCanAndNotLessThanTheLimit()
        {
            Party[] parties = await PartiesAsync(3);
            using Party issuer = parties[0];
            using Party sender = parties[1];
            using Party receiver = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, issuer, new AccountSet { Account = issuer.Address, SetFlag = AccountSetAsfFlag.asfDefaultRipple });
            await Task.WhenAll(
                SendAsync(client, sender, Trust(sender, issuer, "100")), SendAsync(client, receiver, Trust(receiver, issuer, "100")));
            await SendAsync(client, issuer, Pay(issuer, sender, Usd(issuer, "10")));
            Payment payment = Pay(sender, receiver, Usd(issuer, "50")) with
            {
                SendMax = Usd(issuer, "10"),
                DeliverMin = Usd(issuer, "20"),
                Paths = [[XahauPathStep.Create(issuer.Address, null, null)]],
                TypeFlags = PaymentFlags.tfPartialPayment | PaymentFlags.tfNoRippleDirect,
            };

            await SendAsync(client, sender, payment, "tecPATH_PARTIAL");
            PaymentResponse sent = (PaymentResponse)(await SendAsync(
                client, sender, payment with { DeliverMin = Usd(issuer, "5") }))!;

            Assert.AreEqual(Usd(issuer, "50"), sent.Amount);
            Assert.AreEqual(Usd(issuer, "10"), sent.DeliveredAmount!.Amount);
            Assert.AreEqual(10m, await HeldAsync(client, receiver, issuer));
            Assert.AreEqual(0m, await HeldAsync(client, sender, issuer));
        }

        [TestMethod]
        public async Task TestITickets_AreMadeAndEachIsUsedOnce()
        {
            Party[] parties = await PartiesAsync(2);
            using Party sender = parties[0];
            using Party receiver = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();

            XahauTransactionResponse created =
                (await SendAsync(client, sender, new TicketCreate { Account = sender.Address, TicketCount = 2 }))!;
            uint first = created.Sequence!.Value + 1;
            AccountRootEntry account = await AccountAsync(client, sender);
            Assert.AreEqual(2u, account.TicketCount);
            Assert.AreEqual(first + 2, account.Sequence);
            Assert.AreEqual(first, (await TicketAsync(client, sender, first))!.TicketSequence);

            // The second one first: the order is free.
            foreach (uint ticket in new[] { first + 1, first })
            {
                Payment payment = Pay(sender, receiver, XahauAmount.Native(1_000_000)) with { TicketSequence = ticket };
                XahauTransactionResponse sent = (await SendAsync(client, sender, payment))!;
                Assert.AreEqual(0u, sent.Sequence);
                Assert.AreEqual(ticket, sent.TicketSequence);
                Assert.IsNull(await TicketAsync(client, sender, ticket));
                await SendAsync(client, sender, payment with { SourceTag = 1 }, "tefNO_TICKET");
            }
            Assert.AreEqual(52_000_000, await DropsAsync(client, receiver));
            Assert.AreEqual(first + 2, (await AccountAsync(client, sender)).Sequence, "Tickets leave the sequence alone.");
        }

        [TestMethod]
        public async Task TestITicketCreate_NeedsTheReserve()
        {
            using Party poor = new(await XahauStand.FundAsync(2_000_000));
            await using XahauClient client = await RpcStand.ConnectAsync();

            await SendAsync(
                client, poor, new TicketCreate { Account = poor.Address, TicketCount = 250 }, "tecINSUFFICIENT_RESERVE");

            Assert.IsNull((await AccountAsync(client, poor)).TicketCount);
        }

        [TestMethod]
        public async Task TestITrustSet_MakesALineWithItsSettings()
        {
            Party[] parties = await PartiesAsync(2);
            using Party issuer = parties[0];
            using Party holder = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();

            await SendAsync(client, holder, Trust(holder, issuer, "100") with
            {
                QualityIn = 990_000_000,
                QualityOut = 1_010_000_000,
                TypeFlags = TrustSetFlags.tfSetNoRipple,
            });

            RippleStateEntry line = (await LineAsync(client, holder, issuer))!;
            bool isLow = line.LowLimit!.Issuer == holder.Address;
            Assert.AreEqual(Usd(holder, "100"), isLow ? line.LowLimit : line.HighLimit);
            Assert.AreEqual(990_000_000u, isLow ? line.LowQualityIn : line.HighQualityIn);
            Assert.AreEqual(1_010_000_000u, isLow ? line.LowQualityOut : line.HighQualityOut);
            Assert.IsTrue(line.EntryFlags!.Value.HasFlag(isLow ? RippleStateFlags.LowNoRipple : RippleStateFlags.HighNoRipple));

            await SendAsync(client, holder, new TrustSet
            {
                Account = holder.Address,
                LimitAmount = XahauAmount.Issued("USD", Nobody, "1"),
            }, "tecNO_DST");
        }

        [TestMethod]
        public async Task TestITrustSet_ApprovesAHolder()
        {
            Party[] parties = await PartiesAsync(2);
            using Party issuer = parties[0];
            using Party holder = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            TrustSet approve = Trust(issuer, holder, "0") with { TypeFlags = TrustSetFlags.tfSetfAuth };

            await SendAsync(client, issuer, approve, "tefNO_AUTH_REQUIRED");
            await SendAsync(client, issuer, new AccountSet { Account = issuer.Address, SetFlag = AccountSetAsfFlag.asfRequireAuth });
            await SendAsync(client, issuer, approve);

            RippleStateEntry line = (await LineAsync(client, holder, issuer))!;
            Assert.IsTrue(line.EntryFlags!.Value.HasFlag(
                line.LowLimit!.Issuer == issuer.Address ? RippleStateFlags.LowAuth : RippleStateFlags.HighAuth));
        }

        [TestMethod]
        public async Task TestITrustSet_FreezesDeeplyOnlyWhatIsFrozen()
        {
            Party[] parties = await PartiesAsync(2);
            using Party issuer = parties[0];
            using Party holder = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            using Party other = (await PartiesAsync(1))[0];
            await SendAsync(client, issuer, new AccountSet { Account = issuer.Address, SetFlag = AccountSetAsfFlag.asfDefaultRipple });
            await SendAsync(client, holder, Trust(holder, issuer, "100"));
            await SendAsync(client, other, Trust(other, issuer, "100"));
            await SendAsync(client, issuer, Pay(issuer, holder, Usd(issuer, "10")));
            await SendAsync(client, issuer, Pay(issuer, other, Usd(issuer, "10")));
            TrustSet change = Trust(issuer, holder, "0");

            await SendAsync(
                client, issuer, change with { TypeFlags = TrustSetFlags.tfSetDeepFreeze }, "tecNO_PERMISSION");
            await SendAsync(
                client, issuer, change with { TypeFlags = TrustSetFlags.tfSetFreeze | TrustSetFlags.tfSetDeepFreeze });

            RippleStateEntry frozen = (await LineAsync(client, holder, issuer))!;
            RippleStateFlags both = frozen.LowLimit!.Issuer == issuer.Address
                ? RippleStateFlags.LowFreeze | RippleStateFlags.LowDeepFreeze
                : RippleStateFlags.HighFreeze | RippleStateFlags.HighDeepFreeze;
            Assert.AreEqual(both, frozen.EntryFlags & both);
            // The holder can neither send nor receive the token, and cannot offer it.
            await SendAsync(client, holder, Pay(holder, other, Usd(issuer, "1")), "tecPATH_DRY");
            await SendAsync(client, other, Pay(other, holder, Usd(issuer, "1")), "tecPATH_DRY");
            await SendAsync(client, holder, new OfferCreate
            {
                Account = holder.Address,
                TakerPays = XahauAmount.Native(1_000_000),
                TakerGets = Usd(issuer, "1"),
            }, "tecUNFUNDED_OFFER");
            Assert.AreEqual(10m, await HeldAsync(client, holder, issuer));

            await SendAsync(
                client, issuer, change with { TypeFlags = TrustSetFlags.tfClearFreeze | TrustSetFlags.tfClearDeepFreeze });
            Assert.AreEqual(RippleStateFlags.None, (await LineAsync(client, holder, issuer))!.EntryFlags & both);
        }

        [TestMethod]
        public async Task TestIClawback_TakesTokensBackIfTheIssuerSaidSoBefore()
        {
            Party[] parties = await PartiesAsync(2);
            using Party issuer = parties[0];
            using Party holder = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            AccountSet allow = new() { Account = issuer.Address, SetFlag = AccountSetAsfFlag.asfAllowTrustLineClawback };
            await SendAsync(client, issuer, allow);
            await SendAsync(client, holder, Trust(holder, issuer, "100"));
            await SendAsync(client, issuer, Pay(issuer, holder, Usd(issuer, "10")));

            // The holder stands where the issuer of the token usually does.
            await SendAsync(client, issuer, new Clawback { Account = issuer.Address, Amount = Usd(holder, "4") });
            Assert.AreEqual(6m, await HeldAsync(client, holder, issuer));

            await SendAsync(client, issuer, new Clawback { Account = issuer.Address, Amount = Usd(holder, "100") });
            Assert.AreEqual(0m, await HeldAsync(client, holder, issuer));
        }

        [TestMethod]
        public async Task TestIClawback_IsRefusedWithoutTheSettingAndTheSettingComesFirst()
        {
            Party[] parties = await PartiesAsync(2);
            using Party issuer = parties[0];
            using Party holder = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, holder, Trust(holder, issuer, "100"));
            await SendAsync(client, issuer, Pay(issuer, holder, Usd(issuer, "10")));

            await SendAsync(
                client, issuer, new Clawback { Account = issuer.Address, Amount = Usd(holder, "4") }, "tecNO_PERMISSION");
            // A ticket is something the account owns.
            await SendAsync(client, issuer, new TicketCreate { Account = issuer.Address, TicketCount = 1 });
            await SendAsync(
                client,
                issuer,
                new AccountSet { Account = issuer.Address, SetFlag = AccountSetAsfFlag.asfAllowTrustLineClawback },
                "tecOWNERS");

            Assert.AreEqual(10m, await HeldAsync(client, holder, issuer));
        }

        [TestMethod]
        public async Task TestIDepositPreauth_LetsOneAccountPay()
        {
            Party[] parties = await PartiesAsync(2);
            using Party sender = parties[0];
            using Party receiver = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, receiver, new AccountSet { Account = receiver.Address, SetFlag = AccountSetAsfFlag.asfDepositAuth });
            Payment payment = Pay(sender, receiver, XahauAmount.Native(1_000_000));
            DepositPreauth allow = new() { Account = receiver.Address, Authorize = sender.Address };
            Task<DepositPreauthEntry?> Permission() => EntryAsync<DepositPreauthEntry>(
                client, XahauLedgerEntrySelector.DepositPreauth(receiver.Address, sender.Address));

            await SendAsync(client, sender, payment, "tecNO_PERMISSION");
            await SendAsync(client, receiver, allow);
            Assert.AreEqual(sender.Address, (await Permission())!.Authorize);
            await SendAsync(client, sender, payment);
            await SendAsync(client, receiver, allow, "tecDUPLICATE");

            DepositPreauth forbid = new() { Account = receiver.Address, Unauthorize = sender.Address };
            await SendAsync(client, receiver, forbid);
            Assert.IsNull(await Permission());
            await SendAsync(client, receiver, forbid, "tecNO_ENTRY");
            await SendAsync(client, sender, payment, "tecNO_PERMISSION");
        }

        private static Payment Pay(Party sender, Party receiver, XahauAmount amount)
            => new() { Account = sender.Address, Destination = receiver.Address, Amount = amount };

        private static TrustSet Trust(Party holder, Party issuer, string limit)
            => new() { Account = holder.Address, LimitAmount = Usd(issuer, limit) };

        private static Task<TicketEntry?> TicketAsync(IXahauClient client, Party owner, uint ticket)
            => EntryAsync<TicketEntry>(client, XahauLedgerEntrySelector.Ticket(owner.Address, ticket));
    }
}
