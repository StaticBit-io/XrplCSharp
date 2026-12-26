using System;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Transactions;

using Xrpl.Client.Exceptions;

namespace Xahau.Tests
{
    /// <summary>The times of the ledger as <see cref="DateTimeOffset"/>, beside the number.</summary>
    [TestClass]
    public class TestULedgerTimes
    {
        private static readonly DateTimeOffset Epoch = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

        private static readonly EscrowCreate Escrow = new()
        {
            Account = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh",
            Destination = "rrrrrrrrrrrrrrrrrrrrBZbvji",
            Amount = XahauAmount.Native(1),
        };

        [TestMethod]
        public void TestUTheTimeAndTheNumber_AreOneValue()
        {
            // With an offset, and with a part of a second, which is cut off.
            DateTimeOffset given = new(2000, 1, 1, 5, 1, 40, 999, TimeSpan.FromHours(5));

            EscrowCreate escrow = Escrow with { FinishAfter = 7, FinishAfterDate = given };

            Assert.AreEqual(100u, escrow.FinishAfter);
            Assert.AreEqual(Epoch.AddSeconds(100), escrow.FinishAfterDate);
            Assert.AreEqual(TimeSpan.Zero, escrow.FinishAfterDate!.Value.Offset);
            Assert.AreEqual(7u, (escrow with { FinishAfter = 7 }).FinishAfter);
            Assert.AreEqual(Epoch.AddSeconds(7), (escrow with { FinishAfter = 7 }).FinishAfterDate);
            Assert.IsNull((escrow with { FinishAfterDate = null }).FinishAfter);
            Assert.IsNull((escrow with { FinishAfter = null }).FinishAfterDate);

            JsonObject json = escrow.ToJson();
            Assert.AreEqual(100u, json["FinishAfter"]!.GetValue<uint>());
            Assert.IsFalse(json.ContainsKey("FinishAfterDate"), json.ToJsonString());
        }

        [TestMethod]
        public void TestUEveryTimeThatAUserWrites_HasTheTime()
        {
            DateTimeOffset time = Epoch.AddSeconds(5);
            string account = Escrow.Account;

            Assert.AreEqual(5u, (Escrow with { CancelAfterDate = time }).CancelAfter);
            Assert.AreEqual(5u, new PaymentChannelCreate
            {
                Account = account, Destination = account, Amount = XahauAmount.Native(1), SettleDelay = 0, PublicKey = "",
                CancelAfterDate = time,
            }.CancelAfter);
            Assert.AreEqual(5u, new PaymentChannelFund
            {
                Account = account, Channel = "", Amount = XahauAmount.Native(1), ExpirationDate = time,
            }.Expiration);
            Assert.AreEqual(5u, new CheckCreate
            {
                Account = account, Destination = account, SendMax = XahauAmount.Native(1), ExpirationDate = time,
            }.Expiration);
            Assert.AreEqual(5u, new OfferCreate
            {
                Account = account, TakerGets = XahauAmount.Native(1), TakerPays = XahauAmount.Native(1), ExpirationDate = time,
            }.Expiration);
            Assert.AreEqual(5u, new CronSet { Account = account, StartTimeDate = time }.StartTime);
        }

        [TestMethod]
        public void TestUATimeThatTheLedgerCannotHold_IsRefused()
        {
            DateTimeOffset last = Epoch.AddSeconds(uint.MaxValue);

            Assert.AreEqual(0u, (Escrow with { CancelAfterDate = Epoch }).CancelAfter);
            Assert.AreEqual(uint.MaxValue, (Escrow with { CancelAfterDate = last.AddMilliseconds(999) }).CancelAfter);
            foreach (DateTimeOffset time in new[] { Epoch.AddTicks(-1), last.AddSeconds(1), DateTimeOffset.UnixEpoch })
            {
                ArgumentException refused = Assert.ThrowsExactly<ArgumentException>(
                    () => Escrow with { CancelAfterDate = time });
                Assert.AreEqual(nameof(EscrowCreate.CancelAfterDate), refused.ParamName);
            }
        }

        [TestMethod]
        public void TestUWhatIsRead_HasTheTime()
        {
            EscrowCreateResponse read = (EscrowCreateResponse)JsonSerializer.Deserialize<XahauTransactionResponse>(
                """{"TransactionType":"EscrowCreate","FinishAfter":100}""", XahauJsonOptions.Default)!;

            Assert.AreEqual(Epoch.AddSeconds(100), read.FinishAfterDate);
            Assert.IsNull(read.CancelAfterDate);
        }

        /// <summary>Only an end after which no later request succeeds.</summary>
        [TestMethod]
        public void TestUHasStopped_TellsAnEndFromAPassingTrouble()
        {
            Exception[] ends =
            [
                new ObjectDisposedException("client"),
                new ClientDisconnectedException("disconnected"),
                new NotConnectingException("not connecting"),
                new ReconnectExhaustedException("gave up", attempts: 5, maxAttempts: 5),
                new ConnectionClosedPermanentlyException("closed"),
                new NetworkMismatchException(21338, 21337, "XAH"),
            ];
            Exception[] passing =
            [
                new NotConnectedException(),
                new Xrpl.Client.Exceptions.TimeoutException("no answer"),
                new RequestRefusedException("refused at once"),
                new DisconnectedException("lost"),
                new OperationCanceledException(),
            ];

            foreach (Exception error in ends)
                Assert.IsTrue(IXahauClient.HasStopped(error), error.GetType().Name);
            foreach (Exception error in passing)
                Assert.IsFalse(IXahauClient.HasStopped(error), error.GetType().Name);
        }
    }
}
