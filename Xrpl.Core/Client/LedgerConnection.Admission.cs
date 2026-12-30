#nullable enable
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;
using Xrpl.Client.Exceptions;

namespace Xrpl.Core;

// The admission of a session: the step that gives the verdict, the verdict, and what a request is
// bound to. The state itself is on ConnectionSession.
public abstract partial class LedgerConnection
{
    /// <summary>
    /// How long <see cref="CoreAdmitSessionAsync"/> may take. Counts from its first <c>await</c>; a step
    /// that is not done by then is given up, which counts as <see cref="SessionAdmission.Retry"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual TimeSpan CoreAdmissionTimeout => TimeSpan.FromSeconds(10);

    /// <summary>
    /// Decides whether a session may be used. Runs for every new session, automatic reconnects and
    /// changes of the server included, before anything else is sent on it and before anybody who waits
    /// for the connection is released. Without an override every session is admitted at once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only <see cref="ISessionRequests.SendAsync"/> of <paramref name="session"/> may be used in here.
    /// Every other way to send, and <c>Connect</c>, <c>ChangeServer</c> and the waits, need an admitted
    /// session and cannot complete here, awaited or not.
    /// </para>
    /// <para>
    /// Until its first <c>await</c> the step runs on the thread that opens the socket, and nothing is
    /// received meanwhile: it must not block. An exception counts as <see cref="SessionAdmission.Retry"/>.
    /// A step that was given up may go on and overlap the next one; its session is over by then and its
    /// result is ignored.
    /// </para>
    /// </remarks>
    /// <param name="session">Sends on this session, also after its admission and until its end.</param>
    /// <param name="cancellationToken">
    /// Cancelled when the session ends, which includes that the step is given up. An admission does not
    /// cancel it.
    /// </param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual ValueTask<SessionAdmission> CoreAdmitSessionAsync(
        ISessionRequests session,
        CancellationToken cancellationToken) =>
        new ValueTask<SessionAdmission>(SessionAdmission.Accepted);

    /// <summary>
    /// Whether what a node sends before its session is admitted is ignored, except the answers to the
    /// requests of the admission step. It is then neither dispatched nor reported, and not kept
    /// for later.
    /// </summary>
    /// <remarks>
    /// Without an admission step nothing arrives that early, because the session is admitted before its
    /// socket is read. What remains are sockets that opened too late to become the connection: they
    /// are never admitted. A library that has no step and has always passed on their messages
    /// returns <c>false</c>. The value must not change.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual bool CoreIgnoresFramesBeforeAdmission => true;

    /// <summary>How many frames were ignored because of <see cref="CoreIgnoresFramesBeforeAdmission"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected long CoreIgnoredFrames => Interlocked.Read(ref _ignoredFrames);

    private long _ignoredFrames;

    /// <summary>
    /// Whether the present session is admitted and its socket open: a request would be sent now. Socket,
    /// session and admission are read in one critical section. False for a socket that is not the
    /// one of the present session.
    /// </summary>
    /// <remarks>The next moment can change it, so what may be sent is decided again at the write.</remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected bool CoreIsAdmitted
    {
        get
        {
            lock (_transitionLock)
            {
                return TryGetTargetLocked(out RequestTarget target) && target.Session is not null;
            }
        }
    }

    /// <summary>
    /// The id of the present session if it is admitted and its socket open, as <see cref="CoreIsAdmitted"/>
    /// says; otherwise null.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected long? CoreAdmittedSessionId
    {
        get
        {
            lock (_transitionLock)
            {
                return TryGetTargetLocked(out RequestTarget target) ? target.Session?.SessionId : null;
            }
        }
    }

    /// <summary>
    /// Waits for the connection by the policy, as sending a request does, and returns the id of the
    /// session a request would be written on. Null when the socket is not the one of a session.
    /// </summary>
    /// <param name="policyOverride">Used instead of <see cref="TransportOptions.RequestPolicy"/>.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected async Task<long?> CoreWaitForSessionAsync(RequestFailurePolicy? policyOverride, CancellationToken cancellationToken)
    {
        RequestTarget target = await EnsureConnectionForRequest(policyOverride, cancellationToken);
        return target.Session?.SessionId;
    }

    /// <summary>
    /// Registers a request, writes it on one certain session and returns its result.
    /// </summary>
    /// <param name="sessionId">The <see cref="ISessionRequests.SessionId"/> of the session.</param>
    /// <param name="create">
    /// Registers the request, as for the overload that waits for the connection. Runs only when the
    /// session is live.
    /// </param>
    /// <exception cref="DisconnectedException">This very session is not live, or not admitted.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected async Task<object> CoreSendAsync(long sessionId, Func<TransportOptions, PendingRequest> create)
    {
        RequestTarget target;
        lock (_transitionLock)
        {
            if (!TryGetTargetLocked(out target) || target.Session?.SessionId != sessionId)
            {
                throw SessionIsOver();
            }
        }

        return await SendPreparedAsync(create, target);
    }

    /// <summary>
    /// What a request is prepared for: a session, its socket and the options that belong to them, read
    /// in one critical section.
    /// </summary>
    /// <param name="Session">
    /// Null when the socket is not the one of the newest session: a user can put a socket of his own
    /// into the field of the connection, and it is used as it is.
    /// </param>
    /// <param name="Socket">The socket to write on.</param>
    /// <param name="Options">The options in effect.</param>
    /// <param name="ForAdmission">The request belongs to the admission step and does not need its verdict.</param>
    private readonly record struct RequestTarget(
        ConnectionSession? Session,
        WebSocketClient Socket,
        TransportOptions Options,
        bool ForAdmission = false);

    private static DisconnectedException SessionIsOver() =>
        new DisconnectedException("The session this request belongs to is over.");

    /// <summary>
    /// Whether <paramref name="session"/> is the connection right now, admitted or not. Must be called
    /// with <see cref="_transitionLock"/> held.
    /// </summary>
    private bool IsCurrentLocked(ConnectionSession session) =>
        session.Generation == _generation &&
        ReferenceEquals(_activeSession, session) &&
        ReferenceEquals(ws, session.Socket) &&
        !session.IsRetiring &&
        !session.IsEnded;

    /// <summary><see cref="IsCurrentLocked"/>, and admitted.</summary>
    private bool IsLiveLocked(ConnectionSession session) => session.IsAdmitted && IsCurrentLocked(session);

    /// <summary>
    /// Whether no other session has been opened after <paramref name="session"/>. True without one: a
    /// callback that cannot name its session is taken to be about the connection as it is.
    /// </summary>
    private bool IsNewestLocked(ConnectionSession? session) =>
        session is null || ReferenceEquals(_activeSession, session);

    /// <summary>The newest session, if <paramref name="socket"/> is its socket.</summary>
    private ConnectionSession? SessionOfLocked(WebSocketClient? socket)
    {
        ConnectionSession? session = _activeSession;
        return session is not null && socket is not null && ReferenceEquals(session.Socket, socket) ? session : null;
    }

    private bool TryGetTargetLocked(out RequestTarget target)
    {
        WebSocketClient? socket = ws;
        ConnectionSession? session = SessionOfLocked(socket);
        if (socket is not { State: WebSocketState.Open } || (session is not null && !IsLiveLocked(session)))
        {
            target = default;
            return false;
        }

        target = new RequestTarget(session, socket, CoreOptions);
        return true;
    }

    private bool IsUsableLocked(RequestTarget target)
    {
        if (!ReferenceEquals(ws, target.Socket) || target.Socket.State != WebSocketState.Open)
        {
            return false;
        }

        return target.Session is not ConnectionSession session ||
               (target.ForAdmission ? IsCurrentLocked(session) : IsLiveLocked(session));
    }

    private bool IsLive(ConnectionSession session)
    {
        lock (_transitionLock)
        {
            return IsLiveLocked(session);
        }
    }

    private bool HasEnded(long generation)
    {
        lock (_transitionLock)
        {
            return HasEndedLocked(generation);
        }
    }

    /// <summary>
    /// Whether the client opens no other connection for <paramref name="generation"/>, which owns it: the node has closed the last
    /// one for good, or the client has given up on the <c>OnConnected</c> handler. The latter is recorded before it
    /// is announced and until the next takeover, so a close that comes in between does not dial again.
    /// </summary>
    private bool HasEndedLocked(long generation) =>
        _closedForGoodGeneration == generation || (_generation == generation && _connectHandlerGaveUp is not null);

    private void EndSession(ConnectionSession? session)
    {
        lock (_transitionLock)
        {
            session?.End();
        }
    }

    /// <summary>
    /// Whether a frame that arrives on the socket of <paramref name="session"/> now came too early.
    /// </summary>
    /// <remarks>
    /// Read without a lock: a session goes from "not opened" to "opened" once and never back. The one
    /// thread that reads the socket asks for each frame, so frames are ignored up to one of them and
    /// passed on from there. The session itself is asked and not the newest one, because a late frame of
    /// a session that ended without a verdict must not be reported either.
    /// </remarks>
    private bool IsIgnored(ConnectionSession session) => !session.IsOpened && CoreIgnoresFramesBeforeAdmission;

    /// <summary>
    /// Gives a frame of a session without a verdict to the request of the admission step it answers.
    /// Everything else about it is dropped, its warnings included.
    /// </summary>
    private void HandleFrameBeforeAdmission(byte[] frame, ConnectionSession session)
    {
        bool answered = false;
        try
        {
            answered = IsLikelyResponse(frame) && CoreRequests.HandleFrame(frame, session.SessionId, boundOnly: true).Handled;
        }
        catch (Exception)
        {
            // Not reported: the text can repeat what the node has sent. A request that was answered in a
            // way nobody can read has been rejected, or runs into the limit of the step.
        }

        if (!answered)
        {
            Interlocked.Increment(ref _ignoredFrames);
            session.CountIgnoredFrame();
            Debug.WriteLine($"{DateTime.Now}Ignored a frame of {frame.Length} bytes from session {session.SessionId}, which is not admitted");
        }
    }

    private async Task<object> SendPreparedAsync(Func<TransportOptions, PendingRequest> create, RequestTarget target)
    {
        PendingRequest request = CoreRequests.PrepareFor(target.Session?.SessionId, () => create(target.Options));
        SendOrReject(request, target);

        return await request.Promise;
    }

    /// <summary>
    /// Rejects the requests of a session that has ended, with those bound to none that were there when it
    /// ended. The next session may be open already; what was registered since is left alone.
    /// </summary>
    // Tests recognize this method by its frame on the stack.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void RejectRequestsOf(ConnectionSession session, Exception error)
    {
        CoreRequests.RejectSession(session.SessionId, error);
        session.RejectUnbound(error);
    }

    /// <summary>
    /// Waits until the session on the open socket has its verdict, or has ended and said so.
    /// </summary>
    private Task WaitForVerdictAsync(CancellationToken cancellationToken)
    {
        ConnectionSession? session;
        lock (_transitionLock)
        {
            session = _activeSession;

            // A session that has not ended and is not on the open socket will never get one.
            if (session is null || (!session.IsEnded && !(IsCurrentLocked(session) && IsConnected())))
            {
                return Task.CompletedTask;
            }
        }

        return session.Settled.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Runs the admission step for a session whose socket has just opened, and applies its verdict.
    /// </summary>
    /// <returns>Whether the session was admitted. If not, it is over and everything about it is done.</returns>
    private async Task<bool> AdmitAsync(ConnectionSession session, WebSocketClient socket)
    {
        SessionAdmission verdict = await RunAdmissionStepAsync(session).ConfigureAwait(false);

        bool abandoned = false;
        bool retry = false;
        Takeover? refused = null;
        CancellationTokenSource? retiredCts = null;
        (Task? task, CancellationTokenSource? cts) processor = default;
        lock (_transitionLock)
        {
            // Looked at again: the step took its time, and a later operation or the close of the socket
            // may have ended the session. The verdict is about nothing then.
            if (!IsCurrentLocked(session))
            {
                abandoned = session.End();
            }
            else if (verdict.Kind == SessionAdmission.Verdict.Accepted)
            {
                // Not earlier: until here the attempt is not over, and a failure of it has to be
                // reported as one of a running reconnect.
                _reconnectMode = ReconnectMode.None;
                _isFastReconnectActive = false;
                return session.TryAdmit();
            }
            else if (verdict.Kind == SessionAdmission.Verdict.Rejected)
            {
                // Recorded, handed to everyone who waits and taken down in one critical section. A
                // status handler that reacts with ChangeServer comes too late to turn the refusal
                // into a success for them, and the reconnect loop finds a later transition.
                _rejected = verdict.Error;
                WakeConnectionWaiters(verdict.Error);
                CoreWaiters.RejectAllAwaiting(verdict.Error!);
                refused = TakeOverForDisconnectLocked(handlerFailure: null, out retiredCts).Takeover;
            }
            else
            {
                ws = null;
                lock (_messageProcessorLock)
                {
                    processor = DetachMessageProcessor();
                }

                session.End(settle: false);
                retry = true;
            }
        }

        if (refused is Takeover takeover)
        {
            retiredCts?.Cancel();
            retiredCts?.Dispose();
            await FinishRejectionAsync(session, takeover, verdict.Error!).ConfigureAwait(false);
        }
        else if (retry)
        {
            await FinishRetryAsync(session, socket, verdict.Reason, processor).ConfigureAwait(false);
        }
        else if (abandoned)
        {
            // Whoever ends a session closes its socket. Nobody had ended this one: a user has put
            // another socket into the field, and this one would stay open behind his back.
            CloseSocketIntentionally(socket);
        }

        return false;
    }

    /// <summary>
    /// Gets the verdict of the step, whatever the step does. Never throws.
    /// </summary>
    private async Task<SessionAdmission> RunAdmissionStepAsync(ConnectionSession session)
    {
        Task<SessionAdmission> step;
        try
        {
            ValueTask<SessionAdmission> started = CoreAdmitSessionAsync(new SessionRequests(this, session), session.StepToken);
            if (started.IsCompletedSuccessfully)
            {
                session.MarkStepReturned();
                return started.Result;
            }

            step = started.AsTask();
        }
        catch (Exception error)
        {
            session.MarkStepReturned();
            return SessionAdmission.Retry(error.Message);
        }

        // Also looks at the failure of a step that nobody waits for any more.
        _ = step.ContinueWith(
            finished =>
            {
                _ = finished.Exception;
                session.MarkStepReturned();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        try
        {
            TimeSpan limit = CoreAdmissionTimeout;
            using CancellationTokenSource timer = new CancellationTokenSource();
            Task first = await Task.WhenAny(step, session.Ended, Task.Delay(limit, timer.Token)).ConfigureAwait(false);
            timer.Cancel();

            if (ReferenceEquals(first, step))
            {
                return await step.ConfigureAwait(false);
            }

            return SessionAdmission.Retry(
                ReferenceEquals(first, session.Ended) ? "the session has ended" : $"no verdict within {limit.TotalSeconds:F1} seconds (ignored messages: {session.IgnoredFrames})");
        }
        catch (Exception error)
        {
            return SessionAdmission.Retry(error.Message);
        }
    }

    /// <summary>
    /// Ends an attempt whose session was not admitted and sees to the next one.
    /// </summary>
    /// <remarks>
    /// Only the requests of this session are rejected: nothing else could be sent on it. The reconnect
    /// loop, if this was its attempt, waits until the end of this method, so that the status below
    /// cannot come after one of the next session.
    /// </remarks>
    private async Task FinishRetryAsync(
        ConnectionSession session,
        WebSocketClient socket,
        string? reason,
        (Task? Task, CancellationTokenSource? Cts) processor)
    {
        try
        {
            SetConnectionState(
                XrpConnectionState.RestoringConnection,
                message: $"The session was not admitted: {reason ?? "no verdict"}. Reconnecting...",
                severity: ConnectionCloseSeverity.Warning,
                reconnect: BuildReconnectInfo(),
                announcingGeneration: session.Generation);
            RejectRequestsOf(session, SweptBy(ConnectionTransitionKind.Reconnect, url));

            await AwaitMessageProcessorExitAsync(processor.Task, processor.Cts).ConfigureAwait(false);

            StartReconnectLoop(session.Generation, lost: session);
        }
        finally
        {
            session.Settle();

            // Not marked as closed by the user, as for a failing OnConnected handler: OnceClose must
            // treat it as a real close.
            socket.Cancel();
            socket.Disconnect();
        }
    }

    /// <summary>
    /// Announces a refusal that is already in effect, and closes the socket.
    /// </summary>
    private async Task FinishRejectionAsync(ConnectionSession session, Takeover refused, SessionRejectedException error)
    {
        WebSocketClient socket = refused.Socket!;
        try
        {
            SetConnectionState(
                XrpConnectionState.Disconnected,
                message: $"The session was refused: {error.Message}",
                severity: ConnectionCloseSeverity.Error,
                stopReason: ConnectionStopReason.Rejected,
                announcingGeneration: refused.Generation);
            RejectRequestsOf(session, error);

            await refused.ProcessorExit.ConfigureAwait(false);
        }
        finally
        {
            // Taken by this path, so nobody else closes it, whatever a status handler has started.
            CloseSocketIntentionally(socket);
        }
    }

    // The credentials are not for a node that is not admitted; the others are the transport's own.
    private static readonly string[] ReservedFields = { "admin_user", "admin_password", "id", "command" };

    private async Task<JsonElement> SendOnSessionAsync(
        ConnectionSession session,
        string command,
        JsonObject? parameters,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        foreach (string reserved in ReservedFields)
        {
            if (parameters?.ContainsKey(reserved) == true)
            {
                throw new ArgumentException($"'{reserved}' cannot be a parameter of a request on a session.", nameof(parameters));
            }
        }

        RequestTarget target;
        lock (_transitionLock)
        {
            target = new RequestTarget(session, session.Socket!, CoreOptions, ForAdmission: true);
            if (!IsUsableLocked(target))
            {
                throw SessionIsOver();
            }
        }

        return (JsonElement)await SendPreparedAsync(
            options => CoreRequests.RegisterCore(command, parameters, options.RequestTimeout, credentials: null, cancellationToken),
            target).ConfigureAwait(false);
    }

    private sealed class SessionRequests : ISessionRequests
    {
        private readonly LedgerConnection _connection;
        private readonly ConnectionSession _session;

        public SessionRequests(LedgerConnection connection, ConnectionSession session)
        {
            _connection = connection;
            _session = session;
        }

        public long SessionId => _session.SessionId;

        public Task<JsonElement> SendAsync(string command, JsonObject? parameters, CancellationToken cancellationToken)
        {
            Task<JsonElement> answer = _connection.SendOnSessionAsync(_session, command, parameters, cancellationToken);

            // A step may leave a request behind that nobody awaits; the end of the session rejects it,
            // and that must not reach the application as an unobserved exception.
            _ = answer.ContinueWith(
                failed => failed.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return answer;
        }
    }
}
