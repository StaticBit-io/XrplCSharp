using System;
using System.Linq;
using System.Text.Json;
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

    /// <summary>
    /// Reads an envelope. A stream message never has an id in it: an update of <c>path_find</c> repeats the one of the
    /// request that started the search, and can overtake the answer to it. With the id it would end that request.
    /// </summary>
    /// <exception cref="JsonException">
    /// The frame is not an object, or it has a wrong member and is neither a stream message nor an error, or says
    /// <c>success</c>.
    /// </exception>
    internal static ResponseEnvelope ReadEnvelope(byte[] frame)
    {
        ResponseEnvelope envelope = ReadAnyEnvelope(frame);
        return envelope.Type is string type && StreamTypes.All.Contains(type) ? envelope with { Id = null } : envelope;
    }

    /// <summary>
    /// Reads an envelope, also one whose <c>error</c>, <c>error_message</c> or <c>error_exception</c> is not a text, as
    /// a gateway in front of a node may send. Otherwise the request would wait for its timeout with the answer there.
    /// </summary>
    private static ResponseEnvelope ReadAnyEnvelope(byte[] frame)
    {
        try
        {
            return ResponseEnvelope.Read(frame);
        }
        catch (JsonException)
        {
            using JsonDocument document = JsonDocument.Parse(frame);
            JsonElement root = document.RootElement;

            // An event must not be lost for a member of the envelope that it does not need.
            if (root.ValueKind == JsonValueKind.Object && StreamTypes.Of(root) is string stream)
                return new ResponseEnvelope { Type = stream, HasWarnings = Has(root, "warning") || Has(root, "warnings") };

            if (root.ValueKind != JsonValueKind.Object || !(Has(root, "error") || Has(root, "error_message") || Has(root, "error_exception")))
                throw;

            // The node has carried the request out. Told that it was refused, the caller of a submit would send again.
            if (root.TryGetProperty("status", out JsonElement status) && status.ValueKind == JsonValueKind.String
                && status.ValueEquals("success"u8))
            {
                throw;
            }

            return new ResponseEnvelope
            {
                Id = root.TryGetProperty("id", out JsonElement id) && id.ValueKind == JsonValueKind.String
                    && id.TryGetGuid(out Guid parsed) ? parsed : null,
                Status = "error",
                HasError = true,
            };
        }
    }

    private static bool Has(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null;

    /// <inheritdoc/>
    protected override ResponseEnvelope CoreReadEnvelope(byte[] frame) => ReadEnvelope(frame);

    /// <inheritdoc/>
    protected override object CoreCreateResult(ResponseEnvelope envelope, byte[]? frame, Type resultType) =>
        new XahauAnswer(envelope, frame ?? throw new ArgumentNullException(nameof(frame)));

    /// <inheritdoc/>
    protected override Exception CoreCreateNodeError(ResponseEnvelope envelope, byte[] frame) =>
        new XahauNodeException(XahauRawJson.Own(frame));
}
