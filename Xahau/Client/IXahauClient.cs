using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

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
/// The events have the names and the delegates they have in the client for the XRP Ledger. A handler must await what it
/// calls on the client and not block on it: until it has returned, the answer may not be read. What an
/// <see cref="OnDisconnect"/> handler throws goes to <see cref="OnError"/>, and the client reconnects all the same.
/// </para>
/// <para>Every type a member needs can be created in a test.</para>
/// </remarks>
public interface IXahauClient : IDisposable, IAsyncDisposable
{
    /// <summary>The network the client is for. It never changes.</summary>
    XahauNetwork Network { get; }

    /// <summary>
    /// The state of the connection as <see cref="OnConnectionStatus"/> announced it last. It is
    /// <see cref="XrpConnectionState.Connected"/> after the handlers of <see cref="OnConnected"/> have finished.
    /// </summary>
    XrpConnectionState ConnectionState { get; }

    /// <summary>How many stream messages were discarded because handlers were too slow for them.</summary>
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
    /// An error that belongs to no request, from the node or from a gateway in front of it. The text of a message from the node has its secrets masked.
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
    event Action<ConnectionStatusInfo>? OnConnectionStatus;

    /// <summary>The address of the server.</summary>
    string Url();

    /// <summary>
    /// Whether the client is connected and the node is one of <see cref="Network"/>, so that a request is sent without
    /// waiting.
    /// </summary>
    bool IsConnected();

    /// <summary>Connects, and returns when the node has proved to be one of <see cref="Network"/>.</summary>
    /// <param name="cancellationToken">Cancels the wait for the connection.</param>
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
    /// Moves to another server of the same network, with the options in use. Admin credentials and headers therefore go
    /// to the new server too; to change them, use the overload with options.
    /// </summary>
    /// <param name="server">Its address, <c>ws://</c> or <c>wss://</c>.</param>
    /// <param name="cancellationToken">Cancels the wait for the connection.</param>
    /// <exception cref="ArgumentException"><paramref name="server"/> is not such an address.</exception>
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
    /// </remarks>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Gives the request up. The node may still carry it out.</param>
    /// <exception cref="ArgumentException">
    /// The request holds an X-address whose flag "test" is not that of <see cref="Network"/>, or a member that only the
    /// client sets. Nothing was sent.
    /// </exception>
    /// <exception cref="XahauNodeException">The node answered with an error.</exception>
    /// <exception cref="NetworkMismatchException">The node serves another network. Nothing was sent.</exception>
    /// <exception cref="NotConnectedException">There is no connection, and the client is not making one.</exception>
    /// <exception cref="DisconnectedException">The connection ended before the answer came.</exception>
    /// <exception cref="Xrpl.Client.Exceptions.TimeoutException">No answer within <see cref="TransportOptions.RequestTimeout"/>.</exception>
    /// <exception cref="UnreadableResultException">
    /// The request was carried out, and its result is not a <typeparamref name="T"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The client has been disposed.</exception>
    Task<XahauResponse<T>> Request<T>(XahauRequest request, CancellationToken cancellationToken = default);

    /// <summary>Sends a command that has no model, and reads its result.</summary>
    /// <remarks>The same checks and exceptions as for a request object.</remarks>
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
