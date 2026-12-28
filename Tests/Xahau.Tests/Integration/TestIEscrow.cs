using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Utils;
using Xahau.Wallet;

using static Xahau.Tests.Integration.RequestStand;

namespace Xahau.Tests.Integration
{
    /// <summary>The time of the ledgers of the stand, which is what expiry and escrow times are compared with.</summary>
    internal static class LedgerClock
    {
        /// <summary>
        /// The stand rounds close times to 10 seconds or more and closes a ledger every 4 seconds, so a time has to be this far
        /// ahead to still be in the future after a few transactions, on a slow machine too.
        /// </summary>
        internal const uint Ahead = 45;

        /// <summary>The close time of the last validated ledger.</summary>
        internal static async Task<uint> NowAsync()
        {
            JsonObject answer = await XahauStand.CallAsync("ledger", new JsonObject { ["ledger_index"] = "validated" });
            return answer["ledger"]!["close_time"]!.GetValue<uint>();
        }

        /// <summary>Waits until a ledger has closed after a time, so that the next transaction sees it as past.</summary>
        internal static async Task WaitPastAsync(uint time)
        {
            DateTimeOffset deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(90);
            while (await NowAsync() <= time)
            {
                Assert.IsTrue(DateTimeOffset.UtcNow < deadline, "The clock of the stand did not get there.");
                await Task.Delay(TimeSpan.FromMilliseconds(500));
            }
        }
    }

    /// <summary>Escrows in XAH and in a token, made with the classes of the library.</summary>
    [TestClass]
    public class TestIEscrow
    {
        private const long Locked = 5_000_000;

        [TestMethod]
        public async Task TestIEscrow_ByTimeGoesToTheDestinationWhoeverFinishes()
        {
            Party[] parties = await PartiesAsync(3);
            using Party owner = parties[0];
            using Party receiver = parties[1];
            using Party other = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            uint finishAfter = await LedgerClock.NowAsync() + LedgerClock.Ahead;

            XahauTransactionResponse created = (await SendAsync(client, owner, Create(owner, receiver) with
            {
                FinishAfter = finishAfter,
            }))!;

            // The id that is computed here is the one the node gave the object, and the one it finds it by.
            string id = LedgerIds.Escrow(owner.Address, created.Sequence!.Value);
            Assert.AreEqual(id, CreatedId(created, "Escrow"));
            Assert.AreEqual(XahauAmount.Native(Locked), (await EscrowAsync(client, id))!.Amount);
            // The directory of the destination lists the escrow too.
            Assert.IsNotNull((await EscrowAsync(client, id))!.DestinationNode);
            Assert.IsNotNull(await EntryAsync<EscrowEntry>(
                client, XahauLedgerEntrySelector.Escrow(owner.Address, created.Sequence!.Value)));
            long before = await DropsAsync(client, owner);
            Assert.IsTrue(before < 50_000_000 - Locked, "The amount left the balance.");

            EscrowFinish finish = new() { Account = other.Address, Owner = owner.Address, OfferSequence = created.Sequence };
            await SendAsync(client, other, finish, "tecNO_PERMISSION");

            await SendAsync(
                client, receiver, new AccountSet { Account = receiver.Address, SetFlag = AccountSetAsfFlag.asfDepositAuth });
            await LedgerClock.WaitPastAsync(finishAfter);
            await SendAsync(client, other, finish, "tecNO_PERMISSION");
            await SendAsync(client, receiver, new DepositPreauth { Account = receiver.Address, Authorize = other.Address });
            long received = await DropsAsync(client, receiver);
            await SendAsync(client, other, finish);

            Assert.AreEqual(received + Locked, await DropsAsync(client, receiver));
            Assert.AreEqual(before, await DropsAsync(client, owner), "The finish costs the owner nothing.");
            Assert.IsNull(await EscrowAsync(client, id));
        }

        /// <summary>Without FinishAfter the escrow can be finished at once, and the longer fulfillment costs more.</summary>
        [TestMethod]
        public async Task TestIEscrow_WithAConditionNeedsItsFulfillment()
        {
            Party[] parties = await PartiesAsync(2);
            using Party owner = parties[0];
            using Party receiver = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            PreimageCondition pair = PreimageCondition.FromPreimage(RandomNumberGenerator.GetBytes(PreimageCondition.MaxPreimageBytes));
            PreimageCondition other = PreimageCondition.FromPreimage(RandomNumberGenerator.GetBytes(32));

            XahauTransactionResponse created = (await SendAsync(client, owner, Create(owner, receiver) with
            {
                Condition = pair.Condition,
                CancelAfter = await LedgerClock.NowAsync() + 3600,
                DestinationTag = 5,
            }))!;

            string id = LedgerIds.Escrow(owner.Address, created.Sequence!.Value);
            EscrowEntry entry = (await EscrowAsync(client, id))!;
            Assert.AreEqual(pair.Condition, entry.Condition);
            Assert.AreEqual(5u, entry.DestinationTag);

            EscrowFinish finish = new() { Account = receiver.Address, Owner = owner.Address, EscrowId = id };
            await SendAsync(client, receiver, finish, "tecCRYPTOCONDITION_ERROR");
            await SendAsync(
                client,
                receiver,
                finish with { Condition = other.Condition, Fulfillment = other.Fulfillment },
                "tecCRYPTOCONDITION_ERROR");
            long received = await DropsAsync(client, receiver);
            XahauTransactionResponse finished = (await SendAsync(
                client, receiver, finish with { Condition = pair.Condition, Fulfillment = pair.Fulfillment }))!;

            // Escrow.cpp:443-453: the base fee, 10 drops here, times 32 and one more for each 16 of the 134 bytes, on top.
            Assert.IsTrue(finished.Fee!.TryGetDrops(out long fee));
            Assert.IsTrue(fee >= 410, $"The fee is {fee} drops.");
            Assert.AreEqual(received + Locked - fee, await DropsAsync(client, receiver));
        }

        /// <summary>
        /// Autofill does not show the node the real fulfillment, nor what only a hook understands. The node charges the same for the
        /// real one: it counts the bytes and looks at nothing else.
        /// </summary>
        [TestMethod]
        public async Task TestIFee_IsThatOfTheRealSecret()
        {
            using Party party = (await PartiesAsync(1))[0];
            await using XahauClient client = await RpcStand.ConnectAsync();
            string Random(int bytes) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes));
            List<(string Type, string Secret, string Fields)> cases = new();
            foreach (int bytes in new[] { 1, 11, 12, 32, 127, 128 })
            {
                PreimageCondition pair = PreimageCondition.FromPreimage(RandomNumberGenerator.GetBytes(bytes));
                cases.Add(("EscrowFinish", pair.Fulfillment,
                    $"\"Owner\":\"{Nobody}\",\"OfferSequence\":5,\"Condition\":\"{pair.Condition}\",\"Fulfillment\":\"{pair.Fulfillment}\""));
            }
            string secret = Random(100);
            cases.Add(("Invoke", secret, $"\"Blob\":\"{secret}\""));
            cases.Add(("Remit", secret, $"\"Destination\":\"{Nobody}\",\"Blob\":\"{secret}\""));
            cases.Add(("Payment", secret, $"\"Destination\":\"{Nobody}\",\"Amount\":\"5\",\"Memos\":[{{\"Memo\":{{\"MemoData\":\"{secret}\"}}}}],"
                + $"\"HookParameters\":[{{\"HookParameter\":{{\"HookParameterName\":\"61\",\"HookParameterValue\":\"{secret}\"}}}}]"));
            // In the hook that is installed, and in the transaction that does it.
            string parameters = $"\"HookParameters\":[{{\"HookParameter\":{{\"HookParameterName\":\"61\",\"HookParameterValue\":\"{secret}\"}}}}]";
            cases.Add(("SetHook", secret, $"\"Hooks\":[{{\"Hook\":{{\"HookHash\":\"{WalletTransactions.Hash}\",{parameters}}}}}],{parameters}"));
            string claim = WalletTransactions.Fields["PaymentChannelClaim"];
            cases.Add(("PaymentChannelClaim", JsonNode.Parse($"{{{claim}}}")!["Signature"]!.GetValue<string>(), claim));

            AutofillOptions options = AutofillOptions.SignedBy(party.Key);
            foreach ((string type, string hidden, string fields) in cases)
            {
                JsonObject transaction = XahauWallet.Prepare(
                    WalletTransactions.Make(type, party.Address, $"\"Fee\":\"0\",{fields}"), options.PublicKey, client.Network);
                string real = XahauBinary.Encode(transaction);
                string asked = FeeEstimate.Blob(transaction, options);
                StringAssert.Contains(real, hidden);
                Assert.IsFalse(asked.Contains(hidden, StringComparison.Ordinal), $"{type}: autofill shows {fields}");

                // Not what the open ledger asks, which the tests beside this one can raise.
                XahauAmount fee = await CostAsync(real);

                Assert.IsTrue(fee.TryGetDrops(out long drops));
                Assert.IsTrue(drops >= (type == "PaymentChannelClaim" ? 10 : 110), $"{type}: the bytes cost nothing");
                Assert.AreEqual(fee, await CostAsync(asked), $"{type} {fields}");
            }

            async Task<XahauAmount> CostAsync(string blob) => (await client.Request<FeeResponse>(
                new FeeRequest { TxBlob = blob }).WaitAsync(RpcStand.Limit)).Result.HookFeeDrops!;
        }

        [TestMethod]
        public async Task TestIEscrow_ThatIsNotFinishedGoesBack()
        {
            Party[] parties = await PartiesAsync(3);
            using Party owner = parties[0];
            using Party receiver = parties[1];
            using Party other = parties[2];
            await using XahauClient client = await RpcStand.ConnectAsync();
            PreimageCondition pair = PreimageCondition.FromPreimage(RandomNumberGenerator.GetBytes(32));

            // Without CancelAfter only the destination can give it back.
            XahauTransactionResponse forever = (await SendAsync(
                client, owner, Create(owner, receiver) with { Condition = pair.Condition, FinishAfter = await LedgerClock.NowAsync() + 3600 }))!;
            EscrowCancel decline = new() { Account = owner.Address, Owner = owner.Address, OfferSequence = forever.Sequence };
            await SendAsync(client, owner, decline, "tecNO_PERMISSION");
            await SendAsync(client, other, decline with { Account = other.Address }, "tecNO_PERMISSION");
            long before = await DropsAsync(client, owner);
            await SendAsync(client, receiver, decline with { Account = receiver.Address });
            Assert.AreEqual(before + Locked, await DropsAsync(client, owner));

            uint cancelAfter = await LedgerClock.NowAsync() + LedgerClock.Ahead;
            XahauTransactionResponse timed = (await SendAsync(
                client, owner, Create(owner, receiver) with { Condition = pair.Condition, CancelAfter = cancelAfter }))!;
            // By the id of the object here, by the sequence above.
            string timedId = LedgerIds.Escrow(owner.Address, timed.Sequence!.Value);
            EscrowCancel cancel = new() { Account = other.Address, Owner = owner.Address, EscrowId = timedId };
            await SendAsync(client, other, cancel, "tecNO_PERMISSION");
            before = await DropsAsync(client, owner);
            await LedgerClock.WaitPastAsync(cancelAfter);
            await SendAsync(client, receiver, new EscrowFinish
            {
                Account = receiver.Address,
                Owner = owner.Address,
                OfferSequence = timed.Sequence,
                Condition = pair.Condition,
                Fulfillment = pair.Fulfillment,
            }, "tecNO_PERMISSION");
            await SendAsync(client, other, cancel);

            Assert.AreEqual(before + Locked, await DropsAsync(client, owner));
            Assert.IsNull(await EscrowAsync(client, timedId));
        }

        /// <summary>The hooks of the creator can reject a cancellation by somebody else, not one by the destination.</summary>
        [TestMethod]
        public async Task TestIEscrow_CancelledByTheDestinationIsNotRejectedByTheHookOfTheCreator()
        {
            TestAccount account = await XahauStand.FundAsync(50_000_000);
            using Party owner = new(account);
            Party[] parties = await PartiesAsync(2);
            using Party receiver = parties[0];
            using Party other = parties[1];
            await using XahauClient client = await RpcStand.ConnectAsync();
            uint cancelAfter = await LedgerClock.NowAsync() + LedgerClock.Ahead;
            XahauTransactionResponse created = (await SendAsync(client, owner, Create(owner, receiver) with
            {
                FinishAfter = cancelAfter - 1,
                CancelAfter = cancelAfter,
            }))!;
            await HookFixtures.InstallAsync(account.Address, account.Secret, HookFixture.Reject);
            EscrowCancel cancel = new() { Account = other.Address, Owner = owner.Address, OfferSequence = created.Sequence };
            await LedgerClock.WaitPastAsync(cancelAfter);

            XahauTransactionResponse refused = (await SendAsync(client, other, cancel, "tecHOOK_REJECTED"))!;
            long before = await DropsAsync(client, owner);
            XahauTransactionResponse declined =
                (await SendAsync(client, receiver, cancel with { Account = receiver.Address }))!;

            Assert.AreEqual(owner.Address, refused.Meta!.HookExecutions!.Single().HookAccount);
            Assert.IsNull(declined.Meta!.HookExecutions, "A weak hook without collect does not run.");
            Assert.AreEqual(before + Locked, await DropsAsync(client, owner));
        }

        /// <summary>
        /// Sent past the wallet. The node refuses what it cannot read, and takes a condition that nothing can fulfil, which the
        /// wallet refuses.
        /// </summary>
        [TestMethod]
        public async Task TestIEscrowCreate_TheNodeTakesAConditionThatNothingFulfils()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            uint cancelAfter = await LedgerClock.NowAsync() + 3600;
            async Task<string> ResultAsync(string? condition)
            {
                JsonObject escrow = new()
                {
                    ["TransactionType"] = "EscrowCreate",
                    ["Account"] = accounts[0].Address,
                    ["Destination"] = accounts[1].Address,
                    ["Amount"] = "1000000",
                    ["CancelAfter"] = cancelAfter,
                };
                if (condition is not null)
                    escrow["Condition"] = condition;
                return (await XahauStand.SubmitAsync(escrow, accounts[0].Secret))["engine_result"]!.GetValue<string>();
            }

            Assert.AreEqual("temMALFORMED", await ResultAsync(null));
            Assert.AreEqual("temMALFORMED", await ResultAsync("A0258020"));
            Assert.AreEqual(
                "tesSUCCESS",
                await ResultAsync("A02580209834876DCFB05CB167A5C24953EBA58C4AC89B1ADF57F28F2F9D09AF107EE8F0810100"));
        }

        private static EscrowCreate Create(Party owner, Party receiver)
            => new() { Account = owner.Address, Destination = receiver.Address, Amount = XahauAmount.Native(Locked) };

        private static Task<EscrowEntry?> EscrowAsync(IXahauClient client, string id)
            => EntryAsync<EscrowEntry>(client, XahauLedgerEntrySelector.Index(id));

        /// <summary>The id the node gave the object that a transaction created.</summary>
        internal static string CreatedId(XahauTransactionResponse sent, string type)
            => sent.Meta!.AffectedNodes!.Single(node => node.LedgerEntryTypeName == type).LedgerIndex!;
    }

    /// <summary>
    /// Escrows in a token, apart from those in XAH: together they took longer than the five minutes that a class of the
    /// stand has.
    /// </summary>
    [TestClass]
    public class TestIEscrowTokens
    {
        [TestMethod]
        public async Task TestIEscrow_OfATokenLocksItOnTheTrustLine()
        {
            Party[] parties = await PartiesAsync(4);
            using Party issuer = parties[0];
            using Party owner = parties[1];
            using Party receiver = parties[2];
            using Party other = parties[3];
            await using XahauClient client = await RpcStand.ConnectAsync();
            // Before the lines are made: they take the setting of the issuer then.
            await SendAsync(client, issuer, new AccountSet
            {
                Account = issuer.Address,
                SetFlag = AccountSetAsfFlag.asfDefaultRipple,
                TransferRate = 1_250_000_000,
            });
            await SendAsync(client, owner, new TrustSet { Account = owner.Address, LimitAmount = Usd(issuer, "100") });
            await SendAsync(
                client, issuer, new Payment { Account = issuer.Address, Destination = owner.Address, Amount = Usd(issuer, "20") });
            EscrowCreate create = new()
            {
                Account = owner.Address,
                Destination = receiver.Address,
                Amount = Usd(issuer, "10"),
                FinishAfter = await LedgerClock.NowAsync() + LedgerClock.Ahead,
            };

            XahauTransactionResponse first = (await SendAsync(client, owner, create))!;

            EscrowEntry entry = (await EscrowAsync(client, LedgerIds.Escrow(owner.Address, first.Sequence!.Value)))!;
            Assert.AreEqual(Usd(issuer, "10"), entry.Amount);
            Assert.AreEqual(1_250_000_000u, entry.TransferRate);
            Assert.AreEqual((10m, 1u), await LockedAsync(client, owner, issuer));
            Assert.AreEqual(20m, await HeldAsync(client, owner, issuer), "It is still on the line.");
            // The later ones must not depend on how many ledgers have passed.
            EscrowCreate later = create with { FinishAfter = create.FinishAfter + 3600 };
            // What is locked can neither be locked again nor be spent.
            await SendAsync(client, owner, later with { Amount = Usd(issuer, "15") }, "tecINSUFFICIENT_FUNDS");
            await SendAsync(
                client,
                owner,
                new Payment { Account = owner.Address, Destination = issuer.Address, Amount = Usd(issuer, "15") },
                "tecPATH_PARTIAL");

            XahauTransactionResponse second = (await SendAsync(client, owner, later with { Amount = Usd(issuer, "4") }))!;
            Assert.AreEqual((14m, 2u), await LockedAsync(client, owner, issuer));
            await SendAsync(client, receiver, new EscrowCancel
            {
                Account = receiver.Address,
                Owner = owner.Address,
                OfferSequence = second.Sequence,
            });
            Assert.AreEqual((10m, 1u), await LockedAsync(client, owner, issuer));

            await LedgerClock.WaitPastAsync(create.FinishAfter!.Value);
            EscrowFinish finish = new() { Account = other.Address, Owner = owner.Address, OfferSequence = first.Sequence };
            await SendAsync(client, other, finish, "tecNO_LINE");
            await SendAsync(client, receiver, new TrustSet { Account = receiver.Address, LimitAmount = Usd(issuer, "100") });
            await SendAsync(client, other, finish);

            // The fee of the issuer comes out of what was locked: 10 at the rate 1.25.
            Assert.AreEqual(8m, await HeldAsync(client, receiver, issuer));
            Assert.AreEqual(10m, await HeldAsync(client, owner, issuer));
            RippleStateEntry line = (await LineAsync(client, owner, issuer))!;
            Assert.IsNull(line.LockedBalance);
            Assert.IsNull(line.LockCount);
        }

        /// <summary>A condition needs no waiting: the escrow can be finished at once.</summary>
        [TestMethod]
        public async Task TestIEscrow_OfATokenMakesTheLineOfADestinationThatFinishesItself()
        {
            Party[] parties = await PartiesAsync(4);
            using Party issuer = parties[0];
            using Party owner = parties[1];
            using Party receiver = parties[2];
            using Party other = parties[3];
            await using XahauClient client = await RpcStand.ConnectAsync();
            await SendAsync(
                client, issuer, new AccountSet { Account = issuer.Address, SetFlag = AccountSetAsfFlag.asfDefaultRipple });
            await SendAsync(client, owner, new TrustSet { Account = owner.Address, LimitAmount = Usd(issuer, "100") });
            await SendAsync(
                client, issuer, new Payment { Account = issuer.Address, Destination = owner.Address, Amount = Usd(issuer, "5") });
            PreimageCondition pair = PreimageCondition.FromPreimage(RandomNumberGenerator.GetBytes(32));
            XahauTransactionResponse created = (await SendAsync(client, owner, new EscrowCreate
            {
                Account = owner.Address,
                Destination = receiver.Address,
                Amount = Usd(issuer, "3"),
                Condition = pair.Condition,
                CancelAfter = await LedgerClock.NowAsync() + 3600,
            }))!;
            EscrowFinish finish = new()
            {
                Account = other.Address,
                Owner = owner.Address,
                OfferSequence = created.Sequence,
                Condition = pair.Condition,
                Fulfillment = pair.Fulfillment,
            };

            await SendAsync(client, other, finish, "tecNO_LINE");
            Assert.IsNull(await LineAsync(client, receiver, issuer));
            await SendAsync(client, receiver, finish with { Account = receiver.Address });

            Assert.AreEqual(3m, await HeldAsync(client, receiver, issuer));
            Assert.AreEqual(2m, await HeldAsync(client, owner, issuer));
        }

        private static Task<EscrowEntry?> EscrowAsync(IXahauClient client, string id)
            => EntryAsync<EscrowEntry>(client, XahauLedgerEntrySelector.Index(id));

        /// <summary>The locked part of the line of a holder, and how many hold it.</summary>
        private static async Task<(decimal Locked, uint? Count)> LockedAsync(IXahauClient client, Party holder, Party issuer)
        {
            RippleStateEntry line = (await LineAsync(client, holder, issuer))!;
            Assert.IsTrue(line.LockedBalance!.TryGetDecimal(out decimal locked));
            // Like the balance, it is negative when the holder is the high side.
            return (Math.Abs(locked), line.LockCount);
        }
    }
}
