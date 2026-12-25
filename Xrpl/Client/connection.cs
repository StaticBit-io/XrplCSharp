using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;

using Xrpl.Client.Exceptions;
using Xrpl.Client.Json;
using Xrpl.Core;
using Xrpl.Models.Methods;
using Xrpl.Models.Subscriptions;

using Timer = System.Timers.Timer;

// https://github.com/XRPLF/xrpl.js/blob/main/packages/xrpl/src/client/connection.ts

namespace Xrpl.Client;

public class Connection : LedgerConnection
{
    public event OnServerWarning OnServerWarning;

    public event OnLedgerClosed OnLedgerClosed;

    public event OnTransaction OnTransaction;

    public event OnValidationReceived OnValidationReceived;

    public event OnManifestReceived OnManifestReceived;

    public event OnPeerStatusChange OnPeerStatusChange;

    public event OnConsensusPhase OnConsensusPhase;

    public event OnPathFind OnPathFind;

    public event OnBookChanges OnBookChanges;

    public event OnServerStatus OnServerStatus;

    public static string Base64Encode(string plainText)
    {
        var plainTextBytes = System.Text.Encoding.UTF8.GetBytes(plainText);
        return Convert.ToBase64String(plainTextBytes);
    }

    public static string Base64Decode(string base64EncodedData)
    {
        var base64EncodedBytes = Convert.FromBase64String(base64EncodedData);
        return System.Text.Encoding.UTF8.GetString(base64EncodedBytes);
    }

    /// <summary>
    /// The settings of a <see cref="Connection"/>. All of them are inherited from
    /// <see cref="TransportOptions"/>.
    /// </summary>
    public class ConnectionOptions : TransportOptions
    {
    }

    // The public fields below stay on this class. The runtime does not look for a field in a base
    // class, so an application compiled against an earlier version would not find them there.

    // Volatile: this is the connectivity gate. It is written only under _transitionLock - by the
    // takeover that begins a transition and by ConnectCoreAsync installing that transition's
    // socket - and read lock-free by ShouldBeConnected/State/CheckIfNotConnected.
    public volatile WebSocketClient ws;

    public Timer timer;

    // A view of the one place that holds the options, so that server and options are still
    // published together. The constructor and ChangeServer let nothing but a ConnectionOptions in.
    // A subclass can hand something else to CoreChangeServerAsync, against its contract; every read
    // here throws InvalidCastException then.
    public ConnectionOptions config => (ConnectionOptions)CoreOptions;

    public RequestManager requestManager = new();

    public ConnectionManager connectionManager = new();

    public Connection(string server, ConnectionOptions? options = null)
        : base(server, options ?? new ConnectionOptions())
    {
    }

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected override LedgerRequestManager CoreRequests => requestManager;

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected override ConnectionManager CoreWaiters => connectionManager;

#pragma warning disable CS0420 // The base class reads and writes the reference through Volatile.
    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected override ref WebSocketClient CoreSocket => ref ws;
#pragma warning restore CS0420

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected override ref Timer CoreAttemptTimer => ref timer;

    /// <inheritdoc/>
    /// <remarks>
    /// Every session is admitted at once, so this is only about a socket that opened too late to become the
    /// connection. Its messages have always been passed on.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected override bool CoreIgnoresFramesBeforeAdmission => false;

    /// <summary>
    /// Moves the client to another server: retires the current session and connects to
    /// <paramref name="server"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is a transition of the connection and it can be superseded by a later one - a
    /// <c>Disconnect()</c>, another <c>ChangeServer</c>, a <c>Connect()</c> - issued while it is
    /// still under way, from another thread or from a consumer callback it runs. It then stops
    /// where it is, leaves the rest to the operation that took over, and tells the caller:
    /// <see cref="NotConnectedException"/> when a <c>Disconnect()</c> won, because the client is
    /// down; <see cref="OperationCanceledException"/> when anything else won, because the client
    /// is connecting, or connected, somewhere this call did not ask for. It used to reset the
    /// disconnect and connect anyway - the client online after the consumer took it down.
    /// </para>
    /// <para>
    /// The old session is retired in the background whatever happens, and the switch is
    /// announced through <see cref="OnSessionEnded"/> before the new connection is opened.
    /// </para>
    /// </remarks>
    public Task ChangeServer(
        string server,
        ConnectionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        CoreChangeServerAsync(server, options, cancellationToken);

    public async Task<XrplResponse<Dictionary<string, object>>> Request(
        Dictionary<string, object> request,
        TimeSpan? timeout = null,
        RequestFailurePolicy? policyOverride = null,
        CancellationToken cancellationToken = default)
    {
        object resolved = await SendToXrplAsync(
            request,
            CommandOf(request),
            request is not null && request.TryGetValue("api_version", out object version) && Models.Transactions.Common.TryGetUInt32(version, out uint known) ? known : null,
            options => requestManager.Prepare(request, timeout ?? options.RequestTimeout, cancellationToken, CoreGetAdminCredentials(options)),
            policyOverride,
            cancellationToken);
        return XrplResponse.From<Dictionary<string, object>>(resolved);
    }

    public async Task<XrplResponse<T>> GRequest<T, R>(
        R request,
        TimeSpan? timeout = null,
        RequestFailurePolicy? policyOverride = null,
        CancellationToken cancellationToken = default)
    {
        BaseRequest known = request as BaseRequest;
        object resolved = await SendToXrplAsync(
            request,
            known is not null ? known.Command : RequestManager.CommandOf(request),
            known?.ApiVersion,
            options => requestManager.PrepareG<T, R>(request, timeout ?? options.RequestTimeout, cancellationToken, CoreGetAdminCredentials(options)),
            policyOverride,
            cancellationToken);
        return XrplResponse.From<T>(resolved);
    }

    // A node takes the name of the command from "method" when there is no "command".
    private static string CommandOf(Dictionary<string, object> request) =>
        request is not null && (request.TryGetValue("command", out object name) || request.TryGetValue("method", out name))
            ? name?.ToString()
            : null;

    // The node of the newest session. A subclass that decides about sessions itself and does not call this
    // class leaves it null, or on an earlier session: its nodes are not asked.
    private SessionNode _node;

    /// <summary>The session the newest node was met on, whether it is still there or not.</summary>
    internal long? NewestSessionId => Volatile.Read(ref _node)?.SessionId;

    /// <inheritdoc/>
    /// <remarks>
    /// Admits at once and sends nothing. It keeps the way to ask this very node what network it belongs to, which
    /// is done when the first transaction needs to know: a client that only reads sends no request for it.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected override ValueTask<SessionAdmission> CoreAdmitSessionAsync(ISessionRequests session, CancellationToken cancellationToken)
    {
        SessionNode node = new SessionNode(session);
        SessionNode before = Volatile.Read(ref _node);
        // An attempt that was overtaken can come here late, and must not hide the newer session.
        while (before is null || before.SessionId < node.SessionId)
        {
            SessionNode found = Interlocked.CompareExchange(ref _node, node, before);
            if (ReferenceEquals(found, before))
            {
                break;
            }

            before = found;
        }

        return base.CoreAdmitSessionAsync(session, cancellationToken);
    }

    /// <summary>
    /// Sends a request. A transaction goes only to a node that does not belong to Xahau, on the session the node was
    /// asked on: the client can be on another node by the time it writes.
    /// </summary>
    private async Task<object> SendToXrplAsync(
        object request,
        string command,
        uint? apiVersion,
        Func<TransportOptions, PendingRequest> prepare,
        RequestFailurePolicy? policyOverride,
        CancellationToken cancellationToken)
    {
        if (!ForeignNetwork.IsSubmission(command))
        {
            return command is "server_info" or "server_state"
                ? await SendAndLearnAsync(prepare, policyOverride, cancellationToken)
                : await CoreSendAsync(prepare, policyOverride, cancellationToken);
        }

        ForeignNetwork.ThrowIfForeignSubmission(request);

        while (true)
        {
            SessionNode node = await RequireXrplNodeAsync(wait: true, apiVersion, policyOverride, cancellationToken);
            if (node is null)
            {
                return await CoreSendAsync(prepare, policyOverride, cancellationToken);
            }

            bool prepared = false;
            try
            {
                return await CoreSendAsync(node.SessionId, options =>
                {
                    prepared = true;
                    return prepare(options);
                });
            }
            catch (DisconnectedException) when (!prepared)
            {
                // The session ended after the question, and nothing was written: the next node is asked.
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    /// <summary>
    /// Sends <c>server_info</c> or <c>server_state</c> and keeps what the answer says about the node, so that nobody has
    /// to ask again.
    /// </summary>
    private async Task<object> SendAndLearnAsync(
        Func<TransportOptions, PendingRequest> prepare,
        RequestFailurePolicy? policyOverride,
        CancellationToken cancellationToken)
    {
        // A request is written on the session that is there, or on a later one. If this one is still the
        // newest when the answer is in, it is the one that answered.
        SessionNode node = Volatile.Read(ref _node);
        bool isPresent = node is not null && CoreAdmittedSessionId == node.SessionId;
        object resolved = await CoreSendAsync(prepare, policyOverride, cancellationToken);

        if (isPresent && ReferenceEquals(node, Volatile.Read(ref _node)))
        {
            if (node.Known is null && (resolved as ResolvedResponse)?.Envelope?.RawResult is { IsEmpty: false } result)
            {
                node.Learn(NodeIdentity.Read(result.ToJsonElement()));
            }

            WarnIfForeign(node);
        }

        return resolved;
    }

    /// <summary>
    /// Makes sure that the node of the present session does not belong to Xahau, and asks it if that is not known.
    /// </summary>
    /// <remarks>
    /// A node that answers with an error, not at all, or without saying what it is, is not refused: many proxies and
    /// older servers do not say. The transaction itself is checked in any case.
    /// </remarks>
    /// <param name="wait">
    /// Waits for the connection by the policy. Otherwise there is nothing to refuse while there is no session, and the
    /// answer is null.
    /// </param>
    /// <param name="apiVersion">Sent with the question.</param>
    /// <param name="policyOverride">Used instead of the policy of the options.</param>
    /// <param name="cancellationToken">Gives the wait up.</param>
    /// <returns>The node, or null when the session is not known to this class.</returns>
    /// <exception cref="ForeignNetworkException">The node belongs to Xahau.</exception>
    internal async Task<SessionNode> RequireXrplNodeAsync(
        bool wait,
        uint? apiVersion,
        RequestFailurePolicy? policyOverride,
        CancellationToken cancellationToken)
    {
        int attempts = Math.Max(1, config.MaxReconnectAttempts);
        for (int attempt = 1; ; attempt++)
        {
            long? sessionId = wait
                ? await CoreWaitForSessionAsync(policyOverride, cancellationToken)
                : CoreAdmittedSessionId;
            SessionNode node = Volatile.Read(ref _node);
            if (sessionId is null || node is null || node.SessionId < sessionId)
            {
                return null;
            }

            // A later one means that the session has just been replaced.
            if (node.SessionId == sessionId)
            {
                NodeIdentity identity = default;
                try
                {
                    identity = await node.ReadAsync(apiVersion).WaitAsync(cancellationToken);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    if (CoreAdmittedSessionId != sessionId)
                    {
                        if (!wait)
                        {
                            return null;
                        }

                        if (attempt >= attempts)
                        {
                            throw;
                        }

                        continue;
                    }
                }

                if (identity.IsForeign)
                {
                    WarnIfForeign(node);
                    throw ForeignNetwork.NodeRefusal(identity);
                }

                return node;
            }

            if (!wait)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Asks the node what it is for <c>Connect()</c>, and fails when that fails.
    /// </summary>
    /// <returns>What it says, or null when the session is not known to this class.</returns>
    internal async Task<NodeIdentity?> ReadNodeForConnectAsync(uint? apiVersion, CancellationToken cancellationToken)
    {
        while (true)
        {
            long? sessionId = await CoreWaitForSessionAsync(policyOverride: null, cancellationToken);
            SessionNode node = Volatile.Read(ref _node);
            if (sessionId is null || node is null || node.SessionId < sessionId)
            {
                return null;
            }

            if (node.SessionId == sessionId)
            {
                NodeIdentity identity = await node.ReadForConnectAsync(apiVersion).WaitAsync(cancellationToken);
                WarnIfForeign(node);
                return identity;
            }
        }
    }

    /// <summary>
    /// Tells <c>OnWarning</c> once per session that the node belongs to Xahau. Without a handler the warning is kept for
    /// one that comes later.
    /// </summary>
    private void WarnIfForeign(SessionNode node)
    {
        if (node.Known is { IsForeign: true } identity && CoreHasWarningHandler && node.TryTakeWarning())
        {
            // Not on the way of the caller, as with the warnings of a response.
            _ = Task.Run(() => CoreRaiseWarningAsync(ForeignNetwork.WarningCode, ForeignNetwork.ReadingWarning(identity)));
        }
    }

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected override string CoreDescribeError(Exception error) => XrplErrorClassifier.Classify(error).UserMessage;

    /// <inheritdoc/>
    /// <remarks>
    /// Materializes the text only when something is actually listening: rippled attaches a
    /// warning to every response under load and on a reporting-mode server, so building a
    /// UTF-16 copy for a callback nobody registered would put back, page after page,
    /// exactly the allocation the response path exists to avoid.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected override async Task CoreDispatchWarningsAsync(ResponseEnvelope envelope, byte[] frame)
    {
        BaseResponse response = (BaseResponse)envelope.Document;
        string text = null;
        string Text() => text ??= Encoding.UTF8.GetString(frame);

        if (response.Warning != null && CoreHasWarningHandler)
        {
            await CoreRaiseWarningAsync(response.Warning, Text());
        }

        if (response.Warnings is { Count: > 0 } && OnServerWarning is not null)
        {
            await OnServerWarning.Invoke(response.Warnings, Text());
        }
    }

    /// <summary>
    /// Processes a single stream message (transaction, ledger, etc.) in the background.
    /// This is the async version of stream handling, decoupled from the receive loop.
    /// </summary>
    /// <remarks>
    /// Takes the frame rather than text for the same reason the response path does: a stream
    /// message is not wrapped in a "result" envelope, so the frame IS the event, and each typed
    /// event pairs itself with it through <see cref="BaseStream.AttachFrame(byte[])"/> - the same
    /// mechanism <see cref="RequestManager.HandleResponse(byte[])"/> uses for <see cref="BaseResponse"/>
    /// - so a consumer's <see cref="BaseStream.Raw"/> is the exact bytes rippled sent, not a
    /// re-encode of a string that was itself decoded from them. Text is materialized only for
    /// <see cref="OnWarning"/>/<see cref="OnServerWarning"/>/<see cref="OnError"/>, which predate
    /// this change and still take a string, and only when something is listening.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected override async Task CoreDispatchStreamAsync(byte[] frame)
    {
        // Lazily materialized, and shared by every caller below: rippled can attach both warnings
        // to the same message, and a null frame - OnMessage(null), routed rather than raised at
        // the entry point - must not throw again here, out of the very report that is supposed to
        // surface it.
        string text = null;
        string Text() => text ??= (frame is null ? null : Encoding.UTF8.GetString(frame));

        BaseResponse data;
        try
        {
            data = JsonSerializer.Deserialize<BaseResponse>(frame, XrplJsonOptions.Default);
        }
        catch (Exception error)
        {
            if (CoreHasErrorHandler)
            {
                await CoreRaiseErrorAsync("error", "badMessage", error.Message, Text());
            }
            return;
        }

        if (data.Warning != null && CoreHasWarningHandler)
        {
            await CoreRaiseWarningAsync(data.Warning, Text());
        }

        if (data.Warnings is { Count: > 0, } && OnServerWarning is not null)
        {
            await OnServerWarning.Invoke(data.Warnings, Text());
        }

        // Process stream messages by type
        if (data.Type != null)
        {
            Enum.TryParse(value: data.Type.ToString(), result: out ResponseStreamType type);
            switch (type)
            {
                case ResponseStreamType.ledgerClosed:
                {
                    var response = JsonSerializer.Deserialize<LedgerStream>(frame, XrplJsonOptions.Default);
                    response.AttachFrame(frame);
                    if (OnLedgerClosed is not null)
                    {
                        await OnLedgerClosed.Invoke(response)!;
                    }
                    break;
                }

                case ResponseStreamType.validationReceived:
                {
                    var response = JsonSerializer.Deserialize<ValidationStream>(frame, XrplJsonOptions.Default);
                    response.AttachFrame(frame);
                    if (OnValidationReceived is not null)
                    {
                        await OnValidationReceived.Invoke(response)!;
                    }
                    break;
                }

                case ResponseStreamType.transaction:
                {
                    var response = JsonSerializer.Deserialize<TransactionStream>(frame, XrplJsonOptions.Default);
                    response.AttachFrame(frame);
                    if (OnTransaction is not null)
                    {
                        await OnTransaction.Invoke(response)!;
                    }
                    break;
                }

                case ResponseStreamType.peerStatusChange:
                {
                    var response = JsonSerializer.Deserialize<PeerStatusStream>(frame, XrplJsonOptions.Default);
                    response.AttachFrame(frame);
                    if (OnPeerStatusChange is not null)
                    {
                        await OnPeerStatusChange.Invoke(response)!;
                    }
                    break;
                }

                case ResponseStreamType.consensusPhase:
                {
                    var response = JsonSerializer.Deserialize<ConsensusStream>(frame, XrplJsonOptions.Default);
                    response.AttachFrame(frame);
                    if (OnConsensusPhase is not null)
                    {
                        await OnConsensusPhase.Invoke(response)!;
                    }
                    break;
                }

                case ResponseStreamType.path_find:
                {
                    var response = JsonSerializer.Deserialize<PathFindStream>(frame, XrplJsonOptions.Default);
                    response.AttachFrame(frame);
                    if (OnPathFind is not null)
                    {
                        await OnPathFind.Invoke(response)!;
                    }
                    break;
                }

                case ResponseStreamType.manifestReceived:
                {
                    var response = JsonSerializer.Deserialize<ManifestStream>(frame, XrplJsonOptions.Default);
                    response.AttachFrame(frame);
                    if (OnManifestReceived is not null)
                    {
                        await OnManifestReceived.Invoke(response)!;
                    }
                    break;
                }

                case ResponseStreamType.bookChanges:
                {
                    var response = JsonSerializer.Deserialize<BookChangesStream>(frame, XrplJsonOptions.Default);
                    response.AttachFrame(frame);
                    if (OnBookChanges is not null)
                    {
                        await OnBookChanges.Invoke(response)!;
                    }
                    break;
                }

                case ResponseStreamType.serverStatus:
                {
                    var response = JsonSerializer.Deserialize<ServerStatusStream>(frame, XrplJsonOptions.Default);
                    response.AttachFrame(frame);
                    if (OnServerStatus is not null)
                    {
                        await OnServerStatus.Invoke(response)!;
                    }
                    break;
                }

                case ResponseStreamType.error:
                {
                    var response = JsonSerializer.Deserialize<ErrorResponse>(frame, XrplJsonOptions.Default);
                    response.AttachFrame(frame);
                    if (CoreHasErrorHandler)
                    {
                        await CoreRaiseErrorAsync(response.Error, response.ErrorMessage, response.ErrorCode?.ToString(), response);
                    }

                    break;
                }
            }
        }
    }
}
