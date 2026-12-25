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
            Assert.AreEqual(Pending(), expired.Pending);
            Assert.IsFalse(expired.SequenceWasUsed);
            // Each ledger is read once, and asked for the transaction once.
            int[] range = Enumerable.Range((int)LedgerNode.Before, 7).ToArray();
            CollectionAssert.AreEqual(range, LedgersRead(node));
            CollectionAssert.AreEqual(
                range.Select(index => LedgerNode.LedgerHash((uint)index)).ToArray(),
                node.Received.Where(request => request.Command == "transaction_entry")
                    .Select(request => JsonNode.Parse(request.Text)!["ledger_hash"]!.GetValue<string>()).ToArray());
            Assert.AreEqual(2, node.Count("account_info"));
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
            // One look for an earlier copy.
            Assert.AreEqual(1, node.Count("tx"));
            Assert.AreEqual(0, node.Count("ledger"));
        }

        [TestMethod]
        [DataRow("CheckCancel")]
        [DataRow("CheckCreate")]
        [DataRow("CronSet")]
        [DataRow("DepositPreauth")]
        [DataRow("Invoke")]
        [DataRow("OracleDelete")]
        [DataRow("SetRegularKey")]
        [DataRow("SetRemarks")]
        [DataRow("TicketCreate")]
        public async Task TestUTemOfATypeWithoutLedger_IsFinal(string type)
        {
            await using LedgerNode node = await Mainnet("temMALFORMED").ConnectAsync();

            await Assert.ThrowsExactlyAsync<XahauTransactionFailedException>(() => WaitAsync(node, SignValid(type)));

            Assert.AreEqual(0, node.Count("ledger"));
        }

        /// <summary>
        /// The node gives these after a look into the ledger, or into its amendments, and it keeps the transaction. The seller of
        /// a URI token can change the currency in the next ledger, for example.
        /// </summary>
        [TestMethod]
        [DataRow("Payment", "temBAD_PATH_LOOP")]
        [DataRow("PaymentChannelClaim", "temBAD_SIGNER")]
        [DataRow("PaymentChannelFund", "temBAD_TRANSFER_RATE")]
        [DataRow("CheckCash", "temMALFORMED")]
        [DataRow("URITokenBuy", "temBAD_CURRENCY")]
        [DataRow("Import", "temMALFORMED")]
        [DataRow("OracleSet", "temMALFORMED")]
        [DataRow("OfferCreate", "temBAD_SEQUENCE")]
        [DataRow("OfferCancel", "temBAD_SEQUENCE")]
        [DataRow("TrustSet", "temDST_IS_SRC")]
        [DataRow("CheckCancel", "temDISABLED")]
        [DataRow("CheckCancel", "temBAD_SIGNATURE")]
        [DataRow("CheckCancel", "temNOBODY_KNOWS")]
        public async Task TestUTemThatDependsOnMore_IsNotFinal(string type, string answer)
        {
            foreach (bool failHard in new[] { false, true })
            {
                await using LedgerNode node = await Mainnet(answer).ConnectAsync();
                node.AppliedIn = Last;

                Assert.AreEqual(SubmitOutcome.Succeeded, (await WaitAsync(node, SignValid(type), failHard)).Outcome);
            }
        }

        /// <summary>An earlier copy of the same bytes can be in a ledger that is not looked at.</summary>
        [TestMethod]
        [DataRow("temBAD_AMOUNT", false)]
        [DataRow("temBAD_AMOUNT", true)]
        [DataRow("telINSUF_FEE_P", true)]
        public async Task TestURefusalOfWhatMayHaveBeenApplied_IsNotFinal(string answer, bool failHard)
        {
            await using LedgerNode node = Mainnet(answer);
            node.Sequence = LedgerNode.NextSequence + 1;
            await node.ConnectAsync();

            XahauOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(
                () => WaitAsync(node, failHard: failHard, isNew: true));

            Assert.IsTrue(unknown.Pending.MayHaveBeenAppliedBefore);
        }

        // fail_hard

        [TestMethod]
        [DataRow("telINSUF_FEE_P")]
        [DataRow("telCAN_NOT_QUEUE")]
        [DataRow("terPRE_SEQ")]
        [DataRow("tecPATH_DRY")]
        [DataRow("temBAD_AMOUNT")]
        public async Task TestURefusalWithFailHard_IsFinalForWhatWasMadeInThisCall(string answer)
        {
            JsonObject payment = NewPayment();
            await using LedgerNode node = await Mainnet(answer).ConnectAsync();
            // The node keeps even a transaction that it has dropped in its cache.
            node.HasItInTheCache = true;

            XahauTransactionFailedException failed =
                await Assert.ThrowsExactlyAsync<XahauTransactionFailedException>(() => PayAsync(node, payment, failHard: true));

            Assert.IsTrue(node.Sent("submit")["fail_hard"]!.GetValue<bool>());
            Assert.AreEqual(answer, failed.EngineResult);
            Assert.IsFalse(failed.ReachedLedger);
            Assert.AreEqual(1, node.Count("tx"));
            Assert.AreEqual(0, node.Count("ledger"));
            StringAssert.Contains(failed.Message, "same Sequence 7");
            if (answer == "telINSUF_FEE_P")
            {
                foreach (string expected in new[] { "same signed transaction", "no fee", "Fee of 10 drops", "loaded" })
                    StringAssert.Contains(failed.Message, expected);
            }

            // It left nothing behind, so the next call can say the same.
            await Assert.ThrowsExactlyAsync<XahauTransactionFailedException>(() => PayAsync(node, payment, failHard: true));
        }

        /// <summary>
        /// Another node was given the bytes before, without <c>fail_hard</c>, and kept them. What this one dropped says nothing
        /// about that copy.
        /// </summary>
        [TestMethod]
        [DataRow("telINSUF_FEE_P", true)]
        [DataRow("telINSUF_FEE_P", false)]
        [DataRow("terPRE_SEQ", true)]
        [DataRow("tecPATH_DRY", true)]
        public async Task TestURefusalWithFailHard_IsNotFinalForABlob(string answer, bool wasApplied)
        {
            await using LedgerNode node = await Mainnet(answer).ConnectAsync();
            node.AppliedIn = wasApplied ? Last : null;

            if (wasApplied)
                Assert.AreEqual(SubmitOutcome.Succeeded, (await WaitAsync(node, failHard: true)).Outcome);
            else
                await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => WaitAsync(node, failHard: true));
        }

        /// <summary>With a last ledger of the caller, signing again gives the same bytes at any time.</summary>
        [TestMethod]
        public async Task TestURefusalWithFailHard_IsNotFinalWhenTheCallerGaveTheLastLedger()
        {
            JsonObject payment = NewPayment();
            payment["LastLedgerSequence"] = Last;
            await using LedgerNode node = await Mainnet("telINSUF_FEE_P").ConnectAsync();
            node.AppliedIn = LedgerNode.Before + 1;

            Assert.AreEqual(SubmitOutcome.Succeeded, (await PayAsync(node, payment, failHard: true)).Outcome);
        }

        /// <summary>
        /// Two calls with the same open ledger fill in the same values and sign the same bytes. The first left a copy with the
        /// node.
        /// </summary>
        [TestMethod]
        public async Task TestURefusalWithFailHard_IsNotFinalAfterACallThatMadeTheSameBytes()
        {
            JsonObject payment = NewPayment();
            await using LedgerNode first = await Mainnet("telINSUF_FEE_P").ConnectAsync();
            await using LedgerNode second = await Mainnet("telINSUF_FEE_P").ConnectAsync();
            second.AppliedIn = LedgerNode.Before + 1;

            string hash = (await first.Client.Submit(payment, Wallet()).WaitAsync(Observed<int>.Limit)).Hash;
            XahauTransactionOutcome outcome = await PayAsync(second, payment, failHard: true);

            Assert.AreEqual(hash, outcome.Transaction.Hash);
            Assert.AreEqual(SubmitOutcome.Succeeded, outcome.Outcome);
        }

        /// <summary>A result of a later release, or none at all: nobody knows whether the transaction was dropped.</summary>
        [TestMethod]
        [DataRow("telNOBODY_KNOWS")]
        [DataRow("temBAD_SIGNATURE")]
        [DataRow("refused")]
        [DataRow("tec")]
        public async Task TestUResultThatNobodyKnows_IsNoRefusal(string answer)
        {
            await using LedgerNode node = await Mainnet(answer).ConnectAsync();
            node.AppliedIn = Last;

            Assert.AreEqual(SubmitOutcome.Succeeded, (await WaitAsync(node, failHard: true, isNew: true)).Outcome);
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
            Assert.IsTrue(unknown.Pending.MayHaveBeenAppliedBefore);
        }

        /// <summary>It is in a ledger: advice to replace it, or to send the rest, would have the caller pay again.</summary>
        [TestMethod]
        [DataRow("tesPARTIAL", "7")]
        [DataRow("telINSUF_FEE_P", "tesNEW")]
        [DataRow("telINSUF_FEE_P", null)]
        public async Task TestUAfterInclusion_NoReplacementIsAdvised(string answer, string? result)
        {
            await using LedgerNode node = await Mainnet(answer).ConnectAsync();
            node.AppliedIn = LedgerNode.Before + 1;
            node.FinalResult = result ?? string.Empty;
            node.FindsTransactions = result is not null;

            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));

            StringAssert.Contains(unknown.Message, "do not send another one");
            foreach (string advice in new[] { "the rest", "a new one", "new transaction", "signed transaction again" })
                Assert.IsFalse(unknown.Message.Contains(advice, StringComparison.Ordinal), unknown.Message);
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
            Assert.AreEqual(LedgerNode.LedgerHash(LedgerNode.Before), unknown.Pending.LedgerBeforeHash);
            Assert.AreEqual(21337u, unknown.Pending.NetworkId);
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
            Assert.AreEqual(Pending(), unknown.Pending);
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
            Assert.AreEqual(Pending(), cancelled.Pending);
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
        [DataRow("invalidParams")]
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

        /// <summary>
        /// The node gives the first three when something is thrown while it processes a transaction, or after that. The others
        /// can come from a gateway that has passed the transaction on.
        /// </summary>
        [TestMethod]
        [DataRow("internal")]
        [DataRow("internalSubmit")]
        [DataRow("internalJson")]
        [DataRow("gatewayTimeout")]
        [DataRow("tooBusy")]
        [DataRow("slowDown")]
        [DataRow("notSynced")]
        [DataRow("forbidden")]
        [DataRow("unknownCmd")]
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
        [DataRow("{\"account_data\":{},\"ledger_hash\":\"" + WalletTransactions.Hash + "\",\"ledger_index\":100,\"validated\":true}")]
        [DataRow("{\"account_data\":{\"Sequence\":7},\"ledger_hash\":\"A\",\"ledger_index\":100,\"validated\":true}")]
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

        /// <summary>
        /// Without the ticket at the end, an earlier copy can have used it. No answer to the submission excludes that: the node can
        /// be behind the one that gave the ledger before.
        /// </summary>
        [TestMethod]
        [DataRow("tesSUCCESS", true)]
        [DataRow("tesSUCCESS", false)]
        [DataRow("telINSUF_FEE_P", true)]
        [DataRow("telINSUF_FEE_P", false)]
        [DataRow("tefNO_TICKET", false)]
        [DataRow(null, true)]
        [DataRow(null, false)]
        public async Task TestUTicket_IsExpiredOnlyIfItIsStillThere(string? answer, bool isThere)
        {
            string blob = Sign("Payment", "\"Sequence\":0,\"TicketSequence\":3");
            await using LedgerNode node = Mainnet(answer ?? "tesSUCCESS");
            node.HasTicket = isThere;
            if (answer is null)
                node.OnSubmit = (session, request) => session.FailAsync(request, "internal");
            await node.ConnectAsync();

            if (!isThere)
            {
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node, blob));
                return;
            }
            XahauTransactionExpiredException expired =
                await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => WaitAsync(node, blob));
            Assert.IsFalse(expired.SequenceWasUsed);
            JsonNode asked = node.Sent("ledger_entry");
            Assert.AreEqual("validated", asked["ledger_index"]!.GetValue<string>());
            Assert.AreEqual(3u, asked["ticket"]!["ticket_seq"]!.GetValue<uint>());
        }

        // The second look: the number of the transaction

        /// <summary>No ledger has this transaction, and its number is used: that was another one, perhaps its replacement.</summary>
        [TestMethod]
        public async Task TestUSequenceThatAnotherOneTook_IsToldWithTheExpiry()
        {
            await using LedgerNode node = await Mainnet("telINSUF_FEE_P").ConnectAsync();
            node.UsedIn = LedgerNode.Before + 2;

            XahauTransactionExpiredException expired =
                await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => WaitAsync(node));

            Assert.IsTrue(expired.SequenceWasUsed);
            StringAssert.Contains(expired.Message, "Sequence 7");
            StringAssert.Contains(expired.Message, "may have paid already");
        }

        /// <summary>The node that is asked last can be behind the others, or not say which ledger it answers from.</summary>
        [TestMethod]
        [DataRow("behind once")]
        [DataRow("behind")]
        [DataRow("not validated")]
        public async Task TestUSequence_IsReadFromALedgerAfterTheLastOne(string answer)
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            int asked = 0;
            node.Intercept = async (session, request) =>
            {
                if (request.Command != "account_info" || Interlocked.Increment(ref asked) == 1
                    || (answer == "behind once" && asked > 2))
                    return false;
                string source = answer == "not validated"
                    ? LedgerNode.Source(Last).Replace("true", "false", StringComparison.Ordinal)
                    : LedgerNode.Source(Last - 1);
                await session.AnswerAsync(request, "{\"account_data\":{\"Sequence\":7}," + source + "}");
                return true;
            };
            await node.ConnectAsync();

            if (answer == "behind once")
                await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => WaitAsync(node));
            else
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));
        }

        // The proof for each ledger

        /// <summary>
        /// The node writes the list until something is thrown, and then answers with what it has (<c>LedgerToJson.cpp:237-257</c>).
        /// </summary>
        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestUListThatIsCut_IsNoProof(bool isFoundLater)
        {
            const uint index = LedgerNode.Before + 3;
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.AppliedIn = index;
            node.Ledgers[index] = LedgerNode.Ledger(index, OtherHash);
            node.FindsTransactions = false;
            node.Intercept = (_, request) =>
            {
                node.FindsTransactions |= isFoundLater && request.Command == "transaction_entry";
                return Task.FromResult(false);
            };
            await node.ConnectAsync();

            if (isFoundLater)
            {
                Assert.AreEqual(SubmitOutcome.Succeeded, (await WaitAsync(node)).Outcome);
                return;
            }
            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));
            StringAssert.Contains(unknown.Message, $"in the validated ledger {index}");
            Assert.IsTrue(unknown.Pending.MayHaveBeenAppliedBefore);
        }

        [TestMethod]
        [DataRow("missing")]
        [DataRow("not validated")]
        [DataRow("another ledger")]
        [DataRow("no ledger")]
        public async Task TestULedgerThatDoesNotSayItHasNoSuchTransaction_IsNoProof(string answer)
        {
            const uint index = LedgerNode.Before + 3;
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.Entries[index] = answer switch
            {
                "missing" => string.Empty,
                "not validated" => LedgerNode.Source(index).Replace("true", "false", StringComparison.Ordinal),
                "another ledger" => LedgerNode.Source(index + 1),
                _ => "\"validated\":true",
            };
            await node.ConnectAsync();

            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));

            StringAssert.Contains(unknown.Message, $"ledger {index}");
        }

        /// <summary>Several nodes answer behind one address. What one of them has shown is not undone by another.</summary>
        [TestMethod]
        [DataRow("ledger")]
        [DataRow("tx")]
        public async Task TestUTransactionThatWasSeenOnce_IsNeverExpired(string command)
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            int shown = 0;
            node.Intercept = async (session, request) =>
            {
                if (request.Command != command || node.Validated != LedgerNode.Before + 2 || Interlocked.Exchange(ref shown, 1) == 1)
                    return false;
                await session.AnswerAsync(request, command == "ledger"
                    ? LedgerNode.Ledger(LedgerNode.Before + 2, OtherHash, Hash)
                    : $$$"""{"tx_json":{"TransactionType":"Payment"},"hash":"{{{Hash}}}","validated":true}""");
                return true;
            };
            await node.ConnectAsync();

            XahauOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));

            Assert.AreEqual(1, shown);
            Assert.IsTrue(unknown.Pending.MayHaveBeenAppliedBefore);
        }

        // The chain that is looked at

        [TestMethod]
        [DataRow(null)]
        [DataRow(WalletTransactions.Hash)]
        public async Task TestULedgersOfAnotherChain_AreNoProof(string? before)
        {
            await using LedgerNode node = await Mainnet("tesSUCCESS").ConnectAsync();
            XahauPendingTransaction pending = Pending() with { LedgerBeforeHash = before };

            await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => LookAsync(node, pending));

            // What is found needs no such proof.
            node.AppliedIn = LedgerNode.Before + 1;
            Assert.AreEqual(SubmitOutcome.Succeeded, (await LookAsync(node, pending)).Outcome);
        }

        [TestMethod]
        public async Task TestUTransactionOfAnotherNetwork_IsNotLookedFor()
        {
            await using LedgerNode node = await Mainnet("tesSUCCESS").ConnectAsync();

            await Assert.ThrowsExactlyAsync<ArgumentException>(() => LookAsync(node, Pending() with { NetworkId = 21338 }));

            await node.AssertNothingArrivedAsync();
        }

        /// <summary>A record that a caller has put together without the account cannot be looked at twice.</summary>
        [TestMethod]
        public async Task TestUWithoutTheAccount_NothingIsExpired()
        {
            await using LedgerNode node = await Mainnet("tesSUCCESS").ConnectAsync();

            await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(
                () => LookAsync(node, Pending() with { Account = null, Sequence = null }));
        }

        [TestMethod]
        public async Task TestULargestLedgerIndex_DoesNotBeginAgain()
        {
            await using LedgerNode node =
                await new LedgerNode(XahauNetwork.Mainnet, validated: uint.MaxValue).ConnectAsync();
            XahauPendingTransaction pending = Pending() with
            {
                LastLedgerSequence = uint.MaxValue,
                LedgerBefore = uint.MaxValue,
                LedgerBeforeHash = LedgerNode.LedgerHash(uint.MaxValue),
            };

            await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => LookAsync(node, pending));
        }

        /// <summary>The transaction had expired before it was submitted, so there is no ledger to read.</summary>
        [TestMethod]
        public async Task TestULastLedgerBeforeTheSubmission_IsNotARangeWrittenBackwards()
        {
            await using LedgerNode node =
                await new LedgerNode(XahauNetwork.Mainnet, validated: Last + 10) { EngineResult = "tefMAX_LEDGER" }.ConnectAsync();

            XahauTransactionExpiredException expired =
                await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => WaitAsync(node));

            StringAssert.Contains(expired.Message, $"{Last}, had passed before");
            Assert.IsFalse(expired.Message.Contains($"from {Last + 10}", StringComparison.Ordinal), expired.Message);
        }

        // How much is asked

        [TestMethod]
        public async Task TestUOrdinaryCase_AsksForNothingMore()
        {
            await using LedgerNode node = await Mainnet("tesSUCCESS").ConnectAsync();
            node.AppliedIn = LedgerNode.Before + 2;

            await WaitAsync(node);

            Assert.AreEqual(
                "server_info,account_info,submit,tx,ledger,ledger,ledger,tx,ledger,ledger,tx", node.Sessions.Single().Commands);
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

        /// <summary>
        /// Without the ledger from which the node says that there is no account, an earlier copy can have made it in the
        /// meantime, in a ledger before the search.
        /// </summary>
        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestUMissingAccount_IsAProofOnlyWithItsLedger(bool namesTheLedger)
        {
            string blob = Sign("Import", "\"Blob\":\"7B7D\",\"Sequence\":0,\"Fee\":\"0\"");
            await using LedgerNode node = Mainnet("tesSUCCESS");
            node.Sequence = null;
            node.Intercept = async (session, request) =>
            {
                if (namesTheLedger || request.Command != "account_info")
                    return false;
                await session.FailAsync(request, "actNotFound");
                return true;
            };
            await node.ConnectAsync();

            if (namesTheLedger)
                await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => WaitAsync(node, blob));
            else
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node, blob));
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
                await session.FailAsync(request, "internal");
                return true;
            };
            await node.ConnectAsync();

            if (isFound)
                Assert.AreEqual(SubmitOutcome.Succeeded, (await WaitAsync(node)).Outcome);
            else
                await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(() => WaitAsync(node));
        }

        /// <summary>A node that has no time now has it later: that is about minutes and not about a number of requests.</summary>
        [TestMethod]
        [DataRow("tx", "tooBusy")]
        [DataRow("tx", "notSynced")]
        [DataRow("tx", "noNetwork")]
        [DataRow("ledger", "slowDown")]
        [DataRow("ledger", "noCurrent")]
        [DataRow("transaction_entry", "tooBusy")]
        [DataRow("account_info", "slowDown")]
        public async Task TestUBusyNode_IsWaitedForByTime(string command, string error)
        {
            await using LedgerNode node = Mainnet("tesSUCCESS");
            int refused = 0;
            bool lastsForEver = false;
            node.Intercept = async (session, request) =>
            {
                bool isSearch = node.Count("submit") > 0
                    && request.Command == command && !request.Text.Contains("\"validated\"", StringComparison.Ordinal);
                bool isLastLook = command == "account_info" && request.Command == command && node.Validated >= Last;
                if (!(isSearch || isLastLook) || (Interlocked.Increment(ref refused) > 30 && !lastsForEver))
                    return false;
                await session.FailAsync(request, error);
                return true;
            };
            await node.ConnectAsync();

            await Assert.ThrowsExactlyAsync<XahauTransactionExpiredException>(() => WaitAsync(node));
            Assert.IsTrue(refused > 30, "it was not refused often enough");

            lastsForEver = true;
            XahauOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<XahauOutcomeUnknownException>(
                () => LookAsync(node, Pending(), new SteppingTime()));
            Assert.AreEqual(error, ((XahauNodeException)unknown.InnerException!).Error);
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
        [DataRow("tesPARTIAL", "can still change")]
        [DataRow("telNOBODY_KNOWS", "not know")]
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
            Assert.AreEqual(Pending(), result.Pending);
            Assert.IsFalse(node.Sent("submit").AsObject().ContainsKey("fail_hard"));
            if (advice is null)
                Assert.IsNull(result.Advice);
            else
                StringAssert.Contains(result.Advice!, advice);
            Assert.IsFalse(result.Advice?.Contains("the rest", StringComparison.Ordinal) == true);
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
                () => node.Client.WaitForOutcome(Pending() with { Hash = "AB" }));
            await node.AssertNothingArrivedAsync();
        }

        [TestMethod]
        [DataRow("tesSUCCESS", true, SubmitOutcome.Succeeded)]
        [DataRow("tesPARTIAL", true, SubmitOutcome.AppliedPartially)]
        [DataRow("tecKILLED", true, SubmitOutcome.Failed)]
        [DataRow("\"200\"", true, SubmitOutcome.Failed)]
        [DataRow("\"255\"", true, SubmitOutcome.Failed)]
        [DataRow("\"256\"", true, null)]
        [DataRow("\"99\"", true, null)]
        [DataRow("tec", true, null)]
        [DataRow("tec-something", true, null)]
        [DataRow("tesSUCCESS", false, null)]
        [DataRow("tesSUCCESS", null, null)]
        [DataRow("tefFAILURE", true, null)]
        public void TestUOutcome_IsReadFromValidatedTransactionsOnly(string result, bool? validated, SubmitOutcome? expected)
        {
            string member = validated is null ? string.Empty : $",\"validated\":{(validated.Value ? "true" : "false")}";
            XahauTransactionResponse Read(string index) => NetworkVectors.Transaction(
                $$$"""{"TransactionType":"Payment"{{{index}}},"meta":{"TransactionResult":"{{{result.Trim('"')}}}",{{{LedgerNode.Metadata}}}}{{{member}}}}""");

            Assert.AreEqual(expected, Read(",\"ledger_index\":101").GetOutcome());
            // The wait does not take such an answer for one from a validated ledger either.
            Assert.IsNull(Read(string.Empty).GetOutcome());
        }

        private static XahauPendingTransaction Pending()
            => new(Hash, 21337, Last, LedgerNode.Before, LedgerNode.LedgerHash(LedgerNode.Before))
            {
                Account = Key.DerivedAddress,
                Sequence = LedgerNode.NextSequence,
            };

        /// <summary>The ledgers whose lists were asked for.</summary>
        private static int[] LedgersRead(LedgerNode node)
            => node.Received.Where(request => request.Command == "ledger")
                .Select(request => JsonNode.Parse(request.Text)!["ledger_index"]!.ToJsonString())
                .Where(index => index != "\"validated\"").Select(int.Parse).ToArray();

        private static int _amount = 1000;

        /// <summary>A payment that no other test makes: the library remembers what it has sent in this process.</summary>
        private static JsonObject NewPayment() => new()
        {
            ["TransactionType"] = "Payment",
            ["Account"] = Key.DerivedAddress,
            ["Destination"] = WalletTransactions.One,
            ["Amount"] = Interlocked.Increment(ref _amount).ToString(System.Globalization.CultureInfo.InvariantCulture),
        };

        private static XahauWallet Wallet() => new(Key, XahauNetwork.Mainnet);

        private static Task<XahauTransactionOutcome> PayAsync(LedgerNode node, JsonObject payment, bool failHard)
            => node.Client.SubmitAndWait(payment, Wallet(), failHard).WaitAsync(Observed<int>.Limit);

        private static Task<XahauTransactionOutcome> LookAsync(
            LedgerNode node, XahauPendingTransaction pending, TimeProvider? time = null)
            => XahauSubmit.WaitForOutcomeAsync(node.Client, pending, TimeSpan.Zero, default, time).WaitAsync(Observed<int>.Limit);

        /// <summary>Ten seconds pass between two looks at the clock.</summary>
        private sealed class SteppingTime : TimeProvider
        {
            private long _seconds;

            public override long TimestampFrequency => 1;

            public override long GetTimestamp() => Interlocked.Add(ref _seconds, 10);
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

        /// <summary>A transaction of a type with the fields that it has in the tests of the wallet.</summary>
        private static string SignValid(string type)
        {
            JsonObject transaction = WalletTransactions.Valid(type, Key.DerivedAddress);
            transaction["LastLedgerSequence"] = Last;
            return Wallet().Sign(transaction).Blob;
        }

        private static Task<XahauTransactionOutcome> WaitAsync(
            LedgerNode node, string? blob = null, bool failHard = false, CancellationToken token = default, bool isNew = false)
            => XahauSubmit.SubmitAndWaitAsync(node.Client, blob ?? Blob, failHard, TimeSpan.Zero, token, isNew)
                .WaitAsync(Observed<int>.Limit);

        private static Task<XahauSubmitResult> SubmitAsync(LedgerNode node) => node.Client.Submit(Blob).WaitAsync(Observed<int>.Limit);
    }
}
