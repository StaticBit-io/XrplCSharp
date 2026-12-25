using System;
using System.Linq;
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
/// it counts, so one that is saved in between is missed (<c>getTransaction</c> in <c>Node.cpp</c>). What counts is that the
/// transaction is not in the list of any ledger from <see cref="XahauPendingTransaction.LedgerBefore"/> to its last one. Each is
/// read once it is validated, by its index, and has to be the child of the one before: several nodes can answer behind one address.
/// </para>
/// <para>
/// A read that fails is tried again, because reading changes nothing. After <see cref="FailedReadsBeforeUnknown"/> in a row, or
/// when the client has stopped for good, the outcome is unknown.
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

    private static readonly string NoTransactions = new('0', 64);

    private readonly IXahauClient _client;
    private readonly XahauPendingTransaction _pending;
    private readonly string? _preliminary;
    private readonly string? _cause;
    private readonly string? _advice;
    private readonly TimeSpan _interval;
    private readonly CancellationToken _cancellationToken;

    // The ledgers below this one do not have the transaction. A validated ledger never changes, so none is read twice.
    private uint _firstUnread;
    private string? _lastRead;
    private bool _isInFirstUnread;

    /// <param name="client">The client.</param>
    /// <param name="pending">The transaction.</param>
    /// <param name="preliminary">What the node answered to the submission, or null.</param>
    /// <param name="cause">What the answer says about the transaction, for the messages; or null.</param>
    /// <param name="advice">What can safely be done as long as the outcome is open, for the messages; or null.</param>
    /// <param name="interval">The time between two polls.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    internal OutcomeWait(
        IXahauClient client,
        XahauPendingTransaction pending,
        string? preliminary,
        string? cause,
        string? advice,
        TimeSpan interval,
        CancellationToken cancellationToken)
    {
        _client = client;
        _pending = pending;
        _preliminary = preliminary;
        _cause = cause;
        _advice = advice;
        _interval = interval;
        _cancellationToken = cancellationToken;
        _firstUnread = pending.LedgerBefore;
    }

    /// <summary>Waits until the outcome is certain, or it is certain that it cannot be told.</summary>
    internal async Task<XahauTransactionOutcome> RunAsync()
    {
        uint newest = 0;
        int stalled = 0;
        int failed = 0;
        while (true)
        {
            XahauTransactionResponse? found;
            uint validated;
            try
            {
                await Task.Delay(_interval, _cancellationToken).ConfigureAwait(false);
                found = await FindAsync().ConfigureAwait(false);
                validated = found is null ? await ReadLedgersAsync().ConfigureAwait(false) : 0;
                failed = 0;
            }
            catch (OperationCanceledException error) when (_cancellationToken.IsCancellationRequested)
            {
                throw new XahauWaitCanceledException(_pending, _preliminary, error, _cancellationToken);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (HasStopped(error) || ++failed >= FailedReadsBeforeUnknown)
                    throw Unknown($"Reading it failed: {error.Message}", error);
                continue;
            }

            if (found is not null)
                return Final(found);

            stalled = validated > newest ? 0 : stalled + 1;
            newest = Math.Max(newest, validated);
            if (_pending.LastLedgerSequence is uint last)
            {
                if (_firstUnread > last)
                    throw NotApplied(last);
                if (newest > (ulong)last + LedgersPastExpiryBeforeUnknown)
                {
                    throw Unknown(_isInFirstUnread
                        ? $"It is in the validated ledger {_firstUnread}, but the node does not give it back, so its result is not known."
                        : $"Its last ledger, {last}, has passed, and the node does not have ledger {_firstUnread}, which can hold it.");
                }
            }
            if (stalled >= StalledPollsBeforeUnknown)
                throw Unknown($"The validated ledger of the node stays at {newest}.");
        }
    }

    /// <summary>
    /// Looks once whether a transaction that the node has just dropped is in a ledger nevertheless, because it was submitted
    /// before.
    /// </summary>
    internal async Task<XahauTransactionOutcome?> LookOnceAsync()
    {
        XahauTransactionResponse? found;
        try
        {
            found = await FindAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (_cancellationToken.IsCancellationRequested)
        {
            throw new XahauWaitCanceledException(_pending, _preliminary, error, _cancellationToken);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw Unknown($"Looking whether it is in a ledger failed: {error.Message}", error);
        }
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

        // In version 2 of the API the node gives the index with a validated ledger only (populateJsonResponse, Tx.cpp).
        return found.Validated == true && found.LedgerIndex is not null ? found : null;
    }

    /// <summary>Reads the ledgers that have been validated meanwhile. Gives the index of the newest one.</summary>
    private async Task<uint> ReadLedgersAsync()
    {
        uint validated = await ValidatedLedgerAsync(_client, _cancellationToken).ConfigureAwait(false);
        if (_pending.LastLedgerSequence is not uint last)
            return validated;

        while (_firstUnread <= Math.Min(validated, last))
        {
            XahauLedgerHeader? ledger = await LedgerAsync(_firstUnread).ConfigureAwait(false);
            if (ledger is null || (_lastRead is not null && !IsSame(ledger.ParentHash, _lastRead)))
                break;
            _isInFirstUnread = ledger.Transactions!.Any(transaction => IsSame(transaction.Hash, _pending.Hash));
            if (_isInFirstUnread)
                break;
            _lastRead = ledger.LedgerHash;
            _firstUnread++;
        }
        return validated;
    }

    /// <summary>
    /// A validated ledger with the hashes of all its transactions; null when the node does not have it, or what it gives is not
    /// certainly that.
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
        catch (XahauNodeException)
        {
            return null;
        }

        // An open ledger, which a gateway may call validated, is not closed and has neither of the two hashes.
        XahauLedgerHeader? ledger = response.Ledger;
        return response.Validated == true
            && ledger is { Closed: true, LedgerHash: not null, TransactionHash: not null, Transactions: not null }
            && ledger.LedgerIndex == index
            && ledger.Transactions.All(transaction => transaction.Hash is { Length: 64 })
            // Otherwise the list was cut to nothing.
            && (ledger.Transactions.Count == 0) == IsSame(ledger.TransactionHash, NoTransactions)
                ? ledger
                : null;
    }

    /// <summary>The index of the last validated ledger.</summary>
    /// <exception cref="UnreadableResultException">The answer is not certainly from a validated ledger.</exception>
    internal static async Task<uint> ValidatedLedgerAsync(IXahauClient client, CancellationToken cancellationToken)
    {
        XahauResponse<LedgerResponse> response = await client.Request<LedgerResponse>(
            new LedgerRequest { Ledger = XahauLedgerSpecifier.Validated }, cancellationToken).ConfigureAwait(false);
        return ValidatedIndex(response, "ledger");
    }

    /// <summary>The index of the validated ledger that an answer comes from.</summary>
    /// <remarks>
    /// A gateway can answer from the open ledger and say "validated". An index from there is too high, and the search for a
    /// transaction would begin after the ledger that has it.
    /// </remarks>
    /// <exception cref="UnreadableResultException">The answer is not certainly from a validated ledger.</exception>
    internal static uint ValidatedIndex<T>(XahauResponse<T> response, string command)
        where T : XahauLedgerResponse
    {
        XahauLedgerResponse result = response.Result;
        if (result.Validated != true)
            throw FeeEstimate.Missing(response, command, "validated");
        if (result.LedgerHash is null || result.LedgerCurrentIndex is not null)
            throw FeeEstimate.Missing(response, command, "ledger_hash");
        return result.LedgerIndex ?? throw FeeEstimate.Missing(response, command, "ledger_index");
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
                string number = found.TicketSequence is uint ticket ? $"TicketSequence {ticket}" : $"Sequence {found.Sequence}";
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
                throw Unknown(
                    $"It is in the validated ledger {found.LedgerIndex}, but its result is missing or not one that this version of the "
                    + "library knows. It has been applied: do not send another one.");
        }
    }

    private Exception NotApplied(uint last)
    {
        string range = $"none of the ledgers from {_pending.LedgerBefore} to {last}, the last one that could take it";
        return _pending.MayHaveBeenAppliedBefore
            ? Unknown($"It is in {range}, but it may have been submitted before and be in an earlier ledger.")
            : new XahauTransactionExpiredException(
                $"Transaction {_pending.Hash} was not applied and never will be: it is in {range}.{Answered}",
                _pending,
                _preliminary);
    }

    private XahauOutcomeUnknownException Unknown(string reason, Exception? cause = null) => new(
        $"What became of transaction {_pending.Hash} is not known. {reason}{Answered}{(_advice is null ? string.Empty : " " + _advice)}",
        _pending,
        _preliminary,
        cause);

    private string Answered => _preliminary is null
        ? string.Empty
        : $" The node had answered {_preliminary}.{(_cause is null ? string.Empty : " " + _cause)}";

    /// <summary>Whether no later request can succeed without somebody connecting the client again.</summary>
    private static bool HasStopped(Exception error)
        => error is ObjectDisposedException || (error is NotConnectedException and not RequestRefusedException);

    private static bool IsSame(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
