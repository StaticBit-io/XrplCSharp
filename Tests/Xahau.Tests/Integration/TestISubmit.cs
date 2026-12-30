using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Metadata;
using Xahau.Models.Methods;
using Xahau.Wallet;

using Xrpl.Core;

using static Xahau.Tests.Integration.RpcStand;

namespace Xahau.Tests.Integration
{
    /// <summary>Submitting against a node: what it answers at once, and what becomes of the transaction.</summary>
    [TestClass]
    public class TestISubmit
    {
        [TestMethod]
        public async Task TestIPayment_IsSubmittedAndValidated()
        {
            await using Setup setup = await Setup.CreateAsync();

            XahauTransactionOutcome outcome = await setup.Client.SubmitAndWait(setup.Payment(), setup.Wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);
            XahauSubmitResult next = await setup.Client.Submit(setup.Payment(), setup.Wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);
            XahauResponse<SubmitResponse> raw = await setup.Client.Request<SubmitResponse>(
                new SubmitRequest { TxBlob = (await setup.SignedAsync()).Blob }).WaitAsync(Limit);

            Assert.AreEqual(SubmitOutcome.Succeeded, outcome.Outcome);
            Assert.AreEqual("tesSUCCESS", next.EngineResult);
            Assert.IsTrue(next.Response.Applied);
            Assert.AreEqual(next.Hash, next.Response.TxJson!.Hash);
            AssertKnown(raw);
            Assert.AreEqual(
                SubmitOutcome.Succeeded, (await setup.Client.WaitForOutcome(next.Pending).WaitAsync(Limit)).Outcome);
        }

        [TestMethod]
        public async Task TestIRejectedByAHook_SaysWhyOnlyAfterTheLedger()
        {
            await using Setup setup = await Setup.CreateAsync();
            await HookFixtures.InstallAsync(setup.Receiver.Address, setup.Receiver.Secret, HookFixture.Reject);

            XahauSubmitResult submitted = await setup.Client.Submit(setup.Payment(), setup.Wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);
            XahauTransactionFailedException failed = await Assert.ThrowsExactlyAsync<XahauTransactionFailedException>(
                () => setup.Client.SubmitAndWait(setup.Payment(), setup.Wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit));

            Assert.AreEqual("tecHOOK_REJECTED", submitted.EngineResult);
            Assert.AreEqual("tecHOOK_REJECTED", failed.EngineResult);
            Assert.IsTrue(failed.ReachedLedger);
            HookExecution execution = failed.HookExecutions.Single();
            Assert.AreEqual("refused by test hook", execution.ReturnText);
            Assert.AreEqual(setup.Receiver.Address, execution.HookAccount);
        }

        /// <summary>The node deletes at most 256 entries with one transaction.</summary>
        [TestMethod]
        public async Task TestILargeNamespace_IsClearedInParts()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(100_000_000), XahauStand.FundAsync(200_000_000));
            TestAccount hooked = accounts[1];
            await HookFixtures.InstallAsync(hooked.Address, hooked.Secret, HookFixture.State);
            await HookFixtures.WriteStateAsync(accounts[0], hooked, 300, RpcStand.Limit);
            await using XahauClient client = await ConnectAsync();
            using LedgerKey key = LedgerKey.FromSeed(hooked.Secret);
            XahauWallet wallet = new(key, XahauNetwork.Mainnet);
            JsonObject clear = new()
            {
                ["TransactionType"] = "SetHook",
                ["Account"] = hooked.Address,
                ["Hooks"] = new JsonArray(new JsonObject
                {
                    ["Hook"] = new JsonObject { ["HookNamespace"] = HookFixtures.Namespace, ["Flags"] = 2 },
                }),
            };

            XahauTransactionOutcome first = await client.SubmitAndWait(clear, wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);
            XahauTransactionOutcome second = await client.SubmitAndWait(clear, wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);

            Assert.AreEqual(SubmitOutcome.AppliedPartially, first.Outcome);
            Assert.AreEqual("tesPARTIAL", first.Transaction.Result);
            Assert.AreEqual(SubmitOutcome.Succeeded, second.Outcome);
        }

        /// <summary>
        /// The node keeps what it has refused, and applies it when the obstacle is gone: here the transaction before it, which
        /// arrives later. With <c>fail_hard</c> it does not.
        /// </summary>
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestIRefusal_IsKeptOnlyWithoutFailHard(bool failHard)
        {
            await using Setup setup = await Setup.CreateAsync();
            JsonObject filled = await setup.Client.Autofill(setup.Payment(), AutofillOptions.SignedBy(setup.Wallet.PublicKey));
            XahauSignature before = setup.Wallet.Sign(filled);
            filled["Sequence"] = filled["Sequence"]!.GetValue<uint>() + 1;
            XahauSignature tooEarly = setup.Wallet.Sign(filled);

            XahauSubmitResult refused = await setup.Client.Submit(tooEarly, XahauSubmitOptions.WithoutRecord with { FailHard = failHard }).WaitAsync(Limit);
            Assert.AreEqual("terPRE_SEQ", refused.EngineResult);
            Assert.AreEqual(!failHard, refused.Response.Kept);
            await setup.Client.SubmitAndWait(before, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);

            // 20 ledgers of four seconds.
            Task<XahauTransactionOutcome> waiting = setup.Client.WaitForOutcome(refused.Pending).WaitAsync(TimeSpan.FromMinutes(3));
            if (failHard)
            {
                XahauTransactionExpiredException expired =
                    await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => waiting);
                Assert.AreEqual(refused.Hash, expired.Hash);
                Assert.IsFalse(expired.SequenceWasUsed);
            }
            else
            {
                Assert.AreEqual(SubmitOutcome.Succeeded, (await waiting).Outcome);
            }
        }

        [TestMethod]
        public async Task TestIFeeTooLow_IsExplained()
        {
            await using Setup setup = await Setup.CreateAsync();
            JsonObject cheap = setup.Payment();
            cheap["Fee"] = "9";

            XahauSubmitResult refused = await setup.Client.Submit(cheap, setup.Wallet, XahauSubmitOptions.WithoutRecord with { FailHard = true }).WaitAsync(Limit);

            Assert.AreEqual("telINSUF_FEE_P", refused.EngineResult);
            Assert.IsFalse(refused.Response.Kept);
            StringAssert.Contains(refused.Advice!, "Fee of 9 drops");
        }

        /// <summary>
        /// The proof against a real node: every ledger says that it does not have the transaction, and then the account is asked
        /// for the number. With a ticket the ledger entry of the ticket is.
        /// </summary>
        [TestMethod]
        [DataRow("nothing else")]
        [DataRow("another transaction with the same number")]
        [DataRow("a ticket")]
        [DataRow("a ticket that another one used")]
        public async Task TestIExpired_IsProved(string kind)
        {
            await using Setup setup = await Setup.CreateAsync();
            bool withTicket = kind.StartsWith("a ticket", StringComparison.Ordinal);
            bool isUsed = kind.Contains("another", StringComparison.Ordinal);
            JsonObject payment = setup.Payment();
            if (withTicket)
            {
                XahauTransactionOutcome created = await setup.Client.SubmitAndWait(
                    new JsonObject
                    {
                        ["TransactionType"] = "TicketCreate",
                        ["Account"] = setup.Sender.Address,
                        ["TicketCount"] = 1,
                    },
                    setup.Wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);
                payment["TicketSequence"] = created.Transaction.Sequence + 1;
            }
            JsonObject filled = await setup.Client.Autofill(payment, AutofillOptions.SignedBy(setup.Wallet.PublicKey));
            JsonObject cheap = filled.DeepClone().AsObject();
            cheap["Fee"] = "9";
            cheap["LastLedgerSequence"] = filled["LastLedgerSequence"]!.GetValue<uint>() - 17;

            XahauSubmitResult refused = await setup.Client.Submit(setup.Wallet.Sign(cheap), XahauSubmitOptions.WithoutRecord with { FailHard = true }).WaitAsync(Limit);
            Assert.AreEqual("telINSUF_FEE_P", refused.EngineResult);
            if (isUsed)
                await setup.Client.SubmitAndWait(setup.Wallet.Sign(filled), XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);

            Task<XahauTransactionOutcome> waiting = setup.Client.WaitForOutcome(refused.Pending).WaitAsync(Limit);
            if (withTicket && isUsed)
            {
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => waiting);
                return;
            }
            XahauTransactionExpiredException expired =
                await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => waiting);
            Assert.AreEqual(isUsed, expired.SequenceWasUsed);
            Assert.IsTrue(expired.SequenceLedger >= refused.Pending.LastLedgerSequence);
        }

        /// <summary>
        /// Two equal payments wanted at once. The numbers are given, so that both are the same bytes however the stand is timed: the
        /// receiver gets one payment, and one call says that it made none.
        /// </summary>
        [TestMethod]
        public async Task TestIEqualPaymentsAtOnce_OneIsMadeAndTheOtherIsRefused()
        {
            await using Setup setup = await Setup.CreateAsync();
            JsonObject payment = await setup.Client.Autofill(setup.Payment(), AutofillOptions.SignedBy(setup.Wallet.PublicKey));
            async Task<Exception?> SendAsync()
            {
                try
                {
                    await setup.Client.SubmitAndWait(payment, setup.Wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);
                    return null;
                }
                catch (Exception error)
                {
                    return error;
                }
            }

            Exception?[] ends = await Task.WhenAll(SendAsync(), SendAsync());

            Assert.AreEqual(1, ends.Count(error => error is null), string.Join('\n', ends.Select(error => $"{error}")));
            Assert.IsInstanceOfType<XahauDuplicateTransactionException>(ends.Single(error => error is not null));
            JsonObject info = await XahauStand.CallAsync(
                "account_info", new JsonObject { ["account"] = setup.Receiver.Address, ["ledger_index"] = "validated" });
            Assert.AreEqual("51000000", info["account_data"]!["Balance"]!.GetValue<string>());

            // The next one, after the first has returned, is another payment.
            XahauTransactionOutcome next = await setup.Client.SubmitAndWait(
                setup.Payment(), setup.Wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);
            Assert.AreEqual(SubmitOutcome.Succeeded, next.Outcome);
        }

        /// <summary>
        /// The same payment once more with the same numbers, when the first is over or was submitted with a request. The call would
        /// find the payment that was made and report it as its own.
        /// </summary>
        [TestMethod]
        [DataRow("after the first")]
        [DataRow("after the last ledger")]
        [DataRow("after a request")]
        public async Task TestIEqualPaymentLater_IsRefusedAndMadeOnce(string when)
        {
            await using Setup setup = await Setup.CreateAsync();
            JsonObject payment = await setup.Client.Autofill(setup.Payment(), AutofillOptions.SignedBy(setup.Wallet.PublicKey));
            uint last = payment["LastLedgerSequence"]!.GetValue<uint>() - 16;
            payment["LastLedgerSequence"] = last;
            XahauSignature signature = setup.Wallet.Sign(payment);

            if (when == "after a request")
                await setup.Client.Request<SubmitResponse>(new SubmitRequest { TxBlob = signature.Blob }).WaitAsync(Limit);
            else
                await setup.Client.SubmitAndWait(payment, setup.Wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);
            if (when == "after the last ledger")
            {
                while ((await setup.Client.Request<LedgerResponse>(new LedgerRequest { Ledger = XahauLedgerSpecifier.Validated })
                    .WaitAsync(Limit)).Result.LedgerIndex <= last)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1));
                }
            }

            Task<XahauTransactionOutcome> second = setup.Client.SubmitAndWait(payment, setup.Wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);

            if (when == "after the last ledger")
                Assert.AreEqual("LastLedgerSequence", (await Assert.ThrowsExactlyAsync<XahauTransactionException>(() => second)).Path);
            else
                Assert.AreEqual(signature.Hash, (await Assert.ThrowsExactlyAsync<XahauDuplicateTransactionException>(() => second)).Hash);
            // Whoever has the signature gets the one outcome.
            XahauTransactionOutcome first = await setup.Client.SubmitAndWait(signature, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);
            Assert.AreEqual(SubmitOutcome.Succeeded, first.Outcome);
            JsonObject info = await XahauStand.CallAsync(
                "account_info", new JsonObject { ["account"] = setup.Receiver.Address, ["ledger_index"] = "validated" });
            Assert.AreEqual("51000000", info["account_data"]!["Balance"]!.GetValue<string>());
        }

        /// <summary>The bytes go out with <c>submit</c>; the node also takes the same transaction as JSON.</summary>
        [TestMethod]
        public async Task TestISeveralSigners_AreCombinedAndSubmitted()
        {
            await using Setup setup = await Setup.CreateAsync();
            LedgerKey[] keys = new[] { 1, 2 }
                .Select(i => LedgerKey.FromEntropy(Enumerable.Repeat((byte)i, 16).ToArray(), i == 1 ? "ed25519" : "secp256k1"))
                .ToArray();
            XahauWallet[] signers = keys.Select(key => new XahauWallet(key, XahauNetwork.Mainnet)).ToArray();
            await setup.Client.SubmitAndWait(
                new JsonObject
                {
                    ["TransactionType"] = "SignerListSet",
                    ["Account"] = setup.Sender.Address,
                    ["SignerQuorum"] = 2,
                    ["SignerEntries"] = new JsonArray(signers.Select(signer => (JsonNode)new JsonObject
                    {
                        ["SignerEntry"] = new JsonObject { ["Account"] = signer.Account, ["SignerWeight"] = 1 },
                    }).ToArray()),
                },
                setup.Wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);

            XahauSubmitResult submitted = await setup.Client.SubmitMultisigned(setup.Payment(), signers, XahauSubmitOptions.WithoutRecord).WaitAsync(Limit);
            JsonObject filled = await setup.Client.Autofill(setup.Payment(), AutofillOptions.MultisignedBy(2));
            string blob = XahauWallet.Combine(signers.Select(signer => signer.SignFor(filled).Blob).ToArray()).Blob;
            JsonElement asJson = (await setup.Client.Request<JsonElement>(
                "submit_multisigned", new JsonObject { ["tx_json"] = Utils.XahauBinary.Decode(blob, out _) }).WaitAsync(Limit)).Result;

            Assert.AreEqual("tesSUCCESS", submitted.EngineResult);
            Assert.AreEqual(
                SubmitOutcome.Succeeded, (await setup.Client.WaitForOutcome(submitted.Pending).WaitAsync(Limit)).Outcome);
            Assert.AreEqual("tesSUCCESS", asJson.GetProperty("engine_result").GetString(), asJson.GetRawText());
        }

        /// <summary>A funded sender with its wallet, a receiver, and a client.</summary>
        private sealed class Setup : IAsyncDisposable
        {
            private readonly LedgerKey _key;

            private Setup(TestAccount sender, TestAccount receiver, XahauClient client)
            {
                Sender = sender;
                Receiver = receiver;
                Client = client;
                _key = LedgerKey.FromSeed(sender.Secret);
                Wallet = new XahauWallet(_key, XahauNetwork.Mainnet);
            }

            internal TestAccount Sender { get; }

            internal TestAccount Receiver { get; }

            internal XahauClient Client { get; }

            internal XahauWallet Wallet { get; }

            internal static async Task<Setup> CreateAsync()
            {
                TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
                return new Setup(accounts[0], accounts[1], await ConnectAsync());
            }

            internal JsonObject Payment() => new()
            {
                ["TransactionType"] = "Payment",
                ["Account"] = Sender.Address,
                ["Destination"] = Receiver.Address,
                ["Amount"] = "1000000",
            };

            internal async Task<XahauSignature> SignedAsync()
                => Wallet.Sign(await Client.Autofill(Payment(), AutofillOptions.SignedBy(_key)));

            public async ValueTask DisposeAsync()
            {
                await Client.DisposeAsync();
                _key.Dispose();
            }
        }
    }
}
