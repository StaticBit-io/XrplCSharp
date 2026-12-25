using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Metadata;
using Xahau.Models.Transactions;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Core;
using Xrpl.Tests;

namespace Xahau.Tests
{
    /// <summary>
    /// What a caller is told about a transaction it has submitted. Two mistakes would have it pay twice: "failed" for one that
    /// can still be applied, and "never applied" for one that was.
    /// </summary>
    [TestClass]
    public class TestUSubmit
    {
        private const uint Last = LedgerNode.Before + 6;

        private static readonly LedgerKey Key = LedgerKey.FromEntropy(WalletTransactions.Entropy, "secp256k1");
        private static readonly string Blob = Sign("Payment", string.Empty);
        private static readonly string Hash = XahauBinary.TransactionHash(Blob)!;
        private static readonly string OtherHash = new('C', 64);

        // Refusals that are not final

        [TestMethod]
        [DataRow("telINSUF_FEE_P")]
        [DataRow("telCAN_NOT_QUEUE")]
        [DataRow("terPRE_SEQ")]
        [DataRow("terQUEUED")]
        [DataRow("terINSUF_FEE_B")]
        [DataRow("tefPAST_SEQ")]
        [DataRow("tefMAX_LEDGER")]
        [DataRow("tefEXCEPTION")]
        [DataRow("tecPATH_DRY")]
        [DataRow("tesSUCCESS")]
        public async Task TestUAnyAnswerButTem_CanStillBecomeASuccess(string answer)
        {
            await using LedgerNode node = await Mainnet(answer).ConnectAsync();
            node.HasItInTheCache = true;
            node.AppliedIn = Last;

            XahauTransactionOutcome outcome = await WaitAsync(node);

            Assert.AreEqual(SubmitOutcome.Succeeded, outcome.Outcome);
            Assert.AreEqual(Last, outcome.Transaction.LedgerIndex);
            Assert.AreEqual(1, node.Count("submit"));
        }

        [TestMethod]
        [DataRow("telINSUF_FEE_P", true)]
        [DataRow("telINSUF_FEE_P", false)]
        [DataRow("terPRE_SEQ", true)]
        [DataRow("tefPAST_SEQ", true)]
        [DataRow("tesSUCCESS", false)]
        [DataRow("tecPATH_DRY", false)]
        public async Task TestUTransactionInNoLedger_IsExpiredOnlyAfterItsLastOne(string answer, bool isInTheCache)
        {
            await using LedgerNode node = await Mainnet(answer).ConnectAsync();
            node.HasItInTheCache = isInTheCache;

            XahauTransactionExpiredException expired =
                await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => WaitAsync(node));

            Assert.AreEqual(Last, node.Validated);
            Assert.AreEqual(answer, expired.PreliminaryResult);
            Assert.AreEqual(new XahauPendingTransaction(Hash, Last, LedgerNode.Before), expired.Pending);
            // Each ledger is read once.
            CollectionAssert.AreEqual(
                Enumerable.Range((int)LedgerNode.Before, 7).ToArray(),
                node.Received.Where(request => request.Command == "ledger")
                    .Select(request => JsonNode.Parse(request.Text)!["ledger_index"]!.ToJsonString())
                    .Where(index => index != "\"validated\"").Select(int.Parse).ToArray());
            Assert.AreEqual(1, node.Count("submit"));
            if (answer == "telINSUF_FEE_P")
                StringAssert.Contains(expired.Message, "Fee of 12 drops");
        }

        [TestMethod]
        public async Task TestUTem_IsFinalAtOnce()
        {
            await using LedgerNode node = await Mainnet("temBAD_AMOUNT").ConnectAsync();

            XahauTransactionFailedException failed =
                await Assert.ThrowsExactlyAsync<XahauTransactionFailedException>(() => WaitAsync(node));

            Assert.AreEqual("temBAD_AMOUNT", failed.EngineResult);
            Assert.AreEqual(Hash, failed.Hash);
            Assert.IsFalse(failed.ReachedLedger);
            StringAssert.Contains(failed.Message, "same Sequence 7");
            Assert.AreEqual(0, node.Count("tx"));
        }

        /// <summary>
        /// The node compares the currency of the payment with that of the sale and calls another one malformed
        /// (<c>URIToken.cpp</c>, <c>preclaim</c>). The seller can change the sale in the next ledger, and the node still has the
        /// transaction then.
        /// </summary>
        [TestMethod]
        public async Task TestUTemThatDependsOnTheLedger_IsNotFinal()
        {
            string blob = Sign("URITokenBuy", WalletTransactions.Fields["URITokenBuy"]);
            await using LedgerNode node = await Mainnet("temBAD_CURRENCY").ConnectAsync();
            node.AppliedIn = Last;

            Assert.AreEqual(SubmitOutcome.Succeeded, (await WaitAsync(node, blob)).Outcome);

            await using LedgerNode hard = await Mainnet("temBAD_CURRENCY").ConnectAsync();
            await Assert.ThrowsExactlyAsync<XahauTransactionFailedException>(() => WaitAsync(hard, blob, failHard: true));
        }

        // fail_hard

        [TestMethod]
        [DataRow("telINSUF_FEE_P")]
        [DataRow("telCAN_NOT_QUEUE")]
        [DataRow("terPRE_SEQ")]
        [DataRow("tecPATH_DRY")]
        public async Task TestURefusalWithFailHard_IsFinal(string answer)
        {
            await using LedgerNode node = await Mainnet(answer).ConnectAsync();
            // The node keeps even a transaction that it has dropped in its cache.
            node.HasItInTheCache = true;

            XahauTransactionFailedException failed =
                await Assert.ThrowsExactlyAsync<XahauTransactionFailedException>(() => WaitAsync(node, failHard: true));

            Assert.IsTrue(node.Sent("submit")["fail_hard"]!.GetValue<bool>());
            Assert.AreEqual(answer, failed.EngineResult);
            Assert.IsFalse(failed.ReachedLedger);
            Assert.AreEqual(1, node.Count("tx"));
            Assert.AreEqual(0, node.Count("ledger"));
            foreach (string expected in new[] { "same signed transaction", "same Sequence 7", "no fee" })
                StringAssert.Contains(failed.Message, expected);
            if (answer == "telINSUF_FEE_P")
            {
                StringAssert.Contains(failed.Message, "Fee of 12 drops");
                StringAssert.Contains(failed.Message, "loaded");
            }
        }

        [TestMethod]
        [DataRow("telINSUF_FEE_P", 0u)]
        [DataRow("tefPAST_SEQ", 3u)]
        [DataRow("tefALREADY", 3u)]
        public async Task TestUFailHard_FindsAnEarlierSubmission(string answer, uint later)
        {
            await using LedgerNode node = await Mainnet(answer).ConnectAsync();
            node.AppliedIn = LedgerNode.Before + later;

            Assert.AreEqual(SubmitOutcome.Succeeded, (await WaitAsync(node, failHard: true)).Outcome);
        }

        // Results in a ledger

        [TestMethod]
        public async Task TestUTec_CarriesEveryHookExecution()
        {
            await using LedgerNode node = await Mainnet("tesSUCCESS").ConnectAsync();
            node.AppliedIn = LedgerNode.Before + 1;
            node.FinalResult = "tecHOOK_REJECTED";
            node.MoreMetadata = $$$"""
                ,"HookExecutions":[{"HookExecution":{"HookAccount":"{{{WalletTransactions.One}}}","HookEmitCount":0,"HookExecutionIndex":0,
                "HookHash":"{{{WalletTransactions.Hash}}}","HookInstructionCount":"5","HookResult":2,"HookReturnCode":"8000000000000005",
                "HookReturnString":"6E6F","HookStateChangeCount":0}}]
                """;

            XahauTransactionFailedException failed =
                await Assert.ThrowsExactlyAsync<XahauTransactionFailedException>(() => WaitAsync(node));

            Assert.AreEqual("tecHOOK_REJECTED", failed.EngineResult);
            Assert.IsTrue(failed.ReachedLedger);
            Assert.AreEqual(SubmitOutcome.Failed, failed.Transaction!.GetOutcome());
            HookExecution execution = failed.HookExecutions.Single();
            Assert.AreEqual("no", execution.ReturnText);
            Assert.AreEqual(-5, execution.ReturnCode);
            StringAssert.Contains(failed.Message, "Sequence 7 is used up");
            StringAssert.Contains(failed.Message, "12 drops");
        }

        [TestMethod]
        public async Task TestUTesPartial_IsAnOutcomeOfItsOwn()
        {
            await using LedgerNode node = await Mainnet("tesPARTIAL").ConnectAsync();
            node.AppliedIn = LedgerNode.Before + 1;
            node.FinalResult = "tesPARTIAL";

            Assert.AreEqual(SubmitOutcome.AppliedPartially, (await WaitAsync(node)).Outcome);
        }

        /// <summary>It has been applied, and nobody knows how. That is neither a success nor a failure.</summary>
        [TestMethod]
        [DataRow("tesNEW")]
        [DataRow("7")]
        public async Task TestUResultThatNobodyKnows_IsUnknown(string result)
        {
            await using LedgerNode node = await Mainnet("tesSUCCESS").ConnectAsync();
            node.AppliedIn = LedgerNode.Before + 1;
            node.FinalResult = result;

            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));

            StringAssert.Contains(unknown.Message, "has been applied");
        }

        // Lost connections and answers

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestUConnectionLostAfterItWasWritten_FindsItAgain(bool wasApplied)
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.AppliedIn = wasApplied ? LedgerNode.Before + 1 : null;
            node.OnSubmit = (session, _) => Dropped(session);
            await node.ConnectAsync();

            if (wasApplied)
                Assert.AreEqual(SubmitOutcome.Succeeded, (await WaitAsync(node)).Outcome);
            else
                await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => WaitAsync(node));

            Assert.AreEqual(2, node.Sessions.Count);
            Assert.AreEqual(1, node.Count("submit"), "it was sent again");
        }

        [TestMethod]
        [DataRow("tx")]
        [DataRow("ledger")]
        public async Task TestUConnectionLostWhileWaiting_FindsItAfterwards(string command)
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.AppliedIn = LedgerNode.Before + 3;
            int drops = 0;
            node.Intercept = async (session, request) =>
            {
                if (request.Command != command || Interlocked.Increment(ref drops) != 2)
                    return false;
                await Dropped(session);
                return true;
            };
            await node.ConnectAsync();

            Assert.AreEqual(SubmitOutcome.Succeeded, (await WaitAsync(node)).Outcome);
            Assert.AreEqual(2, node.Sessions.Count);
            Assert.AreEqual(1, node.Count("submit"));
        }

        /// <summary>Review Focus 2: the node restarts and comes back on another network.</summary>
        [TestMethod]
        [DataRow("submit")]
        [DataRow("tx")]
        [DataRow("ledger")]
        public async Task TestUNodeOfAnotherNetworkAfterAReconnect_LeavesTheOutcomeUnknown(string command)
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.Network = connection => connection == 0 ? 21337u : 21338u;
            node.Intercept = async (session, request) =>
            {
                if (request.Command != command)
                    return false;
                await Dropped(session);
                return true;
            };
            await node.ConnectAsync();

            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));

            Assert.AreEqual(Hash, unknown.Hash);
            Assert.AreEqual(Last, unknown.Pending.LastLedgerSequence);
            Assert.AreEqual(LedgerNode.Before, unknown.Pending.LedgerBefore);
            NetworkMismatchException cause = (NetworkMismatchException)unknown.InnerException!;
            Assert.AreEqual(21338u, cause.Actual);
            Assert.AreEqual("server_info", node.Sessions[1].Commands);
        }

        [TestMethod]
        public async Task TestUClosedClient_LeavesTheOutcomeUnknown()
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.Intercept = async (_, request) =>
            {
                if (request.Command == "tx")
                    await node.Client.Disconnect();
                return false;
            };
            await node.ConnectAsync();

            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));

            Assert.IsInstanceOfType<NotConnectedException>(unknown.InnerException);
        }

        [TestMethod]
        public async Task TestUNoAnswerInTime_IsUnknownForSubmitAndFollowedByTheWait()
        {
            TransportOptions options = new() { RequestTimeout = TimeSpan.FromSeconds(1) };
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet, options)
            {
                OnSubmit = (_, _) => Task.CompletedTask,
                AppliedIn = LedgerNode.Before + 1,
            }.ConnectAsync();

            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => SubmitAsync(node));

            Assert.IsInstanceOfType<global::Xrpl.Client.Exceptions.TimeoutException>(unknown.InnerException);
            Assert.AreEqual(new XahauPendingTransaction(Hash, Last, LedgerNode.Before), unknown.Pending);
            // The way to find out later.
            XahauTransactionOutcome later = await XahauSubmit
                .WaitForOutcomeAsync(node.Client, unknown.Pending, TimeSpan.Zero, default).WaitAsync(Observed<int>.Limit);
            Assert.AreEqual(SubmitOutcome.Succeeded, later.Outcome);
            Assert.AreEqual(SubmitOutcome.Succeeded, (await WaitAsync(node)).Outcome);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUCancelledAfterItWasWritten_IsNoFailure(bool wait)
        {
            using CancellationTokenSource cancelling = new();
            await using LedgerNode node = await new LedgerNode(XahauNetwork.Mainnet)
            {
                OnSubmit = (_, _) => cancelling.CancelAsync(),
            }.ConnectAsync();

            XahauWaitCanceledException cancelled = await Assert.ThrowsExactlyAsync<XahauWaitCanceledException>(
                () => wait ? WaitAsync(node, token: cancelling.Token) : (Task)node.Client.Submit(Blob, cancellationToken: cancelling.Token));

            Assert.AreEqual(cancelling.Token, cancelled.CancellationToken);
            Assert.AreEqual(new XahauPendingTransaction(Hash, Last, LedgerNode.Before), cancelled.Pending);
        }

        [TestMethod]
        public async Task TestUCancelledWhileWaiting_KeepsTheAnswer()
        {
            using CancellationTokenSource cancelling = new();
            await using LedgerNode node = Mainnet("telINSUF_FEE_P");
            node.Intercept = async (_, request) =>
            {
                if (request.Command == "tx")
                    await cancelling.CancelAsync();
                return false;
            };
            await node.ConnectAsync();

            XahauWaitCanceledException cancelled = await Assert.ThrowsExactlyAsync<XahauWaitCanceledException>(
                () => WaitAsync(node, token: cancelling.Token));

            Assert.AreEqual("telINSUF_FEE_P", cancelled.PreliminaryResult);
        }

        [TestMethod]
        public async Task TestUCancelledBeforeItWasSent_SendsNothing()
        {
            using CancellationTokenSource cancelling = new();
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.Intercept = async (_, request) =>
            {
                if (request.Command == "account_info")
                    await cancelling.CancelAsync();
                return false;
            };
            await node.ConnectAsync();

            OperationCanceledException cancelled = await Assert.ThrowsAsync<OperationCanceledException>(
                () => WaitAsync(node, token: cancelling.Token));

            Assert.IsNotInstanceOfType<XahauWaitCanceledException>(cancelled);
            await node.Client.Request<JsonNode>("ping").WaitAsync(Observed<int>.Limit);
            Assert.AreEqual(0, node.Count("submit"));
        }

        // Answers that say something else

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUAnswerAboutAnotherTransaction_IsAnError(bool wait)
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.OnSubmit = (session, request) => node.AnswerSubmitAsync(session, request, OtherHash);
            await node.ConnectAsync();

            XahauOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(
                () => wait ? WaitAsync(node) : (Task)SubmitAsync(node));

            Assert.AreEqual(Hash, unknown.Hash);
            StringAssert.Contains(unknown.Message, "another one");
        }

        [TestMethod]
        [DataRow("invalidTransaction")]
        [DataRow("tooBusy")]
        [DataRow("notSynced")]
        public async Task TestUErrorBeforeItWasProcessed_IsTheErrorOfTheNode(string error)
        {
            foreach (bool wait in new[] { false, true })
            {
                await using LedgerNode node = Mainnet("tesSUCCESS");
                node.OnSubmit = (session, request) => session.FailAsync(request, error);
                await node.ConnectAsync();

                XahauNodeException refused = await Assert.ThrowsExactlyAsync<XahauNodeException>(
                    () => wait ? WaitAsync(node) : (Task)SubmitAsync(node));

                Assert.AreEqual(error, refused.Error);
            }
        }

        /// <summary>The node gives the first three when something is thrown while it processes a transaction, or after that.</summary>
        [TestMethod]
        [DataRow("internal")]
        [DataRow("internalSubmit")]
        [DataRow("internalJson")]
        [DataRow("gatewayTimeout")]
        public async Task TestUErrorThatCanComeLater_LeavesItOpen(string error)
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.OnSubmit = (session, request) => session.FailAsync(request, error);
            node.AppliedIn = LedgerNode.Before + 1;
            await node.ConnectAsync();

            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => SubmitAsync(node));

            Assert.IsInstanceOfType<XahauNodeException>(unknown.InnerException);
            Assert.AreEqual(SubmitOutcome.Succeeded, (await WaitAsync(node)).Outcome);
        }

        [TestMethod]
        [DataRow("{\"account_data\":{\"Sequence\":7},\"ledger_hash\":\"A\",\"ledger_index\":100}")]
        [DataRow("{\"account_data\":{\"Sequence\":7},\"ledger_hash\":\"A\",\"ledger_index\":100,\"validated\":false}")]
        [DataRow("{\"account_data\":{\"Sequence\":7},\"ledger_hash\":\"A\",\"validated\":true}")]
        [DataRow("{\"account_data\":{\"Sequence\":7},\"ledger_current_index\":102,\"ledger_index\":102,\"validated\":true}")]
        [DataRow("{\"account_data\":{\"Sequence\":7},\"ledger_current_index\":102,\"ledger_hash\":\"A\",\"ledger_index\":102,\"validated\":true}")]
        [DataRow("{\"account_data\":{},\"ledger_hash\":\"A\",\"ledger_index\":100,\"validated\":true}")]
        public async Task TestUNoSureLedgerBefore_NothingIsSubmitted(string account)
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.Intercept = async (session, request) =>
            {
                if (request.Command != "account_info")
                    return false;
                await session.AnswerAsync(request, account);
                return true;
            };
            await node.ConnectAsync();

            await Assert.ThrowsExactlyAsync<UnreadableResultException>(() => WaitAsync(node));
            await Assert.ThrowsExactlyAsync<UnreadableResultException>(() => SubmitAsync(node));

            await node.Client.Request<JsonNode>("ping").WaitAsync(Observed<int>.Limit);
            Assert.AreEqual(0, node.Count("submit"));
        }

        // Not found, and no proof

        [TestMethod]
        [DataRow("missing")]
        [DataRow("not validated")]
        [DataRow("open, said to be validated")]
        [DataRow("another index")]
        [DataRow("no list")]
        [DataRow("empty list")]
        [DataRow("unreadable entry")]
        [DataRow("another chain")]
        public async Task TestUGapAmongTheLedgers_IsNoProof(string gap)
        {
            const uint index = LedgerNode.Before + 3;
            string ledger = LedgerNode.Ledger(index, OtherHash);
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.Ledgers[index] = gap switch
            {
                "missing" => string.Empty,
                "not validated" => ledger.Replace("\"validated\":true", "\"validated\":false", StringComparison.Ordinal),
                "open, said to be validated" =>
                    $$$"""{"ledger":{"closed":false,"ledger_index":{{{index}}},"parent_hash":"{{{LedgerNode.LedgerHash(index - 1)}}}","transactions":[]},"ledger_current_index":{{{index}}},"validated":true}""",
                "another index" => LedgerNode.Ledger(index + 1, OtherHash),
                "no list" => ledger.Replace($",\"transactions\":[\"{OtherHash}\"]", string.Empty, StringComparison.Ordinal),
                "empty list" => ledger.Replace($"\"{OtherHash}\"", string.Empty, StringComparison.Ordinal),
                "unreadable entry" => ledger.Replace($"\"{OtherHash}\"", "{\"a\":1}", StringComparison.Ordinal),
                _ => ledger.Replace(LedgerNode.LedgerHash(index - 1), OtherHash, StringComparison.Ordinal),
            };
            Assert.AreNotEqual(ledger, node.Ledgers[index]);
            await node.ConnectAsync();

            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));

            StringAssert.Contains(unknown.Message, $"ledger {index}");
            Assert.AreEqual(Hash, unknown.Hash);
        }

        [TestMethod]
        public async Task TestUGapThatIsFilled_IsAProof()
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            const uint index = LedgerNode.Before + 3;
            node.Ledgers[index] = string.Empty;
            node.Intercept = (_, request) =>
            {
                if (request.Command == "tx" && node.Validated > Last)
                    node.Ledgers.Remove(index);
                return Task.FromResult(false);
            };
            await node.ConnectAsync();

            await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => WaitAsync(node));
        }

        /// <summary>A ledger lists it, and the node does not find it: it lags behind itself, or another one answers.</summary>
        [TestMethod]
        public async Task TestUTransactionThatIsListedButNotFound_IsUnknown()
        {
            await using LedgerNode node = await Mainnet("tesSUCCESS").ConnectAsync();
            node.AppliedIn = LedgerNode.Before + 2;
            node.FindsTransactions = false;

            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));

            StringAssert.Contains(unknown.Message, $"in the validated ledger {LedgerNode.Before + 2}");
        }

        /// <summary>
        /// The Sequence was used before this submission, and the node does not find the transaction: it can be in a ledger before
        /// the ones that were read, from an earlier submission of the same bytes.
        /// </summary>
        [TestMethod]
        [DataRow("tefPAST_SEQ")]
        [DataRow("telINSUF_FEE_P")]
        public async Task TestUSequenceThatWasUsedBefore_IsNeverExpired(string answer)
        {
            await using LedgerNode node = Mainnet(answer);
            node.Sequence = LedgerNode.NextSequence + 1;
            await node.ConnectAsync();

            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));

            Assert.IsTrue(unknown.Pending.MayHaveBeenAppliedBefore);
            // Nor when the caller takes the wait up again.
            await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => XahauSubmit
                .WaitForOutcomeAsync(node.Client, unknown.Pending, TimeSpan.Zero, default).WaitAsync(Observed<int>.Limit));
        }

        [TestMethod]
        [DataRow("tesSUCCESS", false)]
        [DataRow("telINSUF_FEE_P", false)]
        [DataRow("tefNO_TICKET", true)]
        [DataRow(null, true)]
        public async Task TestUTicket_IsExpiredOnlyIfItWasThere(string? answer, bool isOpen)
        {
            string blob = Sign("Payment", "\"Sequence\":0,\"TicketSequence\":3");
            await using LedgerNode node = Mainnet(answer ?? "tesSUCCESS");
            if (answer is null)
                node.OnSubmit = (session, request) => session.FailAsync(request, "internal");
            await node.ConnectAsync();

            if (isOpen)
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node, blob));
            else
                await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => WaitAsync(node, blob));
        }

        /// <summary>The first import of an account that does not exist yet.</summary>
        [TestMethod]
        public async Task TestUMissingAccount_IsNoObstacle()
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.Sequence = null;
            node.AppliedIn = LedgerNode.Before + 2;
            await node.ConnectAsync();

            XahauTransactionOutcome outcome = await WaitAsync(node, Sign("Import", "\"Blob\":\"7B7D\",\"Sequence\":0,\"Fee\":\"0\""));

            Assert.AreEqual(SubmitOutcome.Succeeded, outcome.Outcome);
        }

        [TestMethod]
        public async Task TestUNetworkThatStandsStill_IsNotWaitedForForEver()
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.LastValidated = LedgerNode.Before;
            await node.ConnectAsync();

            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));

            StringAssert.Contains(unknown.Message, "stays at 100");
        }

        [TestMethod]
        [DataRow(9, true)]
        [DataRow(10, false)]
        public async Task TestUFailedReads_AreRepeatedAFewTimes(int failures, bool isFound)
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.AppliedIn = LedgerNode.Before;
            int asked = 0;
            node.Intercept = async (session, request) =>
            {
                if (request.Command != "tx" || Interlocked.Increment(ref asked) > failures)
                    return false;
                await session.FailAsync(request, "tooBusy");
                return true;
            };
            await node.ConnectAsync();

            if (isFound)
                Assert.AreEqual(SubmitOutcome.Succeeded, (await WaitAsync(node)).Outcome);
            else
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));
        }

        [TestMethod]
        public async Task TestUAnotherTransactionFromTheNode_IsNotTakenForThisOne()
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.Intercept = async (session, request) =>
            {
                if (request.Command != "tx")
                    return false;
                await session.AnswerAsync(request, $$$"""
                    {"tx_json":{"TransactionType":"Payment"},"hash":"{{{OtherHash}}}","ledger_index":101,
                     "meta":{"TransactionResult":"tesSUCCESS",{{{LedgerNode.Metadata}}}},"validated":true}
                    """);
                return true;
            };
            await node.ConnectAsync();

            await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));
        }

        // LastLedgerSequence, results of Submit, arguments

        [TestMethod]
        public async Task TestUWithoutLastLedgerSequence_OnlySubmitTakesIt()
        {
            string blob = Sign("Payment", "\"LastLedgerSequence\":null");
            await using LedgerNode node = await Mainnet("tesSUCCESS").ConnectAsync();

            XahauTransactionException refused =
                await Assert.ThrowsExactlyAsync<XahauTransactionException>(() => WaitAsync(node, blob));
            Assert.AreEqual("LastLedgerSequence", refused.Path);
            await node.AssertNothingArrivedAsync();

            XahauSubmitResult result = await node.Client.Submit(blob).WaitAsync(Observed<int>.Limit);
            Assert.IsNull(result.Pending.LastLedgerSequence);

            // It never expires: the wait ends when the transaction is there.
            node.AppliedIn = node.Validated + 40;
            XahauTransactionOutcome outcome = await XahauSubmit
                .WaitForOutcomeAsync(node.Client, result.Pending, TimeSpan.Zero, default).WaitAsync(Observed<int>.Limit);
            Assert.AreEqual(SubmitOutcome.Succeeded, outcome.Outcome);
        }

        [TestMethod]
        [DataRow("tesSUCCESS", null)]
        [DataRow("tesPARTIAL", "next Sequence")]
        [DataRow("terQUEUED", "same Sequence 7")]
        [DataRow("terPRE_SEQ", "not final")]
        [DataRow("tefPAST_SEQ", "earlier submission")]
        [DataRow("tefALREADY", "earlier submission")]
        [DataRow("telINSUF_FEE_P", "loaded")]
        [DataRow("tecHOOK_REJECTED", "can still change")]
        [DataRow("temBAD_AMOUNT", "malformed")]
        public async Task TestUSubmit_GivesTheAnswerAndWhatItMeans(string answer, string? advice)
        {
            await using LedgerNode node = await Mainnet(answer).ConnectAsync();

            XahauSubmitResult result = await SubmitAsync(node);

            Assert.AreEqual(answer, result.EngineResult);
            Assert.AreEqual(Hash, result.Hash);
            Assert.AreEqual(new XahauPendingTransaction(Hash, Last, LedgerNode.Before), result.Pending);
            Assert.IsFalse(node.Sent("submit").AsObject().ContainsKey("fail_hard"));
            if (advice is null)
                Assert.IsNull(result.Advice);
            else
                StringAssert.Contains(result.Advice!, advice);
            if (answer == "telINSUF_FEE_P")
            {
                foreach (string expected in new[] { "Fee of 12 drops", "not final", "same signed transaction", "same Sequence 7" })
                    StringAssert.Contains(result.Advice!, expected);
            }
        }

        /// <summary>Everything in one call: what arrives is filled in, for this network, and signed by the wallet.</summary>
        [TestMethod]
        public async Task TestUTransactionAndWallet_AreFilledInSignedAndSent()
        {
            await using LedgerNode node = await Mainnet("tesSUCCESS").ConnectAsync();
            XahauWallet wallet = new(Key, XahauNetwork.Mainnet);
            LedgerKey[] keys = { LedgerKey.FromEntropy(Of(2), "ed25519"), LedgerKey.FromEntropy(Of(3), "secp256k1") };
            JsonObject payment = new()
            {
                ["TransactionType"] = "Payment",
                ["Account"] = Key.DerivedAddress,
                ["Destination"] = WalletTransactions.One,
                ["Amount"] = "5",
            };

            XahauSubmitResult alone = await node.Client.Submit(payment, wallet).WaitAsync(Observed<int>.Limit);
            JsonObject sent = XahauBinary.Decode(node.Sent("submit")["tx_blob"]!.GetValue<string>(), out _)!;
            node.Hash = null;
            await node.Client.SubmitMultisigned(
                payment, keys.Select(key => new XahauWallet(key, XahauNetwork.Mainnet)).ToArray()).WaitAsync(Observed<int>.Limit);
            JsonObject together = XahauBinary.Decode(node.Sent("submit")["tx_blob"]!.GetValue<string>(), out _)!;

            Assert.AreEqual(XahauBinary.TransactionHash(XahauBinary.Encode(sent)), alone.Hash);
            Assert.AreEqual(Key.PublicKey.ToUpperInvariant(), sent["SigningPubKey"]!.GetValue<string>());
            Assert.AreEqual(alone.Pending.LastLedgerSequence, sent["LastLedgerSequence"]!.GetValue<uint>());
            Assert.AreEqual(2, together["Signers"]!.AsArray().Count);
            // The fee was asked for two signers.
            JsonObject priced = XahauBinary.Decode(node.Sent("fee")["tx_blob"]!.GetValue<string>(), out _)!;
            Assert.AreEqual(2, priced["Signers"]!.AsArray().Count);
        }

        [TestMethod]
        public async Task TestUArguments_AreChecked()
        {
            await using LedgerNode node = await Mainnet("tesSUCCESS").ConnectAsync();
            XahauWallet wallet = new(Key, XahauNetwork.Mainnet);
            JsonObject payment = new();

            await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => ((IXahauClient)null!).Submit(Blob));
            await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => node.Client.Submit((string)null!));
            Assert.ThrowsExactly<ArgumentNullException>(() => { _ = node.Client.Submit((XahauSignature)null!); });
            Assert.ThrowsExactly<ArgumentException>(() => { _ = node.Client.SubmitAndWait(new XahauSignature(Blob, OtherHash)); });
            await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => node.Client.Submit(payment, null!));
            await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => node.Client.SubmitAndWait((JsonObject)null!, wallet));
            await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => node.Client.SubmitMultisigned(payment, null!));
            await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
                () => node.Client.SubmitMultisigned(payment, Array.Empty<XahauWallet>()));
            await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => node.Client.WaitForOutcome(null!));
            await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => node.Client.WaitForOutcome(new XahauPendingTransaction("AB", 5, 1)));
            await node.AssertNothingArrivedAsync();
        }

        [TestMethod]
        [DataRow("tesSUCCESS", true, SubmitOutcome.Succeeded)]
        [DataRow("tesPARTIAL", true, SubmitOutcome.AppliedPartially)]
        [DataRow("tecKILLED", true, SubmitOutcome.Failed)]
        [DataRow("\"200\"", true, SubmitOutcome.Failed)]
        [DataRow("tesSUCCESS", false, null)]
        [DataRow("tesSUCCESS", null, null)]
        [DataRow("tefFAILURE", true, null)]
        public void TestUOutcome_IsReadFromValidatedTransactionsOnly(string result, bool? validated, SubmitOutcome? expected)
        {
            string member = validated is null ? string.Empty : $",\"validated\":{(validated.Value ? "true" : "false")}";
            XahauTransactionResponse transaction = NetworkVectors.Transaction(
                $$$"""{"TransactionType":"Payment","meta":{"TransactionResult":"{{{result.Trim('"')}}}",{{{LedgerNode.Metadata}}}}{{{member}}}}""");

            Assert.AreEqual(expected, transaction.GetOutcome());
        }

        private static LedgerNode Mainnet(string answer) => new(XahauNetwork.Mainnet) { EngineResult = answer };

        private static byte[] Of(byte value) => Enumerable.Repeat(value, 16).ToArray();

        private static Task Dropped(NodeSession session)
        {
            session.Drop();
            return Task.CompletedTask;
        }

        private static string Sign(string type, string fields)
        {
            const string payment = "\"Destination\":\"" + WalletTransactions.One + "\",\"Amount\":\"5\"";
            JsonObject transaction = WalletTransactions.Make(
                type, Key.DerivedAddress, $"\"LastLedgerSequence\":{Last}" + (type == "Payment" ? $",{payment}" : string.Empty));
            return new XahauWallet(Key, XahauNetwork.Mainnet).Sign(WalletTransactions.Change(transaction, fields)).Blob;
        }

        private static Task<XahauTransactionOutcome> WaitAsync(
            LedgerNode node, string? blob = null, bool failHard = false, CancellationToken token = default)
            => XahauSubmit.SubmitAndWaitAsync(node.Client, blob ?? Blob, failHard, TimeSpan.Zero, token).WaitAsync(Observed<int>.Limit);

        private static Task<XahauSubmitResult> SubmitAsync(LedgerNode node) => node.Client.Submit(Blob).WaitAsync(Observed<int>.Limit);
    }
}
