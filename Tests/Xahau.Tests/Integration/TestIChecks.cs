using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Utils;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary>Checks, made with the classes of the library.</summary>
    [TestClass]
    public class TestIChecks
    {
        private const string Hash = WalletTransactions.Hash;

        [TestMethod]
        public async Task TestICheck_OfXahIsCashedWithAnExactAmountOrALeastOne()
        {
            Party[] parties = await PartiesAsync(3);
            using Party writer = parties[0];
            using Party payee = parties[1];
            using Party other = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();

            XahauTransactionResponse created = (await SendAsync(
                client, writer, Write(writer, payee, XahauAmount.Native(5_000_000)) with { DestinationTag = 7, InvoiceId = Hash }))!;

            string id = LedgerIds.Check(writer.Address, created.Sequence!.Value);
            Assert.AreEqual(id, TestIEscrow.CreatedId(created, "Check"));
            CheckEntry entry = (await CheckAsync(client, id))!;
            Assert.AreEqual(XahauAmount.Native(5_000_000), entry.SendMax);
            Assert.AreEqual(7u, entry.DestinationTag);
            Assert.AreEqual(Hash, entry.InvoiceId);
            Assert.IsTrue(await DropsAsync(client, writer) > 49_900_000, "Nothing is locked.");
            // The check is in the history of its destination too.
            Assert.AreEqual(created.Hash, (await AccountAsync(client, payee)).PreviousTxnId);

            CheckCash cash = new() { Account = payee.Address, CheckId = id, Amount = XahauAmount.Native(2_000_000) };
            await SendAsync(client, other, cash with { Account = other.Address }, "tecNO_PERMISSION");
            await SendAsync(client, payee, cash with { Amount = XahauAmount.Native(6_000_000) }, "tecPATH_PARTIAL");
            long before = await DropsAsync(client, payee);
            XahauTransactionResponse cashed = (await SendAsync(client, payee, cash))!;
            Assert.IsTrue(cashed.Fee!.TryGetDrops(out long fee));
            Assert.AreEqual(before + 2_000_000 - fee, await DropsAsync(client, payee));
            Assert.IsNull(await CheckAsync(client, id));

            // A check for more than there is: it is taken, and only cashing tells.
            XahauTransactionResponse large = (await SendAsync(
                client, writer, Write(writer, payee, XahauAmount.Native(100_000_000))))!;
            string largeId = LedgerIds.Check(writer.Address, large.Sequence!.Value);
            await SendAsync(client, payee, new CheckCash
            {
                Account = payee.Address,
                CheckId = largeId,
                Amount = XahauAmount.Native(90_000_000),
            }, "tecPATH_PARTIAL");
            XahauTransactionResponse rest = (await SendAsync(client, payee, new CheckCash
            {
                Account = payee.Address,
                CheckId = largeId,
                DeliverMin = XahauAmount.Native(1_000_000),
            }))!;

            Assert.IsTrue(rest.DeliveredAmount!.Amount!.TryGetDrops(out long delivered));
            Assert.IsTrue(delivered > 40_000_000, $"{delivered} drops arrived.");
            Assert.AreEqual(1_000_000, await DropsAsync(client, writer), "All but the reserve of the account.");
        }

        [TestMethod]
        public async Task TestICheck_OfATokenPaysTheFeeOfTheIssuerOutOfSendMax()
        {
            Party[] parties = await PartiesAsync(3);
            using Party issuer = parties[0];
            using Party writer = parties[1];
            using Party payee = parties[2];
            // Enough for the reserve of an account and fees, not for a trust line.
            using Party poor = new(await XahauStand.FundAsync(1_100_000));
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(client, issuer, new AccountSet
            {
                Account = issuer.Address,
                SetFlag = AccountSetAsfFlag.asfDefaultRipple,
                TransferRate = 1_250_000_000,
            });
            await SendAsync(client, writer, new TrustSet { Account = writer.Address, LimitAmount = Usd(issuer, "100") });
            await SendAsync(
                client, issuer, new Payment { Account = issuer.Address, Destination = writer.Address, Amount = Usd(issuer, "20") });

            XahauTransactionResponse created = (await SendAsync(client, writer, Write(writer, payee, Usd(issuer, "10"))))!;
            CheckCash cash = new()
            {
                Account = payee.Address,
                CheckId = LedgerIds.Check(writer.Address, created.Sequence!.Value),
            };

            await SendAsync(client, payee, cash with { Amount = XahauAmount.Native(1) }, "temMALFORMED");
            // 10 and the fee of 2.5 are more than the check allows.
            await SendAsync(client, payee, cash with { Amount = Usd(issuer, "10") }, "tecPATH_PARTIAL");
            await SendAsync(client, payee, cash with { DeliverMin = Usd(issuer, "9") }, "tecPATH_PARTIAL");
            Assert.IsNull(await LineAsync(client, payee, issuer));
            XahauTransactionResponse cashed = (await SendAsync(client, payee, cash with { DeliverMin = Usd(issuer, "5") }))!;

            Assert.AreEqual(Usd(issuer, "8"), cashed.DeliveredAmount!.Amount);
            Assert.AreEqual(8m, await HeldAsync(client, payee, issuer), "The line was made.");
            Assert.AreEqual(10m, await HeldAsync(client, writer, issuer));

            XahauTransactionResponse second = (await SendAsync(client, writer, Write(writer, poor, Usd(issuer, "1"))))!;
            await SendAsync(client, poor, new CheckCash
            {
                Account = poor.Address,
                CheckId = LedgerIds.Check(writer.Address, second.Sequence!.Value),
                DeliverMin = Usd(issuer, "0.1"),
            }, "tecNO_LINE_INSUF_RESERVE");
        }

        [TestMethod]
        public async Task TestICheck_IsCancelledByItsPartiesAndByAnybodyOnceExpired()
        {
            Party[] parties = await PartiesAsync(3);
            using Party writer = parties[0];
            using Party payee = parties[1];
            using Party other = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            uint expiration = await LedgerClock.NowAsync() + LedgerClock.Ahead;
            async Task<string> WriteAsync(uint? expires)
            {
                XahauTransactionResponse created = (await SendAsync(
                    client, writer, Write(writer, payee, XahauAmount.Native(1_000_000)) with { Expiration = expires }))!;
                return LedgerIds.Check(writer.Address, created.Sequence!.Value);
            }
            Task<XahauTransactionResponse?> CancelAsync(Party sender, string id, string expected = "tesSUCCESS")
                => SendAsync(client, sender, new CheckCancel { Account = sender.Address, CheckId = id }, expected);

            string expiring = await WriteAsync(expiration);
            // At once: every transaction takes a ledger, and the check must not have expired by then.
            await CancelAsync(other, expiring, "tecNO_PERMISSION");
            string first = await WriteAsync(null);
            string second = await WriteAsync(null);
            await CancelAsync(other, first, "tecNO_PERMISSION");
            await CancelAsync(writer, first);
            await CancelAsync(payee, second);
            await CancelAsync(payee, second, "tecNO_ENTRY");

            await LedgerClock.WaitPastAsync(expiration);
            await SendAsync(client, payee, new CheckCash
            {
                Account = payee.Address,
                CheckId = expiring,
                Amount = XahauAmount.Native(1_000_000),
            }, "tecEXPIRED");
            Assert.AreEqual(1u, (await AccountAsync(client, writer)).OwnerCount, "An expired check stays.");
            await CancelAsync(other, expiring);
            Assert.IsNull(await CheckAsync(client, expiring));
            Assert.AreEqual(0u, (await AccountAsync(client, writer)).OwnerCount ?? 0);

            await SendAsync(
                client, writer, Write(writer, payee, XahauAmount.Native(1)) with { Expiration = expiration }, "tecEXPIRED");
        }

        [TestMethod]
        public async Task TestICheckCreate_IsRefusedByAnAccountThatTakesNoChecks()
        {
            Party[] parties = await PartiesAsync(2);
            using Party writer = parties[0];
            using Party payee = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(
                client, payee, new AccountSet { Account = payee.Address, SetFlag = AccountSetAsfFlag.asfDisallowIncomingCheck });

            await SendAsync(client, writer, Write(writer, payee, XahauAmount.Native(1)), "tecNO_PERMISSION");
        }

        private static CheckCreate Write(Party writer, Party payee, XahauAmount sendMax)
            => new() { Account = writer.Address, Destination = payee.Address, SendMax = sendMax };

        private static Task<CheckEntry?> CheckAsync(IXahauClient client, string id)
            => EntryAsync<CheckEntry>(client, XahauLedgerEntrySelector.Check(id));
    }
}
