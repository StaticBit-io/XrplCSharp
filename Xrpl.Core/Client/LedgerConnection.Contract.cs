#nullable enable
using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.Client;

namespace Xrpl.Core;

/// <summary>
/// The WebSocket transport to a node of the XRP Ledger family: sessions, reconnection, requests
/// and the events that carry no model of a network.
/// </summary>
/// <remarks>
/// <para>
/// Made for the client libraries, not for applications. What the transport cannot know - the
/// fields a library declares, the request table, what a stream frame means, the text of an error -
/// it asks for through the abstract members.
/// </para>
/// <para>
/// No event and no overridable member that does work is called under a lock of the transport.
/// <see cref="CoreRequests"/>, <see cref="CoreWaiters"/>, <see cref="CoreSocket"/> and
/// <see cref="CoreAttemptTimer"/> are, and must only return a field.
/// </para>
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract partial class LedgerConnection
{
    /// <summary>
    /// Validates <paramref name="options"/> and keeps the object, not a copy. Calls no overridable
    /// member.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentException">The client cannot run with these options.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected LedgerConnection(string server, TransportOptions options)
    {
        url = server;
        CoreOptions = options ?? throw new ArgumentNullException(nameof(options));

        ValidateOptions(options);
    }

    /// <summary>
    /// The options in effect: the very object that was given last, to the constructor or to
    /// <see cref="CoreChangeServerAsync"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected TransportOptions CoreOptions { get; private set; }

    /// <summary>Whether <see cref="OnError"/> has a handler.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected bool CoreHasErrorHandler => OnError is not null;

    /// <summary>Whether <see cref="OnWarning"/> has a handler.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected bool CoreHasWarningHandler => OnWarning is not null;

    /// <summary>The table of the requests in flight.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected abstract LedgerRequestManager CoreRequests { get; }

    /// <summary>The callers that wait for the connection.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected abstract ConnectionManager CoreWaiters { get; }

    /// <summary>A reference to the field that holds the socket in use.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected abstract ref WebSocketClient? CoreSocket { get; }

    /// <summary>A reference to the field that holds the timer of the connection attempt.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected abstract ref System.Timers.Timer? CoreAttemptTimer { get; }

    /// <summary>
    /// Reads one stream frame and raises its event. The frames come one by one in the order of
    /// arrival, except those that did not go through the queue.
    /// </summary>
    /// <param name="frame">
    /// The whole frame, an array of exact size that nobody reuses. Null only after
    /// <c>OnMessage(null)</c>.
    /// </param>
    /// <remarks>
    /// What it throws is reported through <see cref="OnError"/> as <c>streamHandlerError</c>, and
    /// the next frame follows; an <see cref="OperationCanceledException"/> is dropped.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected abstract Task CoreDispatchStreamAsync(byte[]? frame);

    /// <summary>
    /// Raises the warnings of a response. Runs on a pool thread after the response has been
    /// completed, and only when <see cref="ResponseEnvelope.HasWarnings"/> is set.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected abstract Task CoreDispatchWarningsAsync(ResponseEnvelope envelope, byte[] frame);

    /// <summary>
    /// The text a user reads about an error in a response frame. Called on the receive loop, which
    /// waits for it.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected abstract string CoreDescribeError(Exception error);

    /// <summary>
    /// The address of the server and the options in effect, which belong together: read in one critical section, the one in
    /// which <see cref="CoreChangeServerAsync"/> replaces both. The address and <see cref="CoreOptions"/> read one after the other
    /// can be those of two servers.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected (string Server, TransportOptions Options) CoreServerInUse
    {
        get
        {
            lock (_transitionLock)
            {
                return (url, CoreOptions);
            }
        }
    }

    /// <summary>
    /// The reason that the server gave when it closed the connection, as it is put into events and exceptions. By default as
    /// it came. When it throws, the reason is left out and the close is handled all the same.
    /// </summary>
    /// <param name="reason">The reason in the close frame; null when there is none.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual string? CoreDescribeCloseReason(string? reason) => reason;

    /// <summary>
    /// Moves the client to another server. With no <paramref name="options"/> the current ones stay.
    /// </summary>
    /// <param name="server">The address of the server.</param>
    /// <param name="options">
    /// Must be of the type the library itself uses for its options. It is not checked: a library that
    /// shows <see cref="CoreOptions"/> under that type would fail on every later read.
    /// </param>
    /// <param name="cancellationToken">Cancels the wait for the new connection.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected Task CoreChangeServerAsync(string server, TransportOptions? options, CancellationToken cancellationToken) =>
        ChangeServerAsync(server, options, cancellationToken);

    /// <summary>
    /// Waits for the connection by the policy, registers a request, writes it and returns its result.
    /// </summary>
    /// <remarks>
    /// The request is written only on the session that was there when the wait ended. If that is over
    /// before the write, the request fails with <see cref="Xrpl.Client.Exceptions.DisconnectedException"/>,
    /// or with what the operation that ended it told the pending requests.
    /// </remarks>
    /// <param name="create">
    /// Registers the request, on the thread it is called on. It gets the options as they are after the wait, read once: the admin
    /// credentials and the default timeout have to come from this object, not from
    /// <see cref="CoreOptions"/>, which another thread can replace meanwhile together with the server.
    /// They are the options of the session the request is written on.
    /// Runs only when the client is connected, so a refused request leaves nothing in the table. It must hand
    /// <paramref name="cancellationToken"/> on to <c>CoreRegister</c> and must not throw after that
    /// call: nobody would remove the entry.
    /// </param>
    /// <param name="policyOverride">Used instead of <see cref="TransportOptions.RequestPolicy"/>.</param>
    /// <param name="cancellationToken">Cancels the wait for the connection.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected async Task<object> CoreSendAsync(
        Func<TransportOptions, PendingRequest> create,
        RequestFailurePolicy? policyOverride,
        CancellationToken cancellationToken)
    {
        RequestTarget target = await EnsureConnectionForRequest(policyOverride, cancellationToken);
        return await SendPreparedAsync(create, target);
    }

    /// <summary>
    /// The admin credentials of <paramref name="options"/>, or null. The node requires both
    /// <c>admin_user</c> and <c>admin_password</c>; a half-configured pair sends neither.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected static AdminCredentials? CoreGetAdminCredentials(TransportOptions options) =>
        string.IsNullOrEmpty(options.AdminUser) || string.IsNullOrEmpty(options.AdminPassword)
            ? null
            : new AdminCredentials(options.AdminUser, options.AdminPassword);

    /// <summary>
    /// Raises <see cref="OnError"/> and passes on what the handler throws. With several handlers all
    /// are called and only the last one is awaited.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected Task CoreRaiseErrorAsync(string? error, string? errorMessage, string? message, object? data)
    {
        OnError? handler = OnError;
        return handler is null ? Task.CompletedTask : handler.Invoke(error, errorMessage, message, data);
    }

    /// <summary>
    /// Raises <see cref="OnWarning"/>, in the way <see cref="CoreRaiseErrorAsync"/> does.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected Task CoreRaiseWarningAsync(string warning, string? message)
    {
        OnWarning? handler = OnWarning;
        return handler is null ? Task.CompletedTask : handler.Invoke(warning, message);
    }

    // The words are those of the server, and nothing about them may keep the client from handling the close.
    private string? DescribeCloseReasonSafely(string? reason)
    {
        try
        {
            return CoreDescribeCloseReason(reason);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // The report of a bad frame must not be lost to a second failure inside the library's reader.
    private string DescribeErrorSafely(Exception error)
    {
        try
        {
            return CoreDescribeError(error);
        }
        catch (Exception)
        {
            return error.Message;
        }
    }
}
