using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Utils;

using Xrpl.Client.Exceptions;

namespace Xahau.Client;

/// <summary>Finds out what became of a submitted transaction. It only reads.</summary>
/// <remarks>
/// <para>
/// <b>Applied</b> is what <c>tx</c> says, for this hash, from a validated ledger with an index that can hold the transaction.
/// </para>
/// <para>
/// <b>Not applied</b> needs a proof, and "not found" is none: the node that was given the transaction keeps it in a cache and
/// answers with it, not validated, long after it has expired (<c>TransactionMaster.cpp:67</c>), and another node may lack a
/// ledger. <c>searched_all</c> is not used: it counts only ledgers that have a transaction, and it looks for the transaction before
/// it counts, so one that is saved in between is missed (<c>getTransaction</c> in <c>Node.cpp</c>). The proof is this:
/// </para>
/// <list type="number">
/// <item>The ledgers from <see cref="XahauPendingTransaction.LedgerBefore"/> to the last one of the transaction are read as they are
/// validated. The first has the hash that was noted before the submission, and each has the one before it as its parent: several
/// nodes can answer behind one address. A list of transactions that has this one is evidence. One that does not have it is
/// none, because the node cuts it when something is thrown (<c>LedgerToJson.cpp:237-257</c>).</item>
/// <item>After the last ledger, each of them is asked for the transaction with <c>transaction_entry</c>, by the hash of the ledger.
/// The node looks it up in the tree of the ledger, and a missing part of the tree is another error than
/// <c>transactionNotFound</c>.</item>
/// <item>Last of all the number: whether the <c>Sequence</c> or the ticket is used, in a ledger at least as new as any that was
/// seen. It does not depend on the rest, and it finds a replacement.</item>
/// </list>
/// <para>
/// A read that fails is tried again, because reading changes nothing. After <see cref="FailedReadsBeforeUnknown"/> in a row, or
/// when the client has stopped for good, the outcome is unknown. A node that says it has no time or is not in step with the
/// network is given <see cref="BusyBeforeUnknown"/>, with longer pauses.
/// </para>
/// </remarks>
internal sealed class OutcomeWait
{
    /// <summary>
    /// How many polls a proof may take once the last ledger is validated: as long as some five ledgers. A node fills recent gaps by
    /// itself, and one that is asked much later needs a moment to fetch an old ledger.
    /// </summary>
    internal const int PollsForTheProof = 20;

    /// <summary>
    /// How often in a row the validated ledger may be no newer than before: about a minute. A network that has lost its quorum
    /// would otherwise be asked for ever.
    /// </summary>
    internal const int StalledPollsBeforeUnknown = 60;

    /// <summary>How many polls in a row may fail. A request waits for a reconnect by itself, so this is about other errors.</summary>
    internal const int FailedReadsBeforeUnknown = 10;

    /// <summary>How long a node may be busy or out of step. One that has been restarted needs some minutes.</summary>
    internal static readonly TimeSpan BusyBeforeUnknown = TimeSpan.FromMinutes(5);

    /// <summary>The longest pause for a busy node, as a power of two of the usual one: 16 seconds.</summary>
    private const int LongestPause = 4;

    /// <summary><c>fillHandler</c>, <c>RPCHandler.cpp:132</c>, <c>conditionMet</c>, <c>Handler.h:82</c>, and <c>ServerHandler.cpp:1705</c>.</summary>
    private static readonly HashSet<string> Busy =
        new(StringComparer.Ordinal) { "noClosed", "noCurrent", "noNetwork", "notSynced", "slowDown", "tooBusy" };

    private static readonly string NoTransactions = new('0', 64);

    private readonly IXahauClient _client;
    private readonly XahauPendingTransaction _pending;
    private readonly string? _preliminary;
    private readonly string? _cause;
    private readonly string? _advice;
    private readonly XahauTransactionFailedException? _refusal;
    private readonly TimeSpan _interval;
    private readonly TimeProvider _time;
    private readonly CancellationToken _cancellationToken;

    // The ledgers from the first one on, as far as they are read: a validated ledger never changes, so none is read twice.
    private readonly List<string> _ledgers = [];

    // The last ledger to read: that of the transaction, or the one before the submission if it had expired by then.
    private readonly uint? _end;

    // More than a uint: the last ledger can be the largest one.
    private ulong _next;
    private int _withoutIt;
    private uint _newest;

    // Once it was seen, nothing can prove that it is in no ledger.
    private bool _wasSeen;
    private uint? _seenIn;
    private bool _isApplied;

    /// <param name="client">The client.</param>
    /// <param name="pending">The transaction.</param>
    /// <param name="preliminary">What the node answered to the submission, or null.</param>
    /// <param name="cause">What the answer says about the transaction, for the messages; or null.</param>
    /// <param name="advice">What can safely be done as long as the outcome is open, for the messages; or null.</param>
    /// <param name="refusal">
    /// What to throw when the node has refused the transaction for good and one look does not find it; null to wait.
    /// </param>
    /// <param name="interval">The time between two polls.</param>
    /// <param name="time">The clock for <see cref="BusyBeforeUnknown"/>.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    internal OutcomeWait(
        IXahauClient client,
        XahauPendingTransaction pending,
        string? preliminary,
        string? cause,
        string? advice,
        XahauTransactionFailedException? refusal,
        TimeSpan interval,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        _client = client;
        _pending = pending;
        _preliminary = preliminary;
        _cause = cause;
        _advice = advice;
        _refusal = refusal;
        _interval = interval;
        _time = time;
        _cancellationToken = cancellationToken;
        _next = pending.LedgerBefore;
        _end = pending.LastLedgerSequence is uint last ? Math.Max(last, pending.LedgerBefore) : null;
        _wasSeen = pending.WasSeen;
        _seenIn = pending.SeenInLedger;
    }

    /// <summary>The transaction for the next wait. It must not forget that it was seen.</summary>
    private XahauPendingTransaction Pending => _pending with { WasSeen = _wasSeen, SeenInLedger = _seenIn };

    /// <summary>Waits until the outcome is certain, or it is certain that it cannot be told.</summary>
    /// <remarks>
    /// It ends in no other exception than a <see cref="XahauSubmittedException"/>: any other one tells the caller of
    /// <c>SubmitAndWait</c> that nothing was submitted. That includes an error after which there is no point in going on, such as an
    /// <see cref="OutOfMemoryException"/>.
    /// </remarks>
    internal async Task<XahauTransactionOutcome> RunAsync()
    {
        try
        {
            return await PollAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is not XahauSubmittedException)
        {
            throw Unknown($"The wait for it failed: {error.Message}", error);
        }
    }

    private async Task<XahauTransactionOutcome> PollAsync()
    {
        int stalled = 0;
        int late = 0;
        int failed = 0;
        int busy = 0;
        long busySince = 0;
        while (true)
        {
            XahauTransactionResponse? found;
            Exception? verdict = null;
            uint before = _newest;
            try
            {
                await Task.Delay(_interval * (1 << Math.Min(busy, LongestPause)), _cancellationToken).ConfigureAwait(false);
                found = await FindAsync().ConfigureAwait(false);
                if (found is null && !_wasSeen && _refusal is not null)
                    verdict = _refusal;
                else if (found is null)
                {
                    await ReadLedgersAsync().ConfigureAwait(false);
                    if (_next > _end && !_wasSeen)
                        (found, verdict) = await ProveAbsenceAsync().ConfigureAwait(false);
                }
                failed = 0;
                busy = 0;
            }
            catch (OperationCanceledException error) when (_cancellationToken.IsCancellationRequested)
            {
                throw XahauOutcomeUnknownException.Canceled(Pending, _preliminary, error);
            }
            catch (XahauNodeException error) when (error.Error is not null && Busy.Contains(error.Error))
            {
                if (busy++ == 0)
                    busySince = _time.GetTimestamp();
                else if (_time.GetElapsedTime(busySince) >= BusyBeforeUnknown)
                    throw Unknown($"The node has been busy or out of step for too long: {error.Message}", error);
                continue;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (HasStopped(error) || ++failed >= FailedReadsBeforeUnknown)
                    throw Unknown($"Reading it failed: {error.Message}", error);
                continue;
            }

            if (found is not null)
                return Final(found);
            if (verdict is not null)
                throw verdict;
            if (_newest >= _end && ++late >= PollsForTheProof)
                throw Unknown(_wasSeen ? "The node does not give it back, so its result is not known." : Gap());
            stalled = _newest > before ? 0 : stalled + 1;
            if (stalled >= StalledPollsBeforeUnknown)
                throw Unknown($"The validated ledger of the node stays at {_newest}.");
        }
    }

    /// <summary>The transaction from a validated ledger, or null when the node does not have it there.</summary>
    private async Task<XahauTransactionResponse?> FindAsync()
    {
        XahauTransactionResponse found;
        try
        {
            found = (await _client.Request<XahauTransactionResponse>(
                new TxRequest { Transaction = _pending.Hash }, _cancellationToken).ConfigureAwait(false)).Result;
        }
        catch (XahauNodeException error) when (error.Error == "txnNotFound")
        {
            return null;
        }

        if (!IsSame(found.Hash, _pending.Hash))
            throw new XrplException("The node answered 'tx' with another transaction than the one that was asked for.");
        // By the signed bytes and not by what the answer says about them.
        bool canBeThere = found.LedgerIndex is not 0 && !(found.LedgerIndex > _pending.LastLedgerSequence);
        if (canBeThere && found.IsFromValidatedLedger())
            return found;
        if (!canBeThere)
        {
            // No ledger 0 has anything, and none after the last one has this. Such an answer proves no outcome, but whoever gives
            // it knows the transaction, so nobody is told either that it was never applied.
            Saw(index: null, isApplied: false);
            return null;
        }

        // In version 2 of the API the node gives the index with a validated ledger only (populateJsonResponse, Tx.cpp). One of
        // the two alone is not enough for an outcome, and too much for "not applied". The copy in the cache has neither.
        if (found.Validated == true || found.LedgerIndex is not null)
            Saw(found.LedgerIndex, isApplied: found.Validated == true);
        return null;
    }

    /// <summary>Reads the ledgers that have been validated meanwhile.</summary>
    private async Task ReadLedgersAsync()
    {
        (uint validated, _) = await ValidatedLedgerAsync(_client, _cancellationToken).ConfigureAwait(false);
        _newest = Math.Max(_newest, validated);
        SubmittedTransactions.Of(_client).Validated(validated);
        while (!_wasSeen && _next <= _end && _next <= validated)
        {
            XahauLedgerHeader? ledger = await LedgerAsync((uint)_next).ConfigureAwait(false);
            bool fits = ledger is not null && (_ledgers.Count == 0
                ? IsSame(ledger.LedgerHash, _pending.LedgerBeforeHash)
                : IsSame(ledger.ParentHash, _ledgers[^1]));
            if (_wasSeen || !fits)
                return;
            _ledgers.Add(ledger!.LedgerHash!);
            _next++;
        }
    }

    /// <summary>
    /// A validated ledger with its hash and that of its parent; null when the node does not have it, or what it gives is not
    /// certainly that. It notes whether the transaction is in the list.
    /// </summary>
    private async Task<XahauLedgerHeader?> LedgerAsync(uint index)
    {
        LedgerResponse response;
        try
        {
            response = (await _client.Request<LedgerResponse>(
                new LedgerRequest { Ledger = XahauLedgerSpecifier.Index(index), Transactions = true, Expand = false },
                _cancellationToken).ConfigureAwait(false)).Result;
        }
        catch (XahauNodeException error) when (error.Error == "lgrNotFound")
        {
            return null;
        }

        XahauLedgerHeader? ledger = response.Ledger;
        if (response.Validated == true && ledger?.Transactions?.Any(transaction => IsSame(transaction.Hash, _pending.Hash)) == true)
            Saw(index, isApplied: true);

        // An open ledger, which a gateway may call validated, is not closed and has neither of the two hashes.
        return response.Validated == true
            && ledger is { Closed: true, LedgerHash: not null, TransactionHash: not null, Transactions: not null }
            && ledger.LedgerIndex == index
            && ledger.Transactions.All(transaction => transaction.Hash is { Length: 64 })
            // Otherwise the list was cut to nothing.
            && (ledger.Transactions.Count == 0) == IsSame(ledger.TransactionHash, NoTransactions)
                ? ledger
                : null;
    }

    /// <summary>
    /// Steps 2 and 3 of the proof, once every ledger has been read: the transaction, if one of them has it, or what to throw. Neither
    /// when something is missing: the next poll goes on where this one stopped, and reads the number again.
    /// </summary>
    private async Task<(XahauTransactionResponse? Found, Exception? Verdict)> ProveAbsenceAsync()
    {
        // A Sequence that had been used before the first ledger stays used, whoever used it.
        if (_pending.TicketSequence is null && (_pending.MayHaveBeenAppliedBefore != false || _pending.Sequence is null))
            return (null, Unprovable());

        for (; _withoutIt < _ledgers.Count; _withoutIt++)
        {
            (bool isWithout, XahauTransactionResponse? found) = await AskLedgerAsync(_withoutIt).ConfigureAwait(false);
            if (!isWithout)
                return (found, null);
        }

        // A first import has no number (Transactor.cpp:717).
        if (_pending.TicketSequence is null && _pending.Sequence == 0)
            return (null, Expired(null, isUsed: false));
        (uint ledger, bool isUsed) = await ReadNumberAsync().ConfigureAwait(false);
        if (isUsed && _pending.MayHaveBeenAppliedBefore != false)
            return (null, Unprovable());
        return (null, ledger < _newest ? null : Expired(ledger, isUsed));
    }

    /// <summary>Whether the number of the transaction is used, and the validated ledger that says so.</summary>
    private async Task<(uint Ledger, bool IsUsed)> ReadNumberAsync()
    {
        string account = _pending.Account
            ?? throw new XrplException("The account of the transaction is not known, so its Sequence cannot be looked up.");
        if (_pending.TicketSequence is uint ticket)
        {
            LedgerEntryRequest request = new()
            {
                Ledger = XahauLedgerSpecifier.Validated,
                Selector = XahauLedgerEntrySelector.Ticket(account, ticket),
            };
            try
            {
                XahauResponse<LedgerEntryResponse> entry =
                    await _client.Request<LedgerEntryResponse>(request, _cancellationToken).ConfigureAwait(false);
                bool isIt = entry.Result.Entry is TicketEntry read && read.Account == account && read.TicketSequence == ticket
                    && IsSame(entry.Result.Index, LedgerIds.Ticket(account, ticket));
                return isIt ? (ValidatedLedger(entry, "ledger_entry").Index, false) : throw FeeEstimate.Missing(entry, "ledger_entry", "node");
            }
            catch (XahauNodeException error) when (error.Error == "entryNotFound")
            {
                // The error does not say from which ledger it is. For a ticket nothing is made of it but "unknown".
                return (0, true);
            }
        }

        try
        {
            XahauResponse<AccountInfoResponse> info = await _client.Request<AccountInfoResponse>(
                new AccountInfoRequest { Account = account, Ledger = XahauLedgerSpecifier.Validated }, _cancellationToken)
                .ConfigureAwait(false);
            uint next = AccountAnswer.Read(info, account).Sequence
                ?? throw FeeEstimate.Missing(info, "account_info", "account_data.Sequence");
            return (ValidatedLedger(info, "account_info").Index, next > _pending.Sequence);
        }
        catch (XahauNodeException error) when (AccountAnswer.SaysMissing(error, account)
            && ValidatedLedger(error) is not null)
        {
            // An account that is not there has used no number.
            return (ValidatedLedger(error)!.Value.Index, false);
        }
    }

    /// <summary>Asks one of the ledgers for the transaction: whether it says that it does not have it, or else the transaction.</summary>
    private async Task<(bool IsWithout, XahauTransactionResponse? Found)> AskLedgerAsync(int position)
    {
        uint index = _pending.LedgerBefore + (uint)position;
        string hash = _ledgers[position];
        try
        {
            XahauTransactionResponse found = (await _client.Request<XahauTransactionResponse>(
                new TransactionEntryRequest { TxHash = _pending.Hash, Ledger = XahauLedgerSpecifier.Hash(hash) }, _cancellationToken)
                .ConfigureAwait(false)).Result;
            if (!IsSame(found.Hash, _pending.Hash))
                return (false, null);
            if (found.IsFromValidatedLedger() && found.LedgerIndex == index && IsSame(found.LedgerHash, hash))
                return (false, found);
            Saw(index, isApplied: found.Validated == true);
            return (false, null);
        }
        catch (XahauNodeException error) when (error.Error == "transactionNotFound")
        {
            // The node sends the ledger it has looked in beside the error (TransactionEntry.cpp:41-71).
            return (ValidatedLedger(error) is (uint seen, string seenHash) && seen == index && IsSame(seenHash, hash), null);
        }
        catch (XahauNodeException error) when (error.Error == "lgrNotFound")
        {
            return (false, null);
        }
    }

    /// <param name="index">The ledger, if the answer names one.</param>
    /// <param name="isApplied">Whether the answer says that the ledger is validated. Otherwise it may be replaced by another.</param>
    private void Saw(uint? index, bool isApplied)
    {
        _wasSeen = true;
        _seenIn ??= index;
        _isApplied |= isApplied;
    }

    /// <summary>The index and the hash of the last validated ledger.</summary>
    /// <exception cref="UnreadableResultException">The answer is not certainly from a validated ledger.</exception>
    internal static async Task<(uint Index, string Hash)> ValidatedLedgerAsync(
        IXahauClient client, CancellationToken cancellationToken)
    {
        XahauResponse<LedgerResponse> response = await client.Request<LedgerResponse>(
            new LedgerRequest { Ledger = XahauLedgerSpecifier.Validated }, cancellationToken).ConfigureAwait(false);
        return ValidatedLedger(response, "ledger");
    }

    /// <summary>The index and the hash of the validated ledger that an answer comes from.</summary>
    /// <remarks>
    /// A gateway can answer from the open ledger and say "validated". An index from there is too high, and the search for a
    /// transaction would begin after the ledger that has it.
    /// </remarks>
    /// <exception cref="UnreadableResultException">The answer is not certainly from a validated ledger.</exception>
    internal static (uint Index, string Hash) ValidatedLedger<T>(XahauResponse<T> response, string command)
        where T : XahauLedgerResponse
    {
        XahauLedgerResponse result = response.Result;
        if (result.Validated != true)
            throw FeeEstimate.Missing(response, command, "validated");
        if (result.LedgerHash is not { Length: 64 } hash || result.LedgerCurrentIndex is not null)
            throw FeeEstimate.Missing(response, command, "ledger_hash");
        return (result.LedgerIndex ?? throw FeeEstimate.Missing(response, command, "ledger_index"), hash);
    }

    /// <summary>
    /// The same for an error, beside which the node sends the ledger that it has looked in; null when the answer does not have it.
    /// </summary>
    internal static (uint Index, string Hash)? ValidatedLedger(XahauNodeException error)
    {
        JsonElement answer = error.Answer.ToJsonElement();
        return answer.ValueKind == JsonValueKind.Object
            && answer.TryGetProperty("validated", out JsonElement validated) && validated.ValueKind == JsonValueKind.True
            && !answer.TryGetProperty("ledger_current_index", out _)
            && answer.TryGetProperty("ledger_index", out JsonElement number) && number.ValueKind == JsonValueKind.Number
            && number.TryGetUInt32(out uint index)
            && answer.TryGetProperty("ledger_hash", out JsonElement text) && text.ValueKind == JsonValueKind.String
            && text.GetString() is { Length: 64 } hash
                ? (index, hash)
                : null;
    }

    private XahauTransactionOutcome Final(XahauTransactionResponse found)
    {
        switch (found.GetOutcome())
        {
            case SubmitOutcome.Succeeded:
                return new XahauTransactionOutcome(SubmitOutcome.Succeeded, found);
            case SubmitOutcome.AppliedPartially:
                return new XahauTransactionOutcome(SubmitOutcome.AppliedPartially, found);
            case SubmitOutcome.Failed:
                string number = Number(found.TicketSequence, found.Sequence);
                string hooks = found.Meta?.HookExecutions is { Count: > 0 }
                    ? $" What the hooks said is in {nameof(XahauTransactionFailedException.HookExecutions)}."
                    : string.Empty;
                // A SetManifest uses up no Sequence (Transactor.cpp:948).
                string used = found is SetManifestResponse ? string.Empty : $" and {number} is used up";
                throw new XahauTransactionFailedException(
                    $"Transaction {_pending.Hash} failed with {found.Result} in ledger {found.LedgerIndex}. Its fee of {found.Fee} is "
                    + $"taken{used}.{hooks}",
                    _pending.Hash,
                    found.Result!,
                    found);
            default:
                Saw(found.LedgerIndex, isApplied: true);
                throw Unknown("Its result is missing or not one that this version of the library knows.");
        }
    }

    /// <summary>What the ledgers show, for the messages.</summary>
    private string Searched => _pending.LastLedgerSequence < _pending.LedgerBefore
        ? $"its last ledger, {_pending.LastLedgerSequence}, had passed before the submission"
        : $"it is in none of the ledgers from {_pending.LedgerBefore} to {_pending.LastLedgerSequence}, the last one that could take it";

    private XahauOutcomeUnknownException Unprovable() => Unknown(
        $"As far as the node shows, {Searched}. But "
        + (_pending.MayHaveBeenAppliedBefore is null
            ? "the record does not say whether it was submitted before, so it may be in an earlier ledger, and nothing rules that out."
            : "it may have been submitted before and be in an earlier ledger, and nothing rules that out."));

    private XahauTransactionExpiredException Expired(uint? ledger, bool isUsed)
    {
        string number = Number(_pending.TicketSequence, _pending.Sequence);
        string used = isUsed
            ? $" In ledger {ledger}, another transaction has used its {number}. If that was a replacement, it may have paid already: look "
                + "at it before you send one more."
            : ledger is null ? string.Empty : $" Up to ledger {ledger}, its {number} is not used.";
        return new XahauTransactionExpiredException(
            $"Transaction {_pending.Hash} was not applied and never will be: {Searched}.{used}{Answered}", _pending, _preliminary, isUsed, ledger);
    }

    /// <summary>What was missing for a proof when the wait for it ended.</summary>
    private string Gap()
    {
        string passed = $"Its last ledger, {_pending.LastLedgerSequence}, has passed, and ";
        if (_next <= _end)
        {
            return passed + (_ledgers.Count == 0
                ? $"the node does not have ledger {_next}, or has another one than the one before the submission."
                : $"the node does not have ledger {_next}, which can hold it.");
        }
        return passed + (_withoutIt < _ledgers.Count
            ? $"the node does not say for certain that ledger {_pending.LedgerBefore + (uint)_withoutIt} does not have it."
            : $"the node does not say from a ledger as new as {_newest} whether its number is used.");
    }

    private XahauOutcomeUnknownException Unknown(string reason, Exception? cause = null)
    {
        // Advice to replace it, or to send the rest, is for one that is in no ledger.
        string ledger = _seenIn is null ? "ledger" : $"ledger {_seenIn}";
        string next = _isApplied ? $" It is in the validated {ledger}, so it has been applied: do not send another one."
            : _wasSeen ? $" A {ledger} may hold it: do not send another one."
            : _advice is null ? string.Empty : " " + _advice;
        return new XahauOutcomeUnknownException(
            $"What became of transaction {_pending.Hash} is not known. {reason}{Answered}{next}", Pending, _preliminary, cause);
    }

    private static string Number(uint? ticket, uint? sequence)
        => ticket is null ? $"Sequence {sequence}" : $"TicketSequence {ticket}";

    private string Answered => _preliminary is null
        ? string.Empty
        : $" The node had answered {_preliminary}.{(_cause is null ? string.Empty : " " + _cause)}";

    /// <summary>Whether no later request can succeed without somebody connecting the client again.</summary>
    private static bool HasStopped(Exception error)
        => error is ObjectDisposedException || (error is NotConnectedException and not RequestRefusedException);

    private static bool IsSame(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
