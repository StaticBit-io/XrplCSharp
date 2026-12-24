using System;
using System.Collections.Generic;

namespace Xrpl.Client;

public partial class Connection
{
    public class ConnectionOptions
    {
        /// <summary>
        /// Raw <c>user:password</c> pair sent as an HTTP Basic <c>Authorization</c> header on the
        /// WebSocket upgrade handshake. Matches the <c>authorization</c> option of xrpl.js.
        /// </summary>
        /// <remarks>
        /// rippled itself does not check Basic auth on the ws/wss handshake — its <c>user</c>/<c>password</c>
        /// port-stanza settings only apply to plain HTTP JSON-RPC. This option is for reaching a node behind a
        /// reverse proxy or a provider that requires Basic auth. For admin commands over ws/wss use
        /// <see cref="AdminUser"/>/<see cref="AdminPassword"/> instead.
        /// Ignored under WebAssembly — the browser WebSocket API cannot set request headers.
        /// </remarks>
        public string authorization { get; set; }

        /// <summary>
        /// Extra HTTP headers to put on the WebSocket upgrade handshake.
        /// </summary>
        /// <remarks>Ignored under WebAssembly — the browser WebSocket API cannot set request headers.</remarks>
        public Dictionary<string, string> headers { get; set; }

        /// <summary>
        /// Admin user for rippled's <c>admin_user</c> port-stanza setting.
        /// </summary>
        /// <remarks>
        /// Unlike <see cref="authorization"/>, these credentials travel inside the JSON body of every
        /// request — that is the only mechanism rippled accepts for admin commands over ws/wss.
        /// Both <see cref="AdminUser"/> and <see cref="AdminPassword"/> must be set for them to be sent.
        /// </remarks>
        public string AdminUser { get; set; }

        /// <summary>
        /// Admin password for rippled's <c>admin_password</c> port-stanza setting. See <see cref="AdminUser"/>.
        /// </summary>
        public string AdminPassword { get; set; }

        /// <summary>
        /// Timeout for individual API requests after connection is established.
        /// This controls how long to wait for a response to a single request (e.g., account_info, submit).
        /// Default: 40 seconds.
        /// </summary>
        public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(40);

        /// <summary>
        /// The largest request, in UTF-8 bytes of its JSON, the client sends. A larger one fails
        /// with <see cref="Exceptions.RequestTooLargeException"/> before it leaves. 0 or less sends
        /// every request. Default: 1,000,000, the limit of xrpld 3.5.0.
        /// </summary>
        /// <remarks>
        /// xrpld 3.5.0 closes the WebSocket with code 1009, without a reply, on a message over
        /// 1,000,000 bytes, which drops every other request in flight on the connection. Raise the
        /// limit only for a server that accepts more.
        /// </remarks>
        public int MaxRequestBytes { get; set; } = 1_000_000;

        /// <summary>
        /// Timeout for a single WebSocket connection attempt.
        /// If the connection cannot be established within this time, it will fail and trigger reconnection logic.
        /// Should be shorter than ConnectionAcquisitionTimeout to allow multiple retry attempts.
        /// Default: 30 seconds.
        /// </summary>
        public TimeSpan ConnectionAttemptTimeout { get; set; } = TimeSpan.FromSeconds(20);

        /// <summary>
        /// Gets or sets the base delay interval used between automatic reconnection attempts.
        /// </summary>
        public TimeSpan ReconnectBaseDelay { get; set; } = TimeSpan.FromSeconds(2);

        /// <summary>
        /// Gets or sets the maximum delay between automatic reconnection attempts after a disconnection.
        /// </summary>
        /// <remarks>This value determines the upper bound for the time interval between
        /// reconnection attempts. If the connection is lost, the delay between retries will not exceed this value,
        /// even if a backoff strategy is used.</remarks>
        public TimeSpan ReconnectMaxDelay { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Gets or sets the maximum number of times the system will attempt to reconnect after a disconnection.
        /// </summary>
        /// <remarks>Set this property to limit how many reconnection attempts are made before
        /// giving up. A value of 0 disables automatic reconnection.</remarks>
        public int MaxReconnectAttempts { get; set; } = 5;

        /// <summary>
        /// Gets or sets a value indicating whether the operation should stop after reaching the maximum number of
        /// attempts.
        /// </summary>
        /// <remarks>Set this property to <see langword="true"/> to prevent further retries once
        /// the maximum attempt count is reached. If set to <see langword="false"/>, the operation may continue
        /// beyond the maximum attempts, depending on the retry policy.</remarks>
        public bool StopAfterMaxAttempts { get; set; } = true;

        /// <summary>
        /// Gets or sets a value indicating whether to use a custom ping<br/>
        /// implementation instead of the default behavior.
        /// </summary>
        public bool UseCustomPing { get; set; } = true;

        /// <summary>
        /// Gets or sets a value indicating whether to enable periodic background health monitoring of the WebSocket connection.<br/>
        /// When enabled, the local connection state is checked every <see cref="HealthCheckInterval"/>. If the WebSocket is
        /// detected as no longer Open, an automatic reconnection is triggered.<br/>
        /// This check does not send any network requests — it only inspects the local connection state.<br/>
        /// Automatically enabled when <see cref="UseCustomPing"/> is set to <see langword="true"/>.<br/>
        /// Default: <see langword="false"/>.
        /// </summary>
        /// <remarks>
        /// On its own this detects only a socket the runtime already knows is gone. A peer that vanished without
        /// closing leaves the socket Open, and the only signal for that is silence - which is a signal only when
        /// something is expected to arrive. That is what <see cref="UseCustomPing"/> adds: keepalive pings whose
        /// answers keep the activity clock moving, so <see cref="InactivityTimeout"/> can mean "the node stopped
        /// answering". Without pings an idle connection - no subscriptions, no requests - receives nothing at all,
        /// and silence would declare a healthy socket dead every <see cref="InactivityTimeout"/>; so the inactivity
        /// check runs only when <see cref="UseCustomPing"/> is enabled.
        /// </remarks>
        public bool UseCheckHealth { get; set; } = false;

        /// <summary>
        /// Gets or sets how often the background health check runs — the timer that notices a socket
        /// which is no longer Open and hands the client to the fast-reconnect path.<br/>
        /// Default: 20 seconds, the interval this check has always used.
        /// </summary>
        /// <remarks>
        /// Exposed primarily so tests can exercise the ping and fast-reconnect paths without waiting
        /// out the default interval; those paths were previously unreachable from a unit test, which
        /// is why they went uncovered through several fixes. Lowering it in production only makes the
        /// state check more frequent — it sends no network requests of its own.
        /// </remarks>
        public TimeSpan HealthCheckInterval { get; set; } = TimeSpan.FromSeconds(20);

        /// <summary>
        /// Gets or sets how long a connection may go without any inbound activity before the health
        /// check treats it as dead and hands it to the fast-reconnect path.<br/>
        /// Applies only when <see cref="UseCustomPing"/> is enabled.<br/>
        /// Default: 60 seconds, the threshold this check has always used.
        /// </summary>
        /// <remarks>
        /// A socket whose peer vanished stays <c>Open</c> until the next I/O, so silence is the only
        /// signal that reaches the client - and it is a signal only while keepalive pings are being
        /// sent, because an idle connection with no subscriptions receives nothing by design. With
        /// <see cref="UseCustomPing"/> off this value is not consulted; see the remarks on
        /// <see cref="UseCheckHealth"/>. Exposed together with <see cref="HealthCheckInterval"/> so
        /// the fast-reconnect path is reachable from a test in under a second instead of over a minute.
        /// </remarks>
        public TimeSpan InactivityTimeout { get; set; } = TimeSpan.FromSeconds(60);

        /// <summary>
        /// Gets or sets the policy that determines how failed requests are handled.
        /// </summary>
        /// <remarks>
        /// Use this property to specify the strategy for handling request failures,<br/>
        /// such as whether to retry, delay, or fail immediately.<br/>
        /// The selected policy affects how the system responds to transient errors or network issues.</remarks>
        public RequestFailurePolicy RequestPolicy { get; set; } = RequestFailurePolicy.WaitForConnection;

        /// <summary>
        /// Maximum time to wait for connection when using WaitForConnection request policy.
        /// This is the total time allowed for multiple connection attempts, including retry delays.
        /// Must be >= ConnectionAttemptTimeout to allow at least one full connection attempt.
        /// Default: 30 seconds.
        /// </summary>
        public TimeSpan ConnectionAcquisitionTimeout { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>
        /// How many stream messages may wait for the consumer before the oldest are discarded.
        /// </summary>
        /// <remarks>
        /// Stream events are handed to a background reader through a bounded channel, so a slow
        /// handler never blocks the receive loop. What it does instead is fall behind, and past
        /// this many queued messages the oldest are dropped to make room -
        /// <see cref="Connection.DroppedStreamMessages"/> counts them.
        /// <para>
        /// Raise it for a consumer that must not miss events and can absorb the memory (each slot
        /// holds one frame); lower it to bound memory harder, accepting more loss. Default 10 000.
        /// </para>
        /// </remarks>
        public int StreamMessageQueueCapacity { get; set; } = 10000;
    }
}
