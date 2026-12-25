using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Models.Methods;
using Xahau.Models.Transactions;

using Xrpl.Client.Exceptions;

namespace Xahau.Client;

/// <summary>Finds out what became of a submitted transaction. It only reads.</summary>
/// <remarks>
/// <para>
/// <b>Applied</b> is what <c>tx</c> says, for this hash, from a validated ledger with an index.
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
/// <item>A second look that does not depend on the first: whether the <c>Sequence</c> or the ticket is used by then.</item>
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
    /// How far the network may go past the last ledger of the transaction while one of the ledgers cannot be read. A node
    /// fills recent gaps by itself.
    /// </summary>
    internal const uint LedgersPastExpiryBeforeUnknown = 5;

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
    private readonly TimeSpan _interval;
    private readonly TimeProvider _time;
    private readonly CancellationToken _cancellationToken;

    // The ledgers from the first one on, as far as they are read: a validated ledger never changes, so none is read twice.
    private readonly List<string> _ledgers = [];

    // More than a uint: the last ledger can be the largest one.
    private ulong _next;
    private int _withoutIt;
    private bool? _isNumberUsed;

    // Once it was seen in a validated ledger, nothing can prove that it is in none.
    private bool _wasSeen;
    private uint? _seenIn;

    /// <param name="client">The client.</param>
    /// <param name="pending">The transaction.</param>
    /// <param name="preliminary">What the node answered to the submission, or null.</param>
    /// <param name="cause">What the answer says about the transaction, for the messages; or null.</param>
    /// <param name="advice">What can safely be done as long as the outcome is open, for the messages; or null.</param>
    /// <param name="interval">The time between two polls.</param>
    /// <param name="time">The clock for <see cref="BusyBeforeUnknown"/>.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    internal OutcomeWait(
        IXahauClient client,
        XahauPendingTransaction pending,
        string? preliminary,
        string? cause,
        string? advice,
        TimeSpan interval,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        _client = client;
        _pending = pending;
        _preliminary = preliminary;
        _cause = cause;
        _advice = advice;
        _interval = interval;
        _time = time;
        _cancellationToken = cancellationToken;
        _next = pending.LedgerBefore;
    }

    /// <summary>What can be said when the transaction was not found.</summary>
    private enum Absence
    {
        /// <summary>A ledger is not there yet, or something did not answer as it has to. The next poll looks again.</summary>
        NotProved,

        /// <summary>It is in none of its ledgers and was in none before.</summary>
        Proved,

        /// <summary>It can be in a ledger before the first one, and no later poll changes that.</summary>
        CannotBeProved,
    }

    /// <summary>Whether every ledger that can take the transaction has been read.</summary>
    private bool HasReadAll => _next > _pending.LastLedgerSequence;

    /// <summary>The transaction for the next wait. It must not forget that it was seen.</summary>
    private XahauPendingTransaction Pending => _wasSeen ? _pending with { MayHaveBeenAppliedBefore = true } : _pending;

    /// <summary>Waits until the outcome is certain, or it is certain that it cannot be told.</summary>
    internal async Task<XahauTransactionOutcome> RunAsync()
    {
        uint newest = 0;
        int stalled = 0;
        int failed = 0;
        int busy = 0;
        long busySince = 0;
        while (true)
        {
            XahauTransactionResponse? found;
            uint validated = 0;
            Absence absence = Absence.NotProved;
            try
            {
                await Task.Delay(_interval * (1 << Math.Min(busy, LongestPause)), _cancellationToken).ConfigureAwait(false);
                found = await FindAsync().ConfigureAwait(false);
                if (found is null)
                {
                    validated = await ReadLedgersAsync().ConfigureAwait(false);
                    if (HasReadAll && !_wasSeen)
                        absence = await ProveAbsenceAsync().ConfigureAwait(false);
                }
                failed = 0;
                busy = 0;
            }
            catch (OperationCanceledException error) when (_cancellationToken.IsCancellationRequested)
            {
                throw new XahauWaitCanceledException(Pending, _preliminary, error, _cancellationToken);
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
            if (absence != Absence.NotProved)
                throw NotFound(absence);

            stalled = validated > newest ? 0 : stalled + 1;
            newest = Math.Max(newest, validated);
            if (_pending.LastLedgerSequence is uint last && newest > (ulong)last + LedgersPastExpiryBeforeUnknown)
                throw Unknown(_wasSeen ? "The node does not give it back, so its result is not known." : Gap(last));
            if (stalled >= StalledPollsBeforeUnknown)
                throw Unknown($"The validated ledger of the node stays at {newest}.");
        }
    }

    /// <summary>Looks once whether a transaction that the node has just refused is in a ledger nevertheless.</summary>
    internal async Task<XahauTransactionOutcome?> LookOnceAsync()
    {
        XahauTransactionResponse? found;
        try
        {
            found = await FindAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (_cancellationToken.IsCancellationRequested)
        {
            throw new XahauWaitCanceledException(Pending, _preliminary, error, _cancellationToken);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw Unknown($"Looking whether it is in a ledger failed: {error.Message}", error);
        }
        if (found is null && _wasSeen)
            throw Unknown("The node does not say in which ledger it is.");
        return found is null ? null : Final(found);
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
        if (found.IsFromValidatedLedger())
            return found;

        // In version 2 of the API the node gives the index with a validated ledger only (populateJsonResponse, Tx.cpp). One of
        // the two alone is not enough for an outcome, and too much for "not applied". The copy in the cache has neither.
        if (found.Validated == true || found.LedgerIndex is not null)
            Saw(found.LedgerIndex);
        return null;
    }

    /// <summary>Reads the ledgers that have been validated meanwhile. Gives the index of the newest one.</summary>
    private async Task<uint> ReadLedgersAsync()
    {
        (uint validated, _) = await ValidatedLedgerAsync(_client, _cancellationToken).ConfigureAwait(false);
        if (_pending.LastLedgerSequence is not uint last)
            return validated;

        while (!_wasSeen && _next <= Math.Min(validated, last))
        {
            XahauLedgerHeader? ledger = await LedgerAsync((uint)_next).ConfigureAwait(false);
            if (_wasSeen || ledger is null)
                break;
            if (!(_ledgers.Count == 0
                ? IsSame(ledger.LedgerHash, _pending.LedgerBeforeHash)
                : IsSame(ledger.ParentHash, _ledgers[^1])))
                break;
            _ledgers.Add(ledger.LedgerHash!);
            _next++;
        }
        return validated;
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
            Saw(index);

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

    /// <summary>Steps 2 and 3 of the proof, once every ledger has been read.</summary>
    private async Task<Absence> ProveAbsenceAsync()
    {
        bool hasTicket = _pending.TicketSequence is not null;
        // A Sequence that had been used before the first ledger stays used, whoever used it.
        if (_pending.MayHaveBeenAppliedBefore && !hasTicket)
            return Absence.CannotBeProved;
        if (!hasTicket && _pending.Sequence is null)
            return Absence.CannotBeProved;

        if (_isNumberUsed is null && !await ReadNumberAsync().ConfigureAwait(false))
            return Absence.NotProved;
        if (_pending.MayHaveBeenAppliedBefore && _isNumberUsed == true)
            return Absence.CannotBeProved;

        while (_withoutIt < _ledgers.Count)
        {
            if (!await IsWithoutItAsync(_withoutIt).ConfigureAwait(false))
                return Absence.NotProved;
            _withoutIt++;
        }
        return Absence.Proved;
    }

    /// <summary>
    /// Reads whether the number of the transaction is used in a validated ledger that is not before the last one that can take
    /// it. False when the node is behind.
    /// </summary>
    private async Task<bool> ReadNumberAsync()
    {
        uint least = Math.Max(_pending.LastLedgerSequence!.Value, _pending.LedgerBefore);
        // A first import and a SetManifest use none.
        if (_pending.TicketSequence is null && _pending.Sequence == 0)
        {
            _isNumberUsed = false;
            return true;
        }
        if (string.IsNullOrEmpty(_pending.Account))
            throw new XrplException("The account of the transaction is not known, so its Sequence cannot be looked up.");

        if (_pending.TicketSequence is uint ticket)
        {
            LedgerEntryRequest request = new()
            {
                Ledger = XahauLedgerSpecifier.Validated,
                Selector = XahauLedgerEntrySelector.Ticket(_pending.Account, ticket),
                Binary = true,
            };
            try
            {
                XahauResponse<LedgerEntryResponse> entry =
                    await _client.Request<LedgerEntryResponse>(request, _cancellationToken).ConfigureAwait(false);
                if (ValidatedLedger(entry, "ledger_entry").Index < least)
                    return false;
                _isNumberUsed = false;
            }
            catch (XahauNodeException error) when (error.Error == "entryNotFound")
            {
                // It does not say from which ledger that is, but a ticket that is gone never comes back.
                _isNumberUsed = true;
            }
            return true;
        }

        XahauResponse<AccountInfoResponse> account = await _client.Request<AccountInfoResponse>(
            new AccountInfoRequest { Account = _pending.Account, Ledger = XahauLedgerSpecifier.Validated }, _cancellationToken)
            .ConfigureAwait(false);
        if (ValidatedLedger(account, "account_info").Index < least)
            return false;
        uint next = account.Result.AccountData?.Sequence
            ?? throw FeeEstimate.Missing(account, "account_info", "account_data.Sequence");
        _isNumberUsed = next > _pending.Sequence;
        return true;
    }

    /// <summary>Whether one of the ledgers says itself that it does not have the transaction.</summary>
    private async Task<bool> IsWithoutItAsync(int position)
    {
        uint index = _pending.LedgerBefore + (uint)position;
        string hash = _ledgers[position];
        try
        {
            XahauTransactionResponse found = (await _client.Request<XahauTransactionResponse>(
                new TransactionEntryRequest { TxHash = _pending.Hash, Ledger = XahauLedgerSpecifier.Hash(hash) }, _cancellationToken)
                .ConfigureAwait(false)).Result;
            if (IsSame(found.Hash, _pending.Hash))
                Saw(index);
            return false;
        }
        catch (XahauNodeException error) when (error.Error == "transactionNotFound")
        {
            // The node sends the ledger it has looked in beside the error (TransactionEntry.cpp:41-71).
            return ValidatedLedger(error) is (uint seen, string seenHash) && seen == index && IsSame(seenHash, hash);
        }
        catch (XahauNodeException error) when (error.Error == "lgrNotFound")
        {
            return false;
        }
    }

    private void Saw(uint? index)
    {
        _wasSeen = true;
        _seenIn ??= index;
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
                throw new XahauTransactionFailedException(
                    $"Transaction {_pending.Hash} failed with {found.Result} in ledger {found.LedgerIndex}. Its fee of {found.Fee} is "
                    + $"taken and {number} is used up.{hooks}",
                    _pending.Hash,
                    found.Result!,
                    found);
            default:
                Saw(found.LedgerIndex);
                throw Unknown("Its result is missing or not one that this version of the library knows.");
        }
    }

    private Exception NotFound(Absence absence)
    {
        uint last = _pending.LastLedgerSequence!.Value;
        string where = last < _pending.LedgerBefore
            ? $"its last ledger, {last}, had passed before the submission"
            : $"it is in none of the ledgers from {_pending.LedgerBefore} to {last}, the last one that could take it";
        if (absence == Absence.CannotBeProved)
        {
            return Unknown(
                $"As far as the node shows, {where}. But it may have been submitted before and be in an earlier ledger, and nothing rules that out.");
        }

        string used = _isNumberUsed == true
            ? $" Another transaction has used its {Number(_pending.TicketSequence, _pending.Sequence)}. If that was a replacement, it may "
                + "have paid already: look at it before you send one more."
            : string.Empty;
        return new XahauTransactionExpiredException(
            $"Transaction {_pending.Hash} was not applied and never will be: {where}.{used}{Answered}",
            _pending,
            _preliminary,
            _isNumberUsed == true);
    }

    /// <summary>What was missing for a proof when the wait for it ended.</summary>
    private string Gap(uint last)
    {
        string passed = $"Its last ledger, {last}, has passed, and ";
        if (!HasReadAll)
        {
            return passed + (_ledgers.Count == 0
                ? $"the node does not have ledger {_next}, or has another one than the one before the submission."
                : $"the node does not have ledger {_next}, which can hold it.");
        }
        return passed + (_isNumberUsed is null
            ? "the node does not say from a ledger after it whether the number of the transaction is used."
            : $"the node does not say for certain that ledger {_pending.LedgerBefore + (uint)_withoutIt} does not have it.");
    }

    private XahauOutcomeUnknownException Unknown(string reason, Exception? cause = null)
    {
        // Advice to replace it, or to send the rest, is for one that is in no ledger.
        string next = _wasSeen
            ? $" It is in the validated ledger{(_seenIn is null ? string.Empty : $" {_seenIn}")}, so it has been applied: do not send another one."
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
