using System;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Json;
using Xahau.Models.Common;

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

    internal XahauConnection(string server, XahauNetwork network, TransportOptions options, TimeSpan admissionTimeout)
        : base(server, options)
    {
        _network = network;
        _admissionTimeout = admissionTimeout;
    }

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

    internal Task ChangeServerAsync(string server, TransportOptions? options, CancellationToken cancellationToken) =>
        CoreChangeServerAsync(server, options, cancellationToken);

    /// <summary>
    /// Checks a request and sends it. The only way by which one leaves this library, except the <c>server_info</c> of the
    /// admission and the pings of the transport: a check that belongs before every request belongs here.
    /// </summary>
    /// <param name="request">The request with its command. It is changed, so nobody else may hold it.</param>
    /// <param name="cancellationToken">Gives the request up.</param>
    internal async Task<(string Command, XahauAnswer Answer)> SendAsync(JsonObject request, CancellationToken cancellationToken)
    {
        string command = OutgoingRequest.Check(request, _network);
        object answer = await CoreSendAsync(
            options =>
            {
                // Registering with a cancelled token fails the request and still writes it.
                cancellationToken.ThrowIfCancellationRequested();
                return _requests.Register(
                    command, request, options.RequestTimeout, CoreGetAdminCredentials(options), cancellationToken);
            },
            policyOverride: null,
            cancellationToken).ConfigureAwait(false);
        return (command, (XahauAnswer)answer);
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
                _network.Id, id, currency, currencyIsNotText: namesCurrency && currency is null));
        }

        return SessionAdmission.Accepted;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A server or a proxy in front of it can close normally at any time, and that must not end a client that is meant
    /// to run for months. 1000 is named here so that this does not depend on the default.
    /// </remarks>
    protected override bool CoreReconnectsAfterClose(int? code) => code == 1000 || base.CoreReconnectsAfterClose(code);

    /// <inheritdoc/>
    protected override string CoreDescribeError(Exception error) => error.Message;

    /// <inheritdoc/>
    /// <remarks>
    /// Only <c>warning</c> has an event. The entries of <c>warnings</c> are in the response the caller gets.
    /// </remarks>
    protected override Task CoreDispatchWarningsAsync(ResponseEnvelope envelope, byte[] frame) => RaiseWarningAsync(frame);

    /// <inheritdoc/>
    protected override async Task CoreDispatchStreamAsync(byte[]? frame)
    {
        ResponseEnvelope envelope;
        try
        {
            envelope = XahauRequestManager.ReadEnvelope(frame!);
        }
        catch (Exception error)
        {
            string? text = frame is null ? null : Encoding.UTF8.GetString(frame);
            await CoreRaiseErrorAsync("error", "badMessage", error.Message, text).ConfigureAwait(false);
            return;
        }

        if (envelope.HasWarnings)
            await RaiseWarningAsync(frame!).ConfigureAwait(false);

        // The typed streams join here, by envelope.Type. What is left with an error goes to OnError, not only
        // "type":"error": a gateway has shapes of its own. The late answer to a request that was given up has an id
        // and is nobody's error any more.
        if (envelope.HasError && envelope.Id is null && CoreHasErrorHandler)
        {
            XahauNodeException report = new(XahauRawJson.Own(frame!));
            await CoreRaiseErrorAsync(report.Error, report.ErrorMessage, report.ErrorCode?.ToString(), report.Answer.ToString())
                .ConfigureAwait(false);
        }
    }

    private Task RaiseWarningAsync(byte[] frame) =>
        CoreHasWarningHandler && XahauAnswer.ReadWarnings(frame).Warning is string warning
            ? CoreRaiseWarningAsync(warning, Secrets.Mask(Encoding.UTF8.GetString(frame)))
            : Task.CompletedTask;
}
