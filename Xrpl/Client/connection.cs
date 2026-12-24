using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

using Xrpl.AddressCodec;
using Xrpl.Client.Exceptions;
using Xrpl.Client.Json;
using Xrpl.Models.Methods;
using Xrpl.Models.Subscriptions;

using static System.Runtime.InteropServices.JavaScript.JSType;
using static Xrpl.Client.RequestManager;

using Timer = System.Timers.Timer;

// https://github.com/XRPLF/xrpl.js/blob/main/packages/xrpl/src/client/connection.ts

namespace Xrpl.Client;

public partial class Connection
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

    // Volatile: this is the connectivity gate. It is written only under _transitionLock - by the
    // takeover that begins a transition and by ConnectCoreAsync installing that transition's
    // socket - and read lock-free by ShouldBeConnected/State/CheckIfNotConnected.
    public volatile WebSocketClient ws;

    public Timer timer;

    public ConnectionOptions config { get; private set; }

    public RequestManager requestManager = new();

    public ConnectionManager connectionManager = new();

    public Connection(string server, ConnectionOptions? options = null)
    {
        url = server;
        config = options ?? new ConnectionOptions();

        ValidateConfig();
    }

    public async Task<XrplResponse<Dictionary<string, object>>> Request(
        Dictionary<string, object> request,
        TimeSpan? timeout = null,
        RequestFailurePolicy? policyOverride = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureConnectionForRequest(policyOverride, cancellationToken);

        var _request = requestManager.CreateRequest(request, timeout: timeout ?? config.RequestTimeout, adminCredentials: GetAdminCredentials(), cancellationToken: cancellationToken);
        SendOrReject(_request.Id, _request.Message);

        object resolved = await _request.Promise;
        return XrplResponse.From<Dictionary<string, object>>(resolved);
    }

    public async Task<XrplResponse<T>> GRequest<T, R>(
        R request,
        TimeSpan? timeout = null,
        RequestFailurePolicy? policyOverride = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureConnectionForRequest(policyOverride, cancellationToken);

        var _request = requestManager.CreateGRequest<T, R>(request, timeout: timeout ?? config.RequestTimeout, adminCredentials: GetAdminCredentials(), cancellationToken: cancellationToken);
        SendOrReject(_request.Id, _request.Message);

        object resolved = await _request.Promise;
        return XrplResponse.From<T>(resolved);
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
    private async Task ProcessStreamMessageAsync(byte[] frame)
    {
        lastActivityTime = DateTime.UtcNow;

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
            if (OnError is not null)
            {
                await OnError?.Invoke(error: "error", errorMessage: "badMessage", error.Message, Text())!;
            }
            return;
        }

        if (data.Warning != null && OnWarning is not null)
        {
            await OnWarning.Invoke(data.Warning, Text());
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
                    if (OnError is not null)
                    {
                        await OnError.Invoke(response.Error, response.ErrorMessage, response.ErrorCode?.ToString(), response);
                    }

                    break;
                }
            }
        }
    }
}
