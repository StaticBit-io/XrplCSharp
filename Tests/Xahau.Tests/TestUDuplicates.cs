using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Client.Exceptions;
using Xrpl.Core;
using Xrpl.Tests;

namespace Xahau.Tests
{
    /// <summary>
    /// Two payments that are equal and are filled in at the same time are one transaction. Two calls that both report it as a
    /// success would have the caller believe that he has paid twice.
    /// </summary>
    [TestClass]
    public class TestUDuplicates
    {
        private const uint Last = LedgerNode.Before + 20;

        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "secp256k1");
        private static readonly LedgerKey SecondKey = LedgerKey.FromEntropy(new byte[16], "ed25519");

        private static XahauWallet Wallet => new(Key, XahauNetwork.Mainnet);

        [TestMethod]
        [DataRow("submit")]
        [DataRow("wait")]
        [DataRow("multisigned")]
        public async Task TestUEqualAtTheSameTime_OneIsSubmittedAndTheOtherSaysSo(string way)
        {
            await using LedgerNode node =
                await new LedgerNode(XahauNetwork.Mainnet) { AppliedIn = LedgerNode.Before }.ConnectAsync();
            Func<Task>? answer = null;
            TaskCompletionSource arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
            node.OnSubmit = (session, request) =>
            {
                answer = () => node.AnswerSubmitAsync(session, request);
                arrived.TrySetResult();
                return Task.CompletedTask;
            };
            List<string> records = new();
            XahauSubmitOptions options = XahauSubmitOptions.RecordWith((pending, _) =>
            {
                records.Add(pending.Hash);
                return Task.CompletedTask;
            });

            Task<string> first = SendAsync(node.Client, way, Payment(), options);
            await arrived.Task.WaitAsync(Observed<int>.Limit);
            XahauDuplicateTransactionException refused = await Assert.ThrowsExactlyAsync<XahauDuplicateTransactionException>(
                () => SendAsync(node.Client, way, Payment(), options).WaitAsync(Observed<int>.Limit));
            await answer!();
            string hash = await first.WaitAsync(Observed<int>.Limit);

            Assert.AreEqual(hash, refused.Hash);
            Assert.AreEqual(1, node.Count("submit"));
            // The record of the first is not written over.
            CollectionAssert.AreEqual(new[] { hash }, records);
            foreach (string word in new[] { hash, "submitted nothing", "may be paying", "Sequence", "ticket", "signed bytes again", "Pending.Blob", "later ledger" })
                StringAssert.Contains(refused.Message, word);
        }

        /// <summary>The first call has returned, and the node still gives the old number: another one answers, for example.</summary>
        [TestMethod]
        public async Task TestUEqualAfterTheFirst_IsRefusedUntilTheBytesDiffer()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            XahauSubmitResult first = await SubmitAsync(node, Payment());

            await AssertRefusedAsync(node, Payment(), first.Hash);

            // A later last ledger, as after an expiry: a new try is another transaction.
            await PassAsync(node, node.Validated + 1);
            node.Hash = null;
            XahauSubmitResult next = await SubmitAsync(node, Payment());
            Assert.AreNotEqual(first.Hash, next.Hash);
            Assert.AreEqual(2, node.Count("submit"));
        }

        /// <summary>
        /// The first call has its answer and waits for the outcome, while the last ledger passes and others submit. A second one
        /// would find the transaction of the first and report it too.
        /// </summary>
        [TestMethod]
        public async Task TestUEqualWhileTheFirstStillWaits_IsRefused()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet) { AppliedIn = LedgerNode.Before + 1 }.ConnectAsync();
            TaskCompletionSource<Func<Task>> asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
            node.Intercept = (session, request) =>
                Task.FromResult(request.Command == "tx" && asked.TrySetResult(() => session.FailAsync(request, "txnNotFound")));

            Task<XahauTransactionOutcome> first = node.Client.SubmitAndWait(Filled(), Wallet, XahauSubmitOptions.WithoutRecord);
            Func<Task> answer = await asked.Task.WaitAsync(Observed<int>.Limit);
            string? hash = node.Hash;
            await PassAsync(node, Last + 5);
            node.Hash = null;
            await SubmitAsync(node, Payment("6"));
            node.Hash = hash;

            XrplException refused = await Assert.ThrowsAsync<XrplException>(() => SubmitAsync(node, Filled()));

            Assert.IsNotInstanceOfType<XahauSubmittedException>(refused);
            Assert.AreEqual(2, node.Count("submit"));
            await answer();
            Assert.AreEqual(SubmitOutcome.Succeeded, (await first.WaitAsync(Observed<int>.Limit)).Outcome);
        }

        /// <summary>
        /// Numbers that the caller gives do not change. After the last ledger the same transaction can only be found, and it is that
        /// of the earlier call. The reason says so, and it is the same for one that this client does not know.
        /// </summary>
        [TestMethod]
        [DataRow("5")]
        [DataRow("8")]
        public async Task TestUEqualAfterTheLastLedger_IsRefusedWithThatReason(string amount)
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet) { AppliedIn = LedgerNode.Before + 1 }.ConnectAsync();
            await SubmitAsync(node, Filled());
            await PassAsync(node, Last + 5);
            int records = 0;
            XahauSubmitOptions options = XahauSubmitOptions.RecordWith((_, _) =>
            {
                records++;
                return Task.CompletedTask;
            });

            XahauTransactionException refused = await Assert.ThrowsExactlyAsync<XahauTransactionException>(
                () => node.Client.SubmitAndWait(Filled(amount), Wallet, options).WaitAsync(Observed<int>.Limit));

            Assert.AreEqual("LastLedgerSequence", refused.Path);
            StringAssert.Contains(refused.Message, Wallet.Sign(Filled(amount)).Hash);
            Assert.AreEqual(0, records);
            Assert.AreEqual(1, node.Count("submit"));
        }

        /// <summary>Several nodes answer behind one address, and the next one does not have the last ledger yet.</summary>
        [TestMethod]
        public async Task TestUEqualAtANodeThatLags_IsRefused()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            XahauSubmitResult first = await SubmitAsync(node, Filled());
            await PassAsync(node, Last + 5);
            node.Hash = null;
            await SubmitAsync(node, Payment("6"));
            node.Intercept = async (session, request) =>
            {
                if (request.Command != "account_info")
                    return false;
                await session.AnswerAsync(
                    request, $"{{\"account_data\":{{\"Account\":\"{Key.DerivedAddress}\",\"Sequence\":7}},{LedgerNode.Source(Last - 2)}}}");
                return true;
            };

            await AssertRefusedAsync(node, Filled(), first.Hash);
            Assert.AreEqual(2, node.Count("submit"));
        }

        /// <summary>
        /// Whoever submits bytes with a request of his own is never refused, but it is noted: a call that signs must not take his
        /// transaction for its own.
        /// </summary>
        [TestMethod]
        [DataRow("submit")]
        [DataRow("inject")]
        [DataRow("submit_multisigned")]
        public async Task TestUEqualAfterARequest_IsRefused(string command)
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            XahauWallet[] signers = [new XahauWallet(SecondKey, XahauNetwork.Mainnet)];
            bool isTogether = command == "submit_multisigned";
            XahauSignature signature = isTogether ? XahauWallet.Combine(signers[0].SignFor(Filled()).Blob) : Wallet.Sign(Filled());
            JsonObject Parameters() => isTogether
                ? new JsonObject { ["tx_json"] = XahauBinary.Decode(signature.Blob, out _) }
                : new JsonObject { ["tx_blob"] = signature.Blob };

            await node.Client.Request<JsonNode>(command, Parameters()).WaitAsync(Observed<int>.Limit);

            XahauDuplicateTransactionException refused = await Assert.ThrowsExactlyAsync<XahauDuplicateTransactionException>(
                () => (isTogether
                    ? node.Client.SubmitMultisigned(Filled(), signers, XahauSubmitOptions.WithoutRecord)
                    : node.Client.Submit(Filled(), Wallet, XahauSubmitOptions.WithoutRecord)).WaitAsync(Observed<int>.Limit));
            Assert.AreEqual(signature.Hash, refused.Hash);
            await node.Client.Request<JsonNode>(command, Parameters()).WaitAsync(Observed<int>.Limit);
            Assert.AreEqual(2, node.Received.Count(request => request.Command is "submit" or "inject" or "submit_multisigned"));
        }

        [TestMethod]
        [DataRow("refused by the node")]
        [DataRow("cancelled")]
        [DataRow("too large")]
        public async Task TestUAfterARequestThatSubmittedNothing_TheBytesAreFree(string way)
        {
            TransportOptions transport = new();
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet, transport).ConnectAsync();
            using CancellationTokenSource cancelling = new();
            Task Send() => node.Client.Request<JsonNode>(
                "submit", new JsonObject { ["tx_blob"] = Wallet.Sign(Filled()).Blob }, cancelling.Token).WaitAsync(Observed<int>.Limit);

            switch (way)
            {
                case "refused by the node":
                    node.OnSubmit = (session, request) => session.FailAsync(request, "invalidTransaction");
                    await Assert.ThrowsExactlyAsync<XahauNodeException>(Send);
                    node.OnSubmit = null;
                    break;
                case "cancelled":
                    await cancelling.CancelAsync();
                    await Assert.ThrowsAsync<OperationCanceledException>(Send);
                    break;
                default:
                    transport.MaxRequestBytes = 300;
                    await Assert.ThrowsExactlyAsync<RequestTooLargeException>(Send);
                    transport.MaxRequestBytes = 1_000_000;
                    break;
            }

            await SubmitAsync(node, Filled());
        }

        /// <summary>
        /// The step submits something itself, and its exception says that this may have reached the network. The transaction whose
        /// record it was to store has not.
        /// </summary>
        [TestMethod]
        public async Task TestUStepThatFailsToSubmitAnother_SaysNothingWasSubmitted()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            XahauOutcomeUnknownException other = new(
                "It is not known.", new XahauPendingTransaction(new string('C', 64), XahauNetwork.Mainnet.Id, Last, LedgerNode.Before, null));

            XrplException failed = await Assert.ThrowsAsync<XrplException>(() => node.Client.Submit(
                Filled(), Wallet, XahauSubmitOptions.RecordWith((_, _) => Task.FromException(other))).WaitAsync(Observed<int>.Limit));

            Assert.IsNotInstanceOfType<XahauSubmittedException>(failed);
            Assert.AreSame(other, failed.InnerException);
            StringAssert.Contains(failed.Message, Wallet.Sign(Filled()).Hash);
            Assert.AreEqual(0, node.Count("submit"));
            // And the bytes are free.
            await SubmitAsync(node, Filled());
            Assert.AreEqual(1, node.Count("submit"));
        }

        [TestMethod]
        public async Task TestUDifferentAtTheSameTime_BothAreSubmitted()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            node.OnSubmit = (session, request) => node.AnswerSubmitAsync(
                session, request, XahauBinary.TransactionHash(JsonNode.Parse(request.Text)!["tx_blob"]!.GetValue<string>()));

            XahauSubmitResult[] results = await Task.WhenAll(SubmitAsync(node, Payment("5")), SubmitAsync(node, Payment("6")));

            Assert.AreNotEqual(results[0].Hash, results[1].Hash);
            Assert.AreEqual(2, node.Count("submit"));
        }

        /// <summary>Who has the signature means that very transaction, and sending it again is how he makes sure that it arrives.</summary>
        [TestMethod]
        public async Task TestUSignedBytes_CanBeSubmittedAgain()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            JsonObject filled = await node.Client.Autofill(Payment(), AutofillOptions.SignedBy(Key)).WaitAsync(Observed<int>.Limit);
            XahauSignature signature = Wallet.Sign(filled);

            await node.Client.Submit(signature, XahauSubmitOptions.WithoutRecord).WaitAsync(Observed<int>.Limit);
            await AssertRefusedAsync(node, Payment(), signature.Hash);
            await node.Client.Submit(signature, XahauSubmitOptions.WithoutRecord).WaitAsync(Observed<int>.Limit);
            await node.Client.Submit(signature.Blob, XahauSubmitOptions.WithoutRecord).WaitAsync(Observed<int>.Limit);

            Assert.AreEqual(3, node.Count("submit"));
        }

        /// <summary>Nothing has left, so the same call has to go through the next time.</summary>
        [TestMethod]
        [DataRow("the step throws")]
        [DataRow("cancelled")]
        [DataRow("refused by the node")]
        [DataRow("too large")]
        public async Task TestUAfterACallThatSubmittedNothing_TheBytesAreFree(string way)
        {
            TransportOptions transport = new();
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet, transport).ConnectAsync();
            // Complete, so that nothing large is asked before.
            JsonObject payment = Filled();
            using CancellationTokenSource cancelling = new();
            Task Send(XahauSubmitOptions options) => node.Client.Submit(payment, Wallet, options, cancelling.Token).WaitAsync(Observed<int>.Limit);

            switch (way)
            {
                case "the step throws":
                    await Assert.ThrowsExactlyAsync<IOException>(
                        () => Send(XahauSubmitOptions.RecordWith((_, _) => Task.FromException(new IOException("The disk is full.")))));
                    break;
                case "cancelled":
                    await Assert.ThrowsAsync<OperationCanceledException>(
                        () => Send(XahauSubmitOptions.RecordWith((_, _) => cancelling.CancelAsync())));
                    break;
                case "refused by the node":
                    node.OnSubmit = (session, request) => session.FailAsync(request, "invalidTransaction");
                    await Assert.ThrowsExactlyAsync<XahauNodeException>(() => Send(XahauSubmitOptions.WithoutRecord));
                    node.OnSubmit = null;
                    break;
                default:
                    transport.MaxRequestBytes = 300;
                    await Assert.ThrowsExactlyAsync<RequestTooLargeException>(() => Send(XahauSubmitOptions.WithoutRecord));
                    transport.MaxRequestBytes = 1_000_000;
                    break;
            }
            int before = node.Count("submit");

            await SubmitAsync(node, payment);

            Assert.AreEqual(before + 1, node.Count("submit"));
        }

        /// <summary>It may have been submitted, and that is what counts.</summary>
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUAfterAnUnknownOutcome_TheBytesAreNotFree(bool isCancelled)
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            using CancellationTokenSource cancelling = new();
            node.OnSubmit = (session, request) => isCancelled ? cancelling.CancelAsync() : session.FailAsync(request, "internal");

            XahauOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(
                () => node.Client.Submit(Payment(), Wallet, XahauSubmitOptions.WithoutRecord, cancelling.Token).WaitAsync(Observed<int>.Limit));

            await AssertRefusedAsync(node, Payment(), unknown.Hash);
            Assert.AreEqual(1, node.Count("submit"));
        }

        /// <summary>Each client knows its own submissions only, as the remarks of <see cref="XahauSubmit"/> say.</summary>
        [TestMethod]
        public async Task TestUAnotherClient_DoesNotKnow()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            await using XahauClient other = new(node.Url, XahauNetwork.Mainnet, new TransportOptions { UseCustomPing = false });
            await other.Connect().WaitAsync(Observed<int>.Limit);

            XahauSubmitResult first = await SubmitAsync(node, Payment());
            XahauSubmitResult second =
                await other.Submit(Payment(), Wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Observed<int>.Limit);

            Assert.AreEqual(first.Hash, second.Hash);
        }

        /// <summary>
        /// A process can run for weeks. What is over is forgotten with the next submission, or by a wait that sees the ledgers pass.
        /// </summary>
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUMemory_DoesNotGrow(bool byWaiting)
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            for (int amount = 1; amount <= 5; amount++)
            {
                node.Hash = null;
                await SubmitAsync(node, Payment(amount.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
            SubmittedTransactions known = SubmittedTransactions.Of(node.Client);
            Assert.AreEqual(5, known.Count);

            await PassAsync(node, Last + 10 + SubmittedTransactions.KeptLedgers);
            if (byWaiting)
            {
                node.AppliedIn = node.Validated + 3;
                node.Hash = new string('C', 64);
                await XahauSubmit.WaitForOutcomeAsync(
                    node.Client,
                    new XahauPendingTransaction(
                        node.Hash, XahauNetwork.Mainnet.Id, node.Validated + 5, node.Validated, LedgerNode.LedgerHash(node.Validated)),
                    TimeSpan.Zero, default).WaitAsync(Observed<int>.Limit);
                Assert.AreEqual(0, known.Count);
            }
            else
            {
                node.Hash = null;
                await SubmitAsync(node, Payment("6"));
                Assert.AreEqual(1, known.Count);
            }
        }

        /// <summary>However many there are: forgetting one that can still be applied would let an equal call through.</summary>
        [TestMethod]
        public void TestUMemory_KeepsAllThatAreNotOver()
        {
            SubmittedTransactions known = new();
            for (int i = 0; i < 30_000; i++)
            {
                using SubmittedTransactions.Attempt attempt = known.Begin($"{i}", 200, mustBeNew: true)!;
                attempt.MayBeSubmitted = true;
            }
            known.Validated(200 + SubmittedTransactions.KeptLedgers);
            Assert.AreEqual(30_000, known.Count);
            Assert.IsNull(known.Begin("0", 200, mustBeNew: true));

            known.Validated(201 + SubmittedTransactions.KeptLedgers);
            Assert.AreEqual(0, known.Count);
        }

        [TestMethod]
        public void TestUMemory_KeepsWhatIsRunningAndForgetsItAtItsEnd()
        {
            SubmittedTransactions known = new();
            SubmittedTransactions.Attempt first = known.Begin("a", 10, mustBeNew: true)!;
            SubmittedTransactions.Attempt second = known.Begin("a", 10, mustBeNew: false)!;
            first.MayBeSubmitted = true;

            known.Validated(500);
            Assert.IsNull(known.Begin("a", 10, mustBeNew: true), "it has not ended");
            second.Dispose();
            Assert.AreEqual(1, known.Count, "the first still runs");
            // No newer ledger comes, and it is over all the same. A second end is none.
            first.Dispose();
            first.Dispose();
            Assert.AreEqual(0, known.Count);
        }

        [TestMethod]
        public void TestUMemory_OfACallThatSubmittedNothing_DoesNotUndoAnother()
        {
            SubmittedTransactions known = new();
            SubmittedTransactions.Attempt first = known.Begin("a", 10, mustBeNew: true)!;
            using (SubmittedTransactions.Attempt second = known.Begin("a", 10, mustBeNew: false)!)
                first.MayBeSubmitted = true;
            first.Dispose();
            known.Begin("a", 10, mustBeNew: false)!.Dispose();

            Assert.IsNull(known.Begin("a", 10, mustBeNew: true));
        }

        /// <summary>
        /// One wrong answer must not make everything look over from then on, nor a test network that begins anew keep what comes
        /// after it.
        /// </summary>
        [TestMethod]
        public void TestUMemory_FollowsTheLedgersBack()
        {
            SubmittedTransactions known = new();
            known.Validated(uint.MaxValue);
            known.Validated(5);
            using (SubmittedTransactions.Attempt attempt = known.Begin("a", 10, mustBeNew: true)!)
                attempt.MayBeSubmitted = true;

            Assert.IsNull(known.Begin("a", 10, mustBeNew: true));
        }

        private static async Task AssertRefusedAsync(LedgerNode node, JsonObject payment, string hash)
        {
            XahauDuplicateTransactionException refused = await Assert.ThrowsExactlyAsync<XahauDuplicateTransactionException>(
                () => SubmitAsync(node, payment));
            Assert.AreEqual(hash, refused.Hash);
        }

        private static Task<XahauSubmitResult> SubmitAsync(LedgerNode node, JsonObject payment)
            => node.Client.Submit(payment, Wallet, XahauSubmitOptions.WithoutRecord).WaitAsync(Observed<int>.Limit);

        /// <summary>Lets the network validate ledgers up to one.</summary>
        private static async Task PassAsync(LedgerNode node, uint index)
        {
            while (node.Validated < index)
            {
                await node.Client.Request<JsonNode>("ledger", new JsonObject { ["ledger_index"] = "validated" })
                    .WaitAsync(Observed<int>.Limit);
            }
        }

        private static async Task<string> SendAsync(IXahauClient client, string way, JsonObject payment, XahauSubmitOptions options)
            => way switch
            {
                "submit" => (await client.Submit(payment, Wallet, options)).Hash,
                "wait" => (await client.SubmitAndWait(payment, Wallet, options)).Transaction.Hash!,
                _ => (await client.SubmitMultisigned(payment, new[] { new XahauWallet(SecondKey, XahauNetwork.Mainnet) }, options)).Hash,
            };

        /// <summary>One with numbers of its own, which are the same each time.</summary>
        private static JsonObject Filled(string amount = "5") => WalletTransactions.Change(
            Payment(amount), $"\"NetworkID\":21337,\"Sequence\":7,\"LastLedgerSequence\":{Last},\"Fee\":\"12\"");

        private static JsonObject Payment(string amount = "5") => new()
        {
            ["TransactionType"] = "Payment",
            ["Account"] = Key.DerivedAddress,
            ["Destination"] = WalletTransactions.One,
            ["Amount"] = amount,
        };
    }
}
