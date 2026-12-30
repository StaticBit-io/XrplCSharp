using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Methods;
using Xahau.Models.Subscriptions;

using Xrpl.Client;
using Xrpl.Core;

using Timer = System.Timers.Timer;

namespace Xahau.Client;

/// <summary>The connection of a <see cref="XahauClient"/>.</summary>
/// <remarks>
/// Never handed out: the public <c>WebsocketSendAsync</c> of the base class writes to the socket without asking for the
/// network, the addresses or the credentials.
/// </remarks>
internal sealed class XahauConnection : LedgerConnection
{
    private readonly XahauNetwork _network;
    private readonly TimeSpan _admissionTimeout;
    private readonly XahauRequestManager _requests = new();
    private readonly ConnectionManager _waiters = new();

    // Read and written through the references below, which the base class does with Volatile.
    private WebSocketClient? _socket;
    private Timer? _attemptTimer;

    // What OnError was last told of DroppedStreamMessages, and how often the application has closed the client.
    private long _reportedDrops;
    private int _closes;

    internal XahauConnection(string server, XahauNetwork network, TransportOptions options, TimeSpan admissionTimeout)
        : base(server, options)
    {
        _network = network;
        _admissionTimeout = admissionTimeout;
    }

    internal event Func<IReadOnlyList<XahauWarning>, string, Task>? OnServerWarning;

    internal event Func<LedgerStream, Task>? OnLedgerClosed;

    internal event Func<TransactionStream, Task>? OnTransaction;

    internal event Func<ProposedTransactionStream, Task>? OnProposedTransaction;

    internal event Func<ServerStatusStream, Task>? OnServerStatus;

    internal event Func<ValidationStream, Task>? OnValidationReceived;

    internal event Func<ManifestStream, Task>? OnManifestReceived;

    internal event Func<ConsensusStream, Task>? OnConsensusPhase;

    internal event Func<PeerStatusStream, Task>? OnPeerStatusChange;

    internal event Func<BookChangesResponse, Task>? OnBookChanges;

    internal event Func<XahauPathFindUpdate, Task>? OnPathFind;

    internal event Func<UnknownStream, Task>? OnUnknownStream;

    /// <summary>
    /// Whether the socket is open and its node has been admitted. <see cref="LedgerConnection.IsConnected"/> is true
    /// before the admission as well.
    /// </summary>
    internal bool IsUsable => CoreIsAdmitted;

    protected override LedgerRequestManager CoreRequests => _requests;

    protected override ConnectionManager CoreWaiters => _waiters;

    protected override ref WebSocketClient? CoreSocket => ref _socket;

    protected override ref Timer? CoreAttemptTimer => ref _attemptTimer;

    protected override TimeSpan CoreAdmissionTimeout => _admissionTimeout;

    /// <summary>The application closes the client: handlers that have not begun are not called any more.</summary>
    internal void MarkClosed() => Interlocked.Increment(ref _closes);

    /// <summary>Moves to another server with the options in use, unless they have something that belongs to the present one.</summary>
    /// <exception cref="InvalidOperationException">They have, and the server is another one.</exception>
    internal Task ChangeServerAsync(string server, CancellationToken cancellationToken)
    {
        // Read together, and what was looked at is what is passed on: another call can change the server and its options at any
        // moment, and "the options in use" would be those of that one.
        (string present, TransportOptions options) = CoreServerInUse;
        // Scheme, host and port: ws in the place of wss would show the credentials to everybody on the way.
        bool isSameServer = Uri.Compare(
            new Uri(server), new Uri(present), UriComponents.SchemeAndServer, UriFormat.SafeUnescaped,
            StringComparison.OrdinalIgnoreCase) == 0;
        if (!isSameServer && HasCredentials(options))
        {
            throw new InvalidOperationException(
                "The options have credentials or headers, which belong to the server in use, and this is another one. Call "
                + $"{nameof(XahauClient.ChangeServer)} with the options for the new server.");
        }
        return CoreChangeServerAsync(server, options, cancellationToken);
    }

    /// <summary>
    /// Whether options have something that is meant for one server: the admin credentials, or a header, which a proxy or a
    /// provider asks for and which can be a key under any name.
    /// </summary>
    private static bool HasCredentials(TransportOptions options)
        => !string.IsNullOrEmpty(options.AdminUser) || !string.IsNullOrEmpty(options.AdminPassword)
            || !string.IsNullOrEmpty(options.authorization) || options.headers is { Count: > 0 };

    internal Task ChangeServerAsync(string server, TransportOptions options, CancellationToken cancellationToken) =>
        CoreChangeServerAsync(server, options, cancellationToken);

    /// <summary>
    /// Checks a request and sends it. The only way by which one leaves this library, except the <c>server_info</c> of the
    /// admission and the pings of the transport: a check that belongs before every request belongs here. So does the note of
    /// what is submitted, with whatever command.
    /// </summary>
    /// <param name="request">The request with its command. It is changed, so nobody else may hold it.</param>
    /// <param name="known">Where it is noted that a transaction is submitted. It is never refused here: the caller has the signature.</param>
    /// <param name="cancellationToken">Gives the request up.</param>
    internal async Task<(string Command, XahauAnswer Answer)> SendAsync(
        JsonObject request, SubmittedTransactions known, CancellationToken cancellationToken)
    {
        string command = OutgoingRequest.Check(request, _network, out OutgoingTransaction? submitted);
        // One without a last ledger equals none that this library makes.
        using SubmittedTransactions.Attempt? attempt =
            submitted?.LastLedger is uint last ? known.Begin(submitted.Hash, last, mustBeNew: false) : null;
        try
        {
            object answer = await CoreSendAsync(
                options =>
                {
                    // Registering with a cancelled token fails the request and still writes it.
                    cancellationToken.ThrowIfCancellationRequested();
                    PendingRequest pending = _requests.Register(
                        command, request, options.RequestTimeout, CoreGetAdminCredentials(options), cancellationToken);
                    // It is written next.
                    if (attempt is not null)
                        attempt.MayBeSubmitted = true;
                    return pending;
                },
                policyOverride: null,
                cancellationToken).ConfigureAwait(false);
            // A program that submits with requests of its own only tells the table no other ledger.
            if (submitted is not null && ((XahauAnswer)answer).ValidatedLedger() is uint validated)
                known.Validated(validated);
            return (command, (XahauAnswer)answer);
        }
        catch (Exception error) when (attempt is not null && XahauSubmit.WasNotSubmitted(error))
        {
            attempt.MayBeSubmitted = false;
            throw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// The id decides. The currency is required only where the id does not prove that the network is one of Xahau: the
    /// public gateway of the main network answers without <c>native_currency_code</c>.
    /// </para>
    /// <para>
    /// An error of the node, such as <c>slowDown</c>, a timeout and anything else that is thrown here say nothing about
    /// the network. The base class counts them as a failed attempt and tries again. So does an answer without <c>info</c>, which is none to <c>server_info</c>.
    /// </para>
    /// </remarks>
    protected override async ValueTask<SessionAdmission> CoreAdmitSessionAsync(
        ISessionRequests session, CancellationToken cancellationToken)
    {
        JsonElement answer = await session.SendAsync("server_info", parameters: null, cancellationToken).ConfigureAwait(false);

        if (!answer.TryGetProperty("info", out JsonElement info) || info.ValueKind != JsonValueKind.Object)
            return SessionAdmission.Retry("the answer to server_info has no info");

        uint? id = info.TryGetProperty("network_id", out JsonElement number)
            && number.ValueKind == JsonValueKind.Number
            && number.TryGetUInt32(out uint value) ? value : null;
        bool namesCurrency = answer.TryGetProperty("native_currency_code", out JsonElement code);
        string? currency = namesCurrency && code.ValueKind == JsonValueKind.String ? code.GetString() : null;
        bool currencyFits = namesCurrency ? currency == LedgerText.NativeCode : _network.IdProvesXahau;
        if (id != _network.Id || !currencyFits)
        {
            return SessionAdmission.Rejected(new NetworkMismatchException(
                _network.Id, id, Secrets.MaskText(currency), currencyIsNotText: namesCurrency && currency is null));
        }

        return SessionAdmission.Accepted;
    }

    /// <inheritdoc/>
    protected override string CoreDescribeError(Exception error) => Secrets.MaskText(error.Message);

    /// <inheritdoc/>
    protected override string? CoreDescribeCloseReason(string? reason) => Secrets.MaskText(reason);

    /// <inheritdoc/>
    protected override Task CoreDispatchWarningsAsync(ResponseEnvelope envelope, byte[] frame) =>
        RaiseWarningsAsync(frame, Volatile.Read(ref _closes));

    /// <inheritdoc/>
    /// <remarks>
    /// The one place that decides by <c>type</c>. The base class calls it for one message after another, in the order they
    /// came. Nothing that one message or its handlers do keeps the next one from being dispatched.
    /// </remarks>
    protected override async Task CoreDispatchStreamAsync(byte[]? frame)
    {
        // Before anything is told: a handler of a report or a warning can close the client too.
        int closes = Volatile.Read(ref _closes);
        await ReportDropsAsync().ConfigureAwait(false);

        ResponseEnvelope envelope;
        try
        {
            envelope = XahauRequestManager.ReadEnvelope(frame!);
        }
        catch (Exception error)
        {
            await ReportAsync("badMessage", error.Message, Text(frame)).ConfigureAwait(false);
            return;
        }

        if (envelope.HasWarnings)
            await RaiseWarningsAsync(frame!, closes).ConfigureAwait(false);

        await (envelope.Type switch
        {
            StreamTypes.LedgerClosed => RaiseAsync(OnLedgerClosed, frame!, closes),
            StreamTypes.Transaction => RaiseTransactionAsync(frame!, closes),
            StreamTypes.ServerStatus => RaiseAsync(OnServerStatus, frame!, closes),
            StreamTypes.ValidationReceived => RaiseAsync(OnValidationReceived, frame!, closes),
            StreamTypes.ManifestReceived => RaiseAsync(OnManifestReceived, frame!, closes),
            StreamTypes.ConsensusPhase => RaiseAsync(OnConsensusPhase, frame!, closes),
            StreamTypes.PeerStatusChange => RaiseAsync(OnPeerStatusChange, frame!, closes),
            StreamTypes.BookChanges => RaiseAsync(OnBookChanges, frame!, closes),
            // Its errors as well: they are about the search and not about the connection.
            StreamTypes.PathFind => RaiseAsync(OnPathFind, frame!, closes),
            _ => DispatchOtherAsync(envelope, frame!, closes),
        }).ConfigureAwait(false);
    }

    /// <summary>What is no stream message this library knows: errors, late answers and what is new.</summary>
    private async Task DispatchOtherAsync(ResponseEnvelope envelope, byte[] frame, int closes)
    {
        if (envelope.HasError)
        {
            // Not only "type":"error": a gateway has shapes of its own. The late answer to a request that was given up
            // has an id and is nobody's error any more.
            if (envelope.Id is null && CoreHasErrorHandler)
            {
                XahauNodeException report = new(XahauRawJson.Own(frame));
                await CoreRaiseErrorAsync(
                    report.Error, report.ErrorMessage, report.ErrorCode?.ToString(), report.Answer.ToString()).ConfigureAwait(false);
            }
            return;
        }

        bool isLateAnswer = envelope.Id is not null && envelope.Type is null or "response";
        if (!isLateAnswer)
        {
            UnknownStream message = new() { Type = envelope.Type, Raw = XahauRawJson.Own(frame) };
            await InvokeAsync(OnUnknownStream, handler => handler(message), frame, closes).ConfigureAwait(false);
        }
    }

    private async Task RaiseTransactionAsync(byte[] frame, int closes)
    {
        if (OnTransaction is null && OnProposedTransaction is null)
            return;

        TransactionStreamBase message;
        bool saysWhich;
        try
        {
            message = TransactionStreamReader.Read(frame, out saysWhich);
        }
        catch (Exception error) when (MemberReader.IsContent(error))
        {
            await ReportAsync("badMessage", error.Message, Text(frame)).ConfigureAwait(false);
            return;
        }

        // Raised as proposed, which is safe, but an application that waits for final ones has to learn of it.
        if (!saysWhich)
        {
            await ReportAsync(
                "badMessage",
                "The message does not say whether its transaction is validated. It is passed on as a proposed one.",
                Text(frame)).ConfigureAwait(false);
        }

        await (message switch
        {
            TransactionStream validated => InvokeAsync(OnTransaction, handler => handler(validated), frame, closes),
            ProposedTransactionStream proposed => InvokeAsync(OnProposedTransaction, handler => handler(proposed), frame, closes),
            _ => Task.CompletedTask,
        }).ConfigureAwait(false);
    }

    private async Task RaiseAsync<T>(Func<T, Task>? handlers, byte[] frame, int closes)
        where T : class
    {
        if (handlers is null)
            return;

        T message;
        try
        {
            message = JsonSerializer.Deserialize<T>(frame, XahauJsonOptions.Default)!;
        }
        catch (Exception error) when (MemberReader.IsContent(error))
        {
            await ReportAsync("badMessage", error.Message, Text(frame)).ConfigureAwait(false);
            return;
        }

        if (message is IStreamMessage stream)
            stream.Keep(XahauRawJson.Own(frame));
        await InvokeAsync(handlers, handler => handler(message), frame, closes).ConfigureAwait(false);
    }

    /// <summary>
    /// Calls the handlers of an event one after another. The base class would await only the last of several, and says
    /// nothing about one that ends with a cancellation, as a request that ran out of time does. When the application has closed
    /// the client since <paramref name="closes"/> was read, the rest is not called.
    /// </summary>
    private async Task InvokeAsync<THandler>(THandler? handlers, Func<THandler, Task> call, byte[] frame, int closes)
        where THandler : Delegate
    {
        foreach (THandler handler in Delegate.EnumerateInvocationList(handlers))
        {
            if (Volatile.Read(ref _closes) != closes)
                return;

            try
            {
                await call(handler).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                await ReportAsync("streamHandlerError", error.Message, Text(frame)).ConfigureAwait(false);
            }
        }
    }

    private async Task RaiseWarningsAsync(byte[] frame, int closes)
    {
        if (!CoreHasWarningHandler && OnServerWarning is null)
            return;

        string? warning;
        IReadOnlyList<XahauWarning> warnings;
        string text;
        try
        {
            (warning, warnings) = XahauAnswer.ReadWarnings(frame);
            text = Secrets.Mask(Encoding.UTF8.GetString(frame));
        }
        catch (Exception error) when (MemberReader.IsContent(error))
        {
            await ReportAsync("badMessage", error.Message, Text(frame)).ConfigureAwait(false);
            return;
        }

        if (warning is not null)
        {
            try
            {
                await CoreRaiseWarningAsync(warning, text).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                await ReportAsync("streamHandlerError", error.Message, Text(frame)).ConfigureAwait(false);
            }
        }
        if (warnings.Count > 0)
            await InvokeAsync(OnServerWarning, handler => handler(warnings, text), frame, closes).ConfigureAwait(false);
    }

    /// <summary>
    /// Tells <c>OnError</c> that the queue was full since the last time. Every message comes by here before its handlers, so
    /// the application learns of a gap before it sees what came after it.
    /// </summary>
    private async Task ReportDropsAsync()
    {
        long dropped = DroppedStreamMessages;
        long reported = Volatile.Read(ref _reportedDrops);
        while (dropped > reported)
        {
            // The reader of an old connection can be here at the same time: the larger number stays, and one of them tells.
            long found = Interlocked.CompareExchange(ref _reportedDrops, dropped, reported);
            if (found == reported)
            {
                await ReportAsync(
                    "streamMessagesDropped",
                    $"The handlers are too slow: {dropped - reported} stream messages were discarded, {dropped} since the client "
                        + "was created. Events are missing.",
                    dropped - reported).ConfigureAwait(false);
                return;
            }
            reported = found;
        }
    }

    private static string? Text(byte[]? frame) => frame is null ? null : Encoding.UTF8.GetString(frame);

    /// <summary>
    /// Raises <c>OnError</c>, without the secrets of a text. What its handler throws ends here: there is nobody left to tell.
    /// </summary>
    private async Task ReportAsync(string code, string message, object? data)
    {
        try
        {
            await CoreRaiseErrorAsync("error", code, message, data is string text ? Secrets.Mask(text) : data)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The next message has to be dispatched all the same.
        }
    }
}
