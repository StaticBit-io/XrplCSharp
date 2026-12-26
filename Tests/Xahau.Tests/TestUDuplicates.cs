using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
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
            foreach (string word in new[] { hash, "submitted nothing", "Sequence", "ticket", "signed bytes again" })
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

        [TestMethod]
        public async Task TestUDifferentAtTheSameTime_BothAreSubmitted()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            node.OnSubmit = (session, request) => node.AnswerSubmitAsync(
                session, request, Utils.XahauBinary.TransactionHash(JsonNode.Parse(request.Text)!["tx_blob"]!.GetValue<string>()));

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
            JsonObject payment = WalletTransactions.Change(
                Payment(), "\"NetworkID\":21337,\"Sequence\":7,\"LastLedgerSequence\":120,\"Fee\":\"12\"");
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
        public async Task TestUAfterAnUnknownOutcome_TheBytesAreNotFree()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            node.OnSubmit = (session, request) => session.FailAsync(request, "internal");

            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => SubmitAsync(node, Payment()));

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
        /// A process can run for weeks. What no ledger can take any more is forgotten, and there is a limit for those who choose a
        /// last ledger that is far away.
        /// </summary>
        [TestMethod]
        public async Task TestUMemory_DoesNotGrow()
        {
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet).ConnectAsync();
            for (int amount = 1; amount <= 5; amount++)
            {
                node.Hash = null;
                await SubmitAsync(node, Payment(amount.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
            Assert.AreEqual(5, SubmittedTransactions.Of(node.Client).Count);
            await PassAsync(node, LedgerNode.Before + 25);
            node.Hash = null;
            await SubmitAsync(node, Payment("6"));
            Assert.AreEqual(1, SubmittedTransactions.Of(node.Client).Count);

            SubmittedTransactions known = new();
            for (uint i = 0; i < SubmittedTransactions.Limit + 10; i++)
            {
                // The later ones have an earlier end, so they are the first to go.
                Assert.IsTrue(known.TryBegin($"{i}", uint.MaxValue - i, mustBeNew: true));
                known.End($"{i}", mayBeSubmitted: true);
            }
            Assert.AreEqual(SubmittedTransactions.Limit, known.Count);
            Assert.IsFalse(known.TryBegin("0", uint.MaxValue, mustBeNew: true));
        }

        [TestMethod]
        public void TestUMemory_KeepsWhatIsRunning()
        {
            SubmittedTransactions known = new();
            Assert.IsTrue(known.TryBegin("a", 10, mustBeNew: true));
            Assert.IsTrue(known.TryBegin("a", 10, mustBeNew: false));

            known.Forget(20);
            Assert.IsFalse(known.TryBegin("a", 10, mustBeNew: true), "it has not ended");
            known.End("a", mayBeSubmitted: true);
            // The second call submitted nothing, which does not undo the first.
            known.End("a", mayBeSubmitted: false);
            Assert.IsFalse(known.TryBegin("a", 10, mustBeNew: true));

            known.Forget(21);
            Assert.AreEqual(0, known.Count);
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

        private static JsonObject Payment(string amount = "5") => new()
        {
            ["TransactionType"] = "Payment",
            ["Account"] = Key.DerivedAddress,
            ["Destination"] = WalletTransactions.One,
            ["Amount"] = amount,
        };
    }
}
