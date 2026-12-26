using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Subscriptions;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Core;

using TimeoutException = Xrpl.Client.Exceptions.TimeoutException;

namespace Xahau.Examples.Bot;

/// <summary>
/// Records each payment that its account receives: it calls the hook of another account with <c>Invoke</c>, and the hook
/// writes the hash of the payment into its state.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing is lost over a reconnect.</b> A stream does not repeat what happened while nobody listened, so the bot takes no
/// data from one. The stream <c>ledger</c> only says that there is something new; what is new is read with <c>account_tx</c>,
/// from the last ledger that was handled. A lost connection, a restart and a dropped message are then the same case.
/// </para>
/// <para>
/// <b>Nothing is recorded twice.</b> Before a payment is recorded, the entry is looked for. The ledger is the memory of the
/// bot; its own file only says where to begin.
/// </para>
/// <para>
/// <b>One bot, one key, one process.</b> Two that send with one key take the same <c>Sequence</c>, and their transactions
/// replace each other.
/// </para>
/// </remarks>
internal sealed class Bot
{
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(60);

    private readonly XahauClient _client;
    private readonly XahauWallet _wallet;
    private readonly string _hook;
    private readonly string _cursorFile;
    private readonly uint? _from;
    private readonly XahauSubmitOptions _options;
    private readonly decimal _minimum;
    private uint _left;
    private uint _handled;
    private bool _stopped;

    // Only the newest ledger matters.
    private readonly Channel<uint> _ledgers = Channel.CreateBounded<uint>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });

    internal Bot(XahauClient client, LedgerKey key, string hook, string directory, uint? from, uint? max, ulong maxFee,
        decimal minimum)
    {
        _client = client;
        _wallet = new XahauWallet(key, client.Network);
        if (hook == _wallet.Account)
        {
            // Its hook refuses a transaction without a key, the payments to the bot among them.
            throw new ArgumentException("The hook has to be on another account than the one of the bot.");
        }
        _hook = hook;
        _cursorFile = Path.Combine(directory, $"xahau-bot-{client.Network.Id}-{_wallet.Account}-{hook}.ledger");
        _from = from;
        _left = max ?? uint.MaxValue;
        // No record: the hook writes the same entry however often it is called, so an Invoke that is made twice costs a fee and
        // does no harm. A payment would need one, see the wallet.
        _options = XahauSubmitOptions.WithoutRecord with { MaxFeeDrops = maxFee };
        _minimum = minimum;

        // A handler only passes the news on. While it runs no further message is handled, so the work is done elsewhere.
        client.OnLedgerClosed += ledger =>
        {
            if (ledger.LedgerIndex is uint index)
                _ledgers.Writer.TryWrite(index);
            return Task.CompletedTask;
        };
        // The node forgets a subscription with the connection, so it is made again each time.
        client.OnConnected += SubscribeAsync;
        // No ledger comes from a client that has stopped. 0 is no ledger: it wakes the loop, which asks the node and learns it.
        client.OnConnectionStatus += status =>
        {
            if (status.StopReason != ConnectionStopReason.None)
                _ledgers.Writer.TryWrite(0);
        };
        client.OnDisconnect += (closed, _) =>
        {
            // The program closes the connection itself when it ends.
            if (!_stopped)
                Console.WriteLine($"disconnected (code {closed}), connecting again");
            return Task.CompletedTask;
        };
    }

    internal async Task StartAsync(CancellationToken stop)
    {
        try
        {
            await _client.Request<LedgerEntryResponse>(
                new LedgerEntryRequest
                {
                    Selector = XahauLedgerEntrySelector.Hook(_hook),
                    Ledger = XahauLedgerSpecifier.Validated,
                },
                stop);
        }
        catch (XahauNodeException error) when (error.Error == "entryNotFound")
        {
            throw new InvalidOperationException($"{_hook} has no hook. Install one first, see the README.");
        }

        uint validated = await ValidatedAsync(stop);
        bool kept = File.Exists(_cursorFile);
        uint handled = !kept ? _from - 1 ?? validated
            : uint.TryParse(File.ReadAllText(_cursorFile), NumberStyles.None, CultureInfo.InvariantCulture, out uint read) ? read
            : throw new InvalidOperationException($"{_cursorFile} holds no ledger index.");
        // A node that is a little behind is not another chain.
        if (handled > validated + 20)
        {
            throw new InvalidOperationException(
                $"Ledger {handled + 1} is ahead of the chain, whose last validated ledger is {validated}. "
                + (kept ? $"{_cursorFile} is of another chain, such as a test network that was reset." : "--from is too high."));
        }
        Save(handled);
        Console.WriteLine($"watching {_wallet.Account} from ledger {_handled + 1}");
    }

    internal async Task RunAsync(CancellationToken stop)
    {
        using CancellationTokenRegistration end = stop.Register(() => _stopped = true);
        while (_left > 0 && !stop.IsCancellationRequested)
        {
            try
            {
                uint newest = await NextLedgerAsync(stop);
                if (newest > _handled)
                    await CatchUpAsync(newest, stop);
            }
            catch (Exception error) when (IXahauClient.HasStopped(error))
            {
                throw new InvalidOperationException(
                    $"The client has stopped for good and connects no more: {error.Message}", error);
            }
            // Passing troubles. Nothing is moved on, so the same ledgers are read again with the next one.
            // The transport ends a request with OperationCanceledException too, when the connection is closed.
            catch (Exception error) when (error is NotConnectedException or DisconnectedException or TimeoutException
                or XahauNodeException or UnreadableResultException or FeeLimitExceededException
                || (error is OperationCanceledException && !stop.IsCancellationRequested))
            {
                Console.WriteLine($"not done, will try again: {error.Message}");
            }
        }
        _stopped = true;
    }

    private async Task SubscribeAsync()
    {
        try
        {
            XahauResponse<SubscribeResponse> answer = await _client.Request<SubscribeResponse>(
                new SubscribeRequest { Streams = [XahauStreams.Ledger] });
            if (answer.Result.LedgerIndex is uint index)
                _ledgers.Writer.TryWrite(index);
        }
        catch (Exception error)
        {
            // A handler of the client is no place to throw from. RunAsync tries again when no ledger comes.
            Console.WriteLine($"not subscribed: {error.Message}");
        }
    }

    private async Task<uint> NextLedgerAsync(CancellationToken stop)
    {
        using CancellationTokenSource silence = CancellationTokenSource.CreateLinkedTokenSource(stop);
        silence.CancelAfter(Silence);
        try
        {
            uint ledger = await _ledgers.Reader.ReadAsync(silence.Token);
            if (ledger > 0)
                return ledger;
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            Console.WriteLine($"no ledger for {Silence.TotalSeconds} seconds, subscribing again");
            await SubscribeAsync();
        }
        // A request, unlike the handlers above, says what is wrong with the client.
        return await ValidatedAsync(stop);
    }

    private async Task<uint> ValidatedAsync(CancellationToken stop)
        => (await _client.Request<LedgerResponse>(new LedgerRequest { Ledger = XahauLedgerSpecifier.Validated }, stop))
            .Result.LedgerIndex ?? throw new InvalidOperationException("The node names no validated ledger.");

    private async Task CatchUpAsync(uint newest, CancellationToken stop)
    {
        uint first = _handled + 1;
        AccountTransactionsRequest request = new()
        {
            Account = _wallet.Account,
            LedgerIndexMin = first,
            LedgerIndexMax = newest,
            Forward = true,
        };
        uint searched = newest;
        await foreach (XahauResponse<AccountTransactionsResponse> page in _client.RequestPages(request, stop))
        {
            if (page.Result.LedgerIndexMin > first)
            {
                throw new InvalidOperationException(
                    $"The node begins at ledger {page.Result.LedgerIndexMin}, and ledger {first} is the next one to look at: payments "
                    + "in between would be missed. Use a node with more history.");
            }
            // A node that is behind has searched less than was asked for.
            searched = Math.Min(newest, page.Result.LedgerIndexMax ?? newest);
            foreach (XahauTransactionResponse transaction in page.Result.Transactions ?? [])
            {
                if (transaction is not PaymentResponse payment || !IsReceived(payment))
                    continue;
                if (_left == 0 || stop.IsCancellationRequested)
                    return;
                if (!await RecordAsync(payment, stop))
                    return;
            }
        }
        if (searched >= first)
            Save(searched);
    }

    private bool IsReceived(PaymentResponse payment)
        => payment.Validated == true && payment.Result == "tesSUCCESS"
            && payment.Destination == _wallet.Account && payment.Account != _wallet.Account;

    /// <returns><c>false</c> when the payment has to be taken up again, so the ledger must not be left behind.</returns>
    private async Task<bool> RecordAsync(PaymentResponse payment, CancellationToken stop)
    {
        // 32 bytes, the longest key that a hook can have.
        string key = payment.Hash!;
        // Anybody can send drops and tokens of his own, and each record costs a fee and reserve.
        if (_minimum > 0
            && !(payment.DeliveredAmount?.Amount is XahauAmount arrived && arrived.TryGetXah(out decimal xah) && xah >= _minimum))
        {
            Console.WriteLine($"below the minimum: {key}, {Cli.Delivered(payment.DeliveredAmount)}");
            return true;
        }
        if (await EntryAsync(key, stop) is not null)
        {
            Console.WriteLine($"already recorded: {key}");
            return true;
        }
        Invoke invoke = new()
        {
            Account = _wallet.Account,
            Destination = _hook,
            HookParameters =
            [
                new HookParameter { HookParameterName = Convert.ToHexString("K"u8), HookParameterValue = key },
            ],
        };
        if (!await SendAsync(invoke, stop))
            return false;
        HookStateEntry entry = await EntryAsync(key, stop)
            ?? throw new InvalidOperationException($"The Invoke succeeded and the hook of {_hook} wrote nothing under {key}.");
        if (!string.Equals(entry.HookStateData, key, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The entry {key} holds something else than its key.");
        _left--;
        // The amount that arrived, never the Amount of the transaction: a partial payment delivers less.
        Console.WriteLine($"recorded: {key}, {Cli.Delivered(payment.DeliveredAmount)} from {payment.Account}");
        return true;
    }

    /// <summary>
    /// Sends one transaction and does not return before its outcome is certain: the next one is not filled in while this one
    /// can still be applied. A request to stop lets the first wait finish, and ends the further ones for an unknown outcome.
    /// </summary>
    /// <returns><c>false</c> when there is nothing to record now, so that the payment is taken up again.</returns>
    private async Task<bool> SendAsync(Invoke invoke, CancellationToken stop)
    {
        XahauPendingTransaction? pending = null;
        while (true)
        {
            try
            {
                if (pending is null)
                    await _client.SubmitAndWait(invoke, _wallet, _options, CancellationToken.None);
                else
                    await _client.WaitForOutcome(pending, stop);
                return true;
            }
            catch (XahauOutcomeUnknownException unknown)
            {
                pending = unknown.Pending;
                if (unknown.InnerException is Exception cause && IXahauClient.HasStopped(cause))
                {
                    throw new InvalidOperationException(
                        $"The client has stopped for good, and the outcome of {pending.Hash} is unknown: it may still be applied. "
                        + "The next start looks at the state first, and sends again, for a second fee, if the entry is not there "
                        + $"yet. {cause.Message}",
                        unknown);
                }
                if (stop.IsCancellationRequested)
                {
                    Console.WriteLine(
                        $"stopped while the outcome of {pending.Hash} is unknown: it may still be applied. The next start looks "
                        + "at the state first, and sends again, for a second fee, if the entry is not there yet.");
                    return false;
                }
                Console.WriteLine($"outcome of {pending.Hash} unknown, looking again");
                await Task.Delay(TimeSpan.FromSeconds(4), CancellationToken.None);
            }
            catch (XahauTransactionExpiredException expired)
            {
                Console.WriteLine(expired.Message);
                // It will never be applied. The same ledgers are read again with the next one.
                return false;
            }
            catch (XahauTransactionFailedException failed)
            {
                // Sending it again would cost a fee each time and fail in the same way. A person has to look.
                throw new InvalidOperationException(
                    $"Invoke {failed.Hash} failed with {failed.EngineResult}. {string.Join("; ", Cli.Hooks(failed.HookExecutions))}");
            }
        }
    }

    private async Task<HookStateEntry?> EntryAsync(string key, CancellationToken stop)
    {
        try
        {
            XahauResponse<LedgerEntryResponse> answer = await _client.Request<LedgerEntryResponse>(
                new LedgerEntryRequest
                {
                    Selector = XahauLedgerEntrySelector.HookState(_hook, key, HookInstaller.Namespace),
                    Ledger = XahauLedgerSpecifier.Validated,
                },
                stop);
            return (HookStateEntry?)answer.Result.Entry;
        }
        catch (XahauNodeException error) when (error.Error == "entryNotFound")
        {
            return null;
        }
    }

    private void Save(uint ledger)
    {
        _handled = ledger;
        // Through a second file: a crash must not leave half a number.
        File.WriteAllText(_cursorFile + ".tmp", ledger.ToString(CultureInfo.InvariantCulture));
        File.Move(_cursorFile + ".tmp", _cursorFile, overwrite: true);
    }
}
