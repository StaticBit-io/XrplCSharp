using System;

namespace Xrpl.Client;

public enum ConnectionCloseSeverity
{
    Info,

    Warning,

    Error,
}

public enum RequestFailurePolicy
{
    ImmediateFail,

    WaitForConnection,
}

public enum XrpConnectionState
{
    Disconnected,

    Connecting,

    Connected,

    RestoringConnection,
}

/// <summary>
/// The kind of operation that moved the connection.
/// </summary>
/// <remarks>
/// <para>
/// Carried by <see cref="Xrpl.Client.Exceptions.ConnectionSupersededException"/>, which is how a
/// caller learns that its operation was overtaken - and by what. The reaction differs: another
/// <see cref="ChangeServer"/> put the client on a server the caller did not ask for, while
/// <see cref="Reconnect"/> means the health check rebuilt the connection to the same one.
/// </para>
/// <para>
/// <see cref="Disconnect"/> is reachable only on a request that was in flight when
/// <c>Disconnect()</c> swept it. An operation overtaken by a <c>Disconnect()</c> is told the
/// client is down - <see cref="Xrpl.Client.Exceptions.ClientDisconnectedException"/> - which is
/// what that path has always reported and what a caller catching
/// <see cref="Xrpl.Client.Exceptions.NotConnectedException"/> still expects.
/// </para>
/// </remarks>
public enum ConnectionTransitionKind
{
    /// <summary>A <c>Connect()</c> from the consumer.</summary>
    Connect,

    /// <summary>A <c>ChangeServer</c> from the consumer.</summary>
    ChangeServer,

    /// <summary>A <c>Disconnect()</c> or <c>DisconnectAndWaitAsync()</c> from the consumer.</summary>
    Disconnect,

    /// <summary>A reconnect the client started on its own, from the health check.</summary>
    Reconnect,
}

public class ReconnectInfo
{
    public int CurrentAttempt { get; set; }

    public int MaxAttempts { get; set; }

    public TimeSpan RemainingDelay { get; set; }
}

/// <summary>
/// Why the client stopped, on the notification that says it stopped.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="XrpConnectionState.Disconnected"/> is announced from every ending a connection can
/// have, and they call for different reactions: a consumer's own disconnect is not a failure, a
/// spent reconnect budget is a reason to try another server, and a broken <c>OnConnected</c>
/// handler is a reason to fix the handler rather than move away from a node that is answering.
/// Until now they differed only in the text of the message.
/// </para>
/// <para>
/// It lives here rather than in <see cref="ReconnectInfo"/> on purpose: filling that in on a
/// terminal notification would give <c>Reconnect != null</c> a second meaning, when consumers
/// read it as "a reconnect is in progress".
/// </para>
/// </remarks>
public enum ConnectionStopReason
{
    /// <summary>The notification is not a terminal one.</summary>
    None,

    /// <summary>The consumer called <c>Disconnect()</c> or <c>DisconnectAndWaitAsync()</c>.</summary>
    UserDisconnected,

    /// <summary>The reconnect loop spent its budget of attempts and stopped.</summary>
    ReconnectExhausted,

    /// <summary>The client gave up because its <c>OnConnected</c> handler kept failing.</summary>
    ConnectHandlerFailed,

    /// <summary>The connection was closed for good, with no reconnect to follow.</summary>
    ClosedPermanently,

    /// <summary>The library refused the node for good, for example because it serves another network.</summary>
    Rejected,
}

/// <summary>
/// How a wait for the connection ended.
/// </summary>
/// <remarks>
/// <para>
/// The same events <see cref="Xrpl.Client.Exceptions.NotConnectedException"/> and its subtypes
/// report, for callers who would rather read an answer than catch one: "it did not come back in
/// time" is something a caller has to act on, not an exceptional event.
/// </para>
/// <para>
/// A <c>bool</c> would fold "timed out", "gave up" and "nothing is running" into one <c>false</c>,
/// which is the confusion this whole family of types exists to remove. Two things stay exceptions:
/// cancellation through the caller's own token, which is the .NET convention, and an invalid
/// timeout, which is a mistake by the caller rather than an outcome of the connection.
/// </para>
/// </remarks>
public enum ConnectionWaitOutcome
{
    /// <summary>The connection is up.</summary>
    Connected,

    /// <summary>It did not come up within the time allowed.</summary>
    TimedOut,

    /// <summary>The reconnect loop spent its budget and stopped.</summary>
    ReconnectExhausted,

    /// <summary>
    /// The consumer disconnected the client. The counterpart of
    /// <see cref="ConnectionStopReason.UserDisconnected"/>, and named after it: the two enums are
    /// two views of one event, and a pair that agrees on the event while disagreeing on its name
    /// is a pair nothing can check.
    /// </summary>
    UserDisconnected,

    /// <summary>The client gave up because its <c>OnConnected</c> handler kept failing.</summary>
    ConnectHandlerFailed,

    /// <summary>
    /// The node closed the connection with a code this client does not reconnect after, and no
    /// reconnect was started. The counterpart of
    /// <see cref="ConnectionStopReason.ClosedPermanently"/>.
    /// </summary>
    ClosedPermanently,

    /// <summary>There is no connection and no attempt to make one: <c>Connect()</c> is due.</summary>
    NotConnecting,

    /// <summary>
    /// The library refused the node for good. The counterpart of
    /// <see cref="ConnectionStopReason.Rejected"/>.
    /// </summary>
    Rejected,
}

public class ConnectionStatusInfo
{
    public string Message { get; set; }

    public ConnectionCloseSeverity Severity { get; set; }

    public ReconnectInfo? Reconnect { get; set; }

    public XrpConnectionState ConnectionState { get; set; }

    /// <inheritdoc cref="ConnectionStopReason"/>
    public ConnectionStopReason StopReason { get; set; }
}
