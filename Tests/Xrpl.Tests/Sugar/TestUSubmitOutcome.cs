using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Models.Common;
using Xrpl.Models.Methods;
using Xrpl.Models.Subscriptions;
using Xrpl.Models.Transactions;
using Xrpl.Sugar;
using Xrpl.Utils.Hashes;
using Xrpl.Tests;
using Xrpl.Wallet;

using TimeoutException = Xrpl.Client.Exceptions.TimeoutException;

namespace XrplTests.Xrpl.Sugar;

/// <summary>
/// How reliable submission decides a transaction's outcome (issue #266): the provisional result,
/// <c>fail_hard</c>, the validated ledger, <c>searched_all</c> and the ledgers of the range.
/// </summary>
[TestClass]
public class TestUSubmitOutcome
{
    private const string Hash = "E08D6E9754025BA2534A78707605E0601F03ACE063687A0CA1BDDACFCD1698C7";
    private const uint MinLedger = 100;
    private const uint LastLedger = 120;

    /// <summary>Answers the lookups and the validated-ledger reads in order, the ledger reads by index, and records the calls.</summary>
    private sealed class Script
    {
        private readonly Queue<Func<TransactionSummary>> _lookups = new Queue<Func<TransactionSummary>>();
        private readonly Queue<Func<uint>> _validated = new Queue<Func<uint>>();
        private readonly Dictionary<uint, Func<bool?>> _ledgers = new Dictionary<uint, Func<bool?>>();

        public List<TxRequest> Requests { get; } = new List<TxRequest>();

        /// <summary>The calls in the order they were made: "lookup", "validated" and "ledger N".</summary>
        public List<string> Calls { get; } = new List<string>();

        public Script Found(bool validated, string result = "tesSUCCESS")
        {
            _lookups.Enqueue(() => new TransactionSummary { Validated = validated, Meta = new Meta { TransactionResult = result } });
            return this;
        }

        public Script NotFound(bool? searchedAll, long? session = 1)
        {
            _lookups.Enqueue(() => throw new SubmitSugar.TransactionNotFoundException(searchedAll, session));
            return this;
        }

        public Script LookupThrows(Func<Exception> exception)
        {
            _lookups.Enqueue(() => throw exception());
            return this;
        }

        public Script LookupThrows(Exception exception)
        {
            _lookups.Enqueue(() => throw exception);
            return this;
        }

        public Script Validated(uint index)
        {
            _validated.Enqueue(() => index);
            return this;
        }

        public Script ValidatedThrows(Exception exception)
        {
            _validated.Enqueue(() => throw exception);
            return this;
        }

        /// <summary>What reading ledger <paramref name="index"/> answers; an unset ledger is validated and does not hold the transaction.</summary>
        public Script Ledger(uint index, Func<bool?> holds)
        {
            _ledgers[index] = holds;
            return this;
        }

        public int LedgerReads(uint index) => Calls.FindAll(call => call == $"ledger {index}").Count;

        public Task<TransactionSummary> Run(string submissionResult, bool failHard = false, uint minLedger = MinLedger, uint lastLedger = LastLedger, CancellationToken cancellationToken = default, JsonObject transaction = null) =>
            SubmitSugar.WaitForFinalTransactionOutcome(
                (request, _) =>
                {
                    Calls.Add("lookup");
                    Requests.Add(request);
                    return Task.FromResult(_lookups.Dequeue()());
                },
                _ =>
                {
                    Calls.Add("validated");
                    return Task.FromResult(_validated.Dequeue()());
                },
                (index, _) =>
                {
                    Calls.Add($"ledger {index}");
                    return Task.FromResult(_ledgers.TryGetValue(index, out Func<bool?> holds) ? holds() : false);
                },
                Hash,
                lastLedger,
                minLedger,
                submissionResult,
                failHard,
                TimeSpan.Zero,
                cancellationToken,
                transaction);
    }

    [TestMethod]
    public async Task ValidatedSuccessIsReturned()
    {
        Script script = new Script()
            .Found(validated: false).Validated(110)
            .Found(validated: true);

        TransactionSummary summary = await script.Run("tesSUCCESS");

        Assert.IsTrue(summary.Validated);
        Assert.HasCount(2, script.Requests);
    }

    [TestMethod]
    public async Task ValidatedTecFailsWithTheSummary()
    {
        Script script = new Script().Found(validated: true, result: "tecPATH_DRY");

        TransactionFailedException error = await Assert.ThrowsExactlyAsync<TransactionFailedException>(() => script.Run("tesSUCCESS"));

        Assert.AreEqual("tecPATH_DRY", error.EngineResult);
        Assert.IsNotNull(error.Result);
        Assert.IsTrue(error.ReachedLedger);
        Assert.AreEqual(Hash, error.Hash);
    }

    /// <summary>
    /// The case the issue opens with. The transaction is in the closed ledger <c>LastLedgerSequence</c>,
    /// which is not validated yet while the open ledger is already past it. Read against the open
    /// ledger it used to be reported expired; it is validated a moment later.
    /// </summary>
    [TestMethod]
    public async Task ClosedButNotValidatedAtTheLastLedgerIsNotExpired()
    {
        Script script = new Script()
            .Found(validated: false).Validated(LastLedger)
            .Found(validated: true);

        TransactionSummary summary = await script.Run("tesSUCCESS");

        Assert.IsTrue(summary.Validated);
    }

    /// <summary>Malformed in every ledger: no node can apply it later, so nothing is asked.</summary>
    [TestMethod]
    [DataRow("temARRAY_EMPTY")]
    [DataRow("temARRAY_TOO_LARGE")]
    [DataRow("temBAD_CURRENCY")]
    [DataRow("temBAD_FEE")]
    [DataRow("temBAD_ISSUER")]
    [DataRow("temBAD_LIMIT")]
    [DataRow("temBAD_MPT")]
    [DataRow("temBAD_NFTOKEN_TRANSFER_FEE")]
    [DataRow("temBAD_QUORUM")]
    [DataRow("temBAD_REGKEY")]
    [DataRow("temBAD_SEND_XRP_MAX")]
    [DataRow("temBAD_SEND_XRP_PARTIAL")]
    [DataRow("temBAD_SRC_ACCOUNT")]
    [DataRow("temBAD_TICK_SIZE")]
    [DataRow("temBAD_TRANSFER_FEE")]
    [DataRow("temBAD_TRANSFER_RATE")]
    [DataRow("temBAD_WEIGHT")]
    [DataRow("temCANNOT_PREAUTH_SELF")]
    [DataRow("temDST_IS_SRC")]
    [DataRow("temDST_NEEDED")]
    [DataRow("temEMPTY_DID")]
    [DataRow("temINVALID_ACCOUNT_ID")]
    [DataRow("temINVALID_COUNT")]
    [DataRow("temREDUNDANT")]
    [DataRow("temSEQ_AND_TICKET")]
    [DataRow("temXCHAIN_BAD_PROOF")]
    [DataRow("temXCHAIN_BRIDGE_BAD_ISSUES")]
    [DataRow("temXCHAIN_BRIDGE_BAD_MIN_ACCOUNT_CREATE_AMOUNT")]
    [DataRow("temXCHAIN_BRIDGE_BAD_REWARD_AMOUNT")]
    [DataRow("temXCHAIN_BRIDGE_NONDOOR_OWNER")]
    [DataRow("temXCHAIN_EQUAL_DOOR_ACCOUNTS")]
    public async Task ATemThatNoLedgerCanChangeFailsAtOnceWithoutALookup(string submissionResult)
    {
        Script script = new Script();

        TransactionFailedException error = await Assert.ThrowsExactlyAsync<TransactionFailedException>(() => script.Run(submissionResult));

        Assert.AreEqual(submissionResult, error.EngineResult);
        Assert.IsFalse(error.ReachedLedger);
        Assert.IsEmpty(script.Calls);
    }

    /// <summary>
    /// The same bytes can pass in a later ledger, with another amendment or state, and rippled up to 3.4.1 keeps the
    /// transaction and tries it again: it is waited for.
    /// </summary>
    [TestMethod]
    [DataRow("temBAD_AMM_TOKENS")]
    [DataRow("temBAD_AMOUNT")]
    [DataRow("temBAD_CIPHERTEXT")]
    [DataRow("temBAD_EXPIRATION")]
    [DataRow("temBAD_OFFER")]
    [DataRow("temBAD_PATH")]
    [DataRow("temBAD_PATH_LOOP")]
    [DataRow("temBAD_SEND_XRP_LIMIT")]
    [DataRow("temBAD_SEND_XRP_NO_DIRECT")]
    [DataRow("temBAD_SEND_XRP_PATHS")]
    [DataRow("temBAD_SEQUENCE")]
    [DataRow("temBAD_SIGNATURE")]
    [DataRow("temBAD_SIGNER")]
    [DataRow("temDISABLED")]
    [DataRow("temINVALID")]
    [DataRow("temINVALID_FLAG")]
    [DataRow("temINVALID_INNER_BATCH")]
    [DataRow("temMALFORMED")]
    [DataRow("temRIPPLE_EMPTY")]
    [DataRow("temUNCERTAIN")]
    [DataRow("temUNKNOWN")]
    [DataRow("temA_CODE_OF_A_LATER_NODE")]
    public async Task ATemThatTheLedgerDecidesIsWaitedFor(string submissionResult)
    {
        Script script = new Script()
            .NotFound(searchedAll: false).Validated(105)
            .Found(validated: true);

        TransactionSummary summary = await script.Run(submissionResult);

        Assert.IsTrue(summary.Validated);
    }

    [TestMethod]
    public async Task ATemThatTheLedgerDecidesAndThatNoLedgerTookExpires()
    {
        Script script = new Script()
            .NotFound(searchedAll: true).Validated(LastLedger)
            .NotFound(searchedAll: true);

        TransactionExpiredException expired =
            await Assert.ThrowsExactlyAsync<TransactionExpiredException>(() => script.Run("temDISABLED"));

        Assert.AreEqual("temDISABLED", expired.PreliminaryResult);
    }

    /// <summary>Under <c>fail_hard</c> the node does not keep it, and what the call has signed was never submitted before.</summary>
    [TestMethod]
    public async Task UnderFailHardATemOfWhatTheCallHasSignedFailsAtOnce()
    {
        Script script = new Script();

        await Assert.ThrowsExactlyAsync<TransactionFailedException>(() => script.Run("temDISABLED", failHard: true));

        Assert.IsEmpty(script.Calls);
    }

    [TestMethod]
    public async Task ProvisionalTecWaitsForTheValidatedResult()
    {
        Script script = new Script()
            .Found(validated: false, result: "tecUNFUNDED_PAYMENT").Validated(110)
            .Found(validated: true, result: "tecUNFUNDED_PAYMENT");

        TransactionFailedException error = await Assert.ThrowsExactlyAsync<TransactionFailedException>(() => script.Run("tecUNFUNDED_PAYMENT"));

        Assert.IsNotNull(error.Result, "The failure is reported from the validated ledger, not from the provisional answer.");
        Assert.HasCount(2, script.Requests);
    }

    /// <summary>
    /// Without <c>fail_hard</c> rippled holds a locally submitted transaction whatever its
    /// <c>ter</c>, <c>tef</c> or <c>tel</c> and retries it until its last ledger, so it is waited for.
    /// They used to be reported failed at once.
    /// </summary>
    [TestMethod]
    [DataRow("tefALREADY")]
    [DataRow("tefPAST_SEQ")]
    [DataRow("tefBAD_AUTH")]
    [DataRow("telINSUF_FEE_P")]
    [DataRow("terPRE_SEQ")]
    public async Task WithoutFailHardAProvisionalRefusalIsWaitedFor(string submissionResult)
    {
        Script script = new Script()
            .NotFound(searchedAll: false).Validated(105)
            .Found(validated: true);

        TransactionSummary summary = await script.Run(submissionResult);

        Assert.IsTrue(summary.Validated);
    }

    /// <summary>Under <c>fail_hard</c> the node neither applied, held nor relayed it: one lookup for an earlier copy decides.</summary>
    [TestMethod]
    [DataRow("tefBAD_AUTH")]
    [DataRow("telINSUF_FEE_P")]
    [DataRow("terNO_AMM")]
    [DataRow("tecUNFUNDED_PAYMENT")]
    public async Task UnderFailHardARefusalNotFoundFails(string submissionResult)
    {
        Script script = new Script().NotFound(searchedAll: false);

        TransactionFailedException error = await Assert.ThrowsExactlyAsync<TransactionFailedException>(() => script.Run(submissionResult, failHard: true));

        Assert.AreEqual(submissionResult, error.EngineResult);
        Assert.IsFalse(error.ReachedLedger, "Under fail_hard nothing was applied, a tec included: no fee was taken.");
        CollectionAssert.AreEqual(new[] { "lookup" }, script.Calls, "A refusal under fail_hard is decided by one lookup, without waiting.");
    }

    [TestMethod]
    public async Task UnderFailHardAnEarlierCopyIsFollowed()
    {
        Script script = new Script()
            .Found(validated: false)
            .Found(validated: true);

        TransactionSummary summary = await script.Run("tefBAD_AUTH", failHard: true);

        Assert.IsTrue(summary.Validated);
    }

    /// <summary>
    /// <c>tefPAST_SEQ</c> may report the earlier copy itself, which can still sit in a closed ledger
    /// the lookup does not reach yet: it is waited for even under <c>fail_hard</c>.
    /// </summary>
    [TestMethod]
    public async Task UnderFailHardASequenceAlreadyConsumedIsWaitedFor()
    {
        Script script = new Script()
            .NotFound(searchedAll: false).Validated(110)
            .Found(validated: true);

        TransactionSummary summary = await script.Run("tefPAST_SEQ", failHard: true);

        Assert.IsTrue(summary.Validated);
    }

    /// <summary>A blob submitted again after it was applied: found by its hash, reported as its success.</summary>
    [TestMethod]
    public async Task ABlobAlreadyValidatedSucceeds()
    {
        Script script = new Script().Found(validated: true);

        TransactionSummary summary = await script.Run("tefPAST_SEQ");

        Assert.IsTrue(summary.Validated);
    }

    [TestMethod]
    public async Task NotFoundWithSearchedAllExpires()
    {
        Script script = new Script()
            .NotFound(searchedAll: false).Validated(LastLedger)
            .NotFound(searchedAll: true).Validated(LastLedger)
            .NotFound(searchedAll: true);

        TransactionExpiredException error = await Assert.ThrowsExactlyAsync<TransactionExpiredException>(() => script.Run("tesSUCCESS"));

        Assert.IsTrue(error.SearchedAll);
        Assert.AreEqual(Hash, error.Hash);
        Assert.AreEqual(LastLedger, error.LastLedgerSequence);
        Assert.AreEqual(MinLedger, error.MinLedger);
        Assert.AreEqual("tesSUCCESS", error.PreliminaryResult);
        Assert.IsNotInstanceOfType<ValidationException>(error, "An expiry is not a refusal before submission.");
        Assert.IsFalse(script.Calls.Exists(call => call.StartsWith("ledger", StringComparison.Ordinal)), "searched_all needs no ledger read.");
    }

    /// <summary>
    /// The node looks for the transaction first and counts the ledgers after that (rippled <c>getTransaction</c> in
    /// <c>Node.cpp</c>). A ledger that is saved in between makes the count complete, and the transaction in it is
    /// missed. The payment used to be reported expired, and a caller who sent it again paid twice.
    /// </summary>
    [TestMethod]
    [DataRow(LastLedger)]
    [DataRow(LastLedger - 1)]
    public async Task OneAnswerWithSearchedAllIsNoProof(uint validated)
    {
        Script script = new Script()
            .NotFound(searchedAll: true).Validated(validated)
            .Found(validated: true);

        TransactionSummary summary = await script.Run("tesSUCCESS");

        Assert.IsTrue(summary.Validated);
    }

    /// <summary>
    /// The last ledger is validated, and the first answer with <c>searched_all</c> comes only now. The second one decides a poll
    /// later; to read the ledgers of the range meanwhile, up to 256 with two requests each, only brings the load limits
    /// of the node closer.
    /// </summary>
    [TestMethod]
    [DataRow(1u)]
    [DataRow(50u)]
    public async Task SearchedAllAfterTheLastLedgerIsAskedOnceMoreAndNoLedgerIsRead(uint past)
    {
        Script script = new Script()
            .NotFound(searchedAll: true).Validated(LastLedger + past)
            .NotFound(searchedAll: true);

        TransactionExpiredException error = await Assert.ThrowsExactlyAsync<TransactionExpiredException>(() => script.Run("tesSUCCESS"));

        Assert.IsTrue(error.SearchedAll);
        CollectionAssert.AreEqual(new[] { "lookup", "validated", "lookup" }, script.Calls);
    }

    /// <summary>Of two sessions, each answer is a first one: the two nodes can have missed different ledgers.</summary>
    [TestMethod]
    [DataRow(LastLedger)]
    [DataRow(LastLedger + 1)]
    public async Task SearchedAllCountsTwiceOnOneSessionOnly(uint validated)
    {
        Script applied = new Script()
            .NotFound(searchedAll: true, session: 1).Validated(validated)
            .NotFound(searchedAll: true, session: 2).Validated(validated)
            .Found(validated: true);
        Script lost = new Script()
            .NotFound(searchedAll: true, session: 1).Validated(validated)
            .NotFound(searchedAll: true, session: 2).Validated(validated)
            .NotFound(searchedAll: true, session: 2);

        Assert.IsTrue((await applied.Run("tesSUCCESS")).Validated);
        await Assert.ThrowsExactlyAsync<TransactionExpiredException>(() => lost.Run("tesSUCCESS"));
        Assert.IsFalse(lost.Calls.Exists(call => call.StartsWith("ledger", StringComparison.Ordinal)));
    }

    /// <summary>A client that is on a new connection at every poll gets no second answer: in the end the ledgers are read.</summary>
    [TestMethod]
    public async Task ASecondAnswerThatNeverComesDoesNotKeepTheWaitGoing()
    {
        Script script = new Script();
        for (uint poll = 0; poll < SubmitSugar.ValidatedStallPollsBeforeUnknown; poll++)
            script.NotFound(searchedAll: true, session: poll).Validated(LastLedger + 1 + poll);

        TransactionExpiredException error = await Assert.ThrowsExactlyAsync<TransactionExpiredException>(() => script.Run("tesSUCCESS"));

        Assert.IsFalse(error.SearchedAll);
        Assert.AreEqual(1, script.LedgerReads(LastLedger));
    }

    /// <summary>The client was on another node between the two answers, so they are not two of the same.</summary>
    [TestMethod]
    public async Task TwoAnswersWithSearchedAllAndAChangedNodeBetweenAreNoProof()
    {
        Script script = new Script()
            .NotFound(searchedAll: true).Validated(LastLedger)
            .LookupThrows(new SubmitSugar.NodeChangedException())
            .NotFound(searchedAll: true).Validated(LastLedger)
            .Found(validated: true);

        Assert.IsTrue((await script.Run("tesSUCCESS")).Validated);
    }

    /// <summary>The two answers have to follow each other: they can come from different nodes behind one address.</summary>
    [TestMethod]
    public async Task TwoAnswersWithSearchedAllAndAnotherBetweenAreNoProof()
    {
        Script script = new Script()
            .NotFound(searchedAll: true).Validated(LastLedger)
            .NotFound(searchedAll: false).Validated(LastLedger)
            .NotFound(searchedAll: true).Validated(LastLedger)
            .Found(validated: true);

        Assert.IsTrue((await script.Run("tesSUCCESS")).Validated);
    }

    /// <summary>
    /// rippled answers <c>searched_all</c> only for ranges where every ledger holds a transaction. On a
    /// quiet network an empty ledger keeps it false, and the ledgers of the range are read instead.
    /// </summary>
    [TestMethod]
    public async Task NotFoundOnAQuietNetworkExpiresFromTheLedgers()
    {
        Script script = new Script().NotFound(searchedAll: false).Validated(LastLedger + 1);

        TransactionExpiredException error = await Assert.ThrowsExactlyAsync<TransactionExpiredException>(() => script.Run("terPRE_SEQ"));

        Assert.IsFalse(error.SearchedAll);
        for (uint index = MinLedger; index <= LastLedger; index++)
            Assert.AreEqual(1, script.LedgerReads(index), $"Ledger {index} is read once.");
    }

    /// <summary>Nothing is concluded from the ledgers before the last one is validated.</summary>
    [TestMethod]
    public async Task TheLedgersAreReadOnlyOnceTheLastIsValidated()
    {
        Script script = new Script()
            .NotFound(searchedAll: false).Validated(LastLedger)
            .Found(validated: true);

        await script.Run("tesSUCCESS");

        Assert.IsFalse(script.Calls.Exists(call => call.StartsWith("ledger", StringComparison.Ordinal)));
    }

    /// <summary>
    /// A held transaction (<c>terPRE_SEQ</c>) stays in the node's cache after its last ledger and is
    /// reported found but unvalidated. Seen on the CI stand: it used to end as unknown.
    /// </summary>
    [TestMethod]
    public async Task AHeldTransactionStillCachedPastTheLastLedgerExpires()
    {
        Script script = new Script()
            .Found(validated: false).Validated(LastLedger - 2)
            .Found(validated: false).Validated(LastLedger + 1);

        TransactionExpiredException error = await Assert.ThrowsExactlyAsync<TransactionExpiredException>(() => script.Run("terPRE_SEQ"));

        Assert.IsFalse(error.SearchedAll);
    }

    /// <summary>
    /// A validated ledger that lists the transaction while the lookup misses it - its transactions
    /// not yet written to the server's database - is not an expiry: the wait goes on.
    /// </summary>
    [TestMethod]
    public async Task ALedgerThatHoldsTheTransactionIsNotAnExpiry()
    {
        Script script = new Script()
            .Ledger(110, () => true)
            .NotFound(searchedAll: false).Validated(LastLedger + 1)
            .Found(validated: true);

        TransactionSummary summary = await script.Run("tesSUCCESS");

        Assert.IsTrue(summary.Validated);
    }

    [TestMethod]
    public async Task ALedgerTheServerLacksEndsUnknownAndTheProvenOnesAreNotReadAgain()
    {
        Script script = new Script()
            .Ledger(110, () => null)
            .NotFound(searchedAll: false).Validated(LastLedger + 1)
            .NotFound(searchedAll: false).Validated(LastLedger + SubmitSugar.LedgersPastExpiryBeforeUnknown + 1);

        TransactionOutcomeUnknownException error = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => script.Run("tesSUCCESS"));

        Assert.AreEqual(Hash, error.Hash);
        Assert.AreEqual(MinLedger, error.MinLedger);
        Assert.AreEqual(1, script.LedgerReads(MinLedger), "A ledger proven not to hold it is not read again.");
        Assert.AreEqual(2, script.LedgerReads(110), "The missing ledger is asked again on the next pass.");
        Assert.AreEqual(0, script.LedgerReads(111));
    }

    [TestMethod]
    public async Task ARangeTooWideToReadEndsUnknown()
    {
        uint lastLedger = MinLedger + SubmitSugar.MaxLedgersToRead;
        Script script = new Script()
            .NotFound(searchedAll: false).Validated(lastLedger + SubmitSugar.LedgersPastExpiryBeforeUnknown + 1);

        await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => script.Run("tesSUCCESS", lastLedger: lastLedger));

        Assert.IsFalse(script.Calls.Exists(call => call.StartsWith("ledger", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task LookupsAskForTheRangeTheTransactionCouldBeIn()
    {
        Script script = new Script().Found(validated: true);

        await script.Run("tesSUCCESS");

        Assert.AreEqual(MinLedger, script.Requests[0].MinLedger);
        Assert.AreEqual(LastLedger, script.Requests[0].MaxLedger);
        Assert.AreEqual(Hash, script.Requests[0].Transaction);
    }

    /// <summary>rippled refuses a range wider than 1000 ledgers, so none is asked for.</summary>
    [TestMethod]
    public async Task ARangeWiderThanTheNodeSearchesIsNotAsked()
    {
        Script script = new Script().Found(validated: true);

        await script.Run("tesSUCCESS", minLedger: MinLedger, lastLedger: MinLedger + 1001);

        Assert.IsNull(script.Requests[0].MinLedger);
        Assert.IsNull(script.Requests[0].MaxLedger);
    }

    [TestMethod]
    public async Task AFailedLookupLeavesTheOutcomeUnknown()
    {
        TimeoutException timeout = new TimeoutException("Timeout for request");
        Script script = new Script().LookupThrows(timeout);

        TransactionOutcomeUnknownException error = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => script.Run("tesSUCCESS"));

        Assert.AreSame(timeout, error.InnerException);
        Assert.AreEqual(Hash, error.Hash);
    }

    /// <summary>
    /// A malformed ledger response while waiting used to surface as a <see cref="ValidationException"/>,
    /// the type that otherwise says nothing was submitted.
    /// </summary>
    [TestMethod]
    public async Task AFailedLedgerReadWhileWaitingIsNotAValidationFailure()
    {
        Script script = new Script()
            .NotFound(searchedAll: false)
            .ValidatedThrows(new ValidationException("Ledger response did not include a JSON ledger object."));

        TransactionOutcomeUnknownException error = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => script.Run("tesSUCCESS"));

        Assert.IsInstanceOfType<ValidationException>(error.InnerException);
    }

    [TestMethod]
    public async Task AFailedRangeReadLeavesTheOutcomeUnknown()
    {
        TimeoutException timeout = new TimeoutException("Timeout for request");
        Script script = new Script()
            .Ledger(105, () => throw timeout)
            .NotFound(searchedAll: false).Validated(LastLedger + 1);

        TransactionOutcomeUnknownException error = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => script.Run("tesSUCCESS"));

        Assert.AreSame(timeout, error.InnerException);
    }

    /// <summary>
    /// A cancelled wait stays an <see cref="OperationCanceledException"/> carrying the caller's token,
    /// and carries what resuming the wait takes.
    /// </summary>
    [TestMethod]
    public async Task ACancelledWaitCarriesWhatResumingTakes()
    {
        using CancellationTokenSource cancel = new CancellationTokenSource();
        cancel.Cancel();
        Script script = new Script();

        TransactionWaitCanceledException error = await Assert.ThrowsExactlyAsync<TransactionWaitCanceledException>(
            () => script.Run("terQUEUED", cancellationToken: cancel.Token));

        Assert.IsInstanceOfType<OperationCanceledException>(error);
        Assert.AreEqual(cancel.Token, error.CancellationToken);
        Assert.AreEqual(Hash, error.Hash);
        Assert.AreEqual(LastLedger, error.LastLedgerSequence);
        Assert.AreEqual(MinLedger, error.MinLedger);
        Assert.AreEqual("terQUEUED", error.PreliminaryResult);
    }

    /// <summary>
    /// <c>tefPAST_SEQ</c>, <c>tefNO_TICKET</c> and <c>tefALREADY</c> say this blob or its sequence was
    /// already used, possibly by an earlier submission applied before the range. Absence from the
    /// range then proves nothing about the transaction: it ends unknown, not expired.
    /// </summary>
    [TestMethod]
    [DataRow("tefPAST_SEQ")]
    [DataRow("tefNO_TICKET")]
    [DataRow("tefALREADY")]
    public async Task AResultPointingAtAnEarlierCopyIsNotProvenExpired(string submissionResult)
    {
        Script bySearchedAll = new Script().NotFound(searchedAll: true).Validated(LastLedger).NotFound(searchedAll: true);
        Script byLedgers = new Script().NotFound(searchedAll: false).Validated(LastLedger + 1);

        await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => bySearchedAll.Run(submissionResult));
        await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => byLedgers.Run(submissionResult));
    }

    /// <summary>
    /// A server that keeps answering while its validated ledger stands still - a lost validator
    /// quorum - ends the wait as unknown. Read against the open ledger, which kept advancing, the old
    /// wait ended; read against the validated one it would not.
    /// </summary>
    [TestMethod]
    public async Task AValidatedLedgerThatStopsAdvancingEndsUnknown()
    {
        Script script = new Script();
        for (int poll = 0; poll <= SubmitSugar.ValidatedStallPollsBeforeUnknown; poll++)
            script.NotFound(searchedAll: false).Validated(110);

        TransactionOutcomeUnknownException error = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => script.Run("tesSUCCESS"));

        Assert.HasCount(SubmitSugar.ValidatedStallPollsBeforeUnknown + 1, script.Requests);
        StringAssert.Contains(error.Message, "stayed at 110");
    }

    [TestMethod]
    public async Task AnAdvancingValidatedLedgerIsNotAStall()
    {
        Script script = new Script();
        for (uint poll = 0; poll <= SubmitSugar.ValidatedStallPollsBeforeUnknown; poll++)
            script.NotFound(searchedAll: false).Validated(MinLedger + poll / 4);
        script.Found(validated: true);

        TransactionSummary summary = await script.Run("tesSUCCESS", lastLedger: MinLedger + 100);

        Assert.IsTrue(summary.Validated);
    }

    /// <summary>
    /// A transaction whose last ledger is already behind the first one searched - a blob submitted
    /// again late - is still looked up by its hash, without a range, and followed if found.
    /// </summary>
    [TestMethod]
    public async Task ALastLedgerBeforeTheFirstSearchedIsStillLookedUp()
    {
        Script followed = new Script().Found(validated: true);
        Script lost = new Script().NotFound(searchedAll: null).Validated(LastLedger + SubmitSugar.LedgersPastExpiryBeforeUnknown + 1);

        TransactionSummary summary = await followed.Run("tesSUCCESS", minLedger: LastLedger + 10);
        await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => lost.Run("tesSUCCESS", minLedger: LastLedger + 10));

        Assert.IsTrue(summary.Validated);
        Assert.IsNull(followed.Requests[0].MinLedger);
        Assert.IsFalse(lost.Calls.Exists(call => call.StartsWith("ledger", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Only an error answer from the node proves the submit request left nothing on the network. The
    /// connection rejects a request it already sent with the same types it uses for one it never sent.
    /// </summary>
    [TestMethod]
    public void OnlyAnErrorAnswerProvesNothingWasSubmitted()
    {
        Assert.IsTrue(SubmitSugar.WasNotSubmitted(new RippledException("invalidTransaction", new ErrorResponse { Error = "invalidTransaction" })));

        // rippled answers these when processing the transaction threw, or after it was processed.
        Assert.IsFalse(SubmitSugar.WasNotSubmitted(new RippledException("internalSubmit", new ErrorResponse { Error = "internalSubmit" })));
        Assert.IsFalse(SubmitSugar.WasNotSubmitted(new RippledException("internalJson", new ErrorResponse { Error = "internalJson" })));

        Assert.IsFalse(SubmitSugar.WasNotSubmitted(new DisconnectedException("websocket was closed, code: 1001, reason: going away")));
        Assert.IsFalse(SubmitSugar.WasNotSubmitted(new NotConnectedException()));
        Assert.IsFalse(SubmitSugar.WasNotSubmitted(new ConnectHandlerFailedException("gave up", 3)));
        Assert.IsFalse(SubmitSugar.WasNotSubmitted(new TimeoutException("Timeout for request")));
        Assert.IsFalse(SubmitSugar.WasNotSubmitted(new ConnectionSupersededException("swept", ConnectionTransitionKind.Reconnect)));
    }

    private static Task<Submit> Submitting(Exception failure) => SubmitSugar.SubmitTracked(
        _ => throw failure, Hash, LastLedger, MinLedger, CancellationToken.None);

    [TestMethod]
    public async Task ASubmitRequestThatMayHaveReachedTheNodeIsUnknown()
    {
        TimeoutException timeout = new TimeoutException("Timeout for request");
        RippledException internalSubmit = new RippledException("internalSubmit", new ErrorResponse { Error = "internalSubmit" });

        TransactionOutcomeUnknownException timedOut = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => Submitting(timeout));
        await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => Submitting(internalSubmit));

        Assert.AreSame(timeout, timedOut.InnerException);
        Assert.AreEqual(Hash, timedOut.Hash);
        Assert.AreEqual(MinLedger, timedOut.MinLedger);
        Assert.IsNull(timedOut.PreliminaryResult);
    }

    [TestMethod]
    public async Task ARefusedSubmitRequestPropagatesAsItIs()
    {
        RippledException refused = new RippledException("invalidTransaction", new ErrorResponse { Error = "invalidTransaction" });

        RippledException error = await Assert.ThrowsExactlyAsync<RippledException>(() => Submitting(refused));

        Assert.AreSame(refused, error);
    }

    [TestMethod]
    public async Task ACancelledSubmitRequestCarriesWhatResumingTakes()
    {
        using CancellationTokenSource cancel = new CancellationTokenSource();
        cancel.Cancel();

        TransactionWaitCanceledException error = await Assert.ThrowsExactlyAsync<TransactionWaitCanceledException>(
            () => SubmitSugar.SubmitTracked(token => throw new OperationCanceledException(token), Hash, LastLedger, MinLedger, cancel.Token));

        Assert.AreEqual(cancel.Token, error.CancellationToken);
        Assert.AreEqual(Hash, error.Hash);
        Assert.AreEqual(MinLedger, error.MinLedger);
    }

    [TestMethod]
    public void SearchedAllIsReadFromTheErrorFrame()
    {
        const string frame = "{\"error\":\"txnNotFound\",\"error_code\":29,\"error_message\":\"Transaction not found.\",\"searched_all\":true,\"status\":\"error\",\"type\":\"response\"}";

        ErrorResponse response = JsonSerializer.Deserialize<ErrorResponse>(frame);

        Assert.IsNotNull(response.SearchedAll);
        Assert.IsTrue(response.SearchedAll.Value);
        Assert.IsNull(JsonSerializer.Deserialize<ErrorResponse>("{\"error\":\"txnNotFound\",\"status\":\"error\"}").SearchedAll);
    }

    /// <summary>
    /// A ledger read whose answer came from another node proves nothing, and does not end the wait as a ledger the
    /// server lacks does this far past the last one: the same ledger is read again, and no earlier one.
    /// </summary>
    [TestMethod]
    public async Task ALedgerReadByAChangedNodeIsRepeated()
    {
        bool changed = false;
        Script script = new Script()
            .NotFound(searchedAll: null).Validated(200)
            .NotFound(searchedAll: null).Validated(201)
            .Ledger(105, () =>
            {
                if (changed)
                    return false;
                changed = true;
                throw new SubmitSugar.NodeChangedException();
            });

        await Assert.ThrowsExactlyAsync<TransactionExpiredException>(() => script.Run("tesSUCCESS"));

        Assert.AreEqual(2, script.LedgerReads(105));
        Assert.AreEqual(1, script.LedgerReads(104));
    }

    /// <summary>Only a node that changes with every answer ends the wait, not one that has changed often.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LookupsByAChangedNodeAreCountedInARow(bool everyTime)
    {
        Script script = new Script();
        Changed(SubmitSugar.ValidatedStallPollsBeforeUnknown - 1);
        if (!everyTime)
            script.NotFound(searchedAll: false).Validated(105);
        Changed(SubmitSugar.ValidatedStallPollsBeforeUnknown - 1);
        script.Found(validated: true);

        if (everyTime)
        {
            TransactionOutcomeUnknownException unknown =
                await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => script.Run("tesSUCCESS"));
            Assert.IsInstanceOfType<SubmitSugar.NodeChangedException>(unknown.InnerException);
        }
        else
        {
            Assert.IsTrue((await script.Run("tesSUCCESS")).Validated);
        }

        void Changed(int times)
        {
            for (int i = 0; i < times; i++)
                script.LookupThrows(new SubmitSugar.NodeChangedException());
        }
    }

    /// <summary>A client that cannot tell its session cannot say that two answers came from one.</summary>
    [TestMethod]
    public async Task WithoutAViewOfTheSessionSearchedAllProvesNothing()
    {
        Script script = new Script()
            .NotFound(searchedAll: true, session: null).Validated(LastLedger)
            .NotFound(searchedAll: true, session: null).Validated(LastLedger)
            .Found(validated: true);

        Assert.IsTrue((await script.Run("tesSUCCESS")).Validated);
    }

    /// <summary>
    /// Zero stands for a transaction without a <c>LastLedgerSequence</c>: it never expires, so it is waited for a while and
    /// then reported unknown.
    /// </summary>
    [TestMethod]
    [DataRow(false, 0u)]
    [DataRow(true, 0u)]
    [DataRow(true, MinLedger)]
    public async Task ATransactionWithoutALastLedgerNeverExpires(bool searchedAll, uint minLedger)
    {
        Script script = new Script();
        for (uint poll = 0; poll <= 25; poll++)
            script.NotFound(searchedAll).Validated(MinLedger + poll);

        TransactionOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(
            () => script.Run(null, minLedger: minLedger, lastLedger: 0));

        StringAssert.Contains(unknown.Message, "never expires");
        Assert.HasCount(21, script.Requests, "Twenty ledgers past the first one read.");
        Assert.IsNull(script.Requests[0].MinLedger);
        Assert.IsFalse(script.Calls.Exists(call => call.StartsWith("ledger", StringComparison.Ordinal)));
    }

    /// <summary>A validated ledger holds it: whatever is answered later, it has not expired.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ATransactionThatAValidatedLedgerHeldIsNeverExpired(bool searchedAll)
    {
        int reads = 0;
        Script script = new Script()
            .Ledger(110, () => reads++ == 0)
            .NotFound(searchedAll: false).Validated(LastLedger + 1)
            .NotFound(searchedAll).Validated(LastLedger + 2)
            .NotFound(searchedAll).Validated(LastLedger + SubmitSugar.LedgersPastExpiryBeforeUnknown + 1);

        TransactionOutcomeUnknownException unknown =
            await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => script.Run("tesSUCCESS"));

        StringAssert.Contains(unknown.Message, "ledger 110 holds");
    }

    /// <summary>A resumed wait does not know that a ledger held it, so it gets no first ledger to prove an expiry from.</summary>
    [TestMethod]
    public async Task AfterAValidatedLedgerHeldItNoFirstLedgerIsHandedOn()
    {
        Script script = new Script()
            .Ledger(110, () => true)
            .NotFound(searchedAll: false).Validated(LastLedger + SubmitSugar.LedgersPastExpiryBeforeUnknown + 1);

        TransactionOutcomeUnknownException unknown =
            await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => script.Run("tesSUCCESS"));

        Assert.AreEqual(0u, unknown.MinLedger);
    }

    [TestMethod]
    public async Task ACancellationAfterAValidatedLedgerHeldItHandsOnNoFirstLedger()
    {
        using CancellationTokenSource cancel = new CancellationTokenSource();
        Script script = new Script()
            .Ledger(110, () => true)
            .NotFound(searchedAll: false).Validated(LastLedger + 1)
            .LookupThrows(() =>
            {
                cancel.Cancel();
                return new OperationCanceledException(cancel.Token);
            });

        TransactionWaitCanceledException canceled = await Assert.ThrowsExactlyAsync<TransactionWaitCanceledException>(
            () => script.Run("tesSUCCESS", cancellationToken: cancel.Token));

        Assert.AreEqual(0u, canceled.MinLedger);
    }

    /// <summary>
    /// rippled gives <c>searched_all</c> only to a request with a range, and none is asked for a window wider than 1000.
    /// </summary>
    [TestMethod]
    public async Task SearchedAllWithoutAskedRangeProvesNothing()
    {
        uint lastLedger = MinLedger + 1001;
        Script script = new Script()
            .NotFound(searchedAll: true).Validated(lastLedger)
            .NotFound(searchedAll: true).Validated(lastLedger)
            .Found(validated: true);

        Assert.IsTrue((await script.Run("tesSUCCESS", lastLedger: lastLedger)).Validated);
    }

    /// <summary>A validated ledger index that goes back and forth is no progress.</summary>
    [TestMethod]
    public async Task AValidatedLedgerThatGoesBackAndForthEndsUnknown()
    {
        Script script = new Script();
        for (uint poll = 0; poll <= SubmitSugar.ValidatedStallPollsBeforeUnknown + 1; poll++)
            script.NotFound(searchedAll: false).Validated(110 - (poll % 2));

        TransactionOutcomeUnknownException unknown =
            await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => script.Run("tesSUCCESS"));

        StringAssert.Contains(unknown.Message, "stayed at 110");
    }

    private static JsonObject Of(string type, string amount = "\"1000000\"", bool sendMax = false) =>
        JsonNode.Parse($"{{\"TransactionType\":\"{type}\",\"Amount\":{amount}{(sendMax ? ",\"SendMax\":\"1\"" : "")}}}").AsObject();

    private const string Token = "{\"currency\":\"USD\",\"issuer\":\"rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh\",\"value\":\"1\"}";

    /// <summary>What the type of the transaction, and for some codes its amounts, make final.</summary>
    [TestMethod]
    [DataRow("temBAD_AMOUNT", "Payment", false, false)]
    [DataRow("temBAD_AMOUNT", "Payment", true, true)]
    [DataRow("temBAD_SEND_XRP_PATHS", "Payment", false, false)]
    [DataRow("temBAD_SEND_XRP_LIMIT", "Payment", false, false)]
    [DataRow("temBAD_SEND_XRP_NO_DIRECT", "Payment", false, false)]
    public async Task ATemThatTheTypeMakesFinalFailsAtOnce(string result, string type, bool token, bool sendMax)
    {
        Script script = new Script();

        TransactionFailedException error = await Assert.ThrowsExactlyAsync<TransactionFailedException>(
            () => script.Run(result, transaction: Of(type, token ? Token : "\"1000000\"", sendMax)));

        Assert.AreEqual(result, error.EngineResult);
        Assert.IsEmpty(script.Calls);
    }

    [TestMethod]
    [DataRow("temBAD_AMOUNT", "OfferCreate", false, false)]
    [DataRow("temBAD_AMOUNT", "Clawback", true, false)]
    [DataRow("temBAD_SEND_XRP_PATHS", "CheckCash", false, false)]
    [DataRow("temBAD_SEND_XRP_PATHS", "Payment", true, false)]
    [DataRow("temBAD_SEND_XRP_LIMIT", "Payment", false, true)]
    [DataRow("temBAD_SEND_XRP_NO_DIRECT", "Payment", true, true)]
    [DataRow("temMALFORMED", "Payment", false, false)]
    [DataRow("temINVALID_FLAG", "Payment", false, false)]
    public async Task ATemThatTheTypeDoesNotMakeFinalIsWaitedFor(string result, string type, bool token, bool sendMax)
    {
        Script script = new Script().NotFound(searchedAll: true).Validated(110).NotFound(searchedAll: true);

        TransactionExpiredException expired = await Assert.ThrowsExactlyAsync<TransactionExpiredException>(
            () => script.Run(result, transaction: Of(type, token ? Token : "\"1000000\"", sendMax)));

        Assert.AreEqual(result, expired.PreliminaryResult);
        Assert.Contains($"malformed with {result}", expired.Message);
        Assert.Contains("will usually not help", expired.Message);
    }

    /// <summary>The type is read from the signed bytes.</summary>
    [TestMethod]
    [DataRow("temBAD_AMOUNT")]
    [DataRow("temBAD_SEND_XRP_PATHS")]
    public async Task ATemOfAPaymentIsFinalForSubmitAndWait(string engineResult)
    {
        using PayingNode node = new PayingNode(held: 0) { EngineResult = engineResult, NotFound = int.MaxValue };
        XrplClient client = await ConnectedAsync(node);

        await Assert.ThrowsExactlyAsync<TransactionFailedException>(
            () => client.SubmitAndWait(Payment(), Payer).WaitAsync(Observed<string>.Limit));

        Assert.AreEqual(0, node.Lookups);
        await client.Disconnect();
    }

    private const string PayTo = "rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh";

    /// <summary>
    /// A node that fills every payment of the account in with the same numbers and reports it validated. The first answers to
    /// <c>account_info</c> can be held until the test lets them go.
    /// </summary>
    private sealed class PayingNode : IDisposable
    {
        private readonly List<TaskCompletionSource> _gates = new List<TaskCompletionSource>();
        private int _asked;

        public ScriptedNode Node { get; }

        /// <summary>The answer to <c>submit</c>; an error by name when it is set.</summary>
        public Func<int, string> SubmitError { get; set; } = _ => null;

        /// <summary>Whether that error is one that a Clio server has passed on from a rippled.</summary>
        public bool ErrorIsForwarded { get; set; }

        private int _submitted;

        /// <summary>Whether the account's <c>Sequence</c> goes up with every submitted transaction.</summary>
        public bool SequenceAdvances { get; set; }

        /// <summary>The <c>ledger</c> request with this number, and <c>submit</c>, are never answered.</summary>
        public int SilentLedger { get; set; } = -1;

        public bool SilentSubmit { get; set; }

        /// <summary>Set when a request that stays without an answer has arrived.</summary>
        public TaskCompletionSource Unanswered { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary><c>server_info</c> is answered only when this has ended.</summary>
        public Task ServerInfoAfter { get; set; } = Task.CompletedTask;

        /// <summary>The preliminary result of every submission.</summary>
        public string EngineResult { get; set; } = "tesSUCCESS";

        /// <summary>How many of the first <c>tx</c> requests find nothing.</summary>
        public int NotFound { get; set; }

        /// <summary>The validated ledger, by the number of <c>ledger</c> requests answered before.</summary>
        public Func<int, uint> ValidatedLedger { get; set; } = _ => 100;

        private int _lookups;
        private int _ledgers;

        /// <summary>How often the transaction was looked up.</summary>
        public int Lookups => Volatile.Read(ref _lookups);

        /// <summary>How many of the first <c>account_info</c> requests wait for <see cref="Let"/>.</summary>
        public PayingNode(int held)
        {
            for (int i = 0; i < held; i++)
                _gates.Add(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            Node = new ScriptedNode(AnswerAsync);
        }

        public void Let(int call) => _gates[call].TrySetResult();

        public async Task AskedAsync(int times)
        {
            using CancellationTokenSource limit = new CancellationTokenSource(Observed<string>.Limit);
            while (Volatile.Read(ref _asked) < times)
                await Task.Delay(10, limit.Token);
        }

        public async Task<string[]> SubmittedAsync() => (await Node.SessionAsync(0)).Requests.Items
            .Where(request => request.Command == "submit")
            .Select(request => JsonDocument.Parse(request.Text).RootElement.GetProperty("tx_blob").GetString())
            .ToArray();

        private Task AnswerAsync(NodeSession session, NodeRequest request)
        {
            switch (request.Command)
            {
                case "account_info":
                    int call = Interlocked.Increment(ref _asked) - 1;
                    int sequence = SequenceAdvances ? 23 + Volatile.Read(ref _submitted) : 23;
                    // The node of the test reads on only when this returns, so the answer waits elsewhere.
                    _ = Task.Run(async () =>
                    {
                        if (call < _gates.Count)
                            await _gates[call].Task;
                        await session.AnswerAsync(
                            request, $"{{\"account_data\":{{\"Account\":\"rG1QQv2nh2gr7RCZ1P8YYcBUKCCN633jCn\",\"Balance\":\"1000000000\",\"Flags\":0,\"LedgerEntryType\":\"AccountRoot\",\"OwnerCount\":0,\"Sequence\":{sequence}}},\"account_flags\":{{\"disableMasterKey\":false}},\"ledger_current_index\":101}}");
                    });
                    return Task.CompletedTask;
                case "server_info":
                    Task after = ServerInfoAfter;
                    _ = Task.Run(async () =>
                    {
                        await after;
                        await session.AnswerAsync(
                            request, "{\"info\":{\"load_factor\":1,\"validated_ledger\":{\"base_fee_xrp\":0.00001,\"reserve_base_xrp\":1,\"reserve_inc_xrp\":0.2,\"seq\":100}}}");
                    });
                    return Task.CompletedTask;
                case "ledger":
                    int read = Interlocked.Increment(ref _ledgers) - 1;
                    if (read == SilentLedger)
                    {
                        Unanswered.TrySetResult();
                        return Task.CompletedTask;
                    }

                    uint validated = ValidatedLedger(read);
                    return session.AnswerAsync(request, $"{{\"ledger\":{{\"closed\":true,\"ledger_index\":\"{validated}\"}},\"ledger_index\":{validated},\"validated\":true}}");
                case "submit" when SilentSubmit:
                    Unanswered.TrySetResult();
                    return Task.CompletedTask;
                case "submit":
                    return SubmitError(Interlocked.Increment(ref _submitted) - 1) is { } error
                        ? ErrorIsForwarded
                            ? session.SendAsync($"{{\"id\":\"{request.Id}\",\"status\":\"error\",\"type\":\"response\",\"error\":\"{error}\",\"forwarded\":true}}")
                            : session.FailAsync(request, error)
                        : session.AnswerAsync(request, $"{{\"engine_result\":\"{EngineResult}\",\"engine_result_code\":0,\"engine_result_message\":\"\"}}");
                case "tx" when Interlocked.Increment(ref _lookups) <= NotFound:
                    return session.SendAsync($"{{\"id\":\"{request.Id}\",\"status\":\"error\",\"type\":\"response\",\"error\":\"txnNotFound\",\"searched_all\":true}}");
                default:
                    return session.AnswerAsync(request, "{\"validated\":true,\"ledger_index\":101,\"meta\":{\"TransactionResult\":\"tesSUCCESS\"}}");
            }
        }

        public void Dispose() => Node.Dispose();
    }

    private static readonly XrplWallet Payer = XrplWallet.FromSeed("sEdVJXQmtqNy1pp8uMqsqgxMGL9QdzP");

    private static Dictionary<string, object> Payment(string drops = "1000000") => new Dictionary<string, object>
    {
        ["TransactionType"] = "Payment",
        ["Account"] = Payer.ClassicAddress,
        ["Destination"] = PayTo,
        ["Amount"] = drops,
    };

    private static async Task<XrplClient> ConnectedAsync(PayingNode node)
    {
        XrplClient client = new XrplClient(node.Node.Url);
        await client.Connect();
        return client;
    }

    /// <summary>One of two calls succeeds; the other one says that it submitted nothing.</summary>
    private static async Task AssertOneRefusedAsync(PayingNode node, Task first, Task second)
    {
        try
        {
            await Task.WhenAll(first, second).WaitAsync(Observed<string>.Limit);
        }
        catch (XrplException)
        {
            // Which of the two is refused is read below.
        }

        Task[] calls = { first, second };
        Assert.AreEqual(1, calls.Count(call => call.IsCompletedSuccessfully), "Exactly one call may report the payment as its own.");
        Exception refusal = calls.Single(call => call.IsFaulted).Exception.InnerException;
        Assert.AreEqual("DuplicateTransactionException", refusal.GetType().Name, refusal.ToString());
        Assert.HasCount(1, await node.SubmittedAsync());
    }

    /// <summary>
    /// Two equal payments that are filled in at once are one transaction, and both calls used to report its success.
    /// </summary>
    [TestMethod]
    public async Task TwoEqualPaymentsAtOnce_TheSecondIsRefused()
    {
        using PayingNode node = new PayingNode(held: 2);
        XrplClient client = await ConnectedAsync(node);

        Task<TransactionSummary> first = client.SubmitAndWait(Payment(), Payer);
        Task<TransactionSummary> second = client.SubmitAndWait(Payment(), Payer);
        await node.AskedAsync(2);
        node.Let(0);
        node.Let(1);

        await AssertOneRefusedAsync(node, first, second);
        await client.Disconnect();
    }

    /// <summary>A call that is filled in while another one runs and signs when that one has ended overlaps it all the same.</summary>
    [TestMethod]
    public async Task AnEqualPaymentThatSignsAfterTheFirstHasEndedIsRefused()
    {
        using PayingNode node = new PayingNode(held: 2);
        XrplClient client = await ConnectedAsync(node);

        Task<TransactionSummary> first = client.SubmitAndWait(Payment(), Payer);
        await node.AskedAsync(1);
        Task<TransactionSummary> second = client.SubmitAndWait(Payment(), Payer);
        await node.AskedAsync(2);
        node.Let(0);
        await first.WaitAsync(Observed<string>.Limit);
        node.Let(1);

        await AssertOneRefusedAsync(node, first, second);
        await client.Disconnect();
    }

    [TestMethod]
    public async Task TwoEqualPaymentsAtOnceWithoutAWait_TheSecondIsRefused()
    {
        using PayingNode node = new PayingNode(held: 2);
        XrplClient client = await ConnectedAsync(node);

        Task<Submit> first = client.Submit(Payment(), Payer);
        Task<Submit> second = client.Submit(Payment(), Payer);
        await node.AskedAsync(2);
        node.Let(0);
        node.Let(1);

        await AssertOneRefusedAsync(node, first, second);
        await client.Disconnect();
    }

    [TestMethod]
    public async Task TwoDifferentPaymentsAtOnceBothSucceed()
    {
        using PayingNode node = new PayingNode(held: 2);
        XrplClient client = await ConnectedAsync(node);

        Task<TransactionSummary> first = client.SubmitAndWait(Payment(), Payer);
        Task<TransactionSummary> second = client.SubmitAndWait(Payment("2000000"), Payer);
        await node.AskedAsync(2);
        node.Let(0);
        node.Let(1);
        await Task.WhenAll(first, second).WaitAsync(Observed<string>.Limit);

        Assert.HasCount(2, await node.SubmittedAsync());
        await client.Disconnect();
    }

    [TestMethod]
    public async Task TheSameBytesAfterTheFirstHasEndedAreSubmittedAgain()
    {
        using PayingNode node = new PayingNode(held: 0);
        XrplClient client = await ConnectedAsync(node);

        await client.SubmitAndWait(Payment(), Payer).WaitAsync(Observed<string>.Limit);
        await client.SubmitAndWait(Payment(), Payer).WaitAsync(Observed<string>.Limit);
        await client.Submit(Payment(), Payer).WaitAsync(Observed<string>.Limit);

        string[] blobs = await node.SubmittedAsync();
        Assert.HasCount(3, blobs);
        Assert.AreEqual(1, blobs.Distinct().Count());
        await client.Disconnect();
    }

    /// <summary>Who submits bytes that he holds means that very transaction, however often.</summary>
    [TestMethod]
    public async Task ABlobOfTheCallerCanBeSubmittedTwiceAtOnce()
    {
        using PayingNode node = new PayingNode(held: 0);
        XrplClient client = await ConnectedAsync(node);
        var (blob, _) = await client.GetSignedTx(Payment(), autofill: true, Payer);

        await Task.WhenAll(
            client.SubmitRequestAndWait(blob, failHard: false),
            client.SubmitRequestAndWait(blob, failHard: false)).WaitAsync(Observed<string>.Limit);

        Assert.HasCount(2, await node.SubmittedAsync());
        await client.Disconnect();
    }

    /// <summary>The node refuses the request of the first call, so that one has submitted nothing and the second may.</summary>
    [TestMethod]
    public async Task APaymentWhoseEqualWasNeverSubmittedIsNotRefused()
    {
        using PayingNode node = new PayingNode(held: 2) { SubmitError = call => call == 0 ? "invalidTransaction" : null };
        XrplClient client = await ConnectedAsync(node);

        Task<TransactionSummary> first = client.SubmitAndWait(Payment(), Payer);
        await node.AskedAsync(1);
        Task<TransactionSummary> second = client.SubmitAndWait(Payment(), Payer);
        await node.AskedAsync(2);
        node.Let(0);
        await Assert.ThrowsExactlyAsync<RippledException>(() => first.WaitAsync(Observed<string>.Limit));
        node.Let(1);

        Assert.IsTrue((await second.WaitAsync(Observed<string>.Limit)).Validated);
        await client.Disconnect();
    }
    /// <summary>A signed payment that the node of the test fills in the numbers of.</summary>
    private static async Task<string> SignedAsync(XrplClient client) =>
        (await client.GetSignedTx(Payment(), autofill: true, Payer)).txBlob;

    /// <summary>
    /// The refusal under <c>fail_hard</c> is about this submission only: a copy of the same bytes that was submitted before
    /// without it can still be applied, and a caller of <c>SubmitRequestAndWait</c> can have submitted one.
    /// </summary>
    [TestMethod]
    [DataRow("tefBAD_AUTH")]
    [DataRow("telINSUF_FEE_P")]
    [DataRow("tecUNFUNDED_PAYMENT")]
    public async Task UnderFailHardABlobOfTheCallerIsFollowedToItsOutcome(string engineResult)
    {
        using PayingNode node = new PayingNode(held: 0) { EngineResult = engineResult, NotFound = 1 };
        XrplClient client = await ConnectedAsync(node);

        TransactionSummary summary = await client.SubmitRequestAndWait(await SignedAsync(client), failHard: true)
            .WaitAsync(Observed<string>.Limit);

        Assert.IsTrue(summary.Validated);
        await client.Disconnect();
    }

    [TestMethod]
    public async Task UnderFailHardABlobOfTheCallerThatIsInNoLedgerExpires()
    {
        // The ledger before the submission is the second read of the node, after the one of the autofill.
        using PayingNode node = new PayingNode(held: 0)
        {
            EngineResult = "tefBAD_AUTH", NotFound = int.MaxValue, ValidatedLedger = read => read < 2 ? 100u : 130u,
        };
        XrplClient client = await ConnectedAsync(node);
        string blob = await SignedAsync(client);

        TransactionExpiredException expired = await Assert.ThrowsExactlyAsync<TransactionExpiredException>(
            () => client.SubmitRequestAndWait(blob, failHard: true).WaitAsync(Observed<string>.Limit));

        Assert.AreEqual("tefBAD_AUTH", expired.PreliminaryResult);
        await client.Disconnect();
    }

    /// <summary>What <c>SubmitAndWait</c> has signed itself was never submitted before, so one lookup decides, as before.</summary>
    [TestMethod]
    public async Task UnderFailHardARefusalOfWhatTheCallHasSignedIsFinalAtOnce()
    {
        using PayingNode node = new PayingNode(held: 0) { EngineResult = "tefBAD_AUTH", NotFound = int.MaxValue };
        XrplClient client = await ConnectedAsync(node);

        TransactionFailedException error = await Assert.ThrowsExactlyAsync<TransactionFailedException>(
            () => client.SubmitAndWait(Payment(), Payer, failHard: true).WaitAsync(Observed<string>.Limit));

        Assert.IsFalse(error.ReachedLedger);
        Assert.AreEqual(1, node.Lookups);
        await client.Disconnect();
    }

    /// <summary>A transaction that is malformed in every ledger has no earlier copy that could be applied.</summary>
    [TestMethod]
    public async Task UnderFailHardAMalformedBlobOfTheCallerIsFinalAtOnce()
    {
        using PayingNode node = new PayingNode(held: 0) { EngineResult = "temBAD_SEND_XRP_MAX", NotFound = int.MaxValue };
        XrplClient client = await ConnectedAsync(node);
        string blob = await SignedAsync(client);

        await Assert.ThrowsExactlyAsync<TransactionFailedException>(
            () => client.SubmitRequestAndWait(blob, failHard: true).WaitAsync(Observed<string>.Limit));

        Assert.AreEqual(0, node.Lookups);
        await client.Disconnect();
    }
    [TestMethod]
    public async Task ATemThatTheLedgerDecidesIsNoFailureOfSubmitAndWait()
    {
        using PayingNode node = new PayingNode(held: 0) { EngineResult = "temBAD_PATH", NotFound = 1 };
        XrplClient client = await ConnectedAsync(node);

        TransactionSummary summary = await client.SubmitAndWait(Payment(), Payer).WaitAsync(Observed<string>.Limit);

        Assert.IsTrue(summary.Validated);
        await client.Disconnect();
    }

    /// <summary>A blob of the caller under <c>fail_hard</c>: an earlier copy can have been taken by another node.</summary>
    [TestMethod]
    public async Task UnderFailHardATemThatTheLedgerDecidesIsWaitedForWithABlobOfTheCaller()
    {
        using PayingNode node = new PayingNode(held: 0) { EngineResult = "temDISABLED", NotFound = 1 };
        XrplClient client = await ConnectedAsync(node);

        TransactionSummary summary = await client.SubmitRequestAndWait(await SignedAsync(client), failHard: true)
            .WaitAsync(Observed<string>.Limit);

        Assert.IsTrue(summary.Validated);
        await client.Disconnect();
    }

    private static readonly XrplWallet Other = XrplWallet.FromSeed("sEdTM1uX8pu2do5XvTnutH6HsouMaM2");

    private static Task SubmitWith(XrplClient client, string method, Dictionary<string, object> transaction) => method switch
    {
        "SubmitAndWait" => client.SubmitAndWait(transaction, Payer),
        "Submit" => SubmitSugar.Submit(client, transaction, wallet: Payer),
        "client.Submit" => client.Submit(transaction, Payer),
        "SubmitMulti" => client.SubmitMulti(transaction, new[] { Payer }),
        "SubmitAndWaitSponsored" => client.SubmitAndWaitSponsored(transaction, Payer, Other),
        "SubmitMultiBatch" => client.SubmitMultiBatch(transaction, new[] { Payer, Other }),
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, null),
    };

    /// <summary>A payment, sponsored where the method takes only that, and with a field of the autofill that the caller sets.</summary>
    private static Dictionary<string, object> PaymentFor(string method)
    {
        Dictionary<string, object> payment = Payment();
        payment["Fee"] = "15";
        if (method == "SubmitAndWaitSponsored")
        {
            payment["Sponsor"] = Other.ClassicAddress;
            payment["SponsorFlags"] = 1u;
        }

        return payment;
    }

    /// <summary>
    /// The refusal advises to call again. A dictionary that kept the numbers of the refused call made the first payment once
    /// more, and that was reported as a second success.
    /// </summary>
    [TestMethod]
    [DataRow("SubmitAndWait")]
    [DataRow("Submit")]
    [DataRow("client.Submit")]
    [DataRow("SubmitMulti")]
    [DataRow("SubmitAndWaitSponsored")]
    public async Task TheSameDictionaryAfterARefusalMakesASecondPayment(string method)
    {
        using PayingNode node = new PayingNode(held: 2) { SequenceAdvances = true };
        XrplClient client = await ConnectedAsync(node);
        Dictionary<string, object> refused = PaymentFor(method);

        Task first = SubmitWith(client, method, PaymentFor(method));
        await node.AskedAsync(1);
        Task second = SubmitWith(client, method, refused);
        await node.AskedAsync(2);
        node.Let(0);
        await first.WaitAsync(Observed<string>.Limit);
        node.Let(1);
        await Assert.ThrowsExactlyAsync<DuplicateTransactionException>(() => second.WaitAsync(Observed<string>.Limit));

        await SubmitWith(client, method, refused).WaitAsync(Observed<string>.Limit);

        string[] blobs = await node.SubmittedAsync();
        Assert.HasCount(2, blobs);
        Assert.AreEqual(2, blobs.Distinct().Count(), "The second payment has to be a transaction of its own.");
        Assert.AreEqual("15", refused["Fee"], "What the caller set stays.");
        await client.Disconnect();
    }

    /// <summary>
    /// What the refusal says is enough to follow the other call. <c>MinLedger</c> is a ledger from before the first
    /// submission: one that the first call has read, or the one that the autofill counted <c>LastLedgerSequence</c> from,
    /// never one that was read after. The validated ledger of the node is 100, the autofill sets 120.
    /// </summary>
    [TestMethod]
    [DataRow("SubmitAndWait", "SubmitAndWait", null, 100u)]
    [DataRow("Submit", "Submit", null, 100u)]
    [DataRow("client.Submit", "client.Submit", null, 100u)]
    [DataRow("SubmitAndWait", "Submit", 500u, 0u)]
    [DataRow("Submit", "Submit", 500u, 0u)]
    [DataRow("Submit", "SubmitAndWait", 500u, 0u)]
    public async Task TheRefusalSaysWhatWaitingForTheOtherCallTakes(string firstMethod, string secondMethod, uint? ownLastLedger, uint minLedger)
    {
        using PayingNode node = new PayingNode(held: 2);
        XrplClient client = await ConnectedAsync(node);
        Dictionary<string, object> Own()
        {
            Dictionary<string, object> payment = Payment();
            if (ownLastLedger is { } last)
                payment["LastLedgerSequence"] = last;
            return payment;
        }

        Task first = SubmitWith(client, firstMethod, Own());
        await node.AskedAsync(1);
        Task second = SubmitWith(client, secondMethod, Own());
        await node.AskedAsync(2);
        node.Let(0);
        await first.WaitAsync(Observed<string>.Limit);
        node.Let(1);
        DuplicateTransactionException refused =
            await Assert.ThrowsExactlyAsync<DuplicateTransactionException>(() => second.WaitAsync(Observed<string>.Limit));

        Assert.AreEqual(ownLastLedger ?? 120u, refused.LastLedgerSequence);
        Assert.AreEqual(minLedger, refused.MinLedger);
        TransactionSummary summary = await client.WaitForTransactionOutcome(refused.Hash, refused.LastLedgerSequence, refused.MinLedger)
            .WaitAsync(Observed<string>.Limit);
        Assert.IsTrue(summary.Validated);
        await client.Disconnect();
    }

    /// <summary>
    /// A client that has not yet heard what its node is fills the transaction in and signs a copy of it: the numbers are in
    /// the dictionary of the caller all the same, and have to come out of that one.
    /// </summary>
    [TestMethod]
    public async Task ARefusedSubmissionToANodeNotYetAskedLeavesNoNumbersInTheDictionary()
    {
        using PayingNode node = new PayingNode(held: 2);
        XrplClient client = await ConnectedAsync(node);
        Dictionary<string, object> refused = Payment();
        // Connect has asked the node of the first session; the one of the next has not been asked yet.
        (await node.Node.SessionAsync(0)).Drop();
        await node.Node.SessionAsync(1);
        await client.GetLedgerIndex().WaitAsync(Observed<string>.Limit);

        // Until both calls have started the node does not say what it is, or the second one could take the other way.
        TaskCompletionSource bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        node.ServerInfoAfter = bothStarted.Task;

        Assert.IsTrue(client.connection.HasNodeToAsk);
        Task first = client.Submit(Payment(), Payer);
        Assert.IsTrue(client.connection.HasNodeToAsk, "The second call has to take the same way as the first.");
        Task second = client.Submit(refused, Payer);
        bothStarted.SetResult();
        await node.AskedAsync(2);
        node.Let(0);
        await first.WaitAsync(Observed<string>.Limit);
        node.Let(1);
        await Assert.ThrowsExactlyAsync<DuplicateTransactionException>(() => second.WaitAsync(Observed<string>.Limit));

        CollectionAssert.AreEquivalent(new[] { "TransactionType", "Account", "Destination", "Amount" }, refused.Keys);
        await client.Disconnect();
    }

    private static Dictionary<string, object> Inner(XrplWallet account) => new Dictionary<string, object>
    {
        ["TransactionType"] = "Payment",
        ["Account"] = account.ClassicAddress,
        ["Destination"] = PayTo,
        ["Amount"] = "1",
    };

    /// <summary>The numbers of a Batch are also those of its inner transactions.</summary>
    [TestMethod]
    public async Task ARefusedBatchLeavesNoNumbersInTheDictionary()
    {
        using PayingNode node = new PayingNode(held: 2);
        XrplClient client = await ConnectedAsync(node);
        Dictionary<string, object> own = Inner(Payer);
        Dictionary<string, object> theirs = Inner(Other);
        List<Dictionary<string, object>> wrappers = new List<Dictionary<string, object>>
        {
            new Dictionary<string, object> { ["RawTransaction"] = own },
            new Dictionary<string, object> { ["RawTransaction"] = theirs },
        };

        static Dictionary<string, object> Batch(List<Dictionary<string, object>> raw) => new Dictionary<string, object>
        {
            ["TransactionType"] = "Batch",
            ["Account"] = Payer.ClassicAddress,
            ["Flags"] = 65536u,
            ["RawTransactions"] = raw,
        };

        Dictionary<string, object> refused = Batch(wrappers);
        Task first = SubmitWith(client, "SubmitMultiBatch", Batch(new List<Dictionary<string, object>>
        {
            new Dictionary<string, object> { ["RawTransaction"] = Inner(Payer) },
            new Dictionary<string, object> { ["RawTransaction"] = Inner(Other) },
        }));
        await node.AskedAsync(1);
        Task second = SubmitWith(client, "SubmitMultiBatch", refused);
        await node.AskedAsync(2);
        node.Let(0);
        await first.WaitAsync(Observed<string>.Limit);
        node.Let(1);
        await Assert.ThrowsExactlyAsync<DuplicateTransactionException>(() => second.WaitAsync(Observed<string>.Limit));

        CollectionAssert.AreEquivalent(new[] { "TransactionType", "Account", "Flags", "RawTransactions" }, refused.Keys);
        // The inner transactions that were numbered are the caller's again, with no number.
        foreach (Dictionary<string, object> inner in new[] { own, theirs })
            CollectionAssert.AreEquivalent(new[] { "TransactionType", "Account", "Destination", "Amount" }, inner.Keys);
        Assert.AreSame(wrappers, refused["RawTransactions"]);
        Assert.AreSame(own, wrappers[0]["RawTransaction"]);
        Assert.AreSame(theirs, wrappers[1]["RawTransaction"]);
        await client.Disconnect();
    }

    /// <summary>
    /// A dictionary keeps the numbers of its first submission: submitted again it is the same transaction, which the ledger
    /// applies once, though both calls report a success. A second payment needs a fresh one.
    /// </summary>
    [TestMethod]
    public async Task OneDictionarySubmittedTwiceIsOneTransaction()
    {
        using PayingNode node = new PayingNode(held: 0) { SequenceAdvances = true };
        XrplClient client = await ConnectedAsync(node);
        Dictionary<string, object> payment = Payment();

        await client.SubmitAndWait(payment, Payer).WaitAsync(Observed<string>.Limit);
        await client.SubmitAndWait(payment, Payer).WaitAsync(Observed<string>.Limit);

        string[] blobs = await node.SubmittedAsync();
        Assert.HasCount(2, blobs);
        Assert.AreEqual(1, blobs.Distinct().Count());
        await client.Disconnect();
    }

    private static RippledException Answer(string error, bool? forwarded = null) =>
        new RippledException(error, new ErrorResponse { Error = error, Forwarded = forwarded });

    /// <summary>
    /// A Clio server writes the request to a rippled and then reads the answer, so these can come after rippled took the
    /// transaction; <c>connectionError</c> too, as it tries one rippled after the other. An error that nobody has listed
    /// proves nothing either.
    /// </summary>
    [TestMethod]
    [DataRow("timeout")]
    [DataRow("requestError")]
    [DataRow("invalidResponse")]
    [DataRow("connectionError")]
    [DataRow("internal")]
    [DataRow("internalSubmit")]
    [DataRow("internalJson")]
    [DataRow("aNameOfALaterVersion")]
    // What one server says about itself at one moment: nothing about a server that a gateway asked before it.
    [DataRow("tooBusy")]
    [DataRow("slowDown")]
    [DataRow("commandMissing")]
    [DataRow("missingCommand")]
    [DataRow("invalid_API_version")]
    [DataRow("unknownCmd")]
    [DataRow("noPermission")]
    [DataRow("forbidden")]
    [DataRow("notSupported")]
    [DataRow("amendmentBlocked")]
    [DataRow("unlBlocked")]
    [DataRow("noNetwork")]
    [DataRow("notSynced")]
    [DataRow("noCurrent")]
    [DataRow("noClosed")]
    [DataRow("notReady")]
    public async Task AnErrorThatProvesNothingLeavesTheOutcomeUnknown(string error)
    {
        TransactionOutcomeUnknownException unknown =
            await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => Submitting(Answer(error)));

        Assert.AreEqual(Hash, unknown.Hash);
        Assert.IsInstanceOfType<RippledException>(unknown.InnerException);
    }

    /// <summary>Only these two depend on the bytes alone.</summary>
    [TestMethod]
    [DataRow("invalidTransaction")]
    [DataRow("invalidParams")]
    public async Task ARefusalOfTheBytesProvesThatNothingWasSubmitted(string error)
    {
        RippledException refusal = await Assert.ThrowsExactlyAsync<RippledException>(() => Submitting(Answer(error)));

        Assert.AreEqual(error, refusal.Response.Error);
    }

    /// <summary>
    /// Another rippled, asked first, can have taken the transaction, and servers of different versions can disagree about the
    /// same bytes.
    /// </summary>
    [TestMethod]
    public async Task APassedOnAnswerProvesNothingEvenAboutTheBytes()
    {
        await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => Submitting(Answer("invalidTransaction", forwarded: true)));
        await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => Submitting(Answer("invalidParams", forwarded: true)));
        await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(() => Submitting(Answer("tooBusy", forwarded: true)));
    }

    /// <summary>
    /// A submission that may have reached a node keeps its transaction taken: an equal payment that runs at the same time
    /// must not be sent and reported as a success of its own.
    /// </summary>
    [TestMethod]
    [DataRow("SubmitAndWait", "timeout", false)]
    [DataRow("Submit", "timeout", false)]
    [DataRow("client.Submit", "requestError", false)]
    [DataRow("SubmitMulti", "invalidResponse", false)]
    [DataRow("SubmitAndWaitSponsored", "connectionError", false)]
    [DataRow("Submit", "tooBusy", true)]
    public async Task AnErrorThatProvesNothingKeepsTheTransactionTaken(string method, string error, bool forwarded)
    {
        using PayingNode node = new PayingNode(held: 2) { SubmitError = call => call == 0 ? error : null, ErrorIsForwarded = forwarded };
        XrplClient client = await ConnectedAsync(node);

        Task first = SubmitWith(client, method, PaymentFor(method));
        await node.AskedAsync(1);
        Task second = SubmitWith(client, method, PaymentFor(method));
        await node.AskedAsync(2);
        node.Let(0);
        await Assert.ThrowsAsync<XrplException>(() => first.WaitAsync(Observed<string>.Limit));
        node.Let(1);

        await Assert.ThrowsExactlyAsync<DuplicateTransactionException>(() => second.WaitAsync(Observed<string>.Limit));
        Assert.HasCount(1, await node.SubmittedAsync());
        await client.Disconnect();
    }

    private static readonly string[] Numbers = { "Sequence", "Fee", "LastLedgerSequence" };

    private static void AssertNumbersTakenBack(Dictionary<string, object> transaction)
    {
        Assert.IsFalse(transaction.ContainsKey("Sequence"), "Sequence");
        Assert.IsFalse(transaction.ContainsKey("LastLedgerSequence"), "LastLedgerSequence");
        Assert.AreEqual("15", transaction["Fee"], "What the caller set stays.");
    }

    /// <summary>A call that certainly submitted nothing leaves the dictionary as it was given.</summary>
    [TestMethod]
    [DataRow("SubmitAndWait")]
    [DataRow("Submit")]
    [DataRow("client.Submit")]
    [DataRow("SubmitMulti")]
    [DataRow("SubmitAndWaitSponsored")]
    public async Task ARefusalOfTheNodeTakesTheNumbersBack(string method)
    {
        using PayingNode node = new PayingNode(held: 0) { SubmitError = _ => "invalidTransaction" };
        XrplClient client = await ConnectedAsync(node);
        Dictionary<string, object> payment = PaymentFor(method);

        await Assert.ThrowsExactlyAsync<RippledException>(() => SubmitWith(client, method, payment).WaitAsync(Observed<string>.Limit));

        AssertNumbersTakenBack(payment);
        await client.Disconnect();
    }

    [TestMethod]
    public async Task ACancellationBeforeTheSubmissionTakesTheNumbersBack()
    {
        // The first read of the ledger is the one of the autofill, the second the one before the submission.
        using PayingNode node = new PayingNode(held: 0) { SilentLedger = 1 };
        XrplClient client = await ConnectedAsync(node);
        Dictionary<string, object> payment = PaymentFor("SubmitAndWait");
        using CancellationTokenSource cancel = new CancellationTokenSource();

        Task call = client.SubmitAndWait(payment, Payer, cancellationToken: cancel.Token);
        await node.Unanswered.Task.WaitAsync(Observed<string>.Limit);
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => call.WaitAsync(Observed<string>.Limit));

        AssertNumbersTakenBack(payment);
        await client.Disconnect();
    }

    /// <summary>A call that fails on its own before anything is sent; the opt-out of an expiry is the caller's.</summary>
    [TestMethod]
    public async Task AFailureBeforeTheSubmissionTakesTheNumbersBack()
    {
        using PayingNode node = new PayingNode(held: 0);
        XrplClient client = await ConnectedAsync(node);
        Dictionary<string, object> payment = PaymentFor("SubmitAndWait");
        payment["LastLedgerSequence"] = 0u;

        await Assert.ThrowsExactlyAsync<ValidationException>(() => client.SubmitAndWait(payment, Payer).WaitAsync(Observed<string>.Limit));

        Assert.IsFalse(payment.ContainsKey("Sequence"));
        Assert.AreEqual(0u, payment["LastLedgerSequence"]);
        await client.Disconnect();
    }

    /// <summary>
    /// What may be on the network keeps its numbers: submitted again with the same dictionary it is the same transaction,
    /// which the ledger applies once.
    /// </summary>
    [TestMethod]
    public async Task ACancellationAfterTheSubmissionLeavesTheNumbers()
    {
        using PayingNode node = new PayingNode(held: 0) { SilentSubmit = true };
        XrplClient client = await ConnectedAsync(node);
        Dictionary<string, object> payment = PaymentFor("SubmitAndWait");
        using CancellationTokenSource cancel = new CancellationTokenSource();

        Task call = client.SubmitAndWait(payment, Payer, cancellationToken: cancel.Token);
        await node.Unanswered.Task.WaitAsync(Observed<string>.Limit);
        cancel.Cancel();
        await Assert.ThrowsExactlyAsync<TransactionWaitCanceledException>(() => call.WaitAsync(Observed<string>.Limit));

        Assert.IsTrue(Numbers.All(payment.ContainsKey));
        await client.Disconnect();
    }

    [TestMethod]
    [DataRow("SubmitAndWait", "timeout")]
    [DataRow("Submit", "timeout")]
    [DataRow("SubmitMulti", "requestError")]
    public async Task AnErrorThatProvesNothingLeavesTheNumbers(string method, string error)
    {
        using PayingNode node = new PayingNode(held: 0) { SubmitError = _ => error };
        XrplClient client = await ConnectedAsync(node);
        Dictionary<string, object> payment = PaymentFor(method);

        await Assert.ThrowsAsync<XrplException>(() => SubmitWith(client, method, payment).WaitAsync(Observed<string>.Limit));

        Assert.IsTrue(Numbers.All(payment.ContainsKey));
        await client.Disconnect();
    }

    /// <summary>No engine result is a proof that nothing was submitted: the node has processed the transaction.</summary>
    [TestMethod]
    public async Task AnEngineResultLeavesTheNumbers()
    {
        using PayingNode node = new PayingNode(held: 0) { EngineResult = "temBAD_AMOUNT", NotFound = int.MaxValue };
        XrplClient client = await ConnectedAsync(node);
        Dictionary<string, object> payment = PaymentFor("SubmitAndWait");

        await Assert.ThrowsExactlyAsync<TransactionFailedException>(() => client.SubmitAndWait(payment, Payer).WaitAsync(Observed<string>.Limit));

        Assert.IsTrue(Numbers.All(payment.ContainsKey));
        await client.Disconnect();
    }

    private static Task SubmitWithoutWaitingAsync(XrplClient client, string method, string blob) => method switch
    {
        "typed Submit" => client.Submit(
            new Payment { Account = Payer.ClassicAddress, Destination = PayTo, Amount = new Currency { Value = "1000000", CurrencyCode = "XRP" } },
            Payer),
        "SubmitRequest" => client.SubmitRequest(blob, failHard: false),
        "SubmitMultiBatch" => SubmitWith(client, method, new Dictionary<string, object>
        {
            ["TransactionType"] = "Batch",
            ["Account"] = Payer.ClassicAddress,
            ["Flags"] = 65536u,
            ["RawTransactions"] = new List<Dictionary<string, object>>
            {
                new Dictionary<string, object> { ["RawTransaction"] = Inner(Payer) },
                new Dictionary<string, object> { ["RawTransaction"] = Inner(Other) },
            },
        }),
        _ => SubmitWith(client, method, Payment()),
    };

    /// <summary>
    /// A method that does not wait says "unknown" as well, and what it takes to find out: a caller who caught the error of the
    /// node and paid again would pay twice, a typed request with the next <c>Sequence</c>.
    /// </summary>
    [TestMethod]
    [DataRow("typed Submit", 100u)]
    [DataRow("Submit", 100u)]
    [DataRow("SubmitMulti", 100u)]
    [DataRow("SubmitMultiBatch", 100u)]
    [DataRow("SubmitRequest", 0u)]
    public async Task AMethodThatDoesNotWaitSaysThatTheOutcomeIsUnknown(string method, uint minLedger)
    {
        using PayingNode node = new PayingNode(held: 0) { SubmitError = _ => "timeout" };
        XrplClient client = await ConnectedAsync(node);
        string blob = method == "SubmitRequest" ? await SignedAsync(client) : null;

        TransactionOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(
            () => SubmitWithoutWaitingAsync(client, method, blob).WaitAsync(Observed<string>.Limit));

        Assert.AreEqual(HashLedger.HashSignedTx((await node.SubmittedAsync()).Single()), unknown.Hash);
        Assert.AreEqual(120u, unknown.LastLedgerSequence);
        Assert.AreEqual(minLedger, unknown.MinLedger);
        Assert.IsInstanceOfType<RippledException>(unknown.InnerException);
        await client.Disconnect();
    }

    /// <summary>
    /// The waiting methods say it once. Bytes of the caller can have been submitted before, so no first ledger goes with it.
    /// </summary>
    [TestMethod]
    public async Task AWaitingMethodSaysThatTheOutcomeIsUnknownOnce()
    {
        using PayingNode node = new PayingNode(held: 0) { SubmitError = _ => "timeout" };
        XrplClient client = await ConnectedAsync(node);
        string blob = await SignedAsync(client);

        TransactionOutcomeUnknownException unknown = await Assert.ThrowsExactlyAsync<TransactionOutcomeUnknownException>(
            () => client.SubmitRequestAndWait(blob, failHard: false).WaitAsync(Observed<string>.Limit));

        Assert.AreEqual(0u, unknown.MinLedger);
        Assert.IsInstanceOfType<RippledException>(unknown.InnerException);
        await client.Disconnect();
    }
}
