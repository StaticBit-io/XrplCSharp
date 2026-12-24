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
        object resolved = await CoreSendAsync(
            options => requestManager.Prepare(request, timeout ?? options.RequestTimeout, cancellationToken, GetAdminCredentials(options)),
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
        object resolved = await CoreSendAsync(
            options => requestManager.PrepareG<T, R>(request, timeout ?? options.RequestTimeout, cancellationToken, GetAdminCredentials(options)),
            policyOverride,
            cancellationToken);
        return XrplResponse.From<T>(resolved);
    }

    /// <summary>
    /// rippled requires both <c>admin_user</c> and <c>admin_password</c>; a half-configured pair sends neither.
    /// </summary>
    // The transport has the same rule for its own requests, privately.
    private static AdminCredentials? GetAdminCredentials(TransportOptions options) =>
        string.IsNullOrEmpty(options.AdminUser) || string.IsNullOrEmpty(options.AdminPassword)
            ? null
            : new AdminCredentials(options.AdminUser, options.AdminPassword);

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
