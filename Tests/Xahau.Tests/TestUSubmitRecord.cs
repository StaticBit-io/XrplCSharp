using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Transactions;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Client;
using Xrpl.Core;
using Xrpl.Tests;

namespace Xahau.Tests
{
    /// <summary>
    /// The record that a caller stores before his transaction is sent. A program that dies after it has sent something has
    /// nothing else to go on with.
    /// </summary>
    [TestClass]
    public class TestUSubmitRecord
    {
        private const uint Last = LedgerNode.Before + 6;

        // What autofill takes from the scripted node.
        private const uint OpenLedger = LedgerNode.Before + 2;

        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "secp256k1");
        private static readonly LedgerKey SecondKey = LedgerKey.FromEntropy(Enumerable.Repeat((byte)2, 16).ToArray(), "ed25519");

        private static XahauWallet Wallet => new(Key, XahauNetwork.Mainnet);

        [TestMethod]
        [DataRow("submit blob")]
        [DataRow("submit signature")]
        [DataRow("submit json")]
        [DataRow("submit dictionary")]
        [DataRow("submit class")]
        [DataRow("multisigned json")]
        [DataRow("multisigned dictionary")]
        [DataRow("multisigned class")]
        [DataRow("wait blob")]
        [DataRow("wait signature")]
        [DataRow("wait json")]
        [DataRow("wait dictionary")]
        [DataRow("wait class")]
        public async Task TestURecord_IsGivenAfterSigningAndBeforeTheFirstByte(string way)
        {
            await using LedgerNode node = await Mainnet().ConnectAsync();
            node.AppliedIn = LedgerNode.Before;
            List<XahauPendingTransaction> records = new();
            bool hasEnded = false;
            bool hadEnded = false;
            node.OnSubmit = (session, request) =>
            {
                hadEnded = hasEnded;
                return node.AnswerSubmitAsync(session, request);
            };
            XahauSubmitOptions options = XahauSubmitOptions.RecordWith(async (pending, _) =>
            {
                records.Add(pending);
                await AssertNothingWasSubmittedAsync(node);
                hasEnded = true;
            });

            string hash = await SendAsync(node.Client, way, options).WaitAsync(Observed<int>.Limit);

            Assert.AreEqual(1, records.Count);
            Assert.IsTrue(hadEnded, "the transaction left before the step had ended");
            Assert.AreEqual(1, node.Count("submit"));
            // The very bytes that were sent.
            XahauPendingTransaction record = records[0];
            string sent = node.Sent("submit")["tx_blob"]!.GetValue<string>();
            Assert.AreEqual(sent, record.Blob);
            Assert.AreEqual(XahauBinary.TransactionHash(sent), record.Hash);
            Assert.AreEqual(hash, record.Hash);
            Assert.AreEqual(XahauNetwork.Mainnet.Id, record.NetworkId);
            Assert.AreEqual(Key.DerivedAddress, record.Account);
            Assert.AreEqual(LedgerNode.NextSequence, record.Sequence);
            Assert.AreEqual(way.EndsWith("blob", StringComparison.Ordinal) || way.EndsWith("signature", StringComparison.Ordinal)
                ? Last : OpenLedger + 20, record.LastLedgerSequence);
            Assert.AreEqual(LedgerNode.Before, record.LedgerBefore);
            Assert.AreEqual(LedgerNode.LedgerHash(LedgerNode.Before), record.LedgerBeforeHash);
            Assert.IsFalse(record.MayHaveBeenAppliedBefore);
        }

        /// <summary>The caller cannot know it, and a wrong "no" would be a wrong "expired" later.</summary>
        [TestMethod]
        public async Task TestURecord_SaysWhetherTheBytesMayBeOld()
        {
            await using LedgerNode node = Mainnet();
            node.Sequence = LedgerNode.NextSequence + 1;
            await node.ConnectAsync();
            XahauPendingTransaction? record = null;

            XahauSubmitResult result = await node.Client.Submit(Signed().Blob, Keep(pending => record = pending))
                .WaitAsync(Observed<int>.Limit);

            Assert.IsTrue(record!.MayHaveBeenAppliedBefore);
            Assert.AreEqual(record, result.Pending);
        }

        [TestMethod]
        [DataRow("submit blob")]
        [DataRow("submit json")]
        [DataRow("multisigned json")]
        [DataRow("wait signature")]
        [DataRow("wait class")]
        public async Task TestUStepThatThrows_SendsNothing(string way)
        {
            await using LedgerNode node = await Mainnet().ConnectAsync();
            IOException full = new("The disk is full.");

            IOException thrown = await Assert.ThrowsExactlyAsync<IOException>(
                () => SendAsync(node.Client, way, XahauSubmitOptions.RecordWith((_, _) => Task.FromException(full)))
                    .WaitAsync(Observed<int>.Limit));

            Assert.AreSame(full, thrown);
            await AssertNothingWasSubmittedAsync(node);
        }

        /// <summary>Whether the step looks at the token or not: cancelled before the submission is not cancelled after it.</summary>
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUCancelledInTheStep_SendsNothing(bool stepLooks)
        {
            await using LedgerNode node = await Mainnet().ConnectAsync();
            using CancellationTokenSource cancelling = new();
            XahauSubmitOptions options = XahauSubmitOptions.RecordWith(async (_, token) =>
            {
                Assert.AreEqual(cancelling.Token, token);
                await cancelling.CancelAsync();
                if (stepLooks)
                    token.ThrowIfCancellationRequested();
            });

            // Not a XahauSubmittedException.
            await Assert.ThrowsAsync<OperationCanceledException>(
                () => node.Client.SubmitAndWait(NewPayment(), Wallet, options, cancelling.Token).WaitAsync(Observed<int>.Limit));

            await AssertNothingWasSubmittedAsync(node);
        }

        /// <summary>
        /// The last ledger passes while the record is stored. No ledger takes the transaction, and that is proved from the ledger
        /// before the step on: a copy that somebody else has sent meanwhile would be found.
        /// </summary>
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUStepThatTakesTooLong_EndsWithAProof(bool wasSentByAnother)
        {
            await using LedgerNode node = Mainnet();
            node.EngineResult = "tefMAX_LEDGER";
            await node.ConnectAsync();
            XahauSignature signature = Signed();
            node.Hash = signature.Hash;
            node.AppliedIn = wasSentByAnother ? LedgerNode.Before + 2 : null;
            XahauSubmitOptions options = XahauSubmitOptions.RecordWith(async (_, stop) =>
            {
                while (node.Validated < Last + 3)
                    await node.Client.Request<JsonNode>("ledger", new JsonObject { ["ledger_index"] = "validated" }, stop);
            });
            Task<XahauTransactionOutcome> Send() => XahauSubmit.SubmitAndWaitAsync(
                node.Client, signature.Blob, options, TimeSpan.Zero, default).WaitAsync(Observed<int>.Limit);

            if (wasSentByAnother)
            {
                Assert.AreEqual(SubmitOutcome.Succeeded, (await Send()).Outcome);
            }
            else
            {
                XahauTransactionExpiredException expired = await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(Send);
                Assert.AreEqual("tefMAX_LEDGER", expired.PreliminaryResult);
                Assert.AreEqual(LedgerNode.Before, expired.Pending.LedgerBefore);
            }
            Assert.AreEqual(1, node.Count("submit"));
        }

        /// <summary>The process dies while it waits for the answer; another one goes on with what was stored.</summary>
        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestURecord_IsEnoughForAnotherProcess(bool wasApplied)
        {
            await using LedgerNode node = Mainnet();
            node.OnSubmit = (_, _) => Task.CompletedTask;
            await node.ConnectAsync();
            string? file = null;
            using CancellationTokenSource death = new();
            Task first = node.Client.SubmitAndWait(
                NewPayment(), Wallet, Keep(pending => file = JsonSerializer.Serialize(pending)), death.Token);
            while (node.Count("submit") == 0 && !first.IsCompleted)
                await Task.Delay(5);
            node.AppliedIn = wasApplied ? LedgerNode.Before + 3 : null;

            await using XahauClient next = new(node.Url, XahauNetwork.Mainnet, new TransportOptions { UseCustomPing = false });
            await next.Connect().WaitAsync(Observed<int>.Limit);
            Assert.IsNotNull(file, "nothing was stored");
            XahauPendingTransaction record = JsonSerializer.Deserialize<XahauPendingTransaction>(file)!;
            Task<XahauTransactionOutcome> Resume()
                => XahauSubmit.WaitForOutcomeAsync(next, record, TimeSpan.Zero, default).WaitAsync(Observed<int>.Limit);

            if (wasApplied)
            {
                XahauTransactionOutcome outcome = await Resume();
                Assert.AreEqual(SubmitOutcome.Succeeded, outcome.Outcome);
                Assert.AreEqual(record.Hash, outcome.Transaction.Hash);
            }
            else
            {
                await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(Resume);
            }
            Assert.AreEqual(1, node.Count("submit"));
            await death.CancelAsync();
            await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => first.WaitAsync(Observed<int>.Limit));
        }

        // The other options

        [TestMethod]
        [DataRow("submit json")]
        [DataRow("multisigned json")]
        [DataRow("wait dictionary")]
        public async Task TestULimits_AreThoseOfTheFilledInTransaction(string way)
        {
            await using LedgerNode node = await Mainnet().ConnectAsync();
            node.AppliedIn = LedgerNode.Before;
            XahauPendingTransaction? record = null;
            XahauSubmitOptions options = Keep(pending => record = pending) with { LastLedgerDistance = 100, MaxFeeDrops = 9 };

            await Assert.ThrowsExactlyAsync<FeeLimitExceededException>(
                () => SendAsync(node.Client, way, options).WaitAsync(Observed<int>.Limit));
            Assert.IsNull(record, "there is a record of a transaction that was not signed");

            await SendAsync(node.Client, way, options with { MaxFeeDrops = 10 }).WaitAsync(Observed<int>.Limit);
            Assert.AreEqual(OpenLedger + 100, record!.LastLedgerSequence);
        }

        /// <summary>A limit for the fee that nobody looks at would be believed.</summary>
        [TestMethod]
        [DataRow("submit blob")]
        [DataRow("submit signature")]
        [DataRow("wait blob")]
        [DataRow("wait signature")]
        public async Task TestULimits_AreRefusedForASignedTransaction(string way)
        {
            await using LedgerNode node = await Mainnet().ConnectAsync();

            foreach (XahauSubmitOptions options in new[]
                {
                    XahauSubmitOptions.WithoutRecord with { MaxFeeDrops = 10 },
                    XahauSubmitOptions.WithoutRecord with { LastLedgerDistance = 20 },
                })
            {
                await Assert.ThrowsExactlyAsync<ArgumentException>(() => SendAsync(node.Client, way, options));
            }
            await node.AssertNothingArrivedAsync();
        }

        [TestMethod]
        public async Task TestUOptions_AreNeeded()
        {
            Assert.ThrowsExactly<ArgumentNullException>(() => XahauSubmitOptions.RecordWith(null!));
            await using LedgerNode node = await Mainnet().ConnectAsync();
            foreach (string way in new[] { "submit blob", "submit json", "multisigned json", "wait blob", "wait class" })
                await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => SendAsync(node.Client, way, null!), way);
            await node.AssertNothingArrivedAsync();
        }

        // What a caller catches

        /// <summary>One class for all that may have reached the network, and nobody can add a fourth kind.</summary>
        [TestMethod]
        public void TestUEndingsAfterTheSubmission_HaveOneBase()
        {
            Type[] kinds = typeof(XahauSubmittedException).Assembly.GetTypes()
                .Where(type => type.IsSubclassOf(typeof(XahauSubmittedException))).ToArray();

            CollectionAssert.AreEquivalent(
                new[]
                {
                    typeof(XahauTransactionFailedException), typeof(XahauTransactionExpiredException),
                    typeof(XahauOutcomeUnknownException),
                },
                kinds);
            Assert.IsTrue(typeof(XahauSubmittedException).IsAbstract);
            Assert.AreEqual(0, typeof(XahauSubmittedException).GetConstructors().Length);
        }

        private static async Task<string> SendAsync(IXahauClient client, string way, XahauSubmitOptions options)
        {
            JsonObject payment = NewPayment();
            Dictionary<string, object> dictionary = WalletTransactions.Dictionary(payment);
            TypedTransaction typed = new(payment, XahauTransactionType.Payment);
            XahauWallet[] signers = { new(SecondKey, XahauNetwork.Mainnet) };
            return way switch
            {
                "submit blob" => (await client.Submit(Signed().Blob, options)).Hash,
                "submit signature" => (await client.Submit(Signed(), options)).Hash,
                "submit json" => (await client.Submit(payment, Wallet, options)).Hash,
                "submit dictionary" => (await client.Submit(dictionary, Wallet, options)).Hash,
                "submit class" => (await client.Submit(typed, Wallet, options)).Hash,
                "multisigned json" => (await client.SubmitMultisigned(payment, signers, options)).Hash,
                "multisigned dictionary" => (await client.SubmitMultisigned(dictionary, signers, options)).Hash,
                "multisigned class" => (await client.SubmitMultisigned(typed, signers, options)).Hash,
                "wait blob" => (await client.SubmitAndWait(Signed().Blob, options)).Transaction.Hash!,
                "wait signature" => (await client.SubmitAndWait(Signed(), options)).Transaction.Hash!,
                "wait json" => (await client.SubmitAndWait(payment, Wallet, options)).Transaction.Hash!,
                "wait dictionary" => (await client.SubmitAndWait(dictionary, Wallet, options)).Transaction.Hash!,
                "wait class" => (await client.SubmitAndWait(typed, Wallet, options)).Transaction.Hash!,
                _ => throw new ArgumentException(way),
            };
        }

        /// <summary>A later request on the same connection would have arrived after a submission.</summary>
        private static async Task AssertNothingWasSubmittedAsync(LedgerNode node)
        {
            await node.Client.Request<JsonNode>("ping").WaitAsync(Observed<int>.Limit);
            Assert.AreEqual(0, node.Count("submit"));
        }

        private static XahauSubmitOptions Keep(Action<XahauPendingTransaction> keep) => XahauSubmitOptions.RecordWith((pending, _) =>
        {
            keep(pending);
            return Task.CompletedTask;
        });

        private static LedgerNode Mainnet() => new(XahauNetwork.Mainnet);

        private static JsonObject NewPayment() => new()
        {
            ["TransactionType"] = "Payment",
            ["Account"] = Key.DerivedAddress,
            ["Destination"] = WalletTransactions.One,
            ["Amount"] = "5",
        };

        private static XahauSignature Signed() => Wallet.Sign(WalletTransactions.Make(
            "Payment",
            Key.DerivedAddress,
            $"\"LastLedgerSequence\":{Last},\"Destination\":\"{WalletTransactions.One}\",\"Amount\":\"5\""));
    }
}
