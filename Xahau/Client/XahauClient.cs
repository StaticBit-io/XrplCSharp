using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Json;
using Xahau.Models.Methods;
using Xahau.Models.Subscriptions;

using Xrpl.Client;
using Xrpl.Core;

namespace Xahau.Client;

/// <summary>A WebSocket client for one Xahau network. It refuses to work with a node of any other.</summary>
/// <remarks>
/// <para>
/// Each time a connection opens, automatic reconnects included, the client asks the node with <c>server_info</c> for its
/// <c>network_id</c> and its native currency. Until the node has given the id of <see cref="Network"/>, nothing else is
/// sent: requests wait, and <see cref="Connect"/> does not return. Another id, none, or a currency other than
/// <c>XAH</c> is final. A node that names no currency is accepted for <see cref="XahauNetwork.Mainnet"/> and
/// <see cref="XahauNetwork.Testnet"/> only. An error, or no answer within 10 seconds, is a failed attempt, and the client
/// tries again.
/// </para>
/// <para>
/// <b>Credentials.</b> <see cref="TransportOptions.AdminUser"/> and <see cref="TransportOptions.AdminPassword"/> go only
/// to an admitted node. <see cref="TransportOptions.authorization"/> and <see cref="TransportOptions.headers"/>, which a
/// proxy may need, are part of the handshake: they reach the server before anything is known about it, so make sure of
/// its address. The address itself is written into messages and logs; keep keys out of it.
/// </para>
/// <para>
/// <b>It can stop for good.</b> By default it gives up after five failed attempts to connect in a row
/// (<see cref="TransportOptions.MaxReconnectAttempts"/>, <see cref="TransportOptions.StopAfterMaxAttempts"/>). A program that
/// is to wait for its node for as long as it takes clears the second. <see cref="IXahauClient.HasStopped"/> tells such an end
/// from a passing trouble.
/// </para>
/// <para>All members can be used from several threads.</para>
/// </remarks>
public sealed class XahauClient : IXahauClient
{
    // How long DisposeAsync waits for the close to be answered; a node that is gone answers nothing.
    private static readonly TimeSpan CloseLimit = TimeSpan.FromSeconds(5);

    private readonly XahauConnection _connection;
    private int _disposed;

    /// <summary>Creates a client. It connects when <see cref="Connect"/> is called.</summary>
    /// <param name="server">The address of the server, <c>ws://</c> or <c>wss://</c>.</param>
    /// <param name="network">The network the server has to be of.</param>
    /// <param name="options">
    /// The settings of the connection; without them the defaults. The client keeps the object: do not change it later.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="network"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="server"/> is not such an address, or <paramref name="options"/> has an unusable value.
    /// </exception>
    public XahauClient(string server, XahauNetwork network, TransportOptions? options = null)
        : this(server, network, options, admissionTimeout: TimeSpan.FromSeconds(10))
    {
    }

    internal XahauClient(string server, XahauNetwork network, TransportOptions? options, TimeSpan admissionTimeout)
    {
        CheckServer(server);
        ArgumentNullException.ThrowIfNull(network);
        Network = network;
        _connection = new XahauConnection(server, network, options ?? new TransportOptions(), admissionTimeout);

        // Passed on by this class and not attached directly: the transport gives the text of a message it could not
        // read as it came.
        _connection.OnError += RaiseErrorAsync;
    }

    /// <inheritdoc/>
    public event OnError? OnError;

    /// <inheritdoc/>
    public event OnWarning? OnWarning
    {
        add => _connection.OnWarning += value;
        remove => _connection.OnWarning -= value;
    }

    /// <inheritdoc/>
    public event OnConnected? OnConnected
    {
        add => _connection.OnConnected += value;
        remove => _connection.OnConnected -= value;
    }

    /// <inheritdoc/>
    public event OnDisconnect? OnDisconnect
    {
        add => _connection.OnDisconnect += value;
        remove => _connection.OnDisconnect -= value;
    }

    /// <inheritdoc/>
    public event OnSessionEnded? OnSessionEnded
    {
        add => _connection.OnSessionEnded += value;
        remove => _connection.OnSessionEnded -= value;
    }

    /// <inheritdoc/>
    public event OnPing? OnPing
    {
        add => _connection.OnPing += value;
        remove => _connection.OnPing -= value;
    }

    /// <inheritdoc/>
    public event Action<ConnectionStatusInfo>? OnConnectionStatus
    {
        add => _connection.OnConnectionStatus += value;
        remove => _connection.OnConnectionStatus -= value;
    }

    /// <inheritdoc/>
    public event Func<IReadOnlyList<XahauWarning>, string, Task>? OnServerWarning
    {
        add => _connection.OnServerWarning += value;
        remove => _connection.OnServerWarning -= value;
    }

    /// <inheritdoc/>
    public event Func<LedgerStream, Task>? OnLedgerClosed
    {
        add => _connection.OnLedgerClosed += value;
        remove => _connection.OnLedgerClosed -= value;
    }

    /// <inheritdoc/>
    public event Func<TransactionStream, Task>? OnTransaction
    {
        add => _connection.OnTransaction += value;
        remove => _connection.OnTransaction -= value;
    }

    /// <inheritdoc/>
    public event Func<ProposedTransactionStream, Task>? OnProposedTransaction
    {
        add => _connection.OnProposedTransaction += value;
        remove => _connection.OnProposedTransaction -= value;
    }

    /// <inheritdoc/>
    public event Func<BookChangesResponse, Task>? OnBookChanges
    {
        add => _connection.OnBookChanges += value;
        remove => _connection.OnBookChanges -= value;
    }

    /// <inheritdoc/>
    public event Func<XahauPathFindUpdate, Task>? OnPathFind
    {
        add => _connection.OnPathFind += value;
        remove => _connection.OnPathFind -= value;
    }

    /// <inheritdoc/>
    public event Func<ServerStatusStream, Task>? OnServerStatus
    {
        add => _connection.OnServerStatus += value;
        remove => _connection.OnServerStatus -= value;
    }

    /// <inheritdoc/>
    public event Func<ValidationStream, Task>? OnValidationReceived
    {
        add => _connection.OnValidationReceived += value;
        remove => _connection.OnValidationReceived -= value;
    }

    /// <inheritdoc/>
    public event Func<ManifestStream, Task>? OnManifestReceived
    {
        add => _connection.OnManifestReceived += value;
        remove => _connection.OnManifestReceived -= value;
    }

    /// <inheritdoc/>
    public event Func<ConsensusStream, Task>? OnConsensusPhase
    {
        add => _connection.OnConsensusPhase += value;
        remove => _connection.OnConsensusPhase -= value;
    }

    /// <inheritdoc/>
    public event Func<PeerStatusStream, Task>? OnPeerStatusChange
    {
        add => _connection.OnPeerStatusChange += value;
        remove => _connection.OnPeerStatusChange -= value;
    }

    /// <inheritdoc/>
    public event Func<UnknownStream, Task>? OnUnknownStream
    {
        add => _connection.OnUnknownStream += value;
        remove => _connection.OnUnknownStream -= value;
    }

    /// <inheritdoc/>
    public XahauNetwork Network { get; }

    /// <inheritdoc/>
    public XrpConnectionState ConnectionState => _connection.CurrentConnectionState;

    /// <inheritdoc/>
    public long DroppedStreamMessages => _connection.DroppedStreamMessages;

    /// <inheritdoc/>
    public long StaleSessionFramesDropped => _connection.StaleSessionFramesDropped;

    /// <inheritdoc/>
    public long FallbackDispatchedStreamMessages => _connection.FallbackDispatchedStreamMessages;

    /// <inheritdoc/>
    public string Url() => _connection.GetUrl();

    /// <inheritdoc/>
    public bool IsConnected() => _connection.IsUsable;

    /// <inheritdoc/>
    public Task Connect(CancellationToken cancellationToken = default) =>
        OpenAsync(() => _connection.Connect(cancellationToken));

    /// <inheritdoc/>
    public Task Disconnect()
    {
        _connection.MarkClosed();
        return _connection.Disconnect();
    }

    /// <inheritdoc/>
    public Task DisconnectAndWaitAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        _connection.MarkClosed();
        return _connection.DisconnectAndWaitAsync(timeout, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task ChangeServer(string server, CancellationToken cancellationToken = default)
    {
        CheckServer(server);
        await OpenAsync(() => _connection.ChangeServerAsync(server, options: null, cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task ChangeServer(string server, TransportOptions options, CancellationToken cancellationToken = default)
    {
        CheckServer(server);
        ArgumentNullException.ThrowIfNull(options);
        await OpenAsync(() => _connection.ChangeServerAsync(server, options, cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<ConnectionWaitOutcome> WaitForConnectionOutcomeAsync(
        TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        _connection.WaitForConnectionOutcomeAsync(timeout, cancellationToken);

    /// <inheritdoc/>
    public async Task<XahauResponse<T>> Request<T>(XahauRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        JsonObject json = JsonSerializer.SerializeToNode(request, request.GetType(), XahauJsonOptions.Default)!.AsObject();
        if (request is Xahau.Models.Methods.XahauApiRequest method)
            method.Complete(json, Network);
        return await SendAsync<T>(json, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<XahauResponse<T>> Request<T>(
        string command, JsonObject? parameters = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(command);
        if (parameters?.ContainsKey("command") == true)
            throw new ArgumentException("The command is an argument of its own.", nameof(parameters));

        // A copy: the connection changes what it is given.
        JsonObject json = parameters is null ? new JsonObject() : parameters.DeepClone().AsObject();
        json["command"] = command;
        return await SendAsync<T>(json, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Starts to close the connection and does not wait for it.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _ = Disconnect();
    }

    /// <summary>Closes the connection and waits until the socket is closed, for 5 seconds at most.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            await DisconnectAndWaitAsync(CloseLimit).ConfigureAwait(false);
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    private async Task OpenAsync(Func<Task> open)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        Task opening = open();

        // Disposed between the look above and the start: that disconnect came too early to stop this.
        if (IsDisposed)
            await _connection.Disconnect().ConfigureAwait(false);
        try
        {
            await opening.ConfigureAwait(false);
        }
        catch (System.TimeoutException error)
        {
            throw OfTheLibrary(error);
        }
    }

    private async Task<XahauResponse<T>> SendAsync<T>(JsonObject request, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        string command;
        XahauAnswer answer;
        try
        {
            (command, answer) = await _connection.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (System.TimeoutException error)
        {
            throw OfTheLibrary(error);
        }
        return answer.Read<T>(command);
    }

    // The transport ends a wait for the connection with the TimeoutException of System, and every other wait with that of the
    // library: a caller gets one type. Its constructor takes no inner exception, so the original goes with the data.
    private static Xrpl.Client.Exceptions.TimeoutException OfTheLibrary(System.TimeoutException error)
    {
        Xrpl.Client.Exceptions.TimeoutException timeout = new(error.Message);
        timeout.Data[nameof(System.TimeoutException)] = error;
        return timeout;
    }

    private Task RaiseErrorAsync(string error, string errorMessage, string message, object data)
    {
        OnError? handler = OnError;
        return handler is null
            ? Task.CompletedTask
            : handler(error, errorMessage, MaskQuoted(message), data is string text ? Secrets.Mask(text) : data);
    }

    // The text of an exception can quote a message of the node. A plain sentence stays, whatever words it has.
    private static string MaskQuoted(string message) =>
        message is not null && message.Contains('{', StringComparison.Ordinal) ? Secrets.Mask(message) : message!;

    private static void CheckServer(string server)
    {
        // The address is not repeated: it can hold a password or a key.
        if (!Uri.TryCreate(server, UriKind.Absolute, out Uri? address) || address.Scheme is not ("ws" or "wss"))
            throw new ArgumentException("The address of the server has to begin with ws:// or wss://.", nameof(server));
    }
}
