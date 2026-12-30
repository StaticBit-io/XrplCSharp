using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Models.Methods;
using Xahau.Models.Subscriptions;

using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Core;

namespace Xahau.Client;

/// <summary>A connection to a node of one Xahau network, for injection and for tests.</summary>
/// <remarks>
/// <para>
/// Each time a connection opens, automatic reconnects included, the node is asked for its network before anything else is
/// sent. If it serves another one, the client stops, and every call throws <see cref="NetworkMismatchException"/>. Until
/// it has answered, every other message it sends is dropped and raises no event. Only the reason it gives when it closes
/// the connection is passed on, with <see cref="OnDisconnect"/> and <see cref="OnConnectionStatus"/>.
/// </para>
/// <para>
/// That proves the network of the node that answered, and of no other. Behind an address that several nodes share,
/// a gateway can pass a later request to a node of another network. Reading cannot be protected against that; a
/// transaction is, by the <c>NetworkID</c> that is signed with it.
/// </para>
/// <para>
/// After <c>Dispose</c> or <c>DisposeAsync</c>, connecting, changing the server and requests throw
/// <see cref="ObjectDisposedException"/>.
/// </para>
/// <para>
/// The events have the names they have in the client for the XRP Ledger, and <see cref="OnProposedTransaction"/> is an event
/// of its own: there, <c>OnTransaction</c> gives proposed transactions too. A handler must await what it
/// calls on the client and not block on it: until it has returned, the answer may not be read. What an
/// <see cref="OnDisconnect"/> handler throws goes to <see cref="OnError"/>, and the client reconnects all the same.
/// </para>
/// <para>
/// <b>Stream events</b>, from <see cref="OnLedgerClosed"/> to <see cref="OnUnknownStream"/>, need a
/// <see cref="SubscribeRequest"/>. Their messages are handled one after another in the order in which they came: the next one
/// waits until every handler of the last has finished. The answers to requests do not wait. What a handler throws goes to
/// <see cref="OnError"/> with the code <c>streamHandlerError</c>, a message that cannot be read with <c>badMessage</c>, and
/// the next message follows. After a reconnect, a handler that is still busy with a message of the old connection is left
/// to itself after 2 seconds and can then overlap the next one.
/// </para>
/// <para>
/// <b>Events can be missing.</b> The client does not subscribe again by itself; do it in <see cref="OnConnected"/>, which
/// comes after each admission. The node does not repeat what happened while there was no connection, and messages that were
/// still waiting for a handler when the connection ended are discarded. While handlers are slow, messages wait in a queue of
/// <see cref="TransportOptions.StreamMessageQueueCapacity"/> places; when it is full, the oldest is <b>discarded</b>.
/// <see cref="OnError"/> tells with the code <c>streamMessagesDropped</c> and their number as data, before the next message
/// is handled, so not as long as a handler does not return; <see cref="DroppedStreamMessages"/> tells at any time. A node
/// that falls more than 100 ledgers behind leaves out what it missed, transactions too: subscribe to the stream
/// <c>ledger</c> as well, and take an index that is not the next one for a gap.
/// </para>
/// <para>
/// <b>To fill a gap</b> for an account: first subscribe, then read <c>account_tx</c>
/// (<see cref="AccountTransactionsRequest"/>) from the last ledger of which you have seen anything, that ledger
/// <b>included</b>, because the connection can have ended in the middle of it. Handle each transaction once, by its hash:
/// some arrive both ways. The node may lag behind the one before, so if it does not know that ledger yet, ask again. After
/// <c>streamMessagesDropped</c>, read from the last ledger seen before that report.
/// </para>
/// <para>
/// <b>A gap in the stream of all transactions</b> (<c>transactions</c>), which an explorer follows, cannot be filled with
/// <c>account_tx</c>: read each ledger that is missing with <see cref="LedgerRequest"/>, with its transactions and expanded.
/// </para>
/// <para>
/// <b>A handler can close the client or change the server.</b> After <see cref="Disconnect"/> or <c>Dispose</c> the handlers
/// that have not begun are not called any more, not even for the same message. After <see cref="ChangeServer(string, CancellationToken)"/>
/// they still get that message, and none of those that were waiting. Inside a handler these calls can take 2 seconds
/// longer, because the client waits that long for the handler to return.
/// </para>
/// <para>
/// <b>A client of your own that hands requests on to another one</b> has to keep two promises that <see cref="XahauSubmit"/> gives.
/// It lets the exceptions of a submission through unchanged, and it does nothing after one that can throw: "refused before it was
/// processed" is read from the exception, and one from another request would say it about the submission. And what is submitted is
/// known for the client that was called: use the same one for everything, because a request that is sent through the inner client
/// is not known to the outer one, and the other way round.
/// </para>
/// <para>
/// Every type a member needs can be created in a test. A later version can add members to this interface, and an
/// implementation of your own, such as a fake in a test, then has to add them too.
/// </para>
/// </remarks>
public interface IXahauClient : IDisposable, IAsyncDisposable
{
    /// <summary>
    /// Whether an exception says that the client has stopped for good: no later request succeeds unless somebody brings it back.
    /// That is so when it has given up reconnecting, was disconnected, was never connected, has refused the node, was closed
    /// with a code after which it does not reconnect, gave up because the handler of <see cref="OnConnected"/> kept failing, or
    /// is disposed. With <c>false</c> a later attempt can succeed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="Connect"/> or <see cref="ChangeServer(string, CancellationToken)"/> brings it back, after a
    /// <see cref="NetworkMismatchException"/> only <see cref="ChangeServer(string, CancellationToken)"/>, and after
    /// <c>Dispose</c> nothing. When the options have credentials or headers, another server needs
    /// <see cref="ChangeServer(string, TransportOptions, CancellationToken)"/>: without options for it the change is refused.
    /// </para>
    /// <para>
    /// Ask only after <see cref="Connect"/> or <see cref="ChangeServer(string, CancellationToken)"/> has returned, about what
    /// <see cref="Request{T}(XahauRequest, CancellationToken)"/> throws, and about the <see cref="Exception.InnerException"/> of
    /// a <see cref="XahauOutcomeUnknownException"/>.
    /// </para>
    /// </remarks>
    /// <param name="error">The exception.</param>
    static bool HasStopped(Exception error)
        => error is ObjectDisposedException
            // The transport throws the base type for one failed attempt too, after which it goes on trying.
            || (error is NotConnectedException and not RequestRefusedException && error.GetType() != typeof(NotConnectedException));

    /// <summary>The network the client is for. It never changes.</summary>
    XahauNetwork Network { get; }

    /// <summary>
    /// The state of the connection as <see cref="OnConnectionStatus"/> announced it last. It is
    /// <see cref="XrpConnectionState.Connected"/> after the handlers of <see cref="OnConnected"/> have finished.
    /// </summary>
    XrpConnectionState ConnectionState { get; }

    /// <summary>
    /// How many stream messages were discarded because handlers were too slow for them, the oldest first. When it has
    /// grown, events are missing; <see cref="OnError"/> tells too. It counts over all connections of the client.
    /// </summary>
    long DroppedStreamMessages { get; }

    /// <summary>
    /// How many stream messages were discarded because they came from a connection the client had left. A few are normal
    /// after a reconnect.
    /// </summary>
    long StaleSessionFramesDropped { get; }

    /// <summary>
    /// How many stream messages went to the handlers without the queue, and so perhaps not in their order. That happens
    /// while a connection opens or closes.
    /// </summary>
    long FallbackDispatchedStreamMessages { get; }

    /// <summary>
    /// An error that belongs to no request: from the node or a gateway in front of it, a message that cannot be read,
    /// what a handler has thrown, or messages that were discarded. The text of a message from the node has its secrets masked.
    /// </summary>
    event OnError? OnError;

    /// <summary>
    /// The node will soon disconnect this client because of the load it causes. The second argument is the message that
    /// said so, with its secrets masked.
    /// </summary>
    event OnWarning? OnWarning;

    /// <summary>
    /// The client is connected to a node of <see cref="Network"/>, for the first time or again. Subscribe here: the node
    /// forgets subscriptions with the connection.
    /// </summary>
    event OnConnected? OnConnected;

    /// <summary>
    /// The socket has closed. The client connects again, also when the server has closed it normally (code 1000), unless
    /// the application has closed it or the code is 1002, 1003, 1007 or 1010. It gives up after
    /// <see cref="TransportOptions.MaxReconnectAttempts"/> failed attempts if
    /// <see cref="TransportOptions.StopAfterMaxAttempts"/> is set, as it is by default;
    /// <see cref="OnConnectionStatus"/> then says <see cref="ConnectionStopReason.ReconnectExhausted"/>.
    /// </summary>
    /// <remarks>
    /// <b>A handler that calls <c>ChangeServer</c> or <c>Connect</c> has to pause before it, and to limit its attempts.</b> The
    /// client dials at once, and when that fails it calls the handler again, inside the call that the first one still waits
    /// for. Its own pause and <see cref="TransportOptions.MaxReconnectAttempts"/> are for the attempts it makes by itself. So without
    /// a network, a handler without a pause dials without end, and its calls pile up in memory.
    /// <code>
    /// int failures = 0;
    /// client.OnConnected += () => { failures = 0; return Task.CompletedTask; };
    /// client.OnDisconnect += async (code, reason) =>
    /// {
    ///     // The event also comes when the application disconnects. After five failures the client goes on by itself.
    ///     if (stopping || ++failures > 5)
    ///         return;
    ///     await Task.Delay(TimeSpan.FromSeconds(1 &lt;&lt; failures));
    ///     // Asked again: a ChangeServer brings back a client that was stopped during the pause.
    ///     if (stopping)
    ///         return;
    ///     await client.ChangeServer(servers[failures % servers.Length]);
    /// };
    /// </code>
    /// <para>
    /// <b>A handler must not wait for something that the caller of <c>Connect</c> or <c>ChangeServer</c> holds</b>, such as a semaphore
    /// around both. Such a call waits for the handler of its failed attempt, and then neither goes on until the call ends with
    /// <see cref="Xrpl.Core.TransportOptions.ConnectionAcquisitionTimeout"/> or with its token. The client does not dial again
    /// before the handler of a refused connection has returned.
    /// </para>
    /// </remarks>
    event OnDisconnect? OnDisconnect;

    /// <summary>
    /// A connection has ended, in any way, and the subscriptions with it. It comes once for each connection that was
    /// admitted. Do not subscribe again here but in <see cref="OnConnected"/>.
    /// </summary>
    event OnSessionEnded? OnSessionEnded;

    /// <summary>
    /// The client pings the node to notice a dead connection. The text is <c>Ping</c> when it sends one and <c>Pong</c>
    /// when the answer has come, or <c>Ping/Pong</c> for one whose answer it does not wait for.
    /// </summary>
    event OnPing? OnPing;

    /// <summary>
    /// The state of the connection has changed. After a refusal because of the network the reason is
    /// <see cref="ConnectionStopReason.Rejected"/>.
    /// </summary>
    /// <remarks>
    /// An event is raised after the state has changed and outside the lock of the client, so under load one that a later change has
    /// overtaken can arrive after that one. What counts is <c>ConnectionState</c>.
    /// </remarks>
    event Action<ConnectionStatusInfo>? OnConnectionStatus;

    /// <summary>
    /// The node has something to say about itself, such as that it is amendment blocked: the entries of <c>warnings</c> of
    /// an answer or a stream message, with that message, its secrets masked. The node repeats them, some with each answer.
    /// For an answer it is raised apart from the stream events, and can overlap them; the entries are in
    /// <see cref="XahauResponse{T}.Warnings"/> too.
    /// </summary>
    event Func<IReadOnlyList<XahauWarning>, string, Task>? OnServerWarning;

    /// <summary>
    /// A ledger has been validated (stream <c>ledger</c>).
    /// </summary>
    event Func<LedgerStream, Task>? OnLedgerClosed;

    /// <summary>
    /// A transaction is in a validated ledger, applied or failed. From the streams <c>transactions</c> and
    /// <c>transactions_proposed</c>, for the accounts and for the books that were subscribed to. It can come more than once;
    /// see <see cref="TransactionStream"/>.
    /// </summary>
    event Func<TransactionStream, Task>? OnTransaction;

    /// <summary>
    /// The node has seen a transaction that is <b>not validated</b> and can still fail or vanish (stream
    /// <c>transactions_proposed</c> and proposed accounts). When it is validated, it comes with <see cref="OnTransaction"/>.
    /// </summary>
    event Func<ProposedTransactionStream, Task>? OnProposedTransaction;

    /// <summary>
    /// What was traded through the order books in a validated ledger (stream <c>book_changes</c>).
    /// </summary>
    event Func<BookChangesResponse, Task>? OnBookChanges;

    /// <summary>
    /// A new result, or the end, of the search that <see cref="PathFindCreateRequest"/> started.
    /// </summary>
    event Func<XahauPathFindUpdate, Task>? OnPathFind;

    /// <summary>
    /// The state or the load of the node has changed (stream <c>server</c>).
    /// </summary>
    event Func<ServerStatusStream, Task>? OnServerStatus;

    /// <summary>
    /// The node has received the vote of a validator (stream <c>validations</c>).
    /// </summary>
    event Func<ValidationStream, Task>? OnValidationReceived;

    /// <summary>
    /// The node has received the statement of a validator about its keys (stream <c>manifests</c>).
    /// </summary>
    event Func<ManifestStream, Task>? OnManifestReceived;

    /// <summary>
    /// The node has entered another phase of the consensus (stream <c>consensus</c>).
    /// </summary>
    event Func<ConsensusStream, Task>? OnConsensusPhase;

    /// <summary>
    /// A peer of the node has reported its state (stream <c>peer_status</c>, for administrators).
    /// </summary>
    event Func<PeerStatusStream, Task>? OnPeerStatusChange;

    /// <summary>
    /// The node has sent a message that this version of the library does not know. Its JSON is as it came, and secrets in it
    /// are not masked.
    /// </summary>
    event Func<UnknownStream, Task>? OnUnknownStream;

    /// <summary>The address of the server.</summary>
    string Url();

    /// <summary>
    /// Whether the client is connected and the node is one of <see cref="Network"/>, so that a request is sent without
    /// waiting.
    /// </summary>
    bool IsConnected();

    /// <summary>Connects, and returns when the node has proved to be one of <see cref="Network"/>.</summary>
    /// <param name="cancellationToken">Cancels the wait for the connection.</param>
    /// <exception cref="Xrpl.Client.Exceptions.TimeoutException">
    /// No connection within <see cref="TransportOptions.ConnectionAcquisitionTimeout"/>.
    /// </exception>
    /// <exception cref="NetworkMismatchException">The node serves another network.</exception>
    /// <exception cref="NotConnectedException">The client gave up, or was disconnected meanwhile.</exception>
    Task Connect(CancellationToken cancellationToken = default);

    /// <summary>Closes the connection. The client stays down until <see cref="Connect"/> is called.</summary>
    Task Disconnect();

    /// <summary>Closes the connection and waits until the socket is closed and cleaned up.</summary>
    /// <param name="timeout">How long to wait at most.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    Task DisconnectAndWaitAsync(TimeSpan timeout, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves to another server of the same network, with the options in use. <b>Credentials do not move</b>: when the options have
    /// admin credentials, an authorization or headers, and the new address has another scheme, host or port, this is refused. Give
    /// the options for the new server with the other overload then.
    /// </summary>
    /// <param name="server">Its address, <c>ws://</c> or <c>wss://</c>.</param>
    /// <param name="cancellationToken">Cancels the wait for the connection.</param>
    /// <exception cref="ArgumentException"><paramref name="server"/> is not such an address.</exception>
    /// <exception cref="InvalidOperationException">
    /// The options have credentials or headers, and the address is another server. The connection stays as it is.
    /// </exception>
    /// <exception cref="Xrpl.Client.Exceptions.TimeoutException">
    /// No connection within <see cref="TransportOptions.ConnectionAcquisitionTimeout"/>.
    /// </exception>
    /// <exception cref="NetworkMismatchException">The node serves another network. The client does not go back.</exception>
    /// <exception cref="NotConnectedException">The client gave up, or was disconnected meanwhile.</exception>
    Task ChangeServer(string server, CancellationToken cancellationToken = default);

    /// <summary>Moves to another server of the same network, with options of its own.</summary>
    /// <param name="server">Its address, <c>ws://</c> or <c>wss://</c>.</param>
    /// <param name="options">The options from now on, in place of all the previous ones.</param>
    /// <param name="cancellationToken">Cancels the wait for the connection.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="server"/> is not such an address, or <paramref name="options"/> has an unusable value.
    /// </exception>
    /// <exception cref="Xrpl.Client.Exceptions.TimeoutException">
    /// No connection within <see cref="TransportOptions.ConnectionAcquisitionTimeout"/>.
    /// </exception>
    /// <exception cref="NetworkMismatchException">The node serves another network. The client does not go back.</exception>
    /// <exception cref="NotConnectedException">The client gave up, or was disconnected meanwhile.</exception>
    Task ChangeServer(string server, TransportOptions options, CancellationToken cancellationToken = default);

    /// <summary>
    /// Waits until the client is connected and the node admitted, or until it is clear that this will not happen.
    /// </summary>
    /// <param name="timeout">How long to wait; by default <see cref="TransportOptions.ConnectionAcquisitionTimeout"/>.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>How the wait ended; <see cref="ConnectionWaitOutcome.Rejected"/> for a node of another network.</returns>
    Task<ConnectionWaitOutcome> WaitForConnectionOutcomeAsync(
        TimeSpan? timeout = null, CancellationToken cancellationToken = default);

    /// <summary>Sends a request and reads its result.</summary>
    /// <remarks>
    /// While the client connects, the request waits, unless <see cref="TransportOptions.RequestPolicy"/> says otherwise.
    /// If the connection ends after the request was written, it may have been carried out all the same.
    /// <para>
    /// A transaction in <c>submit</c>, <c>submit_multisigned</c> or <c>inject</c> is read and checked before it is sent, with the
    /// rules described at <see cref="XahauSubmit"/>. These commands take <c>tx_blob</c>, or <c>tx_json</c> for
    /// <c>submit_multisigned</c>, with <c>fail_hard</c> and <c>api_version</c>. Every other member is refused: the forms of
    /// <c>submit</c> in which the node gets a secret and signs, or makes the transaction itself, are not used.
    /// </para>
    /// <para>
    /// <b>No secret goes to a node.</b> The commands that take or make one are refused: <c>sign</c>, <c>sign_for</c>,
    /// <c>channel_authorize</c>, <c>wallet_propose</c> and <c>validation_create</c>, the last two although an administrator can have a
    /// use for them. So is every request with a member such as <c>secret</c>, <c>seed</c> or <c>password</c>, at any depth, and one with a
    /// family seed as a text of its own. So is an address with a user or a password in it, such as <c>https://user:password@host</c>:
    /// anything between <c>://</c> and a later <c>@</c> counts, so write an <c>@</c> of a path as <c>%40</c>. The logins of
    /// <c>subscribe</c> with a <c>url</c> are among all these. The admin credentials of the options are
    /// not affected: the client adds them itself. The name of a command has small letters, digits and underscores only, and a
    /// transaction that a request is about, as with <c>fee</c> and <c>simulate</c>, has to be readable and must not be for another network; a signed one has to name
    /// its network.
    /// </para>
    /// <para>
    /// <b>For a transaction use <see cref="XahauSubmit"/>.</b> When the connection fails here after a <c>submit</c> was written, the
    /// exception does not say that the transaction may have been submitted, and has nothing to find that out with.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Gives the request up. The node may still carry it out.</param>
    /// <exception cref="ArgumentException">
    /// The request holds an X-address whose flag "test" is not that of <see cref="Network"/>, a member that only the
    /// client sets, one that holds a secret, or one that a command that sends a transaction does not take here; or its command is
    /// refused. Nothing was sent.
    /// </exception>
    /// <exception cref="Wallet.XahauTransactionException">
    /// The transaction in the request is for another network, cannot be read, breaks a rule, or is not signed right. Nothing was
    /// sent.
    /// </exception>
    /// <exception cref="XahauNodeException">The node answered with an error.</exception>
    /// <exception cref="NetworkMismatchException">The node serves another network. Nothing was sent.</exception>
    /// <exception cref="NotConnectedException">There is no connection, and the client is not making one.</exception>
    /// <exception cref="DisconnectedException">The connection ended before the answer came.</exception>
    /// <exception cref="Xrpl.Client.Exceptions.TimeoutException">
    /// No answer within <see cref="TransportOptions.RequestTimeout"/>; or no connection within
    /// <see cref="TransportOptions.ConnectionAcquisitionTimeout"/>, and then nothing was sent. It is the type of the library for
    /// both, not <see cref="System.TimeoutException"/>.
    /// </exception>
    /// <exception cref="UnreadableResultException">
    /// The request was carried out, and its result is not a <typeparamref name="T"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The client has been disposed.</exception>
    Task<XahauResponse<T>> Request<T>(XahauRequest request, CancellationToken cancellationToken = default);

    /// <summary>Sends a command that has no model, and reads its result.</summary>
    /// <remarks>
    /// The same checks and exceptions as for a request object. A <c>submit</c> has no protection against a lost answer here either:
    /// see <see cref="XahauSubmit"/>.
    /// </remarks>
    /// <typeparam name="T">The type of the result, such as <see cref="System.Text.Json.JsonElement"/>.</typeparam>
    /// <param name="command">The name of the command.</param>
    /// <param name="parameters">Its other members. They are copied.</param>
    /// <param name="cancellationToken">Gives the request up. The node may still carry it out.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="command"/> is empty, or <paramref name="parameters"/> hold something that must not be sent.
    /// </exception>
    Task<XahauResponse<T>> Request<T>(
        string command, JsonObject? parameters = null, CancellationToken cancellationToken = default);
}
