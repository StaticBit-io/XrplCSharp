using System;
using System.Text.Json.Nodes;
using System.Threading;

using Xahau.Json;

using Xrpl.Client;
using Xrpl.Core;

namespace Xahau.Client;

/// <summary>The requests in flight. Keeps no state of its own: two sockets can call it at once.</summary>
internal sealed class XahauRequestManager : LedgerRequestManager
{
    /// <summary>Gives a checked request its id and the credentials, and registers it.</summary>
    internal PendingRequest Register(
        string command,
        JsonObject request,
        TimeSpan timeout,
        AdminCredentials? credentials,
        CancellationToken cancellationToken)
    {
        Guid id = Guid.NewGuid();
        request["id"] = id.ToString();
        string message = CoreApplyAdminCredentials(request.ToJsonString(), credentials);
        return CoreRegister(id, message, () => command, typeof(XahauAnswer), timeout, cancellationToken);
    }

    /// <inheritdoc/>
    protected override object CoreCreateResult(ResponseEnvelope envelope, byte[]? frame, Type resultType) =>
        new XahauAnswer(envelope, frame ?? throw new ArgumentNullException(nameof(frame)));

    /// <inheritdoc/>
    protected override Exception CoreCreateNodeError(ResponseEnvelope envelope, byte[] frame) =>
        new XahauNodeException(XahauRawJson.Own(frame));
}
