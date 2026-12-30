using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Methods;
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

        /// <summary>One program sends more than once with the same options.</summary>
        [TestMethod]
        public async Task TestUOptionsThatAreReused_GiveARecordForEachCall()
        {
            await using LedgerNode node = await Mainnet().ConnectAsync();
            List<string> hashes = new();
            XahauSubmitOptions options = Keep(pending => hashes.Add(pending.Hash));

            string first = await SendAsync(node.Client, "submit blob", options).WaitAsync(Observed<int>.Limit);
            node.Hash = null;
            string second = await SendAsync(node.Client, "submit json", options).WaitAsync(Observed<int>.Limit);

            CollectionAssert.AreEqual(new[] { first, second }, hashes);
            Assert.AreNotEqual(first, second);
        }

        /// <summary>Logs and messages print records, and whoever has the bytes can submit them.</summary>
        [TestMethod]
        public void TestURecord_IsPrintedWithoutTheBytes()
        {
            XahauPendingTransaction record = new(new string('A', 64), 21337, 120, 100, new string('C', 64))
            {
                Blob = "1200002200000000",
                Account = Key.DerivedAddress,
                Sequence = 7,
                SeenInLedger = 111,
            };

            string text = record.ToString();

            Assert.IsFalse(text.Contains(record.Blob, StringComparison.Ordinal), text);
            // A member that is added later must not be forgotten.
            foreach (PropertyInfo member in typeof(XahauPendingTransaction).GetProperties().Where(p => p.Name != "Blob"))
                StringAssert.Contains(text, $"{member.Name} = {member.GetValue(record)}");
        }

        /// <summary>
        /// A store can lose or mix up something. With a last ledger that is too early, or the number of another transaction, one that
        /// can still be applied would look expired.
        /// </summary>
        [TestMethod]
        [DataRow("Hash")]
        [DataRow("NetworkId")]
        [DataRow("Account")]
        [DataRow("Sequence")]
        [DataRow("TicketSequence")]
        [DataRow("LastLedgerSequence")]
        [DataRow("Blob")]
        public async Task TestURecordThatContradictsItsBytes_IsRefused(string member)
        {
            await using LedgerNode node = await Mainnet().ConnectAsync();
            XahauPendingTransaction record = Record(Signed());
            XahauSignature other = new XahauWallet(Key, XahauNetwork.Testnet).Sign(WalletTransactions.Make(
                "Payment", Key.DerivedAddress, $"\"NetworkID\":21338,\"Destination\":\"{WalletTransactions.One}\",\"Amount\":\"5\""));
            record = member switch
            {
                "Hash" => record with { Hash = new string('A', 64) },
                "NetworkId" => record with { Hash = other.Hash, Blob = other.Blob, LastLedgerSequence = null },
                "Account" => record with { Account = WalletTransactions.One },
                "Sequence" => record with { Sequence = 8 },
                "TicketSequence" => record with { TicketSequence = 3 },
                "LastLedgerSequence" => record with { LastLedgerSequence = Last - 1 },
                _ => record with { Blob = "1200" },
            };

            ArgumentException refused = await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => node.Client.WaitForOutcome(record).WaitAsync(Observed<int>.Limit));

            StringAssert.StartsWith(refused.Message, member + " ");
            await node.AssertNothingArrivedAsync();
        }

        /// <summary>What was lost is in the bytes: a ticket, for example, without which the transaction would look like another kind.</summary>
        [TestMethod]
        [DataRow(false, true)]
        [DataRow(true, true)]
        [DataRow(true, false)]
        public async Task TestURecordThatLostMembers_TakesThemFromItsBytes(bool withTicket, bool ticketIsThere)
        {
            await using LedgerNode node = Mainnet();
            node.HasTicket = ticketIsThere;
            await node.ConnectAsync();
            XahauPendingTransaction record = Record(Signed(withTicket ? ",\"Sequence\":0,\"TicketSequence\":3" : string.Empty)) with
            {
                Account = null, Sequence = null, TicketSequence = null, LastLedgerSequence = null,
            };
            Task<XahauTransactionOutcome> Look()
                => XahauSubmit.WaitForOutcomeAsync(node.Client, record, TimeSpan.Zero, default).WaitAsync(Observed<int>.Limit);

            if (ticketIsThere)
            {
                XahauTransactionExpiredException expired =
                    await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(Look);
                Assert.AreEqual(Last, expired.Pending.LastLedgerSequence);
                Assert.AreEqual(withTicket ? 3u : (uint?)null, expired.Pending.TicketSequence);
            }
            else
            {
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(Look);
            }
        }

        /// <summary>A store that has lost the member must not make "unknown" of an earlier copy into "never applied".</summary>
        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestURecordWithoutTheFlag_IsNeverExpired(bool hasIt)
        {
            await using LedgerNode node = await Mainnet().ConnectAsync();
            JsonObject stored = JsonSerializer.SerializeToNode(Record(Signed()) with { Sequence = 7 })!.AsObject();
            Assert.IsTrue(stored.ContainsKey("MayHaveBeenAppliedBefore"));
            if (!hasIt)
                stored.Remove("MayHaveBeenAppliedBefore");
            XahauPendingTransaction record = stored.Deserialize<XahauPendingTransaction>()!;
            Task<XahauTransactionOutcome> Look()
                => XahauSubmit.WaitForOutcomeAsync(node.Client, record, TimeSpan.Zero, default).WaitAsync(Observed<int>.Limit);

            if (hasIt)
                await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(Look);
            else
            {
                XahauOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(Look);
                StringAssert.Contains(unknown.Message, "the record does not say whether it was submitted before");
            }
        }

        /// <summary>Only the task of the last of several would be awaited, and the transaction would leave before the first has ended.</summary>
        [TestMethod]
        public void TestUSeveralStepsInOne_AreRefused()
        {
            Func<XahauPendingTransaction, CancellationToken, Task> store = (_, _) => Task.CompletedTask;
            store += (_, _) => Task.CompletedTask;

            Assert.ThrowsExactly<ArgumentException>(() => XahauSubmitOptions.RecordWith(store));
        }

        // After the submission

        /// <summary>
        /// "Any other exception: this call submitted nothing" is what a caller deletes his record by. So it has to hold for every
        /// exception, also for those that nobody expects.
        /// </summary>
        [TestMethod]
        [DataRow("submit json", "submit", "memory")]
        [DataRow("submit json", "submit", "broken")]
        [DataRow("submit json", "submit", "cancelled")]
        [DataRow("submit json", "submit", "no answer")]
        [DataRow("multisigned json", "submit", "memory")]
        [DataRow("wait json", "submit", "memory")]
        [DataRow("wait json", "tx", "memory")]
        [DataRow("wait json", "tx", "broken")]
        [DataRow("wait json", "tx", "cancelled")]
        [DataRow("wait blob", "ledger", "memory")]
        public async Task TestUAnyErrorAfterTheSubmission_IsAnUnknownOutcome(string way, string command, string kind)
        {
            await using LedgerNode node = await Mainnet().ConnectAsync();
            Exception? error = Error(kind);
            XahauPendingTransaction? record = null;

            XahauOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(
                () => SendAsync(Failing.From(command, error, node.Client), way, Keep(pending => record = pending))
                    .WaitAsync(Observed<int>.Limit));

            Assert.AreEqual(record, unknown.Pending);
            if (error is not null)
                Assert.AreSame(error, unknown.InnerException);
            Assert.AreEqual(1, node.Count("submit"));
        }

        /// <summary>An answer that cannot be read is as good as a lost one: the ledgers still tell.</summary>
        [TestMethod]
        public async Task TestUAnswerThatCannotBeRead_DoesNotEndTheWait()
        {
            await using LedgerNode node = await Mainnet().ConnectAsync();
            node.AppliedIn = LedgerNode.Before;

            await SendAsync(Failing.From("submit", null, node.Client), "wait json", XahauSubmitOptions.WithoutRecord)
                .WaitAsync(Observed<int>.Limit);

            Assert.AreEqual(1, node.Count("submit"));
        }

        [TestMethod]
        [DataRow("memory")]
        [DataRow("broken")]
        public async Task TestUAnyErrorOfTheWait_IsAnUnknownOutcome(string kind)
        {
            await using LedgerNode node = await Mainnet().ConnectAsync();
            Exception error = Error(kind)!;
            XahauPendingTransaction record = new(new string('A', 64), 21337, Last, LedgerNode.Before, null);

            XahauOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(
                () => XahauSubmit.WaitForOutcomeAsync(Failing.From("tx", error, node.Client), record, TimeSpan.Zero, default)
                    .WaitAsync(Observed<int>.Limit));

            Assert.AreSame(error, unknown.InnerException);
            Assert.AreEqual(record, unknown.Pending);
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

        /// <summary>The transaction brings the field, so nothing is filled in and the limit would do nothing.</summary>
        [TestMethod]
        [DataRow("Fee", "submit")]
        [DataRow("Fee", "wait")]
        [DataRow("Fee", "multisigned")]
        [DataRow("LastLedgerSequence", "submit")]
        [DataRow("LastLedgerSequence", "wait")]
        [DataRow("LastLedgerSequence", "multisigned")]
        public async Task TestULimits_AreRefusedForAFieldThatIsThere(string field, string way)
        {
            await using LedgerNode node = await Mainnet().ConnectAsync();
            JsonObject payment = NewPayment();
            payment[field] = field == "Fee" ? JsonValue.Create("12") : JsonValue.Create(150);
            XahauSubmitOptions options = field == "Fee"
                ? XahauSubmitOptions.WithoutRecord with { MaxFeeDrops = 100 }
                : XahauSubmitOptions.WithoutRecord with { LastLedgerDistance = 20 };

            ArgumentException refused = await Assert.ThrowsExactlyAsync<ArgumentException>(() => (way switch
            {
                "submit" => node.Client.Submit(payment, Wallet, options),
                "wait" => (Task)node.Client.SubmitAndWait(payment, Wallet, options),
                _ => node.Client.SubmitMultisigned(payment, new[] { new XahauWallet(SecondKey, XahauNetwork.Mainnet) }, options),
            }).WaitAsync(Observed<int>.Limit));

            StringAssert.Contains(refused.Message, field);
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

        // A node that is away longer than a request waits for the connection

        [TestMethod]
        public async Task TestUNoConnectionBeforeTheSubmission_IsATimeoutAndNothingWasSent()
        {
            await using LedgerNode node = await Impatient().ConnectAsync();
            await TakeAwayAsync(node);

            Xrpl.Client.Exceptions.TimeoutException thrown =
                await Assert.ThrowsExactlyAsync<Xrpl.Client.Exceptions.TimeoutException>(
                    () => SendAsync(node.Client, "wait json", XahauSubmitOptions.WithoutRecord).WaitAsync(Observed<int>.Limit));

            Assert.IsInstanceOfType<System.TimeoutException>(thrown.InnerException);
            Assert.AreEqual(0, node.Count("submit"));
        }

        /// <summary>
        /// The same timeout once the submission has begun says nothing about the transaction: the request that submits can be the
        /// one that waits, and so can every read after it.
        /// </summary>
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUNoConnectionAfterTheSubmissionHasBegun_LeavesTheOutcomeUnknown(bool isSent)
        {
            await using LedgerNode node = await Impatient().ConnectAsync();
            XahauSubmitOptions options = XahauSubmitOptions.WithoutRecord;
            if (isSent)
            {
                node.OnSubmit = async (session, request) =>
                {
                    await node.AnswerSubmitAsync(session, request);
                    await Task.Delay(TimeSpan.FromMilliseconds(200));
                    node.Away = true;
                    session.Drop();
                };
            }
            else
            {
                options = XahauSubmitOptions.RecordWith((_, _) => TakeAwayAsync(node));
            }

            XahauOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(
                () => SendAsync(node.Client, "wait json", options).WaitAsync(Observed<int>.Limit));

            Assert.IsInstanceOfType<Xrpl.Client.Exceptions.TimeoutException>(unknown.InnerException);
            Assert.IsFalse(XahauSubmit.WasNotSubmitted(unknown.InnerException), "a timeout proves nothing");
            Assert.AreEqual(isSent ? 1 : 0, node.Count("submit"));
        }

        private static LedgerNode Impatient() => new(XahauNetwork.Mainnet, new TransportOptions
        {
            StopAfterMaxAttempts = false,
            ConnectionAttemptTimeout = TimeSpan.FromSeconds(1.5),
            ConnectionAcquisitionTimeout = TimeSpan.FromSeconds(1.5),
        });

        private static async Task TakeAwayAsync(LedgerNode node)
        {
            node.Away = true;
            node.Sessions[^1].Drop();
            while (node.Client.IsConnected())
                await Task.Delay(10);
            // The client has to be done with the loss, which ends the waits of that moment.
            await Task.Delay(TimeSpan.FromMilliseconds(500));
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

        /// <summary>What the library throws is caught with one class, whatever part of it throws.</summary>
        [TestMethod]
        public void TestUExceptions_HaveOneBase()
        {
            Type[] others = typeof(XahauClient).Assembly.GetExportedTypes()
                .Where(type => type.IsSubclassOf(typeof(Exception)) && !type.IsSubclassOf(typeof(global::Xrpl.Client.Exceptions.XrplException)))
                .ToArray();

            Assert.AreEqual(0, others.Length, string.Join(", ", others.Select(type => type.Name)));
        }

        private static XahauPendingTransaction Record(XahauSignature signed)
            => new(signed.Hash, 21337, Last, LedgerNode.Before, LedgerNode.LedgerHash(LedgerNode.Before))
            {
                Blob = signed.Blob,
                Account = Key.DerivedAddress,
                MayHaveBeenAppliedBefore = false,
            };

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

        /// <summary>The errors of a client; null for an answer that is none.</summary>
        private static Exception? Error(string kind) => kind switch
        {
            "memory" => new OutOfMemoryException(),
            "broken" => new InvalidOperationException("The client is broken."),
            // Nobody has cancelled: the transport ends its requests with this too.
            "cancelled" => new OperationCanceledException("The connection was closed."),
            _ => null,
        };

        /// <summary>A client whose requests fail from one command on, after the node has got them.</summary>
        public class Failing : DispatchProxy
        {
            private IXahauClient _client = null!;
            private Exception? _error;
            private string _command = string.Empty;
            private bool _began;

            internal static IXahauClient From(string command, Exception? error, IXahauClient client)
            {
                IXahauClient failing = Create<IXahauClient, Failing>();
                Failing self = (Failing)(object)failing;
                (self._client, self._command, self._error) = (client, command, error);
                return failing;
            }

            /// <inheritdoc/>
            protected override object? Invoke(MethodInfo? method, object?[]? arguments)
            {
                object? result = method!.Invoke(_client, BindingFlags.DoNotWrapExceptions, null, arguments, null);
                _began |= arguments is { Length: > 0 } && arguments[0] switch
                {
                    SubmitRequest => _command == "submit",
                    TxRequest => _command == "tx",
                    LedgerRequest => _command == "ledger",
                    _ => false,
                };
                if (!_began || result is not Task sent)
                    return result;
                // The answer does not matter, only that the request has arrived.
                sent.ContinueWith(_ => { }, TaskScheduler.Default).Wait(Observed<int>.Limit);
                if (_error is not null)
                    throw _error;
                return result is Task<XahauResponse<SubmitResponse>> ? Task.FromResult<XahauResponse<SubmitResponse>>(null!) : result;
            }
        }

        private static LedgerNode Mainnet() => new(XahauNetwork.Mainnet);

        private static JsonObject NewPayment() => new()
        {
            ["TransactionType"] = "Payment",
            ["Account"] = Key.DerivedAddress,
            ["Destination"] = WalletTransactions.One,
            ["Amount"] = "5",
        };

        private static XahauSignature Signed(string more = "") => Wallet.Sign(WalletTransactions.Make(
            "Payment",
            Key.DerivedAddress,
            $"\"LastLedgerSequence\":{Last},\"Destination\":\"{WalletTransactions.One}\",\"Amount\":\"5\"" + more));
    }
}
